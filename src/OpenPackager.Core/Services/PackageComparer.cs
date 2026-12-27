using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum ChangeKind { Added, Removed, Changed }

/// <summary>One property that differs between two versions of an item.</summary>
public sealed record ChangeDetail(string Name, string Before, string After);

/// <summary>Something that differs between two packages.</summary>
/// <param name="Section">The page it belongs to, for example "files".</param>
public sealed record PackageChange(string Section, string SectionTitle, ChangeKind Kind, string Name, IReadOnlyList<ChangeDetail> Details);

/// <summary>A row of a table that no page of the app covers.</summary>
public sealed record TableContent(string Table, string Key, string Values);

/// <summary>Finds what changed between two versions of a package or project.</summary>
public static class PackageComparer
{
    /// <summary>Facts about how a package was read or numbered. They say nothing about what it does.</summary>
    private static readonly HashSet<string> Ignored = ["Id", "ManifestEdits", "IsImported", "ComponentId", "ExtraAttributes", "Language", "Level", "Display", "KeyAction", "RawValue", "RawType", "ExecuteNumber", "UiNumber", "SourcePath", "IsShown", "AlwaysOverwrite", "ConfigurableDirectory", "LocatorType"];
    private static readonly HashSet<string> Secret = ["Password", "PfxPassword"];

    private sealed record Section(string Id, string Title, Func<PackageProject, IEnumerable<PackageItem>> Items, Func<PackageProject, PackageItem, string> Name);

    private static Section Of<T>(string id, string title, Func<PackageProject, IEnumerable<T>> items, Func<PackageProject, T, string> name) where T : PackageItem => new(id, title, items, (p, i) => name(p, (T)i));

