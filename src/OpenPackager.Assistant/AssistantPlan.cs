using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

public sealed record PlannedShortcut(string Program, string Name = "", string Place = "startmenu");
public sealed record PlannedService(string Program, string Name, string Start);
public sealed record PlannedFileType(string Extension, string Program);
public sealed record PlannedFirewallRule(string Program, string Protocol, string Ports);

/// <summary>What the model wants to be different. Null means that it stays as it is.</summary>
public sealed record PlanChanges
{
    public string? Name { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? Format { get; init; }
    public string? InstallFor { get; init; }
    public string? MainProgram { get; init; }
    // A small model forgets entries when it has to repeat a list, so it only says what to add and what to remove.
    public IReadOnlyList<PlannedShortcut> AddShortcuts { get; init; } = [];
    public IReadOnlyList<PlannedShortcut> RemoveShortcuts { get; init; } = [];
    public IReadOnlyList<PlannedService> AddServices { get; init; } = [];
    public IReadOnlyList<string> RemoveServices { get; init; } = [];
    public IReadOnlyList<PlannedFileType> AddFileTypes { get; init; } = [];
    public IReadOnlyList<string> RemoveFileTypes { get; init; } = [];
    public IReadOnlyList<PlannedFirewallRule> AddFirewall { get; init; } = [];
    public IReadOnlyList<string> RemoveFirewall { get; init; } = [];
    public IReadOnlyList<string> AddNeeds { get; init; } = [];
    public IReadOnlyList<string> RemoveNeeds { get; init; } = [];
    public bool? AddToPath { get; init; }
    public bool? Wizard { get; init; }
    public string? License { get; init; }
}

/// <summary>What the package should do, in the few words that a small model can handle. The rest of the project has good defaults.</summary>
public sealed record AssistantPlan
{
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>"msi", "msix", "both", or empty while it is open.</summary>
    public string Format { get; init; } = "";
    /// <summary>"everyone" or "me".</summary>
    public string InstallFor { get; init; } = "everyone";
    public string MainProgram { get; init; } = "";
    public IReadOnlyList<PlannedShortcut> Shortcuts { get; init; } = [];
    public IReadOnlyList<PlannedService> Services { get; init; } = [];
    public IReadOnlyList<PlannedFileType> FileTypes { get; init; } = [];
    public IReadOnlyList<PlannedFirewallRule> Firewall { get; init; } = [];
    public bool AddToPath { get; init; }
    /// <summary>Whether setup shows its pages.</summary>
    public bool Wizard { get; init; }
    public string License { get; init; } = "";
    public IReadOnlyList<string> Needs { get; init; } = [];

    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The plan that follows from the files alone.</summary>
    public static AssistantPlan From(FolderFacts facts)
    {
        var apps = facts.Programs.Where(p => !p.LooksLikeService).ToList();
        // Only when there is no doubt. The folder's name is no fact about the program.
        var main = apps.Count == 1 ? apps[0] : apps.Where(p => !p.Path.Contains('/')).ToList() is [var only] ? only : null;
        var source = main ?? facts.Programs.FirstOrDefault(p => p.Product.Length > 0);
        var name = source is null ? "" : source.Product.Length > 0 ? source.Product : source.Description;
        // The compiler puts the program's own name there when nobody wrote anything.
        var maker = source is not null && source.Company.Length > 0 && !source.Company.Equals(Path.GetFileNameWithoutExtension(source.Path), StringComparison.OrdinalIgnoreCase) ? source.Company : "";
        return new()
        {
            Name = name, Publisher = maker, Version = source is { Version.Length: > 0 } v && Names.IsMsiVersion(v.Version, out _) ? v.Version : "1.0.0", MainProgram = main?.Path ?? "",
            Shortcuts = main is null ? [] : [new(main.Path, name, "startmenu")], License = facts.Licenses.FirstOrDefault() ?? "", Wizard = facts.Licenses.Count > 0, Needs = [.. facts.Needs.Where(FolderFacts.KnownNeeds.Contains)]
        };
    }

