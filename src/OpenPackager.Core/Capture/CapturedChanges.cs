using System.Runtime.Versioning;
using Microsoft.Win32;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Capture;

public enum CapturedKind { Files, Registry, Shortcuts, Services, Environment, Links }

/// <summary>Changes that belong together, such as everything in one folder. The user decides about them as one.</summary>
public sealed class CapturedGroup(CapturedKind kind, string name, IReadOnlyList<string> items, bool include)
{
    public CapturedKind Kind { get; } = kind;
    /// <summary>The folder or key.</summary>
    public string Name { get; } = name;
    public IReadOnlyList<string> Items { get; } = items;
    public bool Include { get; set; } = include;
}

/// <summary>How the program announced itself in the list of installed apps.</summary>
public sealed record InstalledProgram(string Name, string Version, string Publisher, string InstallLocation, string UninstallCommand, string? MsiPath);

/// <summary>What a setup changed between two snapshots.</summary>
[SupportedOSPlatform("windows")]
public sealed partial class CapturedChanges
{
    private readonly List<string> files = [];
    private readonly List<(string Key, string Name)> values = [];
    private readonly List<string> services = [];
    private readonly List<string> variables = [];
    private readonly Dictionary<string, (LinkKind Kind, string Target)> links = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CapturedGroup> Groups { get; private set; } = [];
    public InstalledProgram? Program { get; private set; }
    /// <summary>What the capture saw but cannot turn into a project by itself.</summary>
    public IReadOnlyList<string> Notes { get; private set; } = [];

    private const string ServicesKey = @"HKLM\SYSTEM\CurrentControlSet\Services", MachineVariables = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment", UserVariables = @"HKCU\Environment";
    private static readonly string[] UninstallKeys = [@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall"];

    public static CapturedChanges Find(ComputerSnapshot before, ComputerSnapshot after)
    {
        var changes = new CapturedChanges();
        var notes = new List<string>();

        // A changed file belonged to something else before, so taking it along would be wrong more often than right.
        var changed = new List<string>();
        foreach (var (path, now) in after.Files)
            if (!before.Files.TryGetValue(path, out var then)) changes.files.Add(path); else if (then != now) changed.Add(path);
        foreach (var (path, link) in after.Links) if (!before.Links.TryGetValue(path, out var then) || then != link) changes.links[path] = link;
        var gone = before.Files.Keys.Count(p => !after.Files.ContainsKey(p));
        if (changed.Count > 0) notes.Add($"{Count(changed.Count, "file")} that existed before changed and {(changed.Count == 1 ? "is" : "are")} not included: {Some(changed)}");
        if (gone > 0) notes.Add($"{Count(gone, "file")} {(gone == 1 ? "was" : "were")} deleted. The project does not delete files.");

        var parents = after.Keys.Keys.Where(k => !before.Keys.ContainsKey(k)).Select(k => k[..k.LastIndexOf('\\')]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, now) in after.Keys)
        {
            if (key.StartsWith(ServicesKey, StringComparison.OrdinalIgnoreCase))
            {
                if (!before.Keys.ContainsKey(key) && key.Length > ServicesKey.Length && key.IndexOf('\\', ServicesKey.Length + 1) < 0) changes.services.Add(key[(ServicesKey.Length + 1)..]);
                continue;
            }
            var then = before.Keys.GetValueOrDefault(key) ?? [];
            if (now.Length == 0 && !before.Keys.ContainsKey(key) && !parents.Contains(key)) changes.values.Add((key, "")); // An empty key can mean something.
            foreach (var value in now)
            {
                if (then.Any(v => v.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase) && v.Hash == value.Hash)) continue;
                if (key.Equals(MachineVariables, StringComparison.OrdinalIgnoreCase) || key.Equals(UserVariables, StringComparison.OrdinalIgnoreCase)) changes.variables.Add(key + "\\" + value.Name);
                else changes.values.Add((key, value.Name));
            }
        }

