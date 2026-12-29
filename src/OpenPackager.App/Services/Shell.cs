using System.Text.Json;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Services;

public sealed record FileKind(string Name, params string[] Patterns)
{
    public static readonly FileKind Font = new("Fonts", "*.ttf", "*.otf", "*.ttc", "*.otc", "*.fon");
    public static readonly FileKind Extension = new("Browser extensions", "*.crx");
    public static readonly FileKind Company = new("Company settings", "*.json");
    public static readonly FileKind TaskXml = new("Exported task", "*.xml");
    public static readonly FileKind Project = new("OpenPackager project", "*.opkg"), Msi = new("Windows Installer package", "*.msi"), Mst = new("Windows Installer transform", "*.mst"), Msix = new("MSIX package", "*.msix", "*.appx"),
        Any = new("All files", "*"), Icon = new("Icon", "*.ico", "*.exe"), SetupImage = new("Picture", "*.bmp", "*.jpg", "*.jpeg"), Image = new("Image", "*.png", "*.jpg", "*.jpeg", "*.ico"), Logo = new("Picture, icon or program", "*.png", "*.ico", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.exe"), Png = new("PNG image", "*.png"), Certificate = new("Certificate", "*.cer", "*.crt", "*.pfx", "*.p12"), Pfx = new("Certificate with private key", "*.pfx", "*.p12"),
        Inf = new("Driver information", "*.inf"), Reg = new("Registry export", "*.reg"), License = new("Licence text", "*.rtf", "*.txt"), Program = new("Program", "*.exe"), Library = new("Library", "*.dll");
}

/// <summary>What view models need from the window. Kept as an interface so they can be tested without one.</summary>
/// <summary>Something shown in a dialog of its own.</summary>
public interface IDialogContent
{
    /// <summary>False while the dialog cannot be confirmed because something in it is wrong.</summary>
    bool CanConfirm { get; }
}

public interface IShell
{
    Task<IReadOnlyList<string>> PickFilesAsync(string title, bool multiple, params FileKind[] kinds);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickSaveAsync(string title, string suggestedName, FileKind kind);
    /// <summary>Shows a message with buttons and returns the index of the one chosen, or -1 when dismissed.</summary>
    Task<int> AskAsync(string title, string text, params string[] buttons);
    /// <summary>Shows an editor in a dialog. Returns true when it was confirmed.</summary>
    Task<bool> ShowAsync(string title, IDialogContent content, string confirm);
    Task<string?> PromptAsync(string title, string label, string initial = "", string confirm = "OK");
    /// <summary>Runs work in the background behind a progress panel. Returns false when it failed or was cancelled; errors are shown to the user.</summary>
    Task<bool> RunAsync(string title, Func<IProgress<BuildProgress>, CancellationToken, Task> work);
    void Notify(string message);
    void OpenInExplorer(string path);
    void OpenWebPage(string url);
}

public sealed class RecentFile
{
    public string Path { get; set; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Kind => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant() is "OPKG" ? "PROJECT" : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
}

/// <summary>User preferences, stored in the local profile.</summary>
public sealed class AppSettings
{
    public List<RecentFile> Recent { get; set; } = [];
    public string Theme { get; set; } = "System";
    public string Manufacturer { get; set; } = "";
    /// <summary>For virtual machines whose account has no password.</summary>
    public bool SignInMyself { get; set; }
    /// <summary>Whether a virtual machine is stopped after a capture or test.</summary>
    public bool StopMachine { get; set; } = true;
    /// <summary>The user's own model file for the assistant. It is kept while one of the known ones is used.</summary>
    public string AssistantModel { get; set; } = "";
    /// <summary>The model that was chosen last: the name of a known one, or <see cref="OwnAssistantModel"/>. Empty when nothing was chosen yet.</summary>
    public string AssistantChoice { get; set; } = "";
    public const string OwnAssistantModel = "own";

    /// <summary>Whether the guide is open next to the pages.</summary>
    public bool ShowGuide { get; set; }
    /// <summary>Whether the start page has offered the tour.</summary>
    public bool TourOffered { get; set; }

    /// <summary>Panes that the user made wider or narrower, by page.</summary>
    public Dictionary<string, double> PaneWidths { get; set; } = [];

    /// <summary>The virtual machine and the checkpoint that were used last.</summary>
    public string LastMachine { get; set; } = "";
    public string LastCheckpoint { get; set; } = "";
    /// <summary>Whether the last test ran in a virtual machine.</summary>
    public bool TestInMachine { get; set; }

    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>What the last check found.</summary>
    public string LatestVersion { get; set; } = "";
    public string LatestVersionPage { get; set; } = "";
    /// <summary>The version the user does not want to hear about.</summary>
    public string SkippedVersion { get; set; } = "";

    /// <summary>Tests redirect this so they never touch the user's profile.</summary>
    public static string FilePath { get; set; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void AddRecent(string path)
    {
        Recent.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, new() { Path = path });
        if (Recent.Count > 12) Recent.RemoveRange(12, Recent.Count - 12);
        Save();
    }

    public void Save()
    {
        // Losing preferences is not worth interrupting anyone's work.
        try { Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
