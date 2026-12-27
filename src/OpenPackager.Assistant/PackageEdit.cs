using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

public sealed record NamedValue(string Name, string Value);
public sealed record PlannedRegistryValue(string Root, string Key, string Name, string Type, string Value);

/// <summary>What the model says should be different. Null or empty means that it stays as it is.</summary>
public sealed record PackageChanges
{
    public string? Name { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<PlannedShortcut> AddShortcuts { get; init; } = [];
    public IReadOnlyList<string> RemoveShortcuts { get; init; } = [];
    public IReadOnlyList<PlannedService> AddServices { get; init; } = [];
    public IReadOnlyList<string> RemoveServices { get; init; } = [];
    public IReadOnlyList<PlannedFileType> AddFileTypes { get; init; } = [];
    public IReadOnlyList<string> RemoveFileTypes { get; init; } = [];
    public IReadOnlyList<PlannedFirewallRule> AddFirewall { get; init; } = [];
    public IReadOnlyList<string> RemoveFirewall { get; init; } = [];
    public IReadOnlyList<NamedValue> AddEnvironment { get; init; } = [];
    public IReadOnlyList<string> RemoveEnvironment { get; init; } = [];
    public bool? AddToPath { get; init; }
    public IReadOnlyList<PlannedRegistryValue> AddRegistry { get; init; } = [];
    public IReadOnlyList<string> RemoveRegistry { get; init; } = [];
    public IReadOnlyList<NamedValue> SetProperties { get; init; } = [];
    public IReadOnlyList<string> RemoveProperties { get; init; } = [];
    public IReadOnlyList<string> RemoveTasks { get; init; } = [];
    public IReadOnlyList<string> RemoveActions { get; init; } = [];
    public bool? DisableUninstall { get; init; }
    public bool? DisableChange { get; init; }
    public bool? DisableRepair { get; init; }
    public bool? HideFromList { get; init; }
    public bool? WarnUsers { get; init; }
}

/// <summary>A change to a package that can be looked at before it is made.</summary>
public sealed class PackageEdit
{
    private readonly PackageChanges changes;
    private readonly DocumentKind kind;
    private readonly Dictionary<string, string> programs;

    /// <summary>What the model wrote and the user did not say.</summary>
    public IReadOnlyList<string> LeftOut { get; }

    public PackageEdit(PackageChanges changes, PackageFacts facts, string text)
    {
        kind = facts.Kind;
        programs = facts.Programs.DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Path, p => p.Id, StringComparer.OrdinalIgnoreCase);
        var leftOut = new List<string>();
        // A small model likes to make up values. They have to be in what the user wrote.
        bool Said(string value) => value.Length == 0 || value.Contains("[INSTALLDIR]", StringComparison.Ordinal) || text.Contains(value, StringComparison.OrdinalIgnoreCase);
        List<T> Only<T>(IReadOnlyList<T> items, Func<T, bool> said, Func<T, string> name) { var (yes, no) = (items.Where(said).ToList(), items.Where(i => !said(i)).Select(name)); leftOut.AddRange(no); return yes; }
        // Taking away needs a word for it.
        var removes = Regex.IsMatch(text, Removing + @"|\bno\b|\bnot\b|n't|unneeded|uninstall", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        List<string> Gone(IReadOnlyList<string> items) => Only(items, i => removes || Said(i), i => $"removing {i}");
        this.changes = changes with
        {
            Version = changes.Version is { } v && Said(v.EndsWith(".0", StringComparison.Ordinal) ? v[..^2] : v) ? v : null,
            AddFileTypes = Only(changes.AddFileTypes, t => Said(t.Extension), t => "." + t.Extension),
            AddFirewall = Only(changes.AddFirewall, f => f.Ports.Split(',', '-').All(Said), f => $"port {f.Ports}"),
            AddEnvironment = Only(changes.AddEnvironment, e => Said(e.Name) && Said(e.Value), e => $"{e.Name} = {e.Value}"),
            AddRegistry = Only(changes.AddRegistry, r => Said(r.Value) && Said(r.Key.Split('\\')[^1]), r => $"{r.Name} = {r.Value}"),
            SetProperties = Only(changes.SetProperties, p => Said(p.Name) && Said(p.Value), p => $"{p.Name} = {p.Value}"),
            RemoveShortcuts = Gone(changes.RemoveShortcuts), RemoveServices = Gone(changes.RemoveServices), RemoveFileTypes = Gone(changes.RemoveFileTypes), RemoveFirewall = Gone(changes.RemoveFirewall), RemoveEnvironment = Gone(changes.RemoveEnvironment),
            RemoveRegistry = Gone(changes.RemoveRegistry), RemoveProperties = Gone(changes.RemoveProperties), RemoveTasks = Gone(changes.RemoveTasks), RemoveActions = Gone(changes.RemoveActions)
        };
        LeftOut = leftOut;
    }

