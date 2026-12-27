using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Msix;

/// <summary>One thing that a launcher in a package does.</summary>
/// <param name="ItemId">The registry value that says so, when there is one.</param>
public sealed record StubSetting(string Label, string Value, string? ItemId = null);

/// <summary>
/// Reads what Advanced Installer's launcher in an MSIX is set to do. The launcher (AI_STUBS\AiStub*.exe) takes the place of the program in the manifest and starts it.
/// Its settings are ordinary registry values in the package. Only those are read, and the launcher itself is left alone.
/// </summary>
public static partial class LauncherStub
{
    [GeneratedRegex(@"(^|[\\/])AI_STUBS[\\/]AiStub\w*\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex Stub();
    [GeneratedRegex(@"^SOFTWARE\\(?:WOW6432Node\\)?Caphyon\\Advanced Installer(?:\\(.+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex SettingsKey();

    public static bool IsStub(string path) => Stub().IsMatch(path);

    /// <param name="stub">The program of the application in the manifest.</param>
    /// <param name="config">The text of the package's config.json, if it has one.</param>
    /// <param name="exists">Whether the package has a file with this path.</param>
    public static IReadOnlyList<StubSetting> Read(PackageProject project, string application, string stub, string? config, Func<string, bool> exists)
    {
        if (!IsStub(stub)) return [];
        var (own, other) = (new List<(string Name, RegistryItem Item)>(), new List<(string Name, RegistryItem Item)>());
        // Advanced Installer writes every name, also of settings that are not used.
        foreach (var item in project.Registry.Where(r => r.KeyAction is null && r.Value.Length > 0))
        {
            if (SettingsKey().Match(item.Key) is not { Success: true } match) continue;
            var parts = match.Groups[1].Value.Split('\\', 2);
            var name = item.Name.Length > 0 ? item.Name : "(Default)";
            if (parts[0].Equals(application, StringComparison.OrdinalIgnoreCase)) own.Add((parts.Length > 1 ? parts[1] + "\\" + name : name, item));
            else if (project.Applications.All(a => !parts[0].Equals(a.Id, StringComparison.OrdinalIgnoreCase))) other.Add((match.Groups[1].Length > 0 ? match.Groups[1].Value + "\\" + name : name, item));
        }

        List<StubSetting> result = [];
        // Some packages have a second set of names that end in AI. Those come first, and a plain one that says something else is listed as well.
        Take("Starts", true, "PathAI", "Path");
        Take("Arguments", false, "Args");
        Take("Start folder", true, "WorkingDirectoryAI", "WorkingDirectory");
        if (Path.GetFileNameWithoutExtension(stub.Replace('\\', '/')).EndsWith("Elevated", StringComparison.OrdinalIgnoreCase)) result.Add(new("Rights", "Starts the program as administrator"));
        if (config is not null) ReadConfig();

        // Settings that several programs share are in a key for the package, which the program's own key names.
        if (own.FindIndex(v => v.Name.Equals("Package", StringComparison.OrdinalIgnoreCase)) is >= 0 and var link)
        {
            var package = own[link].Item.Value + "\\";
            own.RemoveAt(link);
            other = [.. other.Where(v => v.Name.StartsWith(package, StringComparison.OrdinalIgnoreCase)).Select(v => (v.Name[package.Length..], v.Item))];
            // The page General shows these.
            other.RemoveAll(v => v.Name is "DisplayName" or "PackageVersion");
        }
        // What is not known is still shown, as it is in the package.
        if (own.Concat(other).ToList() is { Count: > 0 } rest) result.Add(new("Other settings", string.Join('\n', rest.Select(v => $"{v.Name} = {v.Item.Value}")), rest[0].Item.Id));
        return result;

        void Take(string label, bool path, params string[] names)
        {
            foreach (var name in names)
                if (own.FindIndex(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && v.Item.Value.Length > 0) is >= 0 and var at)
                {
                    var (_, item) = own[at];
                    var value = path ? InPackage(item.Value, exists) : item.Value;
                    own.RemoveAt(at);
                    // The other name often says the same once more.
                    own.RemoveAll(v => names.Contains(v.Name, StringComparer.OrdinalIgnoreCase) && (v.Item.Value.Length == 0 || (path ? InPackage(v.Item.Value, exists) : v.Item.Value).Equals(value, StringComparison.OrdinalIgnoreCase)));
                    result.Add(new(label, value, item.Id));
                    return;
                }
        }

        // The launcher can work together with Microsoft's Package Support Framework, which has its own file for scripts and fixups.
        void ReadConfig()
        {
            try
            {
                var root = JsonNode.Parse(config, null, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
                foreach (var entry in (root?["applications"] as JsonArray ?? []).OfType<JsonObject>().Where(a => application.Equals(Text(a["id"]), StringComparison.OrdinalIgnoreCase)))
                {
                    if (result.All(r => r.Label != "Starts") && Text(entry["executable"]) is { Length: > 0 } program && !IsStub(program)) result.Insert(0, new("Starts", program.Replace('/', '\\')));
                    if (result.All(r => r.Label != "Arguments") && Text(entry["arguments"]) is { Length: > 0 } arguments) result.Add(new("Arguments", arguments));
                    if (result.All(r => r.Label != "Start folder") && Text(entry["workingDirectory"]) is { Length: > 0 } folder) result.Add(new("Start folder", folder.Replace('/', '\\')));
                    Script("Script before the program", entry["startScript"]);
                    Script("Script after the program", entry["endScript"]);
                }
                var libraries = (root?["processes"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(p => (p["fixups"] as JsonArray ?? []).OfType<JsonObject>()).SelectMany(Fixup).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (libraries.Count > 0) result.Add(new("Fixups", string.Join('\n', libraries)));
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { result.Add(new("Scripts and fixups", "The config.json of the package cannot be read")); }
        }

        void Script(string label, JsonNode? node)
        {
            if (node is not JsonObject script || Text(script["scriptPath"]) is not { Length: > 0 } path) return;
            var text = path + (Text(script["scriptArguments"]) is { Length: > 0 } arguments ? " " + arguments : "");
            if (Is(script["runOnce"])) text += ", only the first time";
            if (Is(script["showWindow"])) text += ", in a window";
            if (Is(script["waitForScriptToFinish"])) text += ", and the program waits for it";
            result.Add(new(label, text));
        }
    }

    /// <summary>A line for each folder whose files go somewhere else, or the name of the library for other fixups.</summary>
    private static IEnumerable<string> Fixup(JsonObject fixup)
    {
        var name = Text(fixup["dll"]);
        if (name.Length == 0) return [];
        if (!name.StartsWith("FileRedirectionFixup", StringComparison.OrdinalIgnoreCase) || (fixup["config"] as JsonObject)?["redirectedPaths"] is not JsonObject paths) return [name];
        var entries = paths.SelectMany(p => p.Value switch
        {
            JsonArray list => list.OfType<JsonObject>(),
            // Folders outside the package have one more level, with the name of the folder.
            JsonObject places => places.SelectMany(k => (k.Value as JsonArray ?? []).OfType<JsonObject>()),
            _ => []
        });
        var lines = entries.Where(e => e["patterns"] is JsonArray { Count: > 0 } && !Is(e["isExclusion"])).Select(e =>
        {
            var (folder, target) = (Text(e["base"]).Replace('/', '\\'), Text(e["redirectTargetBase"]));
            return $"Saves {string.Join(", ", ((JsonArray)e["patterns"]!).Select(Text))}{(folder.Length > 0 ? " of " + folder : "")} in {(target.Length > 0 ? target : "the user's AppData")}";
        }).ToList();
        return lines.Count > 0 ? lines : [name];
    }

    private static string Text(JsonNode? node) => node is JsonValue value ? value.ToString() : "";
    private static bool Is(JsonNode? node) => Text(node).Equals("true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns a path with a token for a folder into one inside the package.</summary>
    private static string InPackage(string value, Func<string, bool> exists)
    {
        const string root = "[{AppVPackageRoot}]";
        if (value.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return value[root.Length..].TrimStart('\\') is { Length: > 0 } rest ? rest : "The package folder";
        if (!value.StartsWith("[{", StringComparison.Ordinal) || value.IndexOf("}]", StringComparison.Ordinal) is not (> 0 and var end)) return value;
        var inside = $"VFS\\{value[2..end]}\\{value[(end + 2)..].TrimStart('\\')}".TrimEnd('\\');
        return exists(inside) ? inside : value;
    }
}