        changes.FindProgram();
        changes.LeaveOutTasks(notes);
        changes.MakeGroups();
        if (changes.Program?.MsiPath is { } msi) notes.Insert(0, $"This setup installed an MSI. Opening that gives a better result than a capture: {msi}");
        changes.Notes = notes;
        return changes;
    }

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
    private static string Some(IReadOnlyList<string> items) => string.Join(", ", items.Take(3)) + (items.Count > 3 ? " and others" : "");

    private void FindProgram()
    {
        var entries = values.Select(v => v.Key).Distinct().Where(k => UninstallKeys.Any(u => k.StartsWith(u + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var entry in entries)
        {
            using var key = ComputerSnapshot.OpenKey(entry);
            string Text(string name) => key?.GetValue(name) as string ?? "";
            if (key is null || Text("DisplayName").Length == 0 || key.GetValue("SystemComponent") is 1) continue;
            // Several entries can be runtimes that came along; the one whose folder has the most files is the program.
            var candidate = new InstalledProgram(Text("DisplayName"), Text("DisplayVersion"), Text("Publisher"), Text("InstallLocation").Trim('"').TrimEnd('\\'), Text("UninstallString"), null);
            if (key.GetValue("WindowsInstaller") is 1) candidate = candidate with { MsiPath = FindMsi(entry[(entry.LastIndexOf('\\') + 1)..]) };
            if (Program is null || FilesIn(candidate) > FilesIn(Program)) Program = candidate;
        }
        // The new package gets an entry and an uninstaller of its own.
        values.RemoveAll(v => entries.Contains(v.Key));
        if (Program is { } program && ProgramOf(program.UninstallCommand) is { } uninstaller && Path.GetFileName(uninstaller).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            files.RemoveAll(f => Path.ChangeExtension(f, null).Equals(Path.ChangeExtension(uninstaller, null), StringComparison.OrdinalIgnoreCase));

        int FilesIn(InstalledProgram p) => p.InstallLocation.Length == 0 ? 0 : files.Count(f => f.StartsWith(p.InstallLocation + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindMsi(string productCode)
    {
        if (!Guid.TryParse(productCode, out var guid)) return null;
        // Windows Installer writes the code with the digits of each part turned around.
        var hex = guid.ToString("N").ToUpperInvariant();
        var packed = string.Concat(Turn(hex[..8], 8), Turn(hex[8..12], 4), Turn(hex[12..16], 4), string.Concat(Enumerable.Range(8, 8).Select(i => Turn(hex.Substring(i * 2, 2), 2))));
        using var users = ComputerSnapshot.OpenKey(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData");
        foreach (var user in users?.GetSubKeyNames() ?? [])
        {
            using var key = users!.OpenSubKey($@"{user}\Products\{packed}\InstallProperties");
            if (key?.GetValue("LocalPackage") is string path && File.Exists(path)) return path;
        }
        return null;
        static string Turn(string text, int length) => string.Concat(text.Take(length).Reverse());
    }

    private void LeaveOutTasks(List<string> notes)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\Tasks") + "\\";
        var tasks = files.Where(f => f.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).ToList();
        files.RemoveAll(tasks.Contains);
        if (tasks.Count > 0) notes.Add($"Add {(tasks.Count == 1 ? "this scheduled task" : "these scheduled tasks")} on the Scheduled tasks page if the program needs {(tasks.Count == 1 ? "it" : "them")}: {string.Join(", ", tasks.Select(t => t[folder.Length..]))}");
    }

    /// <summary>The program in a command line, with or without quotation marks.</summary>
    internal static string? ProgramOf(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith(@"\??\")) command = command[4..];
        if (command.StartsWith('"')) return command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : null;
        var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe < 0 ? command.Split(' ')[0] is { Length: > 0 } first ? first : null : command[..(exe + 4)];
    }

    private void MakeGroups()
    {
        var groups = new List<CapturedGroup>();
        var main = Program?.InstallLocation ?? "";
        foreach (var group in files.Where(f => !IsShortcut(f)).GroupBy(FolderOf, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Key.Equals(main, StringComparison.OrdinalIgnoreCase)).ThenByDescending(g => g.Count()))
            groups.Add(new(CapturedKind.Files, group.Key, [.. group.Order(StringComparer.OrdinalIgnoreCase)], !IsNoise(group.Key)));
        foreach (var group in values.GroupBy(v => KeyOf(v.Key), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            groups.Add(new(CapturedKind.Registry, group.Key, [.. group.Select(v => $"{v.Key}\\{(v.Name.Length > 0 ? v.Name : "(Default)")}")], true));
        Add(CapturedKind.Shortcuts, "Shortcuts", files.Where(IsShortcut));
        Add(CapturedKind.Links, "Junctions and symlinks", links.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Add(CapturedKind.Services, "Services", services);
        Add(CapturedKind.Environment, "Environment variables", variables.Select(v => v[(v.LastIndexOf('\\') + 1)..]));
        Groups = groups;

        void Add(CapturedKind kind, string name, IEnumerable<string> items) { if (items.ToList() is { Count: > 0 } list) groups.Add(new(kind, name, list, true)); }
        // The program's own folder, or the first two below the drive and one more in places that all programs share.
        string FolderOf(string file)
        {
            if (main.Length > 3 && file.StartsWith(main + "\\", StringComparison.OrdinalIgnoreCase)) return main;
            var folder = Path.GetDirectoryName(file)!;
            var shared = CaptureProject.FindRoot(folder)?.Path;
            var parts = (shared is null ? folder : folder.Length > shared.Length ? folder[(shared.Length + 1)..] : "").Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return shared is null ? string.Join('\\', parts.Take(2)) : parts.Length == 0 ? shared : shared + "\\" + parts[0];
        }
        static string KeyOf(string key)
        {
            var parts = key.Split('\\');
            var depth = 3 + (parts.Length > 2 && parts[2].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            if (parts.Length > depth - 1 && parts[depth - 1].Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) depth += 3;
            return string.Join('\\', parts.Take(depth));
        }
        static bool IsNoise(string folder) => folder.Contains(@"\Logs", StringComparison.OrdinalIgnoreCase) || folder.Contains(@"\Cache", StringComparison.OrdinalIgnoreCase) || folder.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase)
            || CaptureProject.FindRoot(folder) is { Id: "WindowsFolder" or "System64Folder" or "SystemFolder" };
    }

    internal static bool IsShortcut(string file) => Path.GetExtension(file).ToLowerInvariant() is ".lnk" or ".url";

    internal IEnumerable<string> Included(CapturedKind kind) => Groups.Where(g => g.Kind == kind && g.Include).SelectMany(g => g.Items);
    internal IEnumerable<(string Path, LinkKind Kind, string Target)> IncludedLinks() => Included(CapturedKind.Links).Select(p => (p, links[p].Kind, links[p].Target));
    internal IEnumerable<(string Key, string Name)> IncludedValues()
    {
        var chosen = Included(CapturedKind.Registry).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return values.Where(v => chosen.Contains($"{v.Key}\\{(v.Name.Length > 0 ? v.Name : "(Default)")}"));
    }
    internal IEnumerable<(string Name, bool Machine)> IncludedVariables() =>
        Included(CapturedKind.Environment).Any() ? variables.Select(v => (v[(v.LastIndexOf('\\') + 1)..], v.StartsWith("HKLM", StringComparison.Ordinal))) : [];
}
