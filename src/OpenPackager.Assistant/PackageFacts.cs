using System.Text;
using System.Text.RegularExpressions;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

/// <summary>A program in the package that shortcuts and services can start.</summary>
public sealed record PackageProgram(string Id, string Path);

/// <summary>What is in a package, in words. A small model can only read a few pages, so this finds what a question is about.</summary>
public sealed partial class PackageFacts
{
    private const int Longest = 2400, LongestLine = 200;

    /// <param name="Page">The page of the app that shows it.</param>
    /// <param name="Words">What people call it.</param>
    public sealed record Section(string Page, string Title, string Words, IReadOnlyList<string> Lines);

    public PackageProject Project { get; }
    public DocumentKind Kind { get; }
    public IReadOnlyList<PackageProgram> Programs { get; }
    public IReadOnlyList<Section> Sections { get; }

    public PackageFacts(PackageProject project, DocumentKind kind, IReadOnlyList<PackageProgram> programs)
    {
        (Project, Kind, Programs) = (project, kind, programs);
        var files = project.Files.ToDictionary(f => f.Id, f => Join(project.GetDisplayPath(f.DirectoryId), f.Name));
        foreach (var program in programs) files.TryAdd(program.Id, program.Path);
        string File(string id, string other = "") => files.GetValueOrDefault(id) ?? (other.Length > 0 ? other : id);
        var hidden = project.Properties.Where(p => p.Hidden || p.Name.Contains("PASS", StringComparison.OrdinalIgnoreCase)).Select(p => p.Id).ToHashSet();

        var (product, msi) = (project.Product, project.Msi);
        var text = new StringBuilder();
        void Say(string what, string value) { if (value.Length > 0) text.AppendLine($"- {what}: {value}"); }
        Say("Name", product.Name); Say("Publisher", product.Manufacturer); Say("Version", product.Version); Say("Description", product.Description);
        Say("This is", kind switch { DocumentKind.Msi => "an MSI package", DocumentKind.Transform => "a transform (MST) for an MSI package", DocumentKind.Msix => "an MSIX package", _ => $"a project that builds {(project.Formats == PackageFormats.Both ? "an MSI and an MSIX" : project.Formats == PackageFormats.Msi ? "an MSI" : "an MSIX")}" });
        Say("Made for", product.Architecture.ToString().ToLowerInvariant()); Say("Website", product.AboutUrl); Say("Support", string.Join(", ", ((string[])[product.HelpUrl, product.SupportPhone]).Where(t => t.Length > 0)));
        if (kind != DocumentKind.Msix)
        {
            Say("Installs for", msi.Scope == InstallScope.Choice ? "everyone or one person, as whoever installs it chooses. Only everyone needs administrator rights" : msi.Scope == InstallScope.PerUser ? "one person, without administrator rights" : "everyone on the computer, which needs administrator rights");
            Say("Product code", msi.ProductCode); Say("Upgrade code", msi.UpgradeCode);
            var off = ((bool Is, string Name)[])[(msi.DisableRemove, "Uninstall"), (msi.DisableModify, "Change"), (msi.DisableRepair, "Repair")];
            Say("Installed apps", msi.HideFromInstalledApps ? "the program is not in the list" : off.Any(o => o.Is) ? "disabled buttons: " + string.Join(", ", off.Where(o => o.Is).Select(o => o.Name)) : "all buttons work");
            Say("Warns people before a silent installation", project.Warning.Enabled ? project.Warning.CanDelay ? $"yes, and they can delay it until later the same day, on up to {project.Warning.DaysToDelay} days" : "yes, and they cannot delay it" : "no");
        }
        Say("Installs into", project.Directories.Any(d => d.Id == PackageProject.InstallDirId) ? project.GetDisplayPath(PackageProject.InstallDirId) : "");

        Section Of<T>(string page, string title, string words, IEnumerable<T> items, Func<T, string> line) => new(page, title, words, [.. items.Select(line).Select(l => Short(l))]);
        Sections =
        [
            Of("files", "Files", "file folder install contain include size exe dll", project.Files, f => $"{files[f.Id]}{(f.Size > 0 ? $" ({f.Size:N0} bytes)" : "")}{(f.Version is { Length: > 0 } v ? $", version {v}" : "")}"),
            Of("files", "Folders whose files are packaged", "file folder mirror", project.FolderSources, f => f.SourceFolder),
            Of("registry", "Registry values", "registry regkey hklm hkcu key setting", project.Registry, r => $"{RegistryLabel(r)} = {r.Value}"),
            Of("shortcuts", "Shortcuts", "shortcut icon desktop start menu link startup autostart", project.Shortcuts, s => $"{ShortcutLabel(project, s)} starts {File(s.TargetFileId, s.CustomTarget)} {s.Arguments}".TrimEnd()),
            Of("associations", "File types and links", "type extension open association protocol", project.FileAssociations.Select(a => $".{a.Extension.TrimStart('.')} opens with {File(a.FileId)}").Concat(project.Protocols.Select(p => $"{p.Scheme}: links open with {File(p.FileId)}")), t => t),
            Of("services", "Windows services", "service background daemon account", project.Services, s => $"{s.Name}{(s.DisplayName.Length > 0 && s.DisplayName != s.Name ? $" ({s.DisplayName})" : "")} runs {File(s.FileId)} {s.Arguments}".TrimEnd() + $", start: {s.Start}, account: {(s.UserName.Length > 0 ? s.UserName : s.Account)}"),
            Of("environment", "Environment variables", "environment variable path", project.Environment, e => $"{e.Name} {(e.Action == EnvironmentAction.Set ? "=" : e.Action.ToString().ToLowerInvariant())} {e.Value}"),
            Of("tasks", "Scheduled tasks", "task schedule daily weekly", project.ScheduledTasks, t => $"{t.Name} runs {File(t.FileId, t.CustomCommand)} {t.Arguments}".TrimEnd() + $", {t.Trigger} {t.StartTime}, account: {(t.UserName.Length > 0 ? t.UserName : t.Account)}"),
            Of("certificates", "Certificates", "certificate trust root", project.Certificates, c => $"{Path.GetFileName(c.SourcePath)} into {c.Store}"),
            Of("drivers", "Drivers", "driver device", project.Drivers, d => Path.GetFileName(d.InfPath)),
            Of("firewall", "Firewall rules", "firewall port network connection", project.FirewallRules, f => $"{f.Name}: {f.Action} {f.Direction} {f.Protocol} {(f.Ports.Length > 0 ? "port " + f.Ports : "all ports")} for {File(f.FileId)}"),
            Of("fonts", "Fonts", "font typeface ttf otf", Fonts.Of(project), f => f.Name),
            Of("extensions", "Browser extensions", "browser extension chrome edge addon plugin", project.BrowserExtensions, e => $"{e.Name} {e.ExtensionId}".Trim() + $" from {e.Source}{(e.InChrome ? ", in Chrome" : "")}{(e.InEdge ? ", in Edge" : "")}"),
            Of("links", "Junctions and symlinks", "junction symbolic link symlink mklink folder redirect", project.Links, l => $"{Links.Place(project, l)} leads to {l.Target}"),
            Of("com", "COM libraries", "com ocx activex register regsvr32 regasm dll class", project.ComLibraries, c => $"{File(c.FileId)}, registered {(c.Method == ComRegistration.Package ? "by the package" : "by the file itself")}"),
            Of("closing", "Closed while installing", "close stop block program service running kill", project.Closing, c => $"{c.Kind.ToString().ToLowerInvariant()} {c.Name}{(c.KeepClosed ? ", kept closed until the installation has finished" : "")}"),
            Of("users", "Users and groups", "user group account", project.Users.Select(u => "user " + u.Name).Concat(project.Groups.Select(g => "group " + g.Name)), t => t),
            Of("requirements", "Requirements", "require requirement condition windows version need launch", project.LaunchConditions, c => $"{c.Condition}: {c.Message}"),
            Of("prerequisites", "Prerequisites", "prerequisite need require runtime", project.Prerequisites, p => p.Name),
            Of("properties", "Properties", "property command line parameter setting", project.Properties, p => $"{p.Name} = {(hidden.Contains(p.Id) ? "(hidden)" : p.Value)}"),
            Of("actions", "Custom actions", "action script custom run command powershell vbscript", project.CustomActions, a => $"{a.Name}: {a.Kind} {a.Source} {(a.HideFromLog ? "(hidden)" : a.Target.ReplaceLineEndings(" "))}, {a.Position} {a.Anchor}, when: {(a.Condition.Length > 0 ? a.Condition : "always")}"),
            Of("features", "Features", "feature part component optional", project.Features, f => $"{(f.Title.Length > 0 ? f.Title : f.Id)}{(f.InstallByDefault ? "" : " (not installed by default)")}"),
            Of("applications", "Applications (MSIX)", "application app start msix", kind == DocumentKind.Msix || project.Formats.HasFlag(PackageFormats.Msix) && kind == DocumentKind.Project ? project.Applications : [], a => $"{a.DisplayName} starts {File(a.FileId, a.ExecutablePath)}"),
            Of("capabilities", "Capabilities (MSIX)", "capability permission access", kind == DocumentKind.Msix || kind == DocumentKind.Project ? project.Capabilities : [], c => c.Name),
            Of("fixups", "Fixups (MSIX)", "fixup fix redirect package support framework psf", kind == DocumentKind.Msix || kind == DocumentKind.Project ? project.Fixups : [], f => $"{f.Kind} {f.Kind switch { FixupKind.SaveFiles => $"{f.Files} in {(f.Folder.Length > 0 ? f.Folder : "the program's folder")} are redirected", FixupKind.Registry => $"{f.Root}\\{f.Key}: {f.RegistryFix}", FixupKind.Variable => $"{f.Name} = {f.Value}", FixupKind.StartFolder => f.Folder, _ => "" }}".Trim()),
        ];

        foreach (var s in Sections.Where(s => s.Lines.Count > 0)) text.AppendLine($"- {s.Title}: {s.Lines.Count}");
        if (Sections.Where(s => s.Lines.Count == 0).Select(s => s.Title.ToLowerInvariant()).ToList() is { Count: > 0 } none) text.AppendLine($"- It has none of these: {string.Join(", ", none)}");
        Basics = text.ToString();
    }

