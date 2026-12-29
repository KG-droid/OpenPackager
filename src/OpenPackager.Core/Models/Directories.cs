namespace OpenPackager.Core.Models;

/// <summary>A folder Windows Installer resolves at install time.</summary>
public sealed record WellKnownFolder(string Id, string DisplayName, string? MsixPath, bool PerUser = false);

public static class WellKnownFolders
{
    /// <summary>Known folders. MsixPath is the VFS folder that redirects to the same place, or null when MSIX has no equivalent.</summary>
    public static readonly IReadOnlyList<WellKnownFolder> All =
    [
        new("ProgramFiles64Folder", "Program Files", @"VFS\ProgramFilesX64"),
        new("ProgramFilesFolder", "Program Files (x86)", @"VFS\ProgramFilesX86"),
        new("CommonFiles64Folder", "Common Files", @"VFS\ProgramFilesCommonX64"),
        new("CommonFilesFolder", "Common Files (x86)", @"VFS\ProgramFilesCommonX86"),
        new("CommonAppDataFolder", "ProgramData", @"VFS\Common AppData"),
        new("LocalAppDataFolder", "Local AppData", @"VFS\Local AppData", true),
        new("AppDataFolder", "Roaming AppData", @"VFS\AppData", true),
        new("WindowsFolder", "Windows", @"VFS\Windows"),
        new("System64Folder", "System32 (64-bit)", @"VFS\SystemX64"),
        new("SystemFolder", "System32 (32-bit)", @"VFS\SystemX86"),
        new("FontsFolder", "Fonts", @"VFS\Fonts"),
        new("ProgramMenuFolder", "Start Menu", null),
        new("StartupFolder", "Startup", null),
        new("DesktopFolder", "Desktop", null),
        new("SendToFolder", "Send To", null, true),
        new("PersonalFolder", "Documents", null, true),
        new("TempFolder", "Temp", null, true),
        new("WindowsVolume", "Windows drive", null),
    ];

    private static readonly Dictionary<string, WellKnownFolder> ById = All.ToDictionary(f => f.Id);

    public static WellKnownFolder? Find(string? id) => id is not null && ById.TryGetValue(id, out var folder) ? folder : null;
}

/// <summary>Readable paths of many folders at once. Asking for them one by one goes through all folders each time. Only good for as long as the package stays as it is.</summary>
public sealed class FolderPaths
{
    private readonly PackageProject project;
    private readonly Dictionary<string, DirectoryItem> folders = [];
    private readonly Dictionary<string, IReadOnlyList<string>> known = [];

    public FolderPaths(PackageProject project)
    {
        this.project = project;
        foreach (var folder in project.Directories) folders.TryAdd(folder.Id, folder);
    }

    /// <summary>The same as <see cref="DirectoryExtensions.GetDisplayPath"/>.</summary>
    public string Show(string id) => Names(id) is { Count: > 0 } names ? string.Join('\\', names) : WellKnownFolders.Find(id)?.DisplayName ?? (folders.ContainsKey(id) ? "" : id);

    private IReadOnlyList<string> Names(string id)
    {
        if (known.TryGetValue(id, out var names)) return names;
        // In case folders are inside each other, which the slow way sorts out.
        known[id] = [];
        if (!folders.TryGetValue(id, out var folder)) return [];
        var chain = 0;
        for (var d = folder; d.ParentId is { } p && folders.TryGetValue(p, out d!);) if (++chain > folders.Count) return known[id] = project.GetFolderNames(id);
        names = folder.ParentId is { } parent ? Names(parent) : [];
        return known[id] = project.AddFolderName(names, folder);
    }
}

public static class DirectoryExtensions
{
    public const string Root = "TARGETDIR";

    /// <summary>
    /// Finds or creates a folder from a path such as <c>ProgramFiles64Folder\Contoso\App</c>, <c>INSTALLDIR\bin</c>
    /// or <c>[CommonAppDataFolder]Contoso</c>. The first segment is a folder key.
    /// </summary>
    public static DirectoryItem GetOrAddDirectory(this PackageProject project, string path)
    {
        var parts = path.Replace("[", "").Replace(']', '\\').Split('\\', '/').Where(p => p.Length > 0).ToArray();
        if (parts.Length == 0) throw new ArgumentException("The folder path is empty.", nameof(path));

        var current = project.Directories.FirstOrDefault(d => d.Id == parts[0]);
        if (current is null)
        {
            if (WellKnownFolders.Find(parts[0]) is null)
                throw new ArgumentException($"'{parts[0]}' is not a known folder. Start the path with a key such as INSTALLDIR or ProgramFiles64Folder.", nameof(path));
            current = new DirectoryItem { Id = parts[0], ParentId = Root, Name = "." };
            project.Directories.Add(current);
        }
        foreach (var name in parts.Skip(1)) current = project.GetOrAddChild(current.Id, name);
        return current;
    }

