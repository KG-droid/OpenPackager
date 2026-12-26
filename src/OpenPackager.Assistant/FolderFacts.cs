using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

/// <summary>A program found in the folder.</summary>
/// <param name="Path">Relative to the folder, with forward slashes.</param>
public sealed record FoundProgram(string Path, string Description, string Product, string Company, string Version, bool LooksLikeService);

/// <summary>What can be read from the files themselves, so nobody has to guess or ask.</summary>
public sealed record FolderFacts(string Folder, IReadOnlyList<string> Files, IReadOnlyList<FoundProgram> Programs, IReadOnlyList<string> Licenses, IReadOnlyList<string> Drivers, IReadOnlyList<string> Needs)
{
    private const int MostPrograms = 30;

    public static FolderFacts Read(string folder)
    {
        folder = Path.GetFullPath(folder);
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase).ToList();
        // Programs near the top matter most. Helpers such as createdump.exe are part of .NET.
        var programs = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f).ToLowerInvariant() is not ("createdump.exe" or "apphost.exe"))
            .OrderBy(f => f.Count(c => c == '/')).Take(MostPrograms).Select(f => ReadProgram(folder, f)).ToList();
        var licenses = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".rtf" or ".txt" && Path.GetFileName(f) is var n && (n.Contains("license", StringComparison.OrdinalIgnoreCase) || n.Contains("licence", StringComparison.OrdinalIgnoreCase) || n.Contains("eula", StringComparison.OrdinalIgnoreCase))).OrderBy(f => f.Count(c => c == '/')).Take(8).ToList();
        var drivers = files.Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).Take(8).ToList();
        return new(folder, files, programs, licenses, drivers, FindNeeds(folder, files));
    }

    private static FoundProgram ReadProgram(string folder, string file)
    {
        var path = Path.Combine(folder, file);
        var info = FileVersionInfo.GetVersionInfo(path);
        static string Clean(string? text) => (text ?? "").Trim() is var t && t.Length > 80 ? t[..80] : (text ?? "").Trim();
        return new(file, Clean(info.FileDescription), Clean(info.ProductName), Clean(info.CompanyName), Clean((info.ProductVersion ?? info.FileVersion ?? "").Split('+', '-')[0]), LooksLikeService(path));
    }

    /// <summary>A service has to call this function of Windows. A .NET service has the library that does.</summary>
    private static bool LooksLikeService(string path)
    {
        var settings = Path.ChangeExtension(path, ".deps.json");
        if (File.Exists(settings) && File.ReadAllText(settings) is var text && (text.Contains("Microsoft.Extensions.Hosting.WindowsServices", StringComparison.Ordinal) || text.Contains("System.ServiceProcess.ServiceController/", StringComparison.Ordinal))) return true;
        if (new FileInfo(path).Length > 64 << 20) return false;
        var bytes = File.ReadAllBytes(path);
        return bytes.AsSpan().IndexOf("StartServiceCtrlDispatcher"u8) >= 0 && bytes.AsSpan().IndexOf("CreateWindowEx"u8) < 0;
    }

    /// <summary>The runtimes that the programs say they need, as identifiers of the ready-made prerequisites.</summary>
    private static List<string> FindNeeds(string folder, IReadOnlyList<string> files)
    {
        var needs = new HashSet<string>();
        foreach (var file in files.Where(f => f.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)).Take(20))
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, file)));
                var options = json.RootElement.GetProperty("runtimeOptions");
                var frameworks = options.TryGetProperty("frameworks", out var many) ? many.EnumerateArray().ToList() : options.TryGetProperty("framework", out var one) ? [one] : [];
                foreach (var f in frameworks) if (f.GetProperty("name").GetString()!.Split('.') is [_, var name, ..]) needs.Add(name + f.GetProperty("version").GetString()!.Split('.')[0]);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException) { }
        // The desktop and web runtimes bring the basic one along.
        foreach (var n in needs.Where(n => n.StartsWith("NETCore", StringComparison.Ordinal) && needs.Contains("WindowsDesktop" + n[7..])).ToList()) needs.Remove(n);
        if (files.Any(f => f.EndsWith("Microsoft.Web.WebView2.Core.dll", StringComparison.OrdinalIgnoreCase))) needs.Add("WebView2");
        return [.. needs.Order(StringComparer.Ordinal)];
    }

    /// <summary>The facts as the model reads them.</summary>
    public string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine($"{Files.Count} files. Kinds: {string.Join(", ", Files.GroupBy(f => Path.GetExtension(f).ToLowerInvariant()).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Count()} {(g.Key.Length > 0 ? g.Key : "without extension")}"))}");
        text.AppendLine("Programs:");
        foreach (var p in Programs.Take(12))
            text.AppendLine($"- {p.Path}{(p.Description.Length > 0 ? $": {p.Description}" : "")}{(p.LooksLikeService ? " (looks like a Windows service)" : "")}");
        if (Programs.Count == 0) text.AppendLine("- none");
        if (Licenses.Count > 0) text.AppendLine("License files: " + string.Join(", ", Licenses));
        if (Drivers.Count > 0) text.AppendLine("Drivers: " + string.Join(", ", Drivers));
        return text.ToString();
    }

    /// <summary>The ready-made prerequisites that can be chosen.</summary>
    public static IReadOnlyList<string> KnownNeeds { get; } = [.. PrerequisitePresets.For(Core.Models.PackageArchitecture.X64).Select(p => p.Id)];
}
