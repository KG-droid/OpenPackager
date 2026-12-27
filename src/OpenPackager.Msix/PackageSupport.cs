using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>What was found of the Package Support Framework in an existing package.</summary>
/// <param name="Launchers">The launcher of each application, by the ID of the application.</param>
/// <param name="Programs">The program each launcher starts.</param>
public sealed record OpenedSupport(IReadOnlyDictionary<string, string> Launchers, IReadOnlyDictionary<string, string> Programs, IReadOnlyList<AppFixup> Fixups);

/// <summary>
/// Puts Microsoft's Package Support Framework into a package. Its launcher starts the program, and its libraries change what the
/// program asks Windows for, as config.json says.
/// </summary>
public static partial class PackageSupport
{
    public const string ConfigName = "config.json";
    private const string Files = "FileRedirectionFixup", Registry = "RegLegacyFixups", Libraries = "DynamicLibraryFixup", Variables = "EnvVarFixup";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex(@"^(PsfLauncher|PsfRuntime|PsfRunDll|FileRedirectionFixup|RegLegacyFixups|DynamicLibraryFixup|EnvVarFixup)\w*\.(exe|dll)$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnFile();
    [GeneratedRegex(@"(^|[\\/])PsfLauncher\w*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex Launcher();

    public static bool IsLauncher(string path) => Launcher().IsMatch(path);
    /// <summary>Whether a file in the package belongs to the framework and not to the program.</summary>
    public static bool IsSupportFile(string path) => path.Equals(ConfigName, StringComparison.OrdinalIgnoreCase) || OwnFile().IsMatch(FileName(path));

    /// <summary>The fixups of one application, including those for all.</summary>
    private static List<AppFixup> For(PackageProject project, string application) => [.. project.Fixups.Where(f => f.ApplicationId.Length == 0 || f.ApplicationId == application)];

    /// <summary>
    /// Makes the applications with fixups start through the launcher, and returns the files that it needs.
    /// </summary>
    /// <param name="files">What is in the package.</param>
    /// <param name="work">A folder for the files, or null when only the manifest is wanted.</param>
    public static IReadOnlyList<MsixPayload> Apply(XDocument manifest, PackageProject project, IReadOnlyList<MsixPayload> files, string? work, ICollection<Diagnostic>? diagnostics = null)
    {
        List<Start> starts = [];
        foreach (var application in Applications(manifest))
        {
            var id = (string?)application.Attribute("Id") ?? "";
            if (For(project, id) is not { Count: > 0 } fixups || (string?)application.Attribute("Executable") is not { Length: > 0 } program) continue;
            var bits = Bits(files.FirstOrDefault(f => Same(f.PackagePath, program))?.SourcePath, project, program);
            starts.Add(new(id, program.Replace('/', '\\'), bits, fixups));
            SetProgram(application, program, $"PsfLauncher{bits}.exe");
        }
        if (starts.Count == 0 || work is null) return [];
        if (files.Any(f => Same(f.PackagePath, ConfigName))) throw new BuildException($"The package has a {ConfigName} of its own at the top, and fixups need that name. Install the program into a folder below, or remove the fixups.");

        var folder = Directory.CreateDirectory(Path.Combine(work, "support")).FullName;
        List<MsixPayload> added = [];
        void Add(string name, Action<Stream> write)
        {
            using (var stream = File.Create(Path.Combine(folder, name))) write(stream);
            added.Add(new(name, Path.Combine(folder, name)));
        }
        Add(ConfigName, s => s.Write(new UTF8Encoding(false).GetBytes(MakeConfig(starts, [.. files.Select(f => f.PackagePath)]).ToJsonString(Json))));
        // A program can start others with a different number of bits, so both kinds go in.
        var used = starts.SelectMany(s => s.Fixups).Select(f => LibraryOf(f.Kind)).OfType<string>().Distinct().ToList();
        foreach (var name in starts.Select(s => $"PsfLauncher{s.Bits}.exe").Concat(used.Prepend("PsfRuntime").SelectMany(n => new[] { n + "32.dll", n + "64.dll" })).Concat(["PsfRunDll32.exe", "PsfRunDll64.exe"]).Distinct())
        {
            using var source = typeof(PackageSupport).Assembly.GetManifestResourceStream("support/" + name) ?? throw new BuildException($"{name} is missing in OpenPackager.");
            Add(name, source.CopyTo);
        }
        if (used.Contains(Registry) && starts.Any(s => s.Bits == 32) && !files.Any(f => Same(FileName(f.PackagePath), "vcruntime140.dll")))
            diagnostics?.Add(new(Severity.Warning, "Fixing the registry for a 32-bit program needs the 32-bit Visual C++ Redistributable on the computer.", "fixups", starts.First(s => s.Bits == 32).Fixups.First(f => f.Kind == FixupKind.Registry).Id, PackageFormats.Msix));
        return added;
    }

    /// <summary>Undoes what <see cref="Apply"/> does to the manifest.</summary>
    public static void Direct(XDocument manifest, Func<string, string?> programOf)
    {
        foreach (var application in Applications(manifest))
            if ((string?)application.Attribute("Executable") is { } launcher && IsLauncher(launcher) && programOf((string?)application.Attribute("Id") ?? "") is { } program) SetProgram(application, launcher, program);
    }

    /// <summary>Sets the launchers an opened package has.</summary>
    public static void UseLaunchers(XDocument manifest, OpenedSupport support)
    {
        foreach (var application in Applications(manifest))
            if (support.Launchers.TryGetValue((string?)application.Attribute("Id") ?? "", out var launcher) && (string?)application.Attribute("Executable") is { } program) SetProgram(application, program, launcher);
    }

    private static IEnumerable<XElement> Applications(XDocument manifest) => manifest.Root?.Elements().Where(e => e.Name.LocalName == "Applications").Elements().Where(e => e.Name.LocalName == "Application") ?? [];

    /// <summary>The Start menu, sign-in and the command name all have to start the same thing.</summary>
    private static void SetProgram(XElement application, string from, string to)
    {
        application.SetAttributeValue("Executable", to);
        foreach (var extension in application.Descendants().Where(e => (string?)e.Attribute("Category") is "windows.startupTask" or "windows.appExecutionAlias"))
            if ((string?)extension.Attribute("Executable") is { } path && Same(path, from)) extension.SetAttributeValue("Executable", to);
    }

    private static bool Same(string a, string b) => a.Replace('/', '\\').Equals(b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    private static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
    private static string FolderOf(string path) => path.LastIndexOfAny(['\\', '/']) is > 0 and var end ? path[..end] : "";
    private static string Stem(string path) => Path.GetFileNameWithoutExtension(FileName(path));
    private static string? LibraryOf(FixupKind kind) => kind switch { FixupKind.SaveFiles => Files, FixupKind.Registry => Registry, FixupKind.Libraries => Libraries, FixupKind.Variable => Variables, _ => null };

    /// <summary>The launcher needs as many bits as the program.</summary>
    private static int Bits(string? file, PackageProject project, string program)
    {
        if (!program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new BuildException($"Fixups need a program that is an .exe file, and {FileName(program)} is not.");
        if (File.Exists(file))
            try
            {
                using var reader = new PEReader(File.OpenRead(file));
                var headers = reader.PEHeaders;
                if (headers.CoffHeader.Machine == Machine.Arm64) throw new BuildException($"{FileName(program)} is made for ARM64. Microsoft's fixups only work with 32-bit and 64-bit Intel programs.");
                // A .NET Framework program for any processor says 32 and runs with 64.
                return headers.CoffHeader.Machine == Machine.I386 && (headers.CorHeader is not { } net || (net.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit)) != 0 || (net.Flags & CorFlags.ILOnly) == 0) ? 32 : 64;
            }
            catch (BadImageFormatException) { }
        return project.Product.Architecture == PackageArchitecture.X86 ? 32 : 64;
    }

    // ---- config.json ---------------------------------------------------------------------------------------------------

    private sealed record Start(string Id, string Program, int Bits, List<AppFixup> Fixups);

    private static JsonObject MakeConfig(IReadOnlyList<Start> starts, IReadOnlyList<string> files)
    {
        var applications = new JsonArray();
        foreach (var start in starts)
        {
            var place = start.Fixups.LastOrDefault(f => f.Kind == FixupKind.StartFolder);
            var entry = new JsonObject { ["id"] = start.Id, ["executable"] = start.Program, ["workingDirectory"] = place is not null && Path.IsPathRooted(place.Folder) && place.Folder.Contains(':') ? place.Folder : FolderIn(place?.Folder ?? "", start.Program) };
            if (place?.Arguments is { Length: > 0 } arguments) entry["arguments"] = arguments;
            applications.Add(entry);
        }
        // The first entry that fits a process counts. The last one is for the other programs that the first ones start.
        var processes = new JsonArray { new JsonObject { ["executable"] = "Psf(Launcher|RunDll).*" } };
        foreach (var group in starts.GroupBy(s => Stem(s.Program), StringComparer.OrdinalIgnoreCase)) Process(Pattern(group.Key), group);
        Process(".*", starts);
        return new() { ["applications"] = applications, ["processes"] = processes };

        void Process(string pattern, IEnumerable<Start> of)
        {
            var fixups = new JsonArray();
            void Library(string name, JsonNode config) => fixups.Add(new JsonObject { ["dll"] = name + ".dll", ["config"] = config });
            var all = of.SelectMany(s => s.Fixups.Select(f => (s.Program, Fixup: f))).DistinctBy(f => (f.Fixup, f.Fixup.Folder.Length == 0 ? FolderOf(f.Program) : "")).ToList();
            var saves = all.Where(f => f.Fixup.Kind == FixupKind.SaveFiles).ToList();
            if (saves.Count > 0)
            {
                JsonObject Paths(string program, AppFixup f, string names) => new() { ["base"] = FolderIn(f.Folder, program), ["patterns"] = new JsonArray([.. Split(names).Select(n => (JsonNode)Pattern(n))]) };
                Library(Files, new JsonObject { ["redirectedPaths"] = new JsonObject { ["packageRelative"] = new JsonArray([
                    .. saves.Where(s => Split(s.Fixup.ExceptFiles).Length > 0).Select(s => { var o = Paths(s.Program, s.Fixup, s.Fixup.ExceptFiles); o["isExclusion"] = true; return (JsonNode)o; }),
                    .. saves.Select(s => (JsonNode)Paths(s.Program, s.Fixup, s.Fixup.Files))]) } });
            }
            var keys = all.Select(f => f.Fixup).Where(f => f.Kind == FixupKind.Registry).Distinct().ToList();
            if (keys.Count > 0) Library(Registry, new JsonArray(new JsonObject { ["remediation"] = new JsonArray([.. keys.Select(k => (JsonNode)KeyEntry(k))]) }));
            if (all.Any(f => f.Fixup.Kind == FixupKind.Libraries))
            {
                // The folder of the program comes first when two libraries have the same name.
                var near = of.Select(s => FolderOf(s.Program)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var libraries = files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !IsSupportFile(f)).OrderBy(f => near.Contains(FolderOf(f)) ? 0 : 1).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).DistinctBy(FileName, StringComparer.OrdinalIgnoreCase);
                Library(Libraries, new JsonObject { ["forcePackageDllUse"] = true, ["relativeDllPaths"] = new JsonArray([.. libraries.Select(f => (JsonNode)new JsonObject { ["name"] = FileName(f), ["filepath"] = f })]) });
            }
            var variables = all.Select(f => f.Fixup).Where(f => f.Kind == FixupKind.Variable).DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (variables.Count > 0) Library(Variables, new JsonObject { ["envVars"] = new JsonArray([.. variables.Select(v => (JsonNode)new JsonObject { ["name"] = Pattern(v.Name), ["value"] = v.Value, ["useregistry"] = "false" })]) });
            if (fixups.Count > 0) processes.Add(new JsonObject { ["executable"] = pattern, ["fixups"] = fixups });
        }
    }

    private static JsonObject KeyEntry(AppFixup f)
    {
        var (hive, pattern) = (f.Root == RegistryRoot.LocalMachine ? "HKLM" : "HKCU", KeyPattern(f.Key));
        return f.RegistryFix switch
        {
            RegistryFix.Hide => new() { ["type"] = "DeletionMarker", ["hive"] = hive, ["key"] = pattern },
            RegistryFix.IgnoreDelete => new() { ["type"] = "FakeDelete", ["hive"] = hive, ["patterns"] = new JsonArray(pattern) },
            var access => new() { ["type"] = "ModifyKeyAccess", ["hive"] = hive, ["patterns"] = new JsonArray(pattern), ["access"] = Access[access] }
        };
    }

    private static readonly Dictionary<RegistryFix, string> Access = new() { [RegistryFix.ReadAndWrite] = "Full2RW", [RegistryFix.ReadOnly] = "RW2R", [RegistryFix.AsMuchAsAllowed] = "RW2MaxAllowed" };

    private static string FolderIn(string folder, string program) => folder.Length == 0 ? FolderOf(program) : folder.Replace('/', '\\').Trim('\\');
    public static string[] Split(string names) => names.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---- Patterns. The framework compares with upper and lower case, and Windows does not. ------------------------------

    private const string Below = @"(\\.*)?", Wow = @"([Ww][Oo][Ww]6432[Nn][Oo][Dd][Ee]\\)?";

    /// <summary>Turns a name with * and ? into an expression the framework understands.</summary>
    public static string Pattern(string name)
    {
        var text = new StringBuilder();
        foreach (var c in name.Replace('/', '\\'))
            if (c == '*') text.Append(".*");
            else if (c == '?') text.Append('.');
            else if (char.ToUpperInvariant(c) is var upper && char.ToLowerInvariant(c) is var lower && upper != lower) text.Append('[').Append(upper).Append(lower).Append(']');
            else if (@"\^$.|+()[]{}".Contains(c)) text.Append('\\').Append(c);
            else text.Append(c);
        return text.ToString();
    }

    private static string KeyPattern(string key)
    {
        key = key.Trim('\\');
        // 32-bit programs see the keys of the computer in a folder of their own.
        const string software = "Software\\";
        return key.StartsWith(software, StringComparison.OrdinalIgnoreCase) ? Pattern(software) + Wow + Pattern(key[software.Length..]) + Below : Pattern(key) + Below;
    }

    /// <summary>The name with * and ? that an expression stands for, or null when there is none.</summary>
    public static string? NameOf(string pattern)
    {
        var name = new StringBuilder();
        var text = pattern.TrimStart('^');
        if (text.EndsWith('$') && !text.EndsWith(@"\$", StringComparison.Ordinal)) text = text[..^1];
        for (var i = 0; i < text.Length; i++)
        {
            var rest = text.AsSpan(i);
            if (rest is ['[', var a, var b, ']', ..] && char.ToUpperInvariant(a) == char.ToUpperInvariant(b)) { name.Append(i == 0 || name.Length == 0 || name[^1] is '\\' ? a : b); i += 3; }
            else if (rest is ['.', '*', ..]) { name.Append('*'); i++; }
            else if (rest is ['\\', var c, ..] && !char.IsLetterOrDigit(c)) { name.Append(c == '/' ? '\\' : c); i++; }
            else if (rest[0] == '.') name.Append('?');
            else if ("\\^$|+*?()[]{}".Contains(rest[0])) return null;
            else name.Append(rest[0]);
        }
        return name.ToString();
    }

    private static string? KeyOf(string pattern)
    {
        var text = pattern.Replace(Wow, "");
        var below = false;
        foreach (var end in (string[])[Below, @"\\.*", ".*"]) if (!below && text.EndsWith(end, StringComparison.Ordinal)) (text, below) = (text[..^end.Length], true);
        return NameOf(text) is { Length: > 0 } key && !key.Contains('*') && !key.Contains('?') ? key : null;
    }

    // ---- Reading -------------------------------------------------------------------------------------------------------

    /// <summary>Reads what another tool or this one put into a package.</summary>
    /// <returns>Null with a reason when it has something that this library does not know, which then stays as it is.</returns>
    public static OpenedSupport? Read(string configFile, XDocument manifest, out string? problem)
    {
        problem = null;
        var launchers = Applications(manifest).Where(a => IsLauncher((string?)a.Attribute("Executable") ?? "")).ToDictionary(a => (string?)a.Attribute("Id") ?? "", a => (string)a.Attribute("Executable")!, StringComparer.OrdinalIgnoreCase);
        if (launchers.Count == 0) return null;
        try
        {
            var root = Known(JsonNode.Parse(File.ReadAllText(configFile), null, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }), "applications", "processes");
            Dictionary<string, string> programs = new(StringComparer.OrdinalIgnoreCase);
            List<(string Application, AppFixup Fixup)> found = [];
            foreach (var node in Items(root["applications"]))
            {
                var entry = Known(node, "id", "executable", "workingDirectory", "arguments");
                var (id, program, folder, arguments) = (Text(entry["id"]), Text(entry["executable"]).Replace('/', '\\').TrimStart('\\'), Text(entry["workingDirectory"]).Replace('/', '\\').Trim('\\'), Text(entry["arguments"]));
                if (!launchers.ContainsKey(id)) continue;
                if (program.Contains('%') || program.Contains(':')) throw new Unknown($"the program {program}");
                programs[id] = program;
                if (arguments.Length > 0 || !Same(folder, FolderOf(program))) found.Add((id, new() { Kind = FixupKind.StartFolder, Folder = Same(folder, FolderOf(program)) ? "" : folder.Length == 0 ? "\\" : folder, Arguments = arguments }));
            }
            if (launchers.Keys.FirstOrDefault(l => !programs.ContainsKey(l)) is { } missing) throw new Unknown($"no program for {missing}");

            List<(string Pattern, List<AppFixup> Fixups)> processes = [.. Items(root["processes"]).Select(p => Known(p, "executable", "fixups")).Select(p => (Text(p["executable"]), ReadFixups(p["fixups"])))];
            foreach (var (id, program) in programs)
                foreach (var fixup in processes.FirstOrDefault(p => Regex.IsMatch(Stem(program), $"^(?:{p.Pattern})$", RegexOptions.ECMAScript)).Fixups ?? []) found.Add((id, Localize(fixup, program)));
            // The other programs in the package get what the applications get.
            if (processes.SelectMany(p => p.Fixups).FirstOrDefault(f => !programs.Values.Any(p => found.Any(x => Key(x.Fixup) == Key(Localize(f, p))))) is { } alone) throw new Unknown($"fixups for a program that is not in the Start menu ({alone.Kind})");

            var applications = Applications(manifest).Count();
            var fixups = found.GroupBy(f => Key(f.Fixup)).SelectMany(g => g.Select(f => f.Application).Distinct().Count() == applications ? [("", g.First().Fixup)] : g.DistinctBy(f => f.Application).Select(f => (f.Application, f.Fixup)))
                .Select((f, i) => { var fixup = JsonSerializer.Deserialize<AppFixup>(JsonSerializer.Serialize(f.Item2))!; (fixup.Id, fixup.IsImported, fixup.ApplicationId) = ($"fixup_{i}", true, f.Item1); return fixup; }).ToList();
            return new(launchers, programs, fixups);
        }
        catch (Exception ex) when (ex is Unknown or JsonException or InvalidOperationException or FormatException or ArgumentException or IOException) { problem = ex is Unknown ? ex.Message : $"a {ConfigName} that cannot be read"; return null; }

        static string Key(AppFixup f) => JsonSerializer.Serialize(f).ToUpperInvariant();
        static AppFixup Localize(AppFixup f, string program)
        {
            if (f.Kind != FixupKind.SaveFiles) return f;
            var folder = f.Folder.Trim('\\');
            return new() { Kind = f.Kind, Files = f.Files, ExceptFiles = f.ExceptFiles, Folder = Same(folder, FolderOf(program)) ? "" : folder.Length == 0 ? "\\" : folder };
        }
    }

    private sealed class Unknown(string what) : Exception(what);

    private static JsonObject Known(JsonNode? node, params string[] names)
    {
        if (node is not JsonObject item) throw new Unknown("an entry without content");
        return item.FirstOrDefault(p => !names.Contains(p.Key)) is { Key: { } other } ? throw new Unknown($"the setting '{other}'") : item;
    }

    private static IEnumerable<JsonNode?> Items(JsonNode? node) => node is null ? [] : node as JsonArray ?? throw new Unknown("an unexpected list");
    private static string Text(JsonNode? node) => node is null ? "" : node.GetValue<string>();

    private static List<AppFixup> ReadFixups(JsonNode? list)
    {
        List<AppFixup> result = [];
        foreach (var node in Items(list))
        {
            var entry = Known(node, "dll", "config");
            var name = Regex.Replace(Text(entry["dll"]), @"(32|64)?\.dll$", "", RegexOptions.IgnoreCase);
            if (name.Equals(Files, StringComparison.OrdinalIgnoreCase))
            {
                List<(string Folder, string Files)> except = [];
                foreach (var path in Items(Known(Known(entry["config"], "redirectedPaths")["redirectedPaths"], "packageRelative")["packageRelative"]))
                {
                    var rule = Known(path, "base", "patterns", "isExclusion");
                    var names = string.Join("; ", Items(rule["patterns"]).Select(p => NameOf(Text(p)) ?? throw new Unknown($"the pattern {Text(p)}")));
                    var folder = Text(rule["base"]).Replace('/', '\\').Trim('\\');
                    if (rule["isExclusion"]?.GetValue<bool>() == true) { if (result.Any(f => f.Kind == FixupKind.SaveFiles)) throw new Unknown("the order of the redirected files"); except.Add((folder, names)); }
                    else result.Add(new() { Kind = FixupKind.SaveFiles, Folder = folder, Files = names, ExceptFiles = string.Join("; ", except.Where(e => Same(e.Folder, folder)).Select(e => e.Files)) });
                }
                if (except.Any(e => !result.Any(f => f.Kind == FixupKind.SaveFiles && Same(f.Folder, e.Folder)))) throw new Unknown("files that are never redirected");
            }
            else if (name.Equals(Registry, StringComparison.OrdinalIgnoreCase))
                foreach (var item in Items(entry["config"]).SelectMany(c => Items(Known(c, "remediation")["remediation"])))
                {
                    var rule = Known(item, "type", "hive", "patterns", "access", "key");
                    var fix = Text(rule["type"]) switch
                    {
                        "DeletionMarker" => RegistryFix.Hide, "FakeDelete" => RegistryFix.IgnoreDelete,
                        "ModifyKeyAccess" => Text(rule["access"]) switch { "Full2RW" => RegistryFix.ReadAndWrite, "RW2R" or "Full2R" => RegistryFix.ReadOnly, "RW2MaxAllowed" or "Full2MaxAllowed" => RegistryFix.AsMuchAsAllowed, var a => throw new Unknown($"the access '{a}'") },
                        var t => throw new Unknown($"the registry fixup '{t}'")
                    };
                    foreach (var pattern in rule["key"] is { } key ? [Text(key)] : Items(rule["patterns"]).Select(Text))
                        result.Add(new() { Kind = FixupKind.Registry, Root = Text(rule["hive"]) == "HKLM" ? RegistryRoot.LocalMachine : RegistryRoot.CurrentUser, RegistryFix = fix, Key = KeyOf(pattern) ?? throw new Unknown($"the pattern {pattern}") });
                }
            else if (name.Equals(Libraries, StringComparison.OrdinalIgnoreCase)) { if (Known(entry["config"], "forcePackageDllUse", "relativeDllPaths")["forcePackageDllUse"]?.GetValue<bool>() == true) result.Add(new() { Kind = FixupKind.Libraries }); }
            else if (name.Equals(Variables, StringComparison.OrdinalIgnoreCase))
                foreach (var item in Items(Known(entry["config"], "envVars")["envVars"]))
                {
                    var rule = Known(item, "name", "value", "useregistry");
                    if (!Text(rule["useregistry"]).Equals("false", StringComparison.OrdinalIgnoreCase)) throw new Unknown("environment variables from the registry");
                    result.Add(new() { Kind = FixupKind.Variable, Name = NameOf(Text(rule["name"])) is { } n && !n.Contains('*') ? n : throw new Unknown("a group of environment variables"), Value = Text(rule["value"]) });
                }
            else throw new Unknown($"the fixup '{name}'");
        }
        return result;
    }

    // ---- Suggestions ---------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Written = new([".log", ".ini", ".cfg", ".dat", ".db", ".sqlite", ".mdb", ".accdb", ".sdf", ".settings"], StringComparer.OrdinalIgnoreCase);

    /// <summary>What an application probably needs, from what is in the package. Only running it shows whether it does.</summary>
    public static IReadOnlyList<AppFixup> Suggest(PackageProject project, MsixApplication application, IReadOnlyList<string> files)
    {
        List<AppFixup> found = [];
        var file = project.Files.FirstOrDefault(f => f.Id == application.FileId);
        var home = file is null ? FolderOf(application.ExecutablePath) : project.GetMsixPath(file.DirectoryId) ?? "";
        bool Inside(string path) => home.Length == 0 || path.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase);
        var saved = files.Where(f => Inside(f) && !IsSupportFile(f)).Select(Path.GetExtension).OfType<string>().Where(Written.Contains).Select(e => "*" + e.ToLowerInvariant()).Distinct().Order().ToList();
        if (saved.Count > 0) found.Add(new() { Kind = FixupKind.SaveFiles, Files = string.Join("; ", saved.Append("*.log").Distinct().Order()) });
        if (files.Any(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !IsSupportFile(f) && !FolderOf(f).Equals(home, StringComparison.OrdinalIgnoreCase))) found.Add(new() { Kind = FixupKind.Libraries });
        foreach (var variable in project.Environment.Where(v => v.Action == EnvironmentAction.Set && v.Value.Length > 0 && !v.Value.Contains('['))) found.Add(new() { Kind = FixupKind.Variable, Name = variable.Name, Value = variable.Value });
        foreach (var fixup in found) fixup.ApplicationId = project.Applications.Count > 1 ? application.Id : "";
        return [.. found.Where(f => !project.Fixups.Any(p => p.Kind == f.Kind && (f.Kind != FixupKind.Variable || p.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)) && (p.ApplicationId.Length == 0 || p.ApplicationId == f.ApplicationId)))];
    }
}