    public static DirectoryItem GetOrAddChild(this PackageProject project, string parentId, string name)
    {
        var child = project.Directories.FirstOrDefault(d => d.ParentId == parentId && string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        if (child is not null) return child;
        child = new DirectoryItem { Id = Services.Names.UniqueId("dir_" + name, project.Directories.Select(d => d.Id)), ParentId = parentId, Name = name };
        project.Directories.Add(child);
        return child;
    }

    /// <summary>Folder names from the root key down, for example ["INSTALLDIR", "bin"].</summary>
    public static IReadOnlyList<DirectoryItem> GetDirectoryChain(this PackageProject project, string id)
    {
        var chain = new List<DirectoryItem>();
        var seen = new HashSet<string>();
        for (var d = project.Directories.FirstOrDefault(x => x.Id == id); d is not null && seen.Add(d.Id); d = project.Directories.FirstOrDefault(x => x.Id == d.ParentId))
            chain.Insert(0, d);
        return chain;
    }

    /// <summary>A readable path such as "Program Files\Contoso\App".</summary>
    public static string GetDisplayPath(this PackageProject project, string id) =>
        project.GetFolderNames(id) is { Count: > 0 } names ? string.Join('\\', names) : WellKnownFolders.Find(id)?.DisplayName ?? (project.Directories.Any(d => d.Id == id) ? "" : id);

    /// <summary>The names of the folders on the computer from the top down, for example ["Program Files", "Contoso", "App"].</summary>
    public static IReadOnlyList<string> GetFolderNames(this PackageProject project, string id)
    {
        var names = new List<string>();
        foreach (var directory in project.GetDirectoryChain(id)) names = [.. project.AddFolderName(names, directory)];
        return names;
    }

    internal static IReadOnlyList<string> AddFolderName(this PackageProject project, IReadOnlyList<string> above, DirectoryItem directory)
    {
        if (project.FindSetPath(directory) is not { } path) return directory.Label() is var name and not ("" or ".") ? [.. above, name] : above;
        var parts = path.Split('\\');
        return [WellKnownFolders.Find(parts[0])!.DisplayName, .. parts.Skip(1)];
    }

    /// <summary>
    /// Where a folder of an opened package really goes when a custom action decides that, such as <c>ProgramFiles64Folder\Contoso\App</c>. Advanced Installer does this
    /// with its application folder: the table only has a folder without a place. Null when the table is right, or when the place depends on the computer.
    /// </summary>
    public static string? FindSetPath(this PackageProject project, DirectoryItem directory)
    {
        if (!directory.IsImported || directory.Id == Root || WellKnownFolders.Find(directory.Id) is not null) return null;
        string? found = null;
        foreach (var action in project.CustomActions)
        {
            if (action.Source != directory.Id || !action.IsImported || action.Kind is not (CustomActionKind.SetDirectory or CustomActionKind.SetProperty) || action.Sequence == CustomActionSequence.NotScheduled) continue;
            // Only when nothing but the folder on the command line changes the outcome.
            var condition = action.Condition.Replace(" ", "");
            if (condition.Length > 0 && condition != directory.Id + "=\"\"" && !condition.Equals("NOTInstalled", StringComparison.OrdinalIgnoreCase)) continue;
            if (project.ResolveFolder(action.Target) is not { } path) continue;
            if (found is not null && !found.Equals(path, StringComparison.OrdinalIgnoreCase)) return null;
            found = path;
        }
        return found;
    }

    /// <summary>Fills in the properties of the package in a path such as <c>[ProgramFilesFolder][Manufacturer]\[ProductName]</c>.</summary>
    private static string? ResolveFolder(this PackageProject project, string target)
    {
        var end = target.IndexOf(']');
        if (!target.StartsWith('[') || end < 0 || WellKnownFolders.Find(target[1..end]) is not { } root) return null;
        var rest = target[(end + 1)..];
        while (rest.IndexOf('[') is >= 0 and var start)
        {
            if (rest.IndexOf(']', start) is not (> 0 and var close)) return null;
            var name = rest[(start + 1)..close];
            var value = name switch
            {
                "ProductName" => project.Product.Name, "Manufacturer" => project.Product.Manufacturer, "ProductVersion" => project.Product.Version,
                _ => project.Properties.FirstOrDefault(p => p.Name == name)?.Value ?? ""
            };
            if (value.Length == 0 || value.Contains('[')) return null;
            rest = rest[..start] + value + rest[(close + 1)..];
        }
        var parts = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 || parts.Any(p => p is "." or ".." || p.IndexOfAny(['/', ':', '*', '?', '"', '<', '>', '|', ']']) >= 0) ? null : root.Id + "\\" + string.Join('\\', parts);
    }

    /// <summary>The folder that this one is the same as. InstallShield and WiX put one with the name "." inside another, which means the same place on the computer.</summary>
    public static DirectoryItem GetSameFolder(this PackageProject project, DirectoryItem directory)
    {
        var passed = new HashSet<string>();
        while (directory.Name == "." && directory.ParentId is { } id && id != Root && WellKnownFolders.Find(directory.Id) is null && passed.Add(directory.Id) && project.Directories.FirstOrDefault(d => d.Id == id) is { } parent) directory = parent;
        return directory;
    }

    public static string Label(this DirectoryItem directory) =>
        directory.Id == Root ? "" : WellKnownFolders.Find(directory.Id)?.DisplayName ?? directory.Name;

    /// <summary>Path relative to INSTALLDIR when inside it, a VFS path for known folders, or null when MSIX cannot represent it.</summary>
    public static string? GetMsixPath(this PackageProject project, string directoryId)
    {
        var chain = project.GetDirectoryChain(directoryId);
        var install = chain.ToList().FindIndex(d => d.Id == PackageProject.InstallDirId);
        if (install >= 0) return string.Join('\\', chain.Skip(install + 1).Select(d => d.Name));
        var root = chain.ToList().FindIndex(d => WellKnownFolders.Find(d.Id) is not null);
        if (root < 0 || WellKnownFolders.Find(chain[root].Id)!.MsixPath is not { } vfs) return null;
        return string.Join('\\', new[] { vfs }.Concat(chain.Skip(root + 1).Select(d => d.Name)));
    }
}
