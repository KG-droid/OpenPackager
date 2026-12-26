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
        project.GetDirectoryChain(id) is { Count: > 0 } chain
            ? string.Join('\\', chain.Select(Label).Where(l => l.Length > 0 && l != "."))
            : WellKnownFolders.Find(id)?.DisplayName ?? id;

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