    /// <summary>The programs that a shortcut or service can start: files in the package, also those in mirrored folders.</summary>
    public static IReadOnlyList<PackageProgram> ProgramsOf(PackageProject project, PathResolver paths)
    {
        var found = project.Files.Where(f => IsProgram(f.Name)).Select(f => new PackageProgram(f.Id, Join(project.GetDisplayPath(f.DirectoryId), f.Name))).ToList();
        foreach (var source in project.FolderSources)
            found.AddRange(ProjectResolver.EnumerateFiles(source, paths.Resolve(source.SourceFolder)).Where(IsProgram).Select(p => new PackageProgram(ProjectResolver.FolderFileId(source, p), Join(project.GetDisplayPath(source.DirectoryId), p.Replace('/', '\\')))));
        return [.. found.DistinctBy(p => p.Id)];
        static bool IsProgram(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public static string ShortcutLabel(PackageProject project, ShortcutItem s) => $"{s.Name} ({project.GetDisplayPath(s.DirectoryId)})";
    public static string RegistryLabel(RegistryItem r) => $"{r.Root switch { RegistryRoot.LocalMachine => "HKLM", RegistryRoot.CurrentUser => "HKCU", RegistryRoot.ClassesRoot => "HKCR", _ => r.Root.ToString() }}\\{r.Key}\\{(r.Name.Length > 0 ? r.Name : "(Default)")}";

    private static string Join(string folder, string name) => folder.Length > 0 ? $"{folder}\\{name}" : name;
    private static string Short(string line) => line.Length > LongestLine ? line[..LongestLine] + "..." : line;

    [GeneratedRegex(@"[\p{L}\p{N}_.\\-]{2,}")] private static partial Regex Word();
    private static readonly HashSet<string> Common = ["the", "is", "it", "an", "in", "on", "of", "to", "does", "do", "what", "which", "this", "that", "and", "are", "any", "with", "for", "can", "you", "how", "many", "add", "remove", "please", "package", "msi", "msix", "there", "have", "has", "be", "from", "my", "me"];
    /// <summary>The words that say what a text is about.</summary>
    internal static HashSet<string> WordsOf(string text) => [.. Word().Matches(text.ToLowerInvariant()).Select(m => m.Value.Trim('.', '-', '\\')).Where(w => w.Length > 1 && !Common.Contains(w)).Select(w => w.Length > 3 && w[^1] == 's' ? w[..^1] : w)];
    internal static int Score(string line, HashSet<string> words) => words.Count(w => line.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>What goes with every question: the basics, and how much there is of everything.</summary>
    public string Basics { get; }

    /// <summary>What the package does, in the program's own words.</summary>
    public string Overview()
    {
        var p = Project.Product;
        var text = new StringBuilder($"{p.Name} {p.Version}{(p.Manufacturer.Length > 0 ? $" by {p.Manufacturer}" : "")}");
        text.AppendLine(Kind switch { DocumentKind.Msix => ", an MSIX package.", DocumentKind.Project => ", a project.", DocumentKind.Transform => ", changed by a transform.", _ => ", an MSI package." });
        if (Kind != DocumentKind.Msix)
        {
            var folder = Project.Directories.Any(d => d.Id == PackageProject.InstallDirId) ? $" into {Project.GetDisplayPath(PackageProject.InstallDirId)}" : "";
            text.AppendLine($"It installs{folder} for {(Project.Msi.Scope == InstallScope.Choice ? "everyone or one person, as whoever installs it chooses" : Project.Msi.Scope == InstallScope.PerUser ? "one person, without administrator rights" : "everyone, with administrator rights")}.");
        }
        foreach (var s in Sections.Where(s => s.Lines.Count > 0 && s.Title != "Features"))
        {
            // Many entries say less than their number. Files and registry values are details.
            var named = s.Page is not ("files" or "registry" or "properties" or "actions") && s.Lines.Count <= 5;
            text.AppendLine(named ? $"\u2022 {s.Title}: {string.Join("; ", s.Lines.Select(l => l.Length > 110 ? l[..110] + "..." : l))}" : $"\u2022 {s.Title}: {s.Lines.Count}");
        }
        if (Kind is DocumentKind.Msi or DocumentKind.Transform && Project.CustomActions.Count > 0) text.AppendLine(PackageAssistant.CustomActionsHint);
        return text.ToString().TrimEnd();
    }

    /// <summary>How to install it without questions.</summary>
    public string SilentInstallation()
    {
        if (Kind == DocumentKind.Msix) return "Add-AppxPackage \"name.msix\"\nAn MSIX never asks anything. Its signature has to be trusted on the computer.";
        var own = Project.Properties.Where(p => p.Secure && !p.Hidden && p.Name.All(c => !char.IsAsciiLetterLower(c))).Select(p => p.Name).Take(5).ToList();
        return "Install: msiexec /i \"name.msi\" /qn /norestart\nRemove: msiexec /x \"name.msi\" /qn /norestart\nAdd /l*v \"install.log\" to get a log."
            + (Kind == DocumentKind.Transform ? "\nAdd TRANSFORMS=\"name.mst\" to use this transform." : "") + (own.Count > 0 ? $"\nYou can set these on the same line, as in {own[0]}=value: {string.Join(", ", own)}." : "")
            + (Project.Msi.Scope == InstallScope.PerUser ? "" : Project.Msi.Scope == InstallScope.Choice ? "\nIt needs administrator rights only when it is installed for everyone, with ALLUSERS=1. For one person, add MSIINSTALLPERUSER=1." : "\nIt needs administrator rights.");
    }

    /// <summary>The entries that a question is about, and a few of the others.</summary>
    public string About(string question)
    {
        var words = WordsOf(question);
        var text = new StringBuilder();
        var filled = Sections.Where(s => s.Lines.Count > 0).ToList();

        // Entries that have the words of the question come first, then the sections that it names, then a little of the rest.
        var ranked = filled.Select(s => (Section: s, Named: words.Count(w => s.Words.Split(' ').Any(k => w.StartsWith(k, StringComparison.Ordinal) || k.StartsWith(w, StringComparison.Ordinal) && w.Length > 3)),
            Lines: s.Lines.Select((l, i) => (Line: l, Score: Score(l, words), Index: i)).OrderByDescending(l => l.Score).ThenBy(l => l.Index).ToList())).OrderByDescending(s => s.Named * 3 + s.Lines[0].Score).ToList();
        foreach (var (section, named, lines) in ranked)
        {
            var most = named > 0 ? 40 : Math.Max(lines.Count(l => l.Score > 0) is var hits ? Math.Min(hits, 20) : 0, 4);
            var part = new StringBuilder($"\n{section.Title.ToUpperInvariant()}\n");
            var shown = 0;
            foreach (var (line, _, _) in lines.Take(most))
            {
                if (text.Length + part.Length + line.Length > Longest) break;
                part.AppendLine("- " + line);
                shown++;
            }
            if (shown == 0) continue;
            if (shown < lines.Count) part.AppendLine($"- and {lines.Count - shown} more that are not listed here");
            text.Append(part);
        }
        return text.ToString();
    }
}
