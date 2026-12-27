using System.Security.Cryptography;
using System.Text.Json;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>
/// How a company's messages look. Everyone can choose this for themselves, as a start for new warnings.
/// An administrator can put the same file next to the program, where it applies to everyone and to every build.
/// </summary>
public sealed record CompanySettings
{
    public const string FileName = "company.json";
    private const int MaxLogoSize = 5_000_000;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Empty to leave the colour open.</summary>
    public string Accent { get; init; } = "";
    /// <summary>The picture itself, so that there is only one file to hand out. Null to leave the logo open.</summary>
    public byte[]? Logo { get; init; }
    /// <summary>The ending of the logo's file name, such as .png.</summary>
    public string LogoType { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore] public bool HasAccent => Accent.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore] public bool HasLogo => Logo is { Length: > 0 };
    [System.Text.Json.Serialization.JsonIgnore] public bool IsEmpty => !HasAccent && !HasLogo;

    /// <summary>Where this person's own settings are, and the logos as files. Tests redirect this.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager");
    public static string PersonalPath => Path.Combine(Folder, FileName);
    /// <summary>Next to the program, where only administrators can write. Tests redirect this.</summary>
    public static string SharedPath { get; set; } = Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>What the administrator chose. Empty when there is no such file.</summary>
    /// <exception cref="BuildException">The file is damaged. It is meant to be binding, so it is not passed over.</exception>
    public static CompanySettings Shared => File.Exists(SharedPath) ? Load(SharedPath) : new();

    /// <summary>What this person chose, or nothing.</summary>
    public static CompanySettings Personal
    {
        get { try { return File.Exists(PersonalPath) ? Load(PersonalPath) : new(); } catch (BuildException) { return new(); } }
    }

    public static CompanySettings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<CompanySettings>(File.ReadAllText(path), Options) ?? new();
            settings = settings with { Accent = settings.Accent ?? "", LogoType = settings.LogoType ?? "" };
            if (settings.HasAccent && !SetupLayout.TryParseColor(settings.Accent, out _)) throw new BuildException($"'{settings.Accent}' in {path} is not a colour such as {SetupDesign.DefaultAccent}.");
            if (settings.HasLogo && settings.LogoType is not (".png" or ".jpg" or ".jpeg" or ".ico")) throw new BuildException($"'{settings.LogoType}' in {path} is not a type of picture such as .png.");
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { throw new BuildException($"The company settings in {path} cannot be read: {ex.Message}"); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
    }

    public CompanySettings WithLogo(string path)
    {
        if (path.Length == 0) return this with { Logo = null, LogoType = "" };
        if (new FileInfo(path).Length > MaxLogoSize) throw new BuildException("The logo is larger than 5 MB. Choose a smaller picture.");
        return this with { Logo = File.ReadAllBytes(path), LogoType = Path.GetExtension(path).ToLowerInvariant() };
    }

    /// <summary>The logo as a file that stays where it is, or an empty text. Another logo gets another file, so nothing that uses this one changes.</summary>
    public string GetLogoFile()
    {
        if (!HasLogo) return "";
        var path = Path.Combine(Folder, "Company", $"logo-{Convert.ToHexString(SHA256.HashData(Logo!))[..12].ToLowerInvariant()}{LogoType}");
        if (File.Exists(path) && new FileInfo(path).Length == Logo!.Length) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Logo!);
        return path;
    }

    /// <summary>Gives a warning that is about to be turned on the company's look.</summary>
    /// <param name="opened">Whether it is in a package that was opened. A build puts the administrator's choice into projects, but an opened package has to get it here.</param>
    public static void StartWarning(UserWarning warning, bool opened)
    {
        if (warning.LogoPath.Length == 0 && !warning.LogoInPackage && warning.Accent == new UserWarning().Accent) Try(() => Personal);
        if (opened) Try(() => Shared);
        void Try(Func<CompanySettings> company) { try { company().ApplyTo(warning); } catch (Exception e) when (e is BuildException or IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>Gives a warning this look, where there is one.</summary>
    public void ApplyTo(UserWarning warning)
    {
        if (HasAccent) warning.Accent = Accent;
        if (HasLogo) warning.LogoPath = GetLogoFile();
    }
}
