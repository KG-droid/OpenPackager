using System.Globalization;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

// Things a package does in another way than OpenPackager would, shown on the same pages as our own.
public static partial class MsiReader
{
    internal static readonly string[] FirewallTables = ["WixFirewallException", "Wix4FirewallException", "Wix5FirewallException"];
    private static readonly string[] WebShortcutTables = ["WixInternetShortcut", "Wix4InternetShortcut"];

    [GeneratedRegex(@"^\s*""\[[#!](?<id>[^\]]+)\]""(?<rest>.*)$|^\s*\[[#!](?<id>[^\]]+)\](?<rest>.*)$", RegexOptions.Singleline)] private static partial Regex FileReference();
    [GeneratedRegex(@"^\s*""\[(?<dir>[\w.]+)\](?<path>[^""\[\]]+)""(?<rest>.*)$|^\s*\[(?<dir>[\w.]+)\](?<path>[^""\[\],]+?\.\w+)(?<rest>[\s,].*)?$", RegexOptions.Singleline)] private static partial Regex PathReference();
    [GeneratedRegex(@"^,\s*(-?\d+)$")] private static partial Regex IconNumber();

    private static ImportedRow Copy(string table, MsiRow row) => new()
    {
        Table = table, Columns = [.. row.Columns.Select(c => $"{(c.IsKey ? "*" : "")}{c.Name}={c.Definition}")], Values = [.. row.Values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) is { Length: > 0 } text ? text : null)]
    };

    private static T With<T>(T item, IEnumerable<ImportedRow> rows, string keyFile = "") where T : PackageItem
    {
        item.IsImported = true;
        item.Imported = new() { Rows = [.. rows], State = ImportedContent.StateOf(item), KeyFile = keyFile };
        return item;
    }

    /// <summary>The file of the package that a command or path starts with, and what follows it.</summary>
    private static (string File, string After)? FindProgram(PackageProject project, string text)
    {
        if (FileReference().Match(text) is { Success: true } direct) return project.Files.Any(f => f.Id == direct.Groups["id"].Value) ? (direct.Groups["id"].Value, direct.Groups["rest"].Value.Trim()) : null;
        if (PathReference().Match(text) is not { Success: true } match) return null;
        var parts = match.Groups["path"].Value.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var folder = match.Groups["dir"].Value;
        foreach (var part in parts[..^1])
        {
            if (project.Directories.FirstOrDefault(d => d.ParentId == folder && d.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next) return null;
            folder = next.Id;
        }
        return parts.Length > 0 && project.Files.FirstOrDefault(f => f.DirectoryId == folder && f.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)) is { } file ? (file.Id, match.Groups["rest"].Value.Trim()) : null;
    }

    private static void ReadOtherWays(MsiDatabase database, PackageProject project, Func<string, string> feature, Func<string, string> keyFile)
    {
        ReadExtensions(database, project, feature, keyFile);
        ReadClasses(database, project, feature, keyFile);
        ReadFirewallRules(database, project, feature);
        ReadWebShortcuts(database, project, feature);
        ReadCommands(database, project);
        ReadRegisteredTypes(database, project);
    }

    // ---- The tables of Windows Installer for file types and COM classes --------------------------------------------------------

    private static void ReadExtensions(MsiDatabase database, PackageProject project, Func<string, string> feature, Func<string, string> keyFile)
    {
        var (types, verbs, contents) = (database.ReadTable("ProgId"), database.ReadTable("Verb").ToLookup(r => r.Text("Extension_")), database.ReadTable("MIME"));
        foreach (var r in database.ReadTable("Extension"))
        {
            var (extension, component, type) = (r.Text("Extension"), r.Text("Component_"), r.Text("ProgId_"));
            var rows = new List<ImportedRow> { Copy("Extension", r) };
            rows.AddRange(verbs[extension].Select(v => Copy("Verb", v)));
            rows.AddRange(contents.Where(m => m.Text("Extension_") == extension || r.Text("MIME_") is { Length: > 0 } own && m.Text("ContentType") == own).Select(m => Copy("MIME", m)));
            rows.AddRange(WithRelatives(types, types.Where(t => t.Text("ProgId") == type)).Select(t => Copy("ProgId", t)));
            var file = keyFile(component);
            project.FileAssociations.Add(With(new FileAssociationItem
            {
                Id = Names.MsiIdentifier($"type_{extension}_{component}"), ComponentId = component, FeatureId = r.TextOrNull("Feature_") ?? feature(component), Extension = extension, ProgId = type, FileId = file,
                Description = types.FirstOrDefault(t => t.Text("ProgId") == type)?.Text("Description") ?? "", ContentType = r.Text("MIME_"), Arguments = MsiGenerator.MainVerb(rows)?["Argument"] ?? ""
            }, rows, file));
        }
    }

    /// <summary>Names of a type can stand for another one, such as Contoso.Document for Contoso.Document.3.</summary>
    private static List<MsiRow> WithRelatives(List<MsiRow> types, IEnumerable<MsiRow> start)
    {
        var found = start.ToList();
        for (var i = 0; i < found.Count; i++)
        {
            var name = found[i].Text("ProgId");
            found.AddRange(types.Where(t => t.Text("ProgId_Parent") == name && !found.Contains(t)).ToList());
        }
        return found;
    }

    private static void ReadClasses(MsiDatabase database, PackageProject project, Func<string, string> feature, Func<string, string> keyFile)
    {
        var (types, applications, libraries) = (database.ReadTable("ProgId"), database.ReadTable("AppId"), database.ReadTable("TypeLib"));
        foreach (var group in database.ReadTable("Class").Select(r => ("Class", Row: r)).Concat(libraries.Select(r => ("TypeLib", Row: r))).GroupBy(r => r.Row.Text("Component_")))
        {
            // A library that also registers itself is in the list already.
            if (keyFile(group.Key) is not { Length: > 0 } file || project.ComLibraries.Any(c => c.FileId == file)) continue;
            var classes = group.Where(r => r.Item1 == "Class").Select(r => r.Row.Text("CLSID")).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = group.Select(r => Copy(r.Item1, r.Row)).ToList();
            rows.AddRange(WithRelatives(types, types.Where(t => classes.Contains(t.Text("Class_")))).Select(t => Copy("ProgId", t)));
            rows.AddRange(applications.Where(a => group.Any(r => r.Row.Text("AppId_") is { Length: > 0 } id && id == a.Text("AppId"))).Select(a => Copy("AppId", a)));
            project.ComLibraries.Add(With(new ComLibraryItem { Id = "com_" + file, ComponentId = group.Key, FeatureId = feature(group.Key), FileId = file, Method = ComRegistration.Package }, rows, file));
        }
    }

    // ---- Tables of WiX ---------------------------------------------------------------------------------------------------------

    /// <summary>WiX keeps firewall rules in a table of its own that its custom actions work through.</summary>
    private static void ReadFirewallRules(MsiDatabase database, PackageProject project, Func<string, string> feature)
    {
        foreach (var table in FirewallTables.Where(database.HasTable))
            foreach (var r in database.ReadTable(table))
            {
                var (program, component) = (r.Text("Program"), r.Text("Component_"));
                var found = program.Length > 0 ? FindProgram(project, program) : null;
                // One-byte columns can come back with the bits above filled in.
                var protocol = int.TryParse(r.Text("Protocol"), out var number) ? number & 0xFF : 0;
                // Without its program, or with a kind of traffic we do not know, the rule would open more than it did.
                if (program.Length > 0 && found is not { After: "" } || protocol is not (0 or 6 or 17) || r.Text("Service").Length > 0) continue;
                var profile = int.TryParse(r.Text("Profile"), out var bits) ? bits : int.MaxValue;
                project.FirewallRules.Add(With(new FirewallRuleItem
                {
                    Id = r.Values[0]?.ToString() ?? "", ComponentId = component.Length > 0 ? component : null, FeatureId = feature(component), Name = r.Text("Name").Replace("\"", ""), FileId = found?.File ?? "",
                    Direction = r.Text("Direction") == "2" ? FirewallDirection.Outbound : FirewallDirection.Inbound, Action = r.Text("Action") == "0" ? FirewallAction.Block : FirewallAction.Allow,
                    Protocol = protocol switch { 6 => FirewallProtocol.Tcp, 17 => FirewallProtocol.Udp, _ => FirewallProtocol.Any }, Ports = r.Text("Port") is "*" ? "" : r.Text("Port"),
                    RemoteAddresses = r.Text("RemoteAddresses") is "*" ? "" : r.Text("RemoteAddresses"), OnDomain = (profile & 1) != 0, OnPrivate = (profile & 2) != 0, OnPublic = (profile & 4) != 0
                }, [Copy(table, r)]));
            }
    }

    private static void ReadWebShortcuts(MsiDatabase database, PackageProject project, Func<string, string> feature)
    {
        foreach (var table in WebShortcutTables.Where(database.HasTable))
            foreach (var r in database.ReadTable(table))
            {
                if (r.Text("Target").Length == 0 || r.Text("Directory_").Length == 0) continue;
                var name = LongName(r.Text("Name"));
                if (Path.GetExtension(name).ToLowerInvariant() is ".lnk" or ".url") name = Path.GetFileNameWithoutExtension(name);
                project.Shortcuts.Add(With(new ShortcutItem { Id = r.Values[0]?.ToString() ?? "", FeatureId = feature(r.Text("Component_")), Name = name, DirectoryId = r.Text("Directory_"), CustomTarget = r.Text("Target") }, [Copy(table, r)]));
            }
    }

    // ---- File and link types as registry values --------------------------------------------------------------------------------

    /// <summary>
    /// Most packages, ours too, write file types and links straight to the registry. The ones that open a program of the package
    /// are shown as such. Their values then no longer appear on the Registry page.
    /// </summary>
    private static void ReadRegisteredTypes(MsiDatabase database, PackageProject project)
    {
        const string classes = "Software\\Classes\\";
        var guarded = project.Permissions.Where(p => p.Target == PermissionTarget.RegistryKey).Select(p => p.TargetId).ToHashSet();
        var values = new Dictionary<(RegistryRoot Root, string Key, string Name), RegistryItem>();
        // Types that share a program entry can each bring the same values.
        var same = new Dictionary<RegistryItem, List<RegistryItem>>();
        foreach (var item in project.Registry.Where(r => r.KeyAction is null && !guarded.Contains(r.Id)))
        {
            var key = item.Key.Trim('\\');
            if (item.Root != RegistryRoot.ClassesRoot) { if (!key.StartsWith(classes, StringComparison.OrdinalIgnoreCase)) continue; key = key[classes.Length..]; }
            var place = (item.Root, key.ToLowerInvariant(), item.Name.ToLowerInvariant());
            if (values.TryAdd(place, item)) same[item] = [item]; else same[values[place]].Add(item);
        }
        if (values.Count == 0) return;
        var rows = new Lazy<Dictionary<string, MsiRow>>(() => database.ReadTable("Registry").ToDictionary(r => r.Text("Registry")));
        var taken = new HashSet<RegistryItem>();
        RegistryItem? Find(RegistryRoot root, string key, string name = "") => values.GetValueOrDefault((root, key.ToLowerInvariant(), name.ToLowerInvariant()));
        static string TextOf(RegistryItem? item) => item is { RawValue: null, Type: RegistryValueType.String or RegistryValueType.ExpandString } ? item.Value : "";

        // What opens a type, and the icon of it. Null when that is not something this page can show.
        (string File, string Arguments, string Icon, int Number, List<RegistryItem> Used)? Open(RegistryRoot root, string type)
        {
            if (Find(root, type + "\\shell\\open\\command") is not { } command || FindProgram(project, TextOf(command)) is not { } program) return null;
            var used = new List<RegistryItem> { command };
            var (icon, index) = ("", 0);
            if (Find(root, type + "\\DefaultIcon") is { } picture)
            {
                if (FindProgram(project, TextOf(picture)) is not { } from) return null;
                if (IconNumber().Match(from.After) is { Success: true } n) { if (!int.TryParse(n.Groups[1].Value, out index)) return null; }
                else if (from.After.Length > 0) return null;
                icon = from.File == program.File ? "" : from.File;
                used.Add(picture);
            }
            return (program.File, program.After, icon, index, used);
        }

        T Take<T>(T item, List<RegistryItem?> used, string suffix) where T : PackageItem
        {
            var own = used.OfType<RegistryItem>().SelectMany(v => same[v]).ToList();
            taken.UnionWith(own);
            // Our own packages name the first value after the item.
            if (own[0].Id.EndsWith(suffix, StringComparison.Ordinal) && own[0].Id.Length > suffix.Length) item.Id = own[0].Id[..^suffix.Length];
            (item.ComponentId, item.FeatureId) = (own[0].ComponentId, own[0].FeatureId);
            return With(item, own.Select(v => Copy("Registry", rows.Value[v.Id])));
        }

        foreach (var ((root, key, name), item) in values.ToList())
        {
            if (name.Length == 0 && key.Length > 1 && key[0] == '.' && !key.Contains('\\') && TextOf(item) is { Length: > 0 } type && !type.Contains('[') && Open(root, type) is { } open)
            {
                var (title, content) = (Find(root, type), Find(root, key, "Content Type"));
                project.FileAssociations.Add(Take(new FileAssociationItem
                {
                    Id = $"type_{key[1..]}", Extension = item.Key.Trim('\\').Split('\\')[^1][1..], ProgId = type, Description = TextOf(title), ContentType = TextOf(content), FileId = open.File, Arguments = open.Arguments, IconFileId = open.Icon, IconIndex = open.Number
                }, [item, title, content, Find(root, key + "\\OpenWithProgids", type), .. open.Used], "_ext"));
            }
            else if (name == "url protocol" && !key.Contains('\\') && Open(root, key) is { } link)
            {
                var title = Find(root, key);
                var text = TextOf(title);
                project.Protocols.Add(Take(new ProtocolItem
                {
                    Id = $"link_{key}", Scheme = key, Description = text.StartsWith("URL:", StringComparison.OrdinalIgnoreCase) ? text[4..].Trim() : text, FileId = link.File, Arguments = link.Arguments, IconFileId = link.Icon, IconIndex = link.Number
                }, title is null ? [item, .. link.Used] : [title, item, .. link.Used], "_name"));
            }
        }
        foreach (var item in taken) project.Registry.Remove(item);
    }
}