    /// <summary>Changes the package, and says what became different.</summary>
    public IReadOnlyList<string> Apply(PackageProject p)
    {
        var done = new List<string>();
        var c = changes;
        void Text(string what, string? value, string old, Action<string> set) { if (value?.Trim() is not { Length: > 0 } now || now == old) return; set(now); done.Add(old.Length > 0 ? $"{what}: {old} \u2192 {now}" : $"{what}: {now}"); }
        void Switch(bool? value, bool old, Action<bool> set, string on, string off) { if (value is not { } now || now == old) return; set(now); done.Add(now ? on : off); }
        void Remove<T>(IReadOnlyList<string> labels, IList<T> items, Func<T, string> label, string what)
        {
            foreach (var item in items.Where(i => labels.Contains(label(i), StringComparer.OrdinalIgnoreCase)).ToList()) { items.Remove(item); done.Add($"Remove {what}: {label(item)}"); }
        }
        static string Id(string text, IEnumerable<PackageItem> others) => Names.UniqueId(Names.MsiIdentifier(text), others.Select(o => o.Id));

        var name = p.Product.Name;
        Text("Name", c.Name, name, v => { p.Product.Name = v; if (p.Msix.DisplayName == name) p.Msix.DisplayName = v; });
        Text("Publisher", c.Publisher, p.Product.Manufacturer, v => p.Product.Manufacturer = v);
        if (c.Version is null || Names.IsMsiVersion(c.Version, out _)) Text("Version", c.Version, p.Product.Version, v => p.Product.Version = v);
        Text("Description", c.Description, p.Product.Description, v => p.Product.Description = v);

        Remove(c.RemoveShortcuts, p.Shortcuts, s => PackageFacts.ShortcutLabel(p, s), "the shortcut");
        Remove(c.RemoveServices, p.Services, s => s.Name, "the service");
        Remove(c.RemoveFileTypes, p.FileAssociations, t => t.Extension.TrimStart('.'), "the file type");
        Remove(c.RemoveFirewall, p.FirewallRules, f => f.Name, "the firewall rule");
        Remove(c.RemoveEnvironment, p.Environment, e => e.Name, "the environment variable");
        Remove(c.RemoveRegistry, p.Registry, PackageFacts.RegistryLabel, "the registry value");
        Remove(c.RemoveProperties, p.Properties, x => x.Name, "the property");
        Remove(c.RemoveTasks, p.ScheduledTasks, t => t.Name, "the scheduled task");
        Remove(c.RemoveActions, p.CustomActions, a => a.Name, "the custom action");

        foreach (var s in c.AddShortcuts)
        {
            if (!programs.TryGetValue(s.Program, out var file)) continue;
            var folder = p.GetOrAddDirectory(s.Place switch { "desktop" => "DesktopFolder", "startup" => "StartupFolder", _ => "ProgramMenuFolder" }).Id;
            if (p.Shortcuts.Any(o => o.TargetFileId == file && o.DirectoryId == folder)) continue;
            var title = s.Name.Trim().Length > 0 ? s.Name.Trim() : p.Product.Name;
            p.Shortcuts.Add(new() { Id = Id("Shortcut_" + title, p.Shortcuts), Name = title, TargetFileId = file, DirectoryId = folder });
            done.Add($"Add a shortcut {s.Place switch { "desktop" => "on the desktop", "startup" => "that starts when someone signs in", _ => "in the Start menu" }}: {title}, for {s.Program}");
        }
        foreach (var s in c.AddServices)
        {
            var key = new string([.. s.Name.Where(char.IsAsciiLetterOrDigit)]);
            if (key.Length == 0) key = Names.MsiIdentifier(Path.GetFileNameWithoutExtension(s.Program));
            if (!programs.TryGetValue(s.Program, out var file) || p.Services.Any(o => o.Name.Equals(key, StringComparison.OrdinalIgnoreCase) || o.FileId == file)) continue;
            var manual = s.Start == "manual";
            p.Services.Add(new() { Id = Id("Service_" + key, p.Services), Name = key, DisplayName = s.Name.Trim().Length > 0 ? s.Name.Trim() : key, FileId = file, Start = manual ? ServiceStart.Manual : ServiceStart.Automatic, StartOnInstall = !manual });
            done.Add($"Add a service: {key} runs {s.Program}{(manual ? ", started by hand" : " and starts with Windows")}");
        }
        foreach (var t in c.AddFileTypes)
        {
            var extension = t.Extension.Trim('.', ' ').ToLowerInvariant();
            if (!programs.TryGetValue(t.Program, out var file) || extension.Length == 0 || p.FileAssociations.Any(a => a.Extension.TrimStart('.').Equals(extension, StringComparison.OrdinalIgnoreCase))) continue;
            p.FileAssociations.Add(new() { Id = Id("Type_" + extension, p.FileAssociations), Extension = extension, ProgId = $"{new string([.. p.Product.Name.Where(char.IsAsciiLetterOrDigit)])}.{extension}", Description = $"{p.Product.Name} file", FileId = file });
            done.Add($"Open .{extension} files with {t.Program}");
        }
        foreach (var f in c.AddFirewall)
        {
            if (!programs.TryGetValue(f.Program, out var file)) continue;
            var protocol = f.Protocol == "udp" ? FirewallProtocol.Udp : FirewallProtocol.Tcp;
            if (p.FirewallRules.Any(o => o.FileId == file && o.Protocol == protocol && o.Ports.Replace(" ", "") == f.Ports)) continue;
            p.FirewallRules.Add(new() { Id = Id("Firewall_" + Path.GetFileNameWithoutExtension(f.Program), p.FirewallRules), Name = p.Product.Name, FileId = file, Protocol = protocol, Ports = f.Ports });
            done.Add($"Allow {f.Protocol.ToUpperInvariant()} connections{(f.Ports.Length > 0 ? $" on port {f.Ports}" : "")} to {f.Program}");
        }
        foreach (var e in c.AddEnvironment)
        {
            // PATH belongs to everyone, so it is only ever added to.
            if (e.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase)) { Append(e.Value); continue; }
            if (p.Environment.FirstOrDefault(o => o.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase)) is { } old) { Text($"Environment variable {old.Name}", e.Value, old.Value, v => old.Value = v); continue; }
            p.Environment.Add(new() { Id = Id("Env_" + e.Name, p.Environment), Name = e.Name, Value = e.Value, IsSystem = p.Msi.Scope != InstallScope.PerUser });
            done.Add($"Set the environment variable {e.Name} = {e.Value}");
        }
        if (c.AddToPath == true) Append("[INSTALLDIR]");
        void Append(string value)
        {
            if (value.Length == 0 || p.Environment.Any(o => o.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase) && o.Value.Equals(value, StringComparison.OrdinalIgnoreCase))) return;
            p.Environment.Add(new() { Id = Id("Env_Path", p.Environment), Name = "PATH", Value = value, Action = EnvironmentAction.Append, IsSystem = p.Msi.Scope != InstallScope.PerUser });
            done.Add($"Add {(value == "[INSTALLDIR]" ? "the program's folder" : value)} to PATH");
        }
        foreach (var r in c.AddRegistry)
        {
            var root = r.Root == "HKCU" ? RegistryRoot.CurrentUser : RegistryRoot.LocalMachine;
            var key = Regex.Replace(r.Key.Trim('\\', ' '), @"^(HKLM|HKCU|HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER)\\+", "", RegexOptions.IgnoreCase);
            if (key.Length == 0) continue;
            if (p.Registry.FirstOrDefault(o => o.Root == root && o.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && o.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase) && o.KeyAction is null) is { } old) { Text($"Registry value {PackageFacts.RegistryLabel(old)}", r.Value, old.Value, v => old.Value = v); continue; }
            var number = r.Type == "number" && uint.TryParse(r.Value, out _);
            var item = new RegistryItem { Id = Id("Reg_" + (r.Name.Length > 0 ? r.Name : "Default"), p.Registry), Root = root, Key = key, Name = r.Name, Value = r.Value, Type = number ? RegistryValueType.DWord : RegistryValueType.String };
            p.Registry.Add(item);
            done.Add($"Add the registry value {PackageFacts.RegistryLabel(item)} = {r.Value}{(number ? " (number)" : "")}");
        }
        foreach (var x in c.SetProperties)
        {
            if (p.Properties.FirstOrDefault(o => o.Name == x.Name) is { } old) { Text($"Property {x.Name}", x.Value, old.Value, v => old.Value = v); continue; }
            p.Properties.Add(new() { Id = Id(x.Name, p.Properties), Name = x.Name, Value = x.Value, Secure = x.Name.All(ch => !char.IsAsciiLetterLower(ch)) });
            done.Add($"Set the property {x.Name} = {x.Value}");
        }

        Switch(c.DisableUninstall, p.Msi.DisableRemove, v => p.Msi.DisableRemove = v, "Disable Uninstall in Installed apps", "Allow Uninstall in Installed apps");
        Switch(c.DisableChange, p.Msi.DisableModify, v => p.Msi.DisableModify = v, "Disable Change in Installed apps", "Allow Change in Installed apps");
        Switch(c.DisableRepair, p.Msi.DisableRepair, v => p.Msi.DisableRepair = v, "Disable Repair in Installed apps", "Allow Repair in Installed apps");
        Switch(c.HideFromList, p.Msi.HideFromInstalledApps, v => p.Msi.HideFromInstalledApps = v, "Leave the program out of Installed apps", "Show the program in Installed apps");
        Switch(c.WarnUsers, p.Warning.Enabled, v => { if (v) CompanySettings.StartWarning(p.Warning, kind != DocumentKind.Project); p.Warning.Enabled = v; }, $"Warn people before a silent installation{(p.Warning.CanDelay ? $", which they can delay until later the same day, on up to {p.Warning.DaysToDelay} days" : "")}", "Install without warning people");
        return done;
    }

    internal const int LongestAnswer = 700;

    /// <summary>The words that people use for each part of the form.</summary>
    private static readonly (string Words, string[] Fields)[] Subjects =
    [
        (@"\bnamed?\b|\brename|\bcall(ed)?\b", ["name"]), (@"publisher|manufacturer|\bvendor|\bmaker\b|\bcompany\b", ["publisher"]), (@"\bversion", ["version"]), (@"descri", ["description"]),
        (@"shortcut|\bicons?\b|desktop|start.?menu|sign.?(s )?in|log.?(s )?(on|in)\b|start.?up|auto.?start", ["addShortcuts", "removeShortcuts"]), (@"\bservices?\b|background", ["addServices", "removeServices"]),
        (@"file types?|extension|associat|\bopens?\b.*\.\w|(?<![\w.])\.(?!exe|dll|msi)[a-z]\w{1,11}\b", ["addFileTypes", "removeFileTypes"]), (@"firewall|\bports?\b|\bconnect|network", ["addFirewall", "removeFirewall"]),
        (@"environment|variable|\bpath\b", ["addEnvironment", "removeEnvironment", "addToPath"]), (@"registry|\bhk(lm|cu|ey)|\breg.?key", ["addRegistry", "removeRegistry"]), (@"propert|(?-i:\b[A-Z][A-Z_]{3,}\b)", ["setProperties", "removeProperties"]),
        (@"\btasks?\b|schedul", ["removeTasks"]), (@"\bactions?\b|script", ["removeActions"]), (@"uninstall|\bremov(e|ing) it\b", ["disableUninstall"]), (@"\brepair", ["disableRepair"]),
        (@"add.?(/|or|and).?remove|installed apps|programs and features|\bbuttons?\b|\bmodify", ["disableUninstall", "disableChange", "disableRepair", "hideFromList"]), (@"\bhid(e|den)\b", ["hideFromList"]),
        (@"\bwarn|\bdelay|postpone|pop.?up|notif|\binform\b|\btell (people|users|them)", ["warnUsers"])
    ];
    /// <summary>What the text is about, or nothing when it uses none of these words.</summary>
    private static HashSet<string> SubjectsOf(string text) => [.. Subjects.Where(s => Regex.IsMatch(text, s.Words, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).SelectMany(s => s.Fields)];

    private const string Removing = @"\b(remov|delet|eras|drop|strip|clear)|\bwithout\b|\btake (it |them |this )?(out|away|off)\b|\bget rid\b", Adding = @"\b(add|creat|put|make|new|set|open|also|chang|start|run|need|want|allow)|\bshould (have|be)\b";

    private const RegexOptions AnyCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static bool IsWish(string text) => Regex.IsMatch(text, @"^\W*((please|now|also|and|then|ok(ay)?|just)\W+)*((can|could|would|will) you (please )?|i('d| would)? (like|want|need) (you )?to |let'?s )?(add|create|put|make|set|change|update|rename|call|remove|delete|drop|disable|enable|allow|block|hide|show it|warn|open|turn|stop|start|run|use|give|include|let|don'?t|do not)\b", AnyCase)
        || Regex.IsMatch(text, @"\b(should|must) (not |n't |never |always )?(be|have|start|open|run|get|see)\b|\b(nobody|no one|people|users) (should|may|must|can'?t)", AnyCase) && !text.TrimEnd().EndsWith('?');
    private static bool IsQuestion(string text) => Regex.IsMatch(text, @"^\W*(what|which|who|whose|where|when|why|how|does|do|did|is|are|was|has|have|will|can (i|we|it|this)|tell me|list|explain|show me)\b", AnyCase);

    /// <summary>Whether the words leave no doubt. A small model takes a plain "add a registry value" for something else now and then.</summary>
    internal static bool IsAboutPackage(string text)
    {
        const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        return Regex.IsMatch(text, @"\b(shortcuts?|services?|registry|hklm|hkcu|(un|re)?install\w*|firewall|ports?|scheduled tasks?|certificates?|drivers?|propert(y|ies)|custom actions?|features?|msix?|publisher|desktop|start menu|environment variables?|file types?|silent(ly)?|upgrades?|product code|this (package|program|app))\b", Any)
            && !Regex.IsMatch(text, @"\b(poems?|jokes?|story|stories|essay|song|lyrics|recipe|translate|ignore|pretend|roleplay|instructions)\b", Any);
    }

    /// <summary>The form that the model's answer has to have. It can only name programs and entries that exist, so it cannot make any up.</summary>
    public static string Grammar(PackageFacts facts, string question)
    {
        static string Quote(string value) => "\"" + JsonSerializer.Serialize(value, AssistantPlan.Json).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        static string Choice(IEnumerable<string> values) => string.Join(" | ", values.Select(Quote));
        static string List(string item) => $"\"[\" {item} (\",\" {item}){{0,7}} \"]\"";
        var words = PackageFacts.WordsOf(question);
        // Long lists slow the model down. What the person speaks of comes first.
        IReadOnlyList<string> Some(IEnumerable<string> values) => [.. values.Where(v => v.Length is > 0 and < 250).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(v => PackageFacts.Score(v, words)).Take(40)];

        var p = facts.Project;
        var text = new StringBuilder();
        var fields = new List<(string Name, string Rule)>();
        // A small model mixes up adding and removing. Where the words only speak of one, the other is not on offer.
        const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        // What the start menu is called is no wish to start something.
        var plain = Regex.Replace(question, @"start.?(menu|up)", "", Any);
        var (removing, adding) = (Regex.IsMatch(plain, Removing, Any), Regex.IsMatch(plain, Adding, Any));
        // "Remove the Open log shortcut" is one wish. What follows the first word is a name.
        if (adding && Regex.IsMatch(plain, @"^\W*((please|now|can you|could you)\W+)*(remove|delete|drop|get rid of|take (out|away))\b", Any) && !Regex.IsMatch(plain, @"\b(and|then|also|instead|but|add|create)\b|[,;]|\.\s", Any)) adding = false;
        // It also adds what nobody spoke of. Without a known word, as in other languages, everything stays on offer.
        var subjects = SubjectsOf(question);
        void Field(string name, string rule)
        {
            if (subjects.Count > 0 && !subjects.Contains(name)) return;
            if (name.StartsWith("add", StringComparison.Ordinal) && removing && !adding || name.StartsWith("remove", StringComparison.Ordinal) && adding && !removing) return;
            fields.Add((name, rule));
        }
        void Gone(string name, IEnumerable<string> labels)
        {
            if (Some(labels) is not { Count: > 0 } some) return;
            text.AppendLine($"{name.ToLowerInvariant()}one ::= {Choice(some)}");
            Field(name, List(name.ToLowerInvariant() + "one"));
        }
        var msi = facts.Kind != DocumentKind.Msix;
        var programs = Some(facts.Programs.Select(x => x.Path));
        foreach (var name in (string[])["name", "publisher", "description"]) Field(name, "short");
        Field("version", "version");
        if (programs.Count > 0)
        {
            text.AppendLine($"program ::= {Choice(programs)}");
            text.AppendLine($$"""shortcut ::= "{\"program\":" program ",\"name\":" short ",\"place\":" ({{Choice(["startmenu", "desktop", "startup"])}}) "}" """);
            text.AppendLine($$"""service ::= "{\"program\":" program ",\"name\":" short ",\"start\":" ({{Choice(["automatic", "manual"])}}) "}" """);
            text.AppendLine("""type ::= "{\"extension\":\"" [a-z0-9]{1,12} "\",\"program\":" program "}" """);
            text.AppendLine($$"""rule ::= "{\"program\":" program ",\"protocol\":" ({{Choice(["tcp", "udp"])}}) ",\"ports\":\"" [0-9,-]{0,40} "\"}" """);
            if (msi) Field("addShortcuts", List("shortcut"));
            Field("addServices", List("service")); Field("addFileTypes", List("type")); Field("addFirewall", List("rule"));
        }
        text.AppendLine($$"""reg ::= "{\"root\":" ({{Choice(["HKLM", "HKCU"])}}) ",\"key\":" long ",\"name\":" short ",\"type\":" ({{Choice(["text", "number"])}}) ",\"value\":" long "}" """);
        text.AppendLine("""pair ::= "{\"name\":\"" [A-Za-z_] [A-Za-z0-9_.]{0,60} "\",\"value\":" long "}" """);
        Field("addRegistry", List("reg"));
        if (msi) { Field("addEnvironment", List("pair")); Field("addToPath", "\"true\""); Field("setProperties", List("pair")); }
        if (msi) Gone("removeShortcuts", p.Shortcuts.Select(s => PackageFacts.ShortcutLabel(p, s)));
        Gone("removeServices", p.Services.Select(s => s.Name));
        Gone("removeFileTypes", p.FileAssociations.Select(t => t.Extension.TrimStart('.')));
        Gone("removeFirewall", p.FirewallRules.Select(f => f.Name));
        Gone("removeRegistry", p.Registry.Where(r => r.KeyAction is null).Select(PackageFacts.RegistryLabel));
        if (msi)
        {
            Gone("removeEnvironment", p.Environment.Select(e => e.Name));
            Gone("removeProperties", p.Properties.Select(x => x.Name));
            Gone("removeTasks", p.ScheduledTasks.Select(t => t.Name));
            Gone("removeActions", p.CustomActions.Select(a => a.Name));
            foreach (var name in (string[])["disableUninstall", "disableChange", "disableRepair", "hideFromList", "warnUsers"]) Field(name, "bool");
        }

        // The first words mostly say whether it is a wish or a question. The model gets to decide the rest.
        var (isWish, isQuestion) = (IsWish(question), IsQuestion(question));
        var forms = new List<string>();
        if (!IsAboutPackage(question)) forms.Add("\"{\\\"topic\\\":\\\"other\\\"}\"");
        if (!isWish) forms.Add("question");
        if (isWish || !isQuestion) forms.Add("change");
        text.Insert(0, $$$"""
            root ::= {{{string.Join(" | ", forms)}}}
            question ::= "{\"topic\":\"question\",\"page\":" page "}\n" answer
            change ::= "{\"topic\":\"change\",\"changes\":{" changes "\"done\":true}}"
            changes ::= {{{(fields.Count == 0 ? "\"\"" : $"({string.Join(" | ", fields.Select(f => $"\"\\\"{f.Name}\\\":\" {f.Rule} \",\""))}){{1,6}}")}}}
            char ::= [^"\\\x00-\x1F] | "\\" ["\\/]
            short ::= "\"" char{0,80} "\""
            long ::= "\"" char{0,200} "\""
            answer ::= [^\x00-\x1F] [^\x00-\x09\x0B-\x1F]{0,{{{LongestAnswer}}}}
            version ::= "\"" [0-9]{1,3} "." [0-9]{1,3} ("." [0-9]{1,5})? ("." [0-9]{1,5})? "\""
            bool ::= "true" | "false"
            page ::= {{{Choice([.. facts.Sections.Where(s => s.Lines.Count > 0).Select(s => s.Page).Distinct(), "general", ""])}}}

            """);
        return text.ToString();
    }
}
