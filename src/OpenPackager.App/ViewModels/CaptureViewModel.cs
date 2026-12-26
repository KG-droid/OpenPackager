using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Capture;

namespace OpenPackager.App.ViewModels;

/// <summary>A folder or key of the capture, with a check mark.</summary>
public sealed partial class CaptureRow(CapturedGroup group) : ObservableObject
{
    public string Name => group.Name;
    public string Detail => $"{group.Items.Count:N0} {(group.Kind, group.Items.Count) switch { (CapturedKind.Files, 1) => "file", (CapturedKind.Files, _) => "files", (CapturedKind.Registry, 1) => "registry value", (CapturedKind.Registry, _) => "registry values", (_, 1) => "item", _ => "items" }}";
    /// <summary>The first few, to see what they are.</summary>
    public string Sample => string.Join("\n", group.Items.Take(200).Select(i => i.StartsWith(group.Name + "\\", StringComparison.OrdinalIgnoreCase) ? i[(group.Name.Length + 1)..] : i)) + (group.Items.Count > 200 ? $"\nand {group.Items.Count - 200:N0} more" : "");
    public bool Include { get => group.Include; set { group.Include = value; OnPropertyChanged(); } }
    [ObservableProperty] public partial bool IsOpen { get; set; }
}

/// <summary>Finds out what a setup program does by comparing the computer before and after it, and makes a project of that.</summary>
public sealed partial class CaptureViewModel : ToolViewModel
{
    private readonly CaptureScope scope;
    private readonly string snapshotPath;
    private ComputerSnapshot? before;
    private CapturedChanges? changes;

    public CaptureViewModel(MainWindowViewModel main, CaptureScope? scope = null, string? snapshotPath = null) : base(main)
    {
        this.scope = scope ?? CaptureScope.Default();
        this.snapshotPath = snapshotPath ?? ComputerSnapshot.DefaultPath;
        // The setup may have restarted Windows.
        if (File.Exists(this.snapshotPath)) { IsInstalling = true; Status = $"The capture that began on {File.GetLastWriteTime(this.snapshotPath):g} is still open."; }
    }

    public override string Title => "Capture an installer";
    public override string Description => "Compares the computer before and after a setup program, and turns the difference into a project.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting))]
    public partial bool IsInstalling { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting))]
    public partial bool IsReviewing { get; set; }
    public bool IsStarting => !IsInstalling && !IsReviewing;

    [ObservableProperty] public partial string SetupPath { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<CaptureRow> Rows { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<string> Notes { get; set; } = [];

    [RelayCommand] private async Task ChooseSetup() { if ((await Shell.PickFilesAsync("Choose the setup program", false, new FileKind("Setup programs", "*.exe", "*.msi"))).FirstOrDefault() is { } path) SetupPath = path; }

    [RelayCommand]
    private async Task Start()
    {
        if (SetupPath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) { await Shell.AskAsync("An MSI needs no capture", "Import it instead. That reads everything the MSI does from the file itself, without installing it.", "OK"); return; }
        if (!await Shell.RunAsync("Looking at this computer", (progress, cancel) => Task.Run(() => { before = ComputerSnapshot.Take(scope, progress, cancel); before.Save(snapshotPath); }, cancel))) return;
        (IsInstalling, Status) = (true, "The first look is done. Now install the program.");
        if (SetupPath.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(SetupPath, Arguments) { UseShellExecute = true })?.Dispose(); Status = $"{Path.GetFileName(SetupPath)} was started."; }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException) { Status = $"The setup program did not start. {ex.Message} You can start it yourself."; }
    }

    [RelayCommand]
    private async Task Finish()
    {
        if (!await Shell.RunAsync("Comparing", (progress, cancel) => Task.Run(() =>
        {
            before ??= ComputerSnapshot.Load(snapshotPath);
            var after = ComputerSnapshot.Take(scope, progress, cancel);
            progress.Report(new("Finding the differences"));
            changes = CapturedChanges.Find(before, after);
        }, cancel))) return;
        Rows = [.. changes!.Groups.Select(g => new CaptureRow(g))];
        Notes = changes.Notes;
        Summary = Rows.Count == 0 ? "Nothing changed. Did the setup finish?" : changes.Program is { } p ? $"{p.Name} {p.Version}".Trim() : "What the setup added";
        (IsInstalling, IsReviewing) = (Rows.Count == 0, Rows.Count > 0);
        if (Rows.Count == 0) Status = Summary;
    }

    [RelayCommand]
    private void Restart()
    {
        File.Delete(snapshotPath);
        (before, changes, IsInstalling, IsReviewing) = (null, null, false, false);
    }

    [RelayCommand]
    private async Task CreateProject()
    {
        if (await Shell.PickFolderAsync("Choose a folder for the project and its files") is not { } folder) return;
        if (Directory.EnumerateFileSystemEntries(folder).Any() && await Shell.AskAsync("This folder is not empty", "Files with the same names will be replaced.", "Use this folder", "Cancel") != 0) return;
        var (path, notes) = ("", new List<string>());
        if (!await Shell.RunAsync("Creating the project", (progress, cancel) => Task.Run(() => path = CaptureProject.Save(changes!, folder, notes, progress, cancel), cancel))) return;
        Restart();
        if (notes.Count > 0) await Shell.AskAsync("Project created", $"Please check:\n\n{string.Join("\n\n", notes)}\n\nThis list is also in \"Capture notes.txt\" in the project's folder.", "OK");
        await Main.OpenAsync(path);
    }
}
