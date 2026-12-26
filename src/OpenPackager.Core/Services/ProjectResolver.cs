using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.FileSystemGlobbing;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Turns an editable project into one that is ready to build: absolute paths and collected folders.</summary>
public static class ProjectResolver
{
    public static PackageProject Resolve(PackageProject source, PathResolver paths)
    {
        var project = ProjectSerializer.Clone(source);
        project.Product.Version = paths.Expand(project.Product.Version, project);
        foreach (var file in project.Files) if (file.SourcePath.Length > 0) file.SourcePath = paths.Resolve(file.SourcePath);
        foreach (var folder in project.FolderSources) folder.SourceFolder = paths.Resolve(folder.SourceFolder);
        foreach (var item in project.Shortcuts) item.IconPath = paths.Resolve(item.IconPath);
        foreach (var item in project.Certificates) item.SourcePath = paths.Resolve(item.SourcePath);
        foreach (var item in project.Drivers) item.InfPath = paths.Resolve(item.InfPath);
        foreach (var item in project.Prerequisites) item.SourcePath = paths.Resolve(item.SourcePath);
        foreach (var item in project.CustomActions)
            if (item.Kind is CustomActionKind.CallEmbeddedDll or CustomActionKind.RunEmbeddedExe && item.ImportedBinary is null) item.Source = paths.Resolve(item.Source);
        foreach (var item in project.LogoImages) item.SourcePath = paths.Resolve(item.SourcePath);
        foreach (var item in project.SetupLanguages) item.LicensePath = paths.Resolve(item.LicensePath);
        project.Msi.PreviousPackage = paths.Resolve(project.Msi.PreviousPackage);
        project.Product.IconPath = paths.Resolve(project.Product.IconPath);
        project.Msi.LicensePath = paths.Resolve(project.Msi.LicensePath);
        project.SetupDesign.SideImagePath = paths.Resolve(project.SetupDesign.SideImagePath);
        project.SetupDesign.LogoPath = paths.Resolve(project.SetupDesign.LogoPath);
        project.Msix.LogoPath = paths.Resolve(project.Msix.LogoPath);
        project.Signing.PfxPath = paths.Resolve(project.Signing.PfxPath);
        CollectFolders(project);
        return project;
    }

    private static void CollectFolders(PackageProject project)
    {
        var existing = project.Files.Select(f => (f.DirectoryId, f.Name.ToLowerInvariant())).ToHashSet();
        var ids = project.Files.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var source in project.FolderSources)
        {
            foreach (var relative in EnumerateFiles(source))
            {
                var path = Path.Combine(source.SourceFolder, relative);
                var directoryId = source.DirectoryId;
                var parts = relative.Split('/', '\\');
                foreach (var part in parts[..^1]) directoryId = project.GetOrAddChild(directoryId, part).Id;
                // A file listed individually wins over the same file found in a folder.
                if (!existing.Add((directoryId, parts[^1].ToLowerInvariant()))) continue;
                var id = Names.UniqueId(FolderFileId(source, relative), ids);
                ids.Add(id);
                project.Files.Add(new FileItem { Id = id, SourcePath = path, DirectoryId = directoryId, Name = parts[^1], FeatureId = source.FeatureId, NeverOverwrite = source.NeverOverwrite, AlwaysOverwrite = source.AlwaysOverwrite });
            }
        }
        project.FolderSources.Clear();
    }

    /// <summary>The key a file collected from a folder will have, so shortcuts and services can point to it.</summary>
    public static string FolderFileId(FolderSource source, string relativePath) =>
        Names.MsiIdentifier($"{Path.GetFileName(relativePath)}_{Names.Hash(source.Id + "|" + relativePath.Replace('\\', '/').ToLowerInvariant())[..8]}");

    public static IEnumerable<string> EnumerateFiles(FolderSource source, string? resolvedFolder = null)
    {
        var folder = resolvedFolder ?? source.SourceFolder;
        if (!Directory.Exists(folder)) return [];
        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddIncludePatterns(Split(source.Include.Length == 0 ? "**/*" : source.Include));
        matcher.AddExcludePatterns(Split(source.Exclude));
        return matcher.GetResultsInFullPath(folder).Select(p => Path.GetRelativePath(folder, p).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase);
    }

    public static string[] Split(string list) => list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public static X509Certificate2 LoadCertificate(string path, string? password = null) =>
        Path.GetExtension(path).ToLowerInvariant() is ".pfx" or ".p12"
            ? X509CertificateLoader.LoadPkcs12FromFile(path, password)
            : X509CertificateLoader.LoadCertificateFromFile(path);
}
