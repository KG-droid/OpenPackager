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
        return project;
    }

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