    public AssistantPlan With(PlanChanges c)
    {
        static IReadOnlyList<T> List<T, TKey>(IReadOnlyList<T> old, IReadOnlyList<T> add, Func<T, TKey> key, IEnumerable<TKey> remove) where TKey : notnull
        {
            // An entry that is there already changes in its place.
            var (added, known, gone) = (add.DistinctBy(key).ToDictionary(key), old.Select(key).ToHashSet(), remove.ToHashSet());
            return [.. old.Where(o => !gone.Contains(key(o))).Select(o => added.GetValueOrDefault(key(o), o)), .. added.Where(a => !known.Contains(a.Key)).Select(a => a.Value)];
        }
        var plan = this with
        {
        // An essential fact that is known does not become unknown again.
        Name = c.Name is { Length: > 0 } ? c.Name : Name, Publisher = c.Publisher is { Length: > 0 } ? c.Publisher : Publisher, Version = c.Version ?? Version, Format = c.Format ?? Format, InstallFor = c.InstallFor ?? InstallFor,
        MainProgram = c.MainProgram ?? MainProgram,
        Shortcuts = List(Shortcuts, c.AddShortcuts, s => (s.Program, s.Place), c.RemoveShortcuts.Select(s => (s.Program, s.Place))), Services = List(Services, c.AddServices, s => s.Program, c.RemoveServices),
        FileTypes = List(FileTypes, c.AddFileTypes, t => t.Extension, c.RemoveFileTypes), Firewall = List(Firewall, c.AddFirewall, f => (f.Program, f.Protocol, f.Ports), Firewall.Where(f => c.RemoveFirewall.Contains(f.Program)).Select(f => (f.Program, f.Protocol, f.Ports))),
        Needs = List(Needs, c.AddNeeds, n => n, c.RemoveNeeds),
        AddToPath = c.AddToPath ?? AddToPath, Wizard = c.Wizard ?? Wizard, License = c.License ?? License
        };
        // A shortcut that has the name of the product follows it.
        if (Name.Length > 0 && plan.Name != Name) plan = plan with { Shortcuts = [.. plan.Shortcuts.Select(s => s.Name == Name ? s with { Name = plan.Name } : s)] };
        // People expect to find the program they start in the Start menu.
        return plan.MainProgram.Length > 0 && plan.MainProgram != MainProgram && plan.Shortcuts.Count == 0 && c.RemoveShortcuts.Count == 0 ? plan with { Shortcuts = [new(plan.MainProgram, plan.Name, "startmenu")] } : plan;
    }

    /// <summary>Removes what cannot be right, whatever the model wrote.</summary>
    public AssistantPlan Checked(FolderFacts facts)
    {
        var programs = facts.Programs.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var services = Services.Where(s => programs.Contains(s.Program)).DistinctBy(s => s.Program).ToList();
        return this with
        {
            Name = Name.Trim(), Publisher = Publisher.Trim(), Version = Names.IsMsiVersion(Version, out _) ? Version : "1.0.0", MainProgram = programs.Contains(MainProgram) ? MainProgram : "",
            Shortcuts = [.. Shortcuts.Where(s => programs.Contains(s.Program)).Select(s => s.Name.Trim().Length > 0 ? s : s with { Name = Name }).DistinctBy(s => (s.Program, s.Place))],
            Services = [.. services.Select(s => s.Name.Trim().Length > 0 ? s : s with { Name = Path.GetFileNameWithoutExtension(s.Program) })],
            FileTypes = [.. FileTypes.Where(t => programs.Contains(t.Program) && t.Extension.Trim('.', ' ').Length > 0).Select(t => t with { Extension = t.Extension.Trim('.', ' ').ToLowerInvariant() }).DistinctBy(t => t.Extension)],
            Firewall = [.. Firewall.Where(f => programs.Contains(f.Program)).Distinct()], License = facts.Licenses.Contains(License) ? License : "", Needs = [.. Needs.Where(FolderFacts.KnownNeeds.Contains).Distinct()]
        };
    }