    private static readonly Section[] Sections =
    [
        Of<FeatureItem>("features", "Features", p => p.Features, (_, i) => i.Title.Length > 0 ? i.Title : i.Id),
        Of<FileItem>("files", "Files", p => p.Files, (p, i) => Join(p.GetDisplayPath(i.DirectoryId), i.Name)),
        Of<FolderSource>("files", "Files", p => p.FolderSources, (_, i) => i.SourceFolder),
        Of<DirectoryItem>("files", "Files", p => p.Directories.Where(d => d.CreateIfEmpty), (p, i) => p.GetDisplayPath(i.Id)),
        Of<RegistryItem>("registry", "Registry", p => p.Registry, (_, i) => $"{Root(i.Root)}\\{i.Key}\\{(i.Name.Length > 0 ? i.Name : "(Default)")}"),
        Of<ShortcutItem>("shortcuts", "Shortcuts", p => p.Shortcuts, (p, i) => Join(p.GetDisplayPath(i.DirectoryId), i.Name)),
        Of<FileAssociationItem>("associations", "File types and links", p => p.FileAssociations, (_, i) => "." + i.Extension.TrimStart('.')),
        Of<ProtocolItem>("associations", "File types and links", p => p.Protocols, (_, i) => i.Scheme + ":"),
        Of<ServiceItem>("services", "Services", p => p.Services, (_, i) => i.Name),
        Of<EnvironmentItem>("environment", "Environment variables", p => p.Environment, (_, i) => i.Name),
        Of<ScheduledTaskItem>("tasks", "Scheduled tasks", p => p.ScheduledTasks, (_, i) => i.Name),
        Of<CertificateItem>("certificates", "Certificates", p => p.Certificates, (_, i) => FileName(i.SourcePath)),
        Of<DriverItem>("drivers", "Drivers", p => p.Drivers, (_, i) => FileName(i.InfPath)),
        Of<FirewallRuleItem>("firewall", "Firewall rules", p => p.FirewallRules, (_, i) => i.Name),
        Of<BrowserExtensionItem>("extensions", "Browser extensions", p => p.BrowserExtensions, (_, i) => i.Name.Length > 0 ? i.Name : i.ExtensionId),
        Of<LinkItem>("links", "Junctions and symlinks", p => p.Links, (p, i) => Join(p.GetDisplayPath(i.DirectoryId), i.Name)),
        Of<ComLibraryItem>("com", "COM libraries", p => p.ComLibraries, (p, i) => p.Files.FirstOrDefault(f => f.Id == i.FileId)?.Name ?? i.FileId),
        Of<ClosingItem>("closing", "Close while installing", p => p.Closing, (_, i) => i.Name),
        Of<UserItem>("users", "Users and groups", p => p.Users, (_, i) => i.Name),
        Of<GroupItem>("users", "Users and groups", p => p.Groups, (_, i) => i.Name),
        Of<PermissionItem>("permissions", "Permissions", p => p.Permissions, (p, i) => Target(p, i.TargetId)),
        Of<PermissionEntry>("permissions", "Permissions", p => p.PermissionEntries, (p, i) => $"{Target(p, p.Permissions.FirstOrDefault(x => x.Id == i.PermissionId)?.TargetId ?? "")}: {i.Account}"),
        Of<SetupLanguage>("languages", "Languages", p => p.SetupLanguages, (_, i) => SetupTexts.NameOf(i.Code)),
        Of<PrerequisiteItem>("prerequisites", "Prerequisites", p => p.Prerequisites, (_, i) => i.Name),
        Of<LaunchConditionItem>("requirements", "Requirements", p => p.LaunchConditions, (_, i) => i.Condition),
        Of<RegistrySearchItem>("requirements", "Requirements", p => p.Searches, (_, i) => i.Property),
        Of<PropertyItem>("properties", "Properties", p => p.Properties, (_, i) => i.Name),
        Of<CustomActionItem>("actions", "Custom actions", p => p.CustomActions, (_, i) => i.Name),
        Of<SetupPage>("setup-ui", "Setup wizard", p => p.SetupPages, (_, i) => i.Title),
        Of<SetupQuestion>("setup-ui", "Setup wizard", p => p.SetupQuestions, (_, i) => i.Label.Length > 0 ? i.Label : i.Property),
        Of<MsixApplication>("applications", "Applications", p => p.Applications, (_, i) => i.Id),
        Of<MsixCapability>("capabilities", "Capabilities", p => p.Capabilities, (_, i) => i.Name),
        Of<AppFixup>("fixups", "Fixups", p => p.Fixups, (_, i) => $"{Label(i.Kind.ToString())} {i.Kind switch { FixupKind.Registry => i.Key, FixupKind.Variable => i.Name, FixupKind.SaveFiles => i.Files, _ => "" }}".Trim()),
    ];

