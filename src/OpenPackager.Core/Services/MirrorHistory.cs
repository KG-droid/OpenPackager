using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum MirrorChangeKind { New, Changed, Removed }

/// <param name="Path">Relative to the mirrored directory. An empty folder ends with a backslash.</param>
public sealed record MirrorChange(MirrorChangeKind Kind, string Path)
{
    public override string ToString() => $"{Kind switch { MirrorChangeKind.New => "new", MirrorChangeKind.Removed => "removed", _ => "changed" }}: {Path}";
}

/// <summary>What is different in one mirrored directory since it was last seen.</summary>
public sealed class MirrorReport
{
    internal MirrorReport(string id, string folder, SeenMirror now, IReadOnlyList<MirrorChange> changes) => (Id, Folder, Now, Changes) = (id, folder, now, changes);
    public string Id { get; }
    public string Folder { get; }
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is { Length: > 0 } name ? name : Folder;
    public IReadOnlyList<MirrorChange> Changes { get; }
    internal SeenMirror Now { get; }
    public string Summary => $"{Name}: {string.Join(", ", Changes.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"))} since last time";
}

/// <summary>A mirrored directory as it was. Files have their size and time, empty folders have nothing.</summary>
internal sealed record SeenMirror(string Folder, string Include, string Exclude, Dictionary<string, long[]> Files);

/// <summary>
/// Remembers what mirrored directories looked like, to say what changed. A build always takes what is there now, whatever is remembered.
/// It is kept on this computer and not in the project, where it would change with every build.
/// </summary>
public sealed class MirrorHistory
{
    /// <summary>Tests redirect this.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Mirrors");

    private Dictionary<string, SeenMirror> seen = [];
    private string? project;

    private static string PathFor(string project) => Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(project).ToUpperInvariant())))[..24] + ".json");

    /// <param name="projectPath">The project file. Null for a project that was never saved: it is remembered while this object lives.</param>
    public static MirrorHistory Load(string? projectPath)
    {
        var history = new MirrorHistory { project = projectPath };
        if (projectPath is null) return history;
        try { history.seen = JsonSerializer.Deserialize<Dictionary<string, SeenMirror>>(File.ReadAllText(PathFor(projectPath))) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { } // Then everything counts as seen now.
        return history;
    }

    /// <summary>Call when the project was saved, perhaps under another name.</summary>
    public void MoveTo(string projectPath) { project = projectPath; Save(); }

    /// <summary>Finds what changed. A directory that is new here is remembered as it is. Changes are reported until they are accepted.</summary>
    public IReadOnlyList<MirrorReport> Check(IEnumerable<FolderSource> mirrors, PathResolver paths)
    {
        var (reports, added) = (new List<MirrorReport>(), false);
        foreach (var mirror in mirrors)
        {
            var folder = paths.Resolve(mirror.SourceFolder);
            // The validator says that it is missing. It may be a drive that comes back.
            if (!Directory.Exists(folder)) continue;
            var now = new SeenMirror(folder, mirror.Include, mirror.Exclude, Scan(mirror, folder));
            // With another folder or other patterns it is another mirror.
            if (!seen.TryGetValue(mirror.Id, out var before) || (before.Folder, before.Include, before.Exclude) != (now.Folder, now.Include, now.Exclude)) { seen[mirror.Id] = now; added = true; continue; }
            var changes = now.Files.Where(f => !before.Files.TryGetValue(f.Key, out var old) || !old.SequenceEqual(f.Value)).Select(f => new MirrorChange(before.Files.ContainsKey(f.Key) ? MirrorChangeKind.Changed : MirrorChangeKind.New, f.Key))
                .Concat(before.Files.Keys.Where(k => !now.Files.ContainsKey(k)).Select(k => new MirrorChange(MirrorChangeKind.Removed, k))).OrderBy(c => c.Kind).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
            if (changes.Count > 0) reports.Add(new(mirror.Id, folder, now, changes));
        }
        if (added) Save();
        return reports;
    }

    /// <summary>From now on, what was reported counts as seen.</summary>
    public void Accept(IEnumerable<MirrorReport> reports) { foreach (var report in reports) seen[report.Id] = report.Now; Save(); }

    private static Dictionary<string, long[]> Scan(FolderSource mirror, string folder)
    {
        var files = new Dictionary<string, long[]>();
        foreach (var file in ProjectResolver.EnumerateFiles(mirror, folder))
            if (new FileInfo(Path.Combine(folder, file)) is { Exists: true } info) files[file.Replace('/', '\\')] = [info.Length, info.LastWriteTimeUtc.Ticks];
        foreach (var empty in ProjectResolver.EnumerateEmptyFolders(mirror, folder)) files[empty.Replace('/', '\\') + "\\"] = [];
        return files;
    }

    private void Save()
    {
        if (project is null) return;
        // Not knowing what changed is no reason to stop anyone's work.
        try
        {
            Directory.CreateDirectory(Folder);
            var (path, temp) = (PathFor(project), Path.Combine(Folder, Path.GetRandomFileName()));
            File.WriteAllText(temp, JsonSerializer.Serialize(seen));
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