    /// <summary>The plan in words, for the user to check.</summary>
    public IReadOnlyList<(string What, string Value)> Describe()
    {
        var lines = new List<(string, string)> { ("Name", Name), ("Publisher", Publisher), ("Version", Version), ("Package", Format switch { "msi" => "MSI", "msix" => "MSIX", "both" => "MSI and MSIX", _ => "" }), ("Install for", InstallFor == "me" ? "The current user" : "Everyone on the computer") };
        if (MainProgram.Length > 0) lines.Add(("Main program", MainProgram));
        foreach (var s in Shortcuts) lines.Add(("Shortcut", $"{s.Name} {s.Place switch { "desktop" => "on the desktop", "startup" => "when Windows starts", _ => "in the Start menu" }}"));
        foreach (var s in Services) lines.Add(("Service", $"{s.Name} runs {s.Program}{(s.Start == "manual" ? ", started by hand" : " and starts with Windows")}"));
        foreach (var t in FileTypes) lines.Add(("File type", $".{t.Extension} opens with {t.Program}"));
        foreach (var f in Firewall) lines.Add(("Firewall", $"{f.Program} accepts {f.Protocol.ToUpperInvariant()} connections{(f.Ports.Length > 0 ? $" on port {f.Ports}" : "")}"));
        if (AddToPath) lines.Add(("Command line", "Runs by name from any folder"));
        if (Wizard) lines.Add(("Setup", "Shows a wizard"));
        if (License.Length > 0) lines.Add(("License", License));
        foreach (var n in Needs) lines.Add(("Needs", PrerequisitePresets.For(PackageArchitecture.X64).First(p => p.Id == n).Name));
        return lines;
    }

