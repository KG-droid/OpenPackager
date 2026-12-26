using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

/// <summary>Finds files that Windows Installer would not replace in an upgrade, because their version number did not go up.</summary>
public static class UpgradeChecker
{
    /// <param name="project">A resolved project, see <see cref="ProjectResolver"/>.</param>
    public static List<Diagnostic> Check(PackageProject project, string previousPackage, CancellationToken cancellationToken = default)
    {
        var result = new List<Diagnostic>();
        if (project.Msi.FileReplacement == FileReplacement.Always) return result;
        using var previous = MsiDocument.Open(previousPackage);
        string Key(PackageProject p, FileItem f) => (p.GetDisplayPath(f.DirectoryId) + "\\" + f.Name).ToLowerInvariant();
        var old = previous.Model.Files.DistinctBy(f => Key(previous.Model, f)).ToDictionary(f => Key(previous.Model, f));
        // An upgrade that removes the old product first also replaces files of the same version. Without one they stay.
        var keepsEqual = project.Msi.Upgrade == UpgradeBehavior.None;
        // Windows decides to skip the file while the newer one is there, and then removes that together with the old product.
        var outcome = keepsEqual ? "An upgrade would keep the old file." : "After an upgrade the file would be missing.";
        var same = new List<(FileItem New, FileItem Old, string Version)>();
        foreach (var file in project.Files.Where(f => f.SourcePath.Length > 0 && !f.AlwaysOverwrite && !f.NeverOverwrite && File.Exists(f.SourcePath)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!old.TryGetValue(Key(project, file), out var before) || before.AlwaysOverwrite || !Version.TryParse(before.Version, out var from)) continue;
            var facts = FileFacts.Read(file.SourcePath);
            if (!Version.TryParse(facts.Version, out var to)) Warn(file, $"'{file.Name}' has no version number, but the previous package has version {before.Version}. {outcome}");
            else if (to < from) Warn(file, $"'{file.Name}' is version {facts.Version}, older than {before.Version} in the previous package. {outcome}");
            else if (to == from && keepsEqual)
            {
                if (facts.Size != before.Size) Same(file, facts.Version!);
                else same.Add((file, before, facts.Version!));
            }
        }
        if (same.Count == 0) return result;

        // Equal version and size: only the content can tell.
        var folder = Directory.CreateTempSubdirectory("openpackager-").FullName;
        try
        {
            var wanted = same.ToDictionary(s => s.Old.Id, s => Path.Combine(folder, Names.Hash(s.Old.Id)));
            previous.ExtractFiles(f => wanted.GetValueOrDefault(f.Id), cancellationToken);
            foreach (var (file, before, version) in same)
                if (!File.ReadAllBytes(wanted[before.Id]).AsSpan().SequenceEqual(File.ReadAllBytes(file.SourcePath))) Same(file, version);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        return result;

        void Same(FileItem file, string version) => Warn(file, $"'{file.Name}' changed but is still version {version}. Windows would keep the old one.");
        void Warn(FileItem file, string message) => result.Add(new(Severity.Warning, message + " Give it a higher version, or set it to always be replaced.", "files", file.Id, PackageFormats.Msi));
    }
}