    public static IReadOnlyList<PackageChange> Compare(PackageDocument before, PackageDocument after)
    {
        if (before.Kind != after.Kind) throw new BuildException("Compare two packages of the same type, or two projects.");
        var (a, b) = (before.Model, after.Model);
        var changes = new List<PackageChange>();

        foreach (var (what, x, y) in new (string, object, object)[] { ("Product", a.Product, b.Product), ("MSI settings", a.Msi, b.Msi), ("MSIX settings", a.Msix, b.Msix) })
        {
            if (before.Kind == DocumentKind.Msix && what == "MSI settings" || before.Kind is DocumentKind.Msi or DocumentKind.Transform && what == "MSIX settings") continue;
            foreach (var d in Differences(a, x, b, y)) changes.Add(new("general", "General", ChangeKind.Changed, d.Name, [d]));
        }
        if (a.Warning.Enabled || b.Warning.Enabled)
            foreach (var d in Differences(a, a.Warning, b, b.Warning)) changes.Add(new("warning", "User warning", ChangeKind.Changed, d.Name, [d]));

        if (!a.Msix.ManifestEdits.Select(Describe).SequenceEqual(b.Msix.ManifestEdits.Select(Describe)))
            changes.Add(new("manifest", "Manifest", ChangeKind.Changed, "Changes made in the manifest builder", [new("Changes", string.Join("; ", a.Msix.ManifestEdits.Select(Describe)), string.Join("; ", b.Msix.ManifestEdits.Select(Describe)))]));
        static string Describe(ManifestEdit e) => $"{e.Kind} {string.Join(" > ", e.Path)} {e.Name[(e.Name.IndexOf('}') + 1)..]} {e.Value}".TrimEnd();

        foreach (var section in Sections)
        {
            var (left, right) = (section.Items(a).ToList(), section.Items(b).ToList());
            var pairs = new List<(PackageItem Before, PackageItem After)>();
            // Things keep their name between versions, or else their key: a folder named after the version renames every file in it.
            Match(section.Name, StringComparer.OrdinalIgnoreCase);
            Match((_, i) => i.Id, StringComparer.Ordinal);
            foreach (var item in right) changes.Add(new(section.Id, section.Title, ChangeKind.Added, section.Name(b, item), []));
            foreach (var item in left) changes.Add(new(section.Id, section.Title, ChangeKind.Removed, section.Name(a, item), []));
            foreach (var (x, y) in pairs)
            {
                var details = Differences(a, x, b, y);
                if (x is FileItem f && y is FileItem g && details.All(d => d.Name is not ("Size" or "Version")) && before.GetContentHash(f) is { } hash && after.GetContentHash(g) is { } other && hash != other) details.Add(new("Contents", "", "different"));
                if (details.Count > 0) changes.Add(new(section.Id, section.Title, ChangeKind.Changed, section.Name(b, y), details));
            }

            void Match(Func<PackageProject, PackageItem, string> key, StringComparer comparer)
            {
                var lookup = right.GroupBy(i => key(b, i), comparer).ToDictionary(g => g.Key, g => new Queue<PackageItem>(g), comparer);
                foreach (var item in left.ToList())
                {
                    if (!lookup.TryGetValue(key(a, item), out var queue) || !queue.TryDequeue(out var other)) continue;
                    pairs.Add((item, other));
                    left.Remove(item);
                }
                var found = pairs.Select(p => p.After).ToHashSet(ReferenceEqualityComparer.Instance);
                right.RemoveAll(found.Contains);
            }
        }

        var tables = before.GetOtherContent().Select(c => (Old: true, Content: c)).Concat(after.GetOtherContent().Select(c => (Old: false, Content: c))).GroupBy(c => c.Content.Table);
        foreach (var table in tables.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var old = table.Where(c => c.Old).DistinctBy(c => c.Content.Key).ToDictionary(c => c.Content.Key, c => c.Content.Values);
            var now = table.Where(c => !c.Old).DistinctBy(c => c.Content.Key).ToDictionary(c => c.Content.Key, c => c.Content.Values);
            List<ChangeDetail> rows = [.. now.Where(r => old.GetValueOrDefault(r.Key) != r.Value).Select(r => new ChangeDetail(r.Key, old.GetValueOrDefault(r.Key, ""), r.Value)), .. old.Where(r => !now.ContainsKey(r.Key)).Select(r => new ChangeDetail(r.Key, r.Value, ""))];
            if (rows.Count > 0) changes.Add(new("tables", "Other tables", old.Count == 0 ? ChangeKind.Added : now.Count == 0 ? ChangeKind.Removed : ChangeKind.Changed, table.Key, rows));
        }
        // Sections stay in page order; two lists of one section are shown together.
        return [.. changes.GroupBy(c => c.Section).SelectMany(g => g.OrderBy(c => c.Kind).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>The changes as plain text.</summary>
    public static string ToText(IReadOnlyList<PackageChange> changes, string before, string after)
    {
        var text = new StringBuilder($"{before}{Environment.NewLine}{after}{Environment.NewLine}");
        if (changes.Count == 0) text.AppendLine().AppendLine("No differences found.");
        foreach (var section in changes.GroupBy(c => c.SectionTitle))
        {
            text.AppendLine().AppendLine(section.Key);
            foreach (var change in section)
            {
                text.AppendLine($"  {change.Kind switch { ChangeKind.Added => "+", ChangeKind.Removed => "-", _ => "*" }} {change.Name}");
                foreach (var d in change.Details) text.AppendLine($"      {(d.Name == change.Name ? "" : d.Name + ": ")}{OneLine(d.Before)} -> {OneLine(d.After)}");
            }
        }
        return text.ToString();
        static string OneLine(string value) => value.Length == 0 ? "(nothing)" : value.ReplaceLineEndings(" | ");
    }

    public static string HashFile(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(MD5.HashData(stream)); }

    private static List<ChangeDetail> Differences(PackageProject a, object x, PackageProject b, object y)
    {
        var list = new List<ChangeDetail>();
        foreach (var p in x.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.SetMethod is not { IsPublic: true } || Ignored.Contains(p.Name) || p.Name.StartsWith("Imported", StringComparison.Ordinal) || p.Name.StartsWith("Extra", StringComparison.Ordinal) || p.Name == "Sequence" && p.PropertyType == typeof(int)) continue;
            var (before, after) = (Show(a, p, x), Show(b, p, y));
            // The value of an imported registry entry can carry formatting that only the raw form shows.
            if (before == after) continue;
            if (Secret.Contains(p.Name)) (before, after) = (before.Length > 0 ? "(hidden)" : "", after.Length > 0 ? "(hidden, different)" : "");
            list.Add(new(Label(p.Name), before, after));
        }
        return list;
    }

    private static string Show(PackageProject project, PropertyInfo property, object item)
    {
        var value = property.GetValue(item);
        if (value is string id && id.Length > 0)
        {
            if (property.Name.EndsWith("FileId", StringComparison.Ordinal)) return project.Files.FirstOrDefault(f => f.Id == id)?.Name ?? id;
            if (property.Name.EndsWith("DirectoryId", StringComparison.Ordinal)) return project.GetDisplayPath(id);
            if (property.Name is "FeatureId" or "ParentId" && project.Features.FirstOrDefault(f => f.Id == id) is { } feature) return feature.Title.Length > 0 ? feature.Title : id;
            if (property.Name == "TargetId") return Target(project, id);
            if (property.Name == "PermissionId") return "";
        }
        return value switch { null => "", bool yes => yes ? "Yes" : "No", Enum e => Label(e.ToString()), long size when property.Name == "Size" => $"{size:N0} bytes", IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture), _ => value.ToString() ?? "" };
    }

    private static string Label(string name)
    {
        name = name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal) ? name[..^2] : name;
        var text = new StringBuilder();
        foreach (var (i, c) in name.Index()) text.Append(i > 0 && char.IsUpper(c) && !char.IsUpper(name[i - 1]) ? " " + char.ToLowerInvariant(c) : c);
        return text.ToString() switch { "Directory" => "Folder", "Working directory" => "Start in", "Ui" => "Windows during setup", var t => t };
    }

    private static string Target(PackageProject p, string id) =>
        p.Files.FirstOrDefault(f => f.Id == id) is { } file ? Join(p.GetDisplayPath(file.DirectoryId), file.Name)
        : p.Directories.Any(d => d.Id == id) ? p.GetDisplayPath(id)
        : p.Registry.FirstOrDefault(r => r.Id == id) is { } key ? $"{Root(key.Root)}\\{key.Key}"
        : p.Services.FirstOrDefault(s => s.Id == id)?.Name ?? id;

    private static string Join(string folder, string name) => folder.Length > 0 ? $"{folder}\\{name}" : name;
    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
    private static string Root(RegistryRoot root) => root switch { RegistryRoot.LocalMachine => "HKLM", RegistryRoot.CurrentUser => "HKCU", RegistryRoot.ClassesRoot => "HKCR", RegistryRoot.Users => "HKU", _ => "HKLM/HKCU" };
}