    /// <summary>Makes the project. Everything in the folder is packaged.</summary>
    public PackageProject ToProject(FolderFacts facts)
    {
        var project = ProjectTemplates.Create(ProjectTemplates.BuiltIn.First(t => t.Id == ProjectTemplates.Desktop), new(Name, Publisher.Length > 0 ? Publisher : "Unknown", Version, Format switch { "msi" => PackageFormats.Msi, "msix" => PackageFormats.Msix, _ => PackageFormats.Both }) { Folder = facts.Folder });
        var source = project.FolderSources.Single();
        string File(string program) => ProjectResolver.FolderFileId(source, program.Replace('/', '\\'));
        string Id(string text, IEnumerable<PackageItem> others) => Names.UniqueId(Names.MsiIdentifier(text), others.Select(o => o.Id));

        if (InstallFor == "me") { project.Msi.Scope = InstallScope.PerUser; project.ResetInstallFolder(); }
        foreach (var program in Shortcuts.Select(s => s.Program).Prepend(MainProgram).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            project.Applications.Add(new() { Id = Names.UniqueId("App", project.Applications.Select(a => a.Id)), DisplayName = Shortcuts.FirstOrDefault(s => s.Program == program)?.Name ?? Name, FileId = File(program) });
        foreach (var s in Shortcuts)
            project.Shortcuts.Add(new() { Id = Id("Shortcut_" + s.Name, project.Shortcuts), Name = s.Name, TargetFileId = File(s.Program), DirectoryId = project.GetOrAddDirectory(s.Place switch { "desktop" => "DesktopFolder", "startup" => "StartupFolder", _ => "ProgramMenuFolder" }).Id });
        foreach (var s in Services)
        {
            var name = new string([.. s.Name.Where(char.IsAsciiLetterOrDigit)]);
            project.Services.Add(new() { Id = Id("Service_" + name, project.Services), Name = name.Length > 0 ? name : "Service", DisplayName = s.Name, FileId = File(s.Program), Start = s.Start == "manual" ? ServiceStart.Manual : ServiceStart.Automatic, StartOnInstall = s.Start != "manual", RestartOnFailure = true });
        }
        foreach (var t in FileTypes)
            project.FileAssociations.Add(new() { Id = Id("Type_" + t.Extension, project.FileAssociations), Extension = t.Extension, ProgId = $"{new string([.. Name.Where(char.IsAsciiLetterOrDigit)])}.{t.Extension}", Description = $"{Name} file", FileId = File(t.Program) });
        foreach (var f in Firewall)
            project.FirewallRules.Add(new() { Id = Id("Firewall_" + Path.GetFileNameWithoutExtension(f.Program), project.FirewallRules), Name = Name, FileId = File(f.Program), Protocol = f.Protocol == "udp" ? FirewallProtocol.Udp : FirewallProtocol.Tcp, Ports = f.Ports });
        if (AddToPath) project.Environment.Add(new() { Id = "Path", Name = "Path", Value = "[INSTALLDIR]", Action = EnvironmentAction.Append, IsSystem = InstallFor != "me" });
        if (Wizard) project.Msi.Ui = InstallerUi.Wizard;
        if (License.Length > 0) project.Msi.LicensePath = Path.Combine(facts.Folder, License.Replace('/', '\\'));
        foreach (var driver in facts.Drivers) project.Drivers.Add(new() { Id = Id("Driver_" + Path.GetFileNameWithoutExtension(driver), project.Drivers), InfPath = Path.Combine(facts.Folder, driver.Replace('/', '\\')) });
        foreach (var need in Needs) project.Prerequisites.Add(ProjectSerializer.CloneItem(PrerequisitePresets.For(project.Product.Architecture).First(p => p.Id == need)));
        return project;
    }

    /// <summary>The form that the model's answer has to have. It can only name programs that exist, so it cannot make any up.
    /// For anything that is not about the package there is no room for an answer at all.</summary>
    public static string Grammar(FolderFacts facts)
    {
        var text = new StringBuilder();
        static string Choice(IEnumerable<string> values) => string.Join(" | ", values.Select(v => "\"" + JsonSerializer.Serialize(v, Json).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""));
        static string List(string item) => $"\"[\" {item} (\",\" {item}){{0,5}} \"]\"";
        var program = facts.Programs.Count > 0;
        // Only what changes is written, in this order. That is quicker, and what is not written cannot be lost.
        text.AppendLine("""root ::= "{\"topic\":\"other\"}" | "{\"topic\":\"question\",\"answer\":" sentence "}" | "{\"topic\":\"change\",\"changes\":{" changes "\"done\":true},\"unclear\":" sentence "}" """);
        text.AppendLine("""
            changes ::= ("\"name\":" short ",")? ("\"publisher\":" short ",")? ("\"version\":" version ",")? ("\"format\":" format ",")? ("\"installFor\":" for ",")? ("\"mainProgram\":" main ",")? ("\"addShortcuts\":" shortcuts ",")? ("\"removeShortcuts\":" gone ",")? ("\"addServices\":" services ",")? ("\"removeServices\":" programs ",")? ("\"addFileTypes\":" types ",")? ("\"removeFileTypes\":" extensions ",")? ("\"addFirewall\":" firewall ",")? ("\"removeFirewall\":" programs ",")? ("\"addToPath\":" bool ",")? ("\"wizard\":" bool ",")? ("\"license\":" license ",")? ("\"addNeeds\":" needs ",")? ("\"removeNeeds\":" needs ",")?
            char ::= [^"\\\x00-\x1F] | "\\" ["\\/]
            short ::= "\"" char{0,60} "\""
            sentence ::= "\"" char{0,280} "\""
            version ::= "\"" [0-9]{1,3} "." [0-9]{1,3} ("." [0-9]{1,5})? "\""
            bool ::= "true" | "false"
            """);
        text.AppendLine($"format ::= {Choice(["msi", "msix", "both"])}");
        text.AppendLine($"for ::= {Choice(["everyone", "me"])}");
        text.AppendLine($"main ::= {Choice([.. facts.Programs.Select(p => p.Path), ""])}");
        text.AppendLine($"license ::= {Choice([.. facts.Licenses, ""])}");
        text.AppendLine($"need ::= {Choice(FolderFacts.KnownNeeds)}");
        text.AppendLine("""extension ::= "\"" [a-z0-9]{1,12} "\"" """);
        text.AppendLine($"extensions ::= {List("extension")}");
        text.AppendLine($"needs ::= {List("need")}");
        if (program)
        {
            text.AppendLine($"program ::= {Choice(facts.Programs.Select(p => p.Path))}");
            text.AppendLine($$"""shortcut ::= "{\"program\":" program ",\"name\":" short ",\"place\":" ({{Choice(["startmenu", "desktop", "startup"])}}) "}" """);
            text.AppendLine($$"""goneone ::= "{\"program\":" program ",\"place\":" ({{Choice(["startmenu", "desktop", "startup"])}}) "}" """);
            text.AppendLine($$"""service ::= "{\"program\":" program ",\"name\":" short ",\"start\":" ({{Choice(["automatic", "manual"])}}) "}" """);
            text.AppendLine("""type ::= "{\"extension\":\"" [a-z0-9]{1,12} "\",\"program\":" program "}" """);
            text.AppendLine($$"""rule ::= "{\"program\":" program ",\"protocol\":" ({{Choice(["tcp", "udp"])}}) ",\"ports\":\"" [0-9,-]{0,40} "\"}" """);
        }
        foreach (var (name, item) in new[] { ("shortcuts", "shortcut"), ("gone", "goneone"), ("programs", "program"), ("services", "service"), ("types", "type"), ("firewall", "rule") }) text.AppendLine($"{name} ::= {(program ? List(item) : "\"[]\"")}");
        return text.ToString();
    }
}
