using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Reads and writes .opkg project files.</summary>
public static class ProjectSerializer
{
    public const string Extension = ".opkg";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        IgnoreReadOnlyProperties = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(PackageProject project) => JsonSerializer.Serialize(project, Options);

    public static PackageProject Deserialize(string json)
    {
        var project = JsonSerializer.Deserialize<PackageProject>(json, Options) ?? throw new InvalidDataException("The project file is empty.");
        if (project.FormatVersion > 1) throw new InvalidDataException("This project was saved by a newer version of OpenPackager.");
        // Projects from before this page existed.
        if (project.SetupPages.Count > 0 && project.SetupPages.All(p => p.Kind != SetupPageKind.Scope))
            project.SetupPages.Insert(project.SetupPages.Index().FirstOrDefault(p => p.Item.Kind == SetupPageKind.Welcome, (-1, null!)).Item1 + 1, SetupPage.CreateDefaults().First(p => p.Kind == SetupPageKind.Scope));
        return project;
    }

    private static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    /// <summary>The settings of the warning as they go into an MSI, without what only matters on this computer.</summary>
    /// <param name="closing">Programs that the installation closes by itself. The message counts them with its own.</param>
    public static string SerializeWarning(UserWarning warning, IReadOnlyList<string> closing)
    {
        var json = JsonSerializer.SerializeToNode(warning, Compact)!.AsObject();
        foreach (var name in (string[])[nameof(UserWarning.Enabled), nameof(UserWarning.LogoPath), nameof(UserWarning.LogoInPackage), nameof(UserWarning.AppLogoPath), nameof(UserWarning.AppLogoInPackage)]) json.Remove(name);
        // Tells a logo that was chosen from the icon of the package, which follows the package.
        if (warning.AppLogoPath.Length > 0 || warning.AppLogoInPackage) json[nameof(UserWarning.AppLogoInPackage)] = true;
        if (closing.Count > 0) json["AlsoCloses"] = string.Join("; ", closing);
        return json.ToJsonString(Compact);
    }

    /// <summary>Null when the text is not from us.</summary>
    public static UserWarning? DeserializeWarning(string json)
    {
        try
        {
            var warning = JsonSerializer.Deserialize<UserWarning>(json, Compact);
            // Packages from before there was a number of days can only be delayed on the first one.
            if (warning is not null && !json.Contains($"\"{nameof(UserWarning.DaysToDelay)}\":", StringComparison.Ordinal) && !json.Contains("\"DelayDays\":", StringComparison.Ordinal)) warning.DaysToDelay = 1;
            return warning;
        }
        catch (JsonException) { return null; }
    }

    public static string SerializeClosing(IEnumerable<ClosingItem> items) => JsonSerializer.Serialize(items.Select(i => new ClosingEntry(i.Id, i.Kind, i.Name, i.KeepClosed, i.WhenUninstalling)), Compact);

    /// <summary>Null when the text is not from us.</summary>
    public static IReadOnlyList<ClosingItem>? DeserializeClosing(string json)
    {
        try { return JsonSerializer.Deserialize<ClosingEntry[]>(json, Compact)?.Select(e => new ClosingItem { Id = e.Id, IsImported = true, Kind = e.Kind, Name = e.Name, KeepClosed = e.KeepClosed, WhenUninstalling = e.WhenUninstalling }).ToList(); }
        catch (JsonException) { return null; }
    }
    private sealed record ClosingEntry(string Id, ClosingKind Kind, string Name, bool KeepClosed, bool WhenUninstalling);

    public static PackageProject Clone(PackageProject project)
    {
        var clone = Deserialize(Serialize(project));
        clone.Signing.PfxPassword = project.Signing.PfxPassword;
        return clone;
    }

    public static T CloneItem<T>(T item) where T : PackageItem => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(item, Options), Options)!;

    public static PackageProject Load(string path) => Deserialize(File.ReadAllText(path));

    public static void Save(PackageProject project, string path)
    {
        // Write next to the target first so a crash cannot leave a half-written project behind.
        var temp = path + ".tmp";
        File.WriteAllText(temp, Serialize(project));
        File.Move(temp, path, overwrite: true);
    }
}
