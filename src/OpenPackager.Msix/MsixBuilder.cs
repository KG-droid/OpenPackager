using System.Diagnostics;
using System.Runtime.Versioning;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;

namespace OpenPackager.Msix;

/// <summary>Builds an MSIX from a project.</summary>
[SupportedOSPlatform("windows")]
public sealed class MsixBuilder : IPackageBuilder
{
    public PackageFormats Format => PackageFormats.Msix;

    public async Task<BuildResult> BuildAsync(PackageProject project, PathResolver paths, BuildOptions options, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var diagnostics = ProjectValidator.Validate(project, paths, PackageFormats.Msix).ToList();
        if (options.Validate && diagnostics.Any(d => d.Severity == Severity.Error)) throw new BuildException("The project has problems that must be fixed first.", diagnostics);
        var output = options.OutputPath ?? OutputPaths.For(project, paths, PackageFormats.Msix);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        var temp = output + ".building";
        try
        {
            await Task.Run(() => Build(project, paths, temp, diagnostics, progress, cancellationToken), cancellationToken);
            File.Move(temp, output, true);
            if (options.Sign) await PackageSigner.SignAsync(output, project.Signing, project.Product.Name, paths, progress, cancellationToken);
        }
        finally { File.Delete(temp); }
        progress?.Report(new($"Created {output}", 1));
        return new BuildResult(output, PackageFormats.Msix, watch.Elapsed, diagnostics);
    }

    /// <summary>The manifest a build would produce, for previews.</summary>
    public static XDocument PreviewManifest(PackageProject project, PathResolver paths, bool withEdits = true)
    {
        var resolved = ProjectResolver.Resolve(project, paths);
        var files = FilePaths(resolved);
        var manifest = ManifestEditor.Create(resolved, files.GetValueOrDefault);
        PackageSupport.Apply(manifest, resolved, Payloads(resolved, files), null);
        if (withEdits) ManifestEdits.Apply(manifest, project.Msix.ManifestEdits);
        return manifest;
    }

    /// <summary>The manifest without the changes of the manifest builder, and the paths of the files in the package.</summary>
    public static (XDocument Manifest, IReadOnlyList<string> Files) Preview(PackageProject project, PathResolver paths)
    {
        var resolved = ProjectResolver.Resolve(project, paths);
        var files = FilePaths(resolved);
        var manifest = ManifestEditor.Create(resolved, files.GetValueOrDefault);
        PackageSupport.Apply(manifest, resolved, Payloads(resolved, files), null);
        return (manifest, [.. files.Values, .. Applications(manifest).Where(PackageSupport.IsLauncher)]);
    }

    private static IEnumerable<string> Applications(XDocument manifest) => manifest.Descendants().Where(e => e.Name.LocalName == "Application").Select(a => (string?)a.Attribute("Executable") ?? "").Distinct();
    private static List<MsixPayload> Payloads(PackageProject project, Dictionary<string, string> targets) => [.. project.Files.Where(f => targets.ContainsKey(f.Id)).Select(f => new MsixPayload(targets[f.Id], f.SourcePath))];

    private static Dictionary<string, string> FilePaths(PackageProject project)
    {
        var folders = project.Files.Select(f => f.DirectoryId).Distinct().ToDictionary(d => d, project.GetMsixPath);
        return project.Files.Where(f => folders[f.DirectoryId] is not null).ToDictionary(f => f.Id, f => folders[f.DirectoryId] is { Length: > 0 } folder ? folder + "\\" + f.Name : f.Name);
    }

    private static void Build(PackageProject source, PathResolver paths, string path, ICollection<Diagnostic> diagnostics, IProgress<BuildProgress>? progress, CancellationToken cancellation)
    {
        progress?.Report(new("Collecting files", 0.005));
        var project = ProjectResolver.Resolve(source, paths);
        var targets = FilePaths(project);
        var work = Directory.CreateTempSubdirectory("openpackager-").FullName;
        try
        {
            var files = Payloads(project, targets);
            // A project with a resource index of its own names its own images in it.
            var indexed = files.Any(f => f.PackagePath.Equals(MsixAssets.IndexName, StringComparison.OrdinalIgnoreCase));
            foreach (var asset in MsixAssets.Create(project, work, indexed ? null : diagnostics))
                if (!files.Any(f => f.PackagePath.Equals(asset.PackagePath, StringComparison.OrdinalIgnoreCase))) files.Add(asset);
            if (project.Registry.Any(r => MsixRegistry.Locate(r) is not null))
            {
                var hives = Directory.CreateDirectory(Path.Combine(work, "hives")).FullName;
                MsixRegistry.Update(hives, [], project.Registry, project.Msi.Scope == InstallScope.PerUser);
                files.AddRange(Directory.EnumerateFiles(hives).Select(f => new MsixPayload(Path.GetFileName(f), f)));
            }
            var manifest = ManifestEditor.Create(project, targets.GetValueOrDefault);
            files.AddRange(PackageSupport.Apply(manifest, project, files, work, diagnostics));
            foreach (var lost in ManifestEdits.Apply(manifest, project.Msix.ManifestEdits))
                diagnostics.Add(new(Severity.Warning, $"A change to the manifest was left out, because {string.Join(" > ", lost.Path)} is not there any more.", "manifest", null, PackageFormats.Msix));
            if (project.Msix.ManifestEdits.Count > 0)
                foreach (var problem in ManifestSchema.Check(manifest, [.. files.Select(f => f.PackagePath)])) diagnostics.Add(new(Severity.Warning, "Manifest: " + problem.Text, "manifest", null, PackageFormats.Msix));
            MsixArchive.Write(path, files, manifest, progress, cancellation);
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } }
    }
}
