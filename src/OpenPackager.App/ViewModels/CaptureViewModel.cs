using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Capture;
using OpenPackager.Core.Services;
using OpenPackager.Core.Testing;

namespace OpenPackager.App.ViewModels;

/// <summary>A folder or key of the capture, with a check mark.</summary>
public sealed partial class CaptureRow(CapturedGroup group) : ObservableObject
{
    public string Name => group.Name;
    public string Detail => $"{group.Items.Count:N0} {(group.Kind, group.Items.Count) switch { (CapturedKind.Files, 1) => "file", (CapturedKind.Files, _) => "files", (CapturedKind.Registry, 1) => "registry value", (CapturedKind.Registry, _) => "registry values", (CapturedKind.Links, 1) => "link", (CapturedKind.Links, _) => "links", (_, 1) => "item", _ => "items" }}";
    /// <summary>The first few, to see what they are.</summary>
    public string Sample => string.Join("\n", group.Items.Take(200).Select(i => i.StartsWith(group.Name + "\\", StringComparison.OrdinalIgnoreCase) ? i[(group.Name.Length + 1)..] : i)) + (group.Items.Count > 200 ? $"\nand {group.Items.Count - 200:N0} more" : "");
    public bool Include { get => group.Include; set { group.Include = value; OnPropertyChanged(); } }
    [ObservableProperty] public partial bool IsOpen { get; set; }
}

public enum CapturePlace { Sandbox, HyperV, Computer }

/// <summary>Finds out what a setup program does by comparing the computer before and after it, and makes a project of that.</summary>
public sealed partial class CaptureViewModel : ToolViewModel
{
    private readonly CaptureScope scope;
    private readonly string snapshotPath;
    private ComputerSnapshot? before;
    private CapturedChanges? changes;
    private CaptureMachine? machine;
    private IReadOnlyList<CapturedGroup> groups = [];
    public const string GuestArgument = "--capture-guest";

    public CaptureViewModel(MainWindowViewModel main, CaptureScope? scope = null, string? snapshotPath = null) : base(main)
    {
        Picker = new(Shell, main.Settings);
        this.scope = scope ?? CaptureScope.Default();
        this.snapshotPath = snapshotPath ?? ComputerSnapshot.DefaultPath;
        Place = scope is not null ? CapturePlace.Computer : IsSandboxAvailable ? CapturePlace.Sandbox : CapturePlace.Computer;
        if (scope is null && !IsSandboxAvailable && HasHyperV) IsHyperV = true;
        // The setup may have restarted Windows.
        if (File.Exists(this.snapshotPath)) { Place = CapturePlace.Computer; IsInstalling = true; Status = $"The capture that began on {File.GetLastWriteTime(this.snapshotPath):g} is still open."; }
    }

    public override string Title => "Capture an installer";
    public override string GuideKey => "capture";
    public override string Description => "Compares the computer before and after a setup program, and turns the difference into a project.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting))]
    public partial bool IsInstalling { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarting))]
    public partial bool IsReviewing { get; set; }
    public bool IsStarting => !IsInstalling && !IsReviewing;

    // ---- Where the setup runs ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSandbox), nameof(IsHyperV), nameof(IsComputer), nameof(InstallHint))]
    public partial CapturePlace Place { get; set; }
    public bool IsSandbox { get => Place == CapturePlace.Sandbox; set { if (value) Place = CapturePlace.Sandbox; } }
    public bool IsHyperV { get => Place == CapturePlace.HyperV; set { if (value) { Place = CapturePlace.HyperV; _ = Picker.LoadAsync(); } } }
    public bool IsComputer { get => Place == CapturePlace.Computer; set { if (value) Place = CapturePlace.Computer; } }
    public bool IsSandboxAvailable { get; } = SandboxTest.IsAvailable;
    public bool HasHyperV { get; } = MachinePicker.HasHyperV;

    public MachinePicker Picker { get; }
    [ObservableProperty] public partial bool IsQuiet { get; set; }
    [ObservableProperty] public partial bool WholeFolder { get; set; }

    [RelayCommand]
    private async Task TurnOnSandbox()
    {
        if (await Shell.RunAsync("Turning on Windows Sandbox", (_, cancel) => SandboxTest.EnableAsync(cancel))) await Shell.AskAsync("Restart Windows", "Windows Sandbox is ready after a restart.", "OK");
    }

    public string InstallHint => Place switch
    {
        CapturePlace.Sandbox => "Finish the installation in the sandbox window, then continue here. Set the program up the way it should be for everyone first: anything you change in it now is captured too.",
        CapturePlace.HyperV => "Finish the installation in the virtual machine, then continue here. Set the program up the way it should be for everyone first: anything you change in it now is captured too.",
        _ => "Finish the installation, then continue. Set the program up the way it should be for everyone first: anything you change in it now is captured too. If the setup restarts Windows, open this page again afterwards."
    };

    private async Task StartMachine()
    {
        if (IsHyperV && !Picker.IsChosen) { await Shell.AskAsync("Choose a virtual machine", "Choose the Hyper-V machine that the setup should run in.", "OK"); return; }
        if (IsHyperV && Picker.CheckpointName.Length > 0 && await Shell.AskAsync($"Go back to {Picker.Checkpoint}?", $"Everything done in {Picker.Machine!.Name} since that checkpoint is lost. The machine goes back to it again after the capture.", "Go back and capture", "Cancel") != 0) return;
        if (IsHyperV && IsQuiet && SetupPath.Length == 0) { await Shell.AskAsync("Choose the setup program", "Without anyone at the screen, OpenPackager has to start the setup itself.", "OK"); return; }
        if (IsHyperV) Picker.Remember();
        CaptureState state = null!;
        var ok = await Shell.RunAsync(IsSandbox ? "Starting Windows Sandbox" : $"Starting {Picker.Machine!.Name}", async (progress, cancel) =>
        {
            progress.Report(new("Copying files"));
            await Task.Run(() =>
            {
                CaptureMachine.CleanUp();
                machine = CaptureMachine.Prepare(SetupPath, Arguments, WholeFolder && SetupPath.Length > 0, GuestArgument);
                machine.AskToSignIn = Picker.AskToSignIn;
                if (IsSandbox) machine.StartSandbox(); else machine.StartHyperV(Picker.Use, IsQuiet);
            }, cancel);
            state = await machine!.WaitAsync(s => s.Step >= CaptureStep.Installing, progress, cancel);
        });
        machineName = IsHyperV ? Picker.Machine!.Name : "";
        if (!ok) { await EndMachine(); return; }
        (IsInstalling, Status) = (true, SetupPath.Length > 0 ? $"{Path.GetFileName(SetupPath)} was started." : "Ready. Now install the program.");
        _ = Watch(machine!);
    }

    /// <summary>Says when the setup has ended, or when the machine was closed.</summary>
    private async Task Watch(CaptureMachine watched)
    {
        try
        {
            var state = await watched.WaitAsync(s => s.SetupCode is not null || s.Step > CaptureStep.Installing || machine != watched, null, default);
            if (machine == watched && state.Step == CaptureStep.Installing) Status = state.SetupCode is 0 or 3010 or 1641 ? "The setup has ended." : $"The setup ended with code {state.SetupCode}.";
        }
        catch (Core.Services.BuildException ex) { if (machine == watched && IsInstalling) { await Restart(); await Shell.AskAsync("The capture ended", ex.Message, "OK"); } }
    }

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
        if (!IsComputer) { await StartMachine(); return; }
        if (!await Shell.RunAsync("Looking at this computer", (progress, cancel) => Task.Run(() => { before = ComputerSnapshot.Take(scope, progress, cancel); before.Save(snapshotPath); }, cancel))) return;
        (IsInstalling, Status) = (true, "The first look is done. Now install the program.");
        if (SetupPath.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(SetupPath, Arguments) { UseShellExecute = true })?.Dispose(); Status = $"{Path.GetFileName(SetupPath)} was started."; }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException) { Status = $"The setup program did not start. {ex.Message} You can start it yourself."; }
    }

    [RelayCommand]
    private async Task Finish()
    {
        if (machine is not null)
        {
            CaptureState state = null!;
            machine.Finish();
            if (!await Shell.RunAsync("Comparing", async (progress, cancel) => state = await machine.WaitAsync(s => s.Step >= CaptureStep.Review, progress, cancel))) return;
            Review(state.Groups, state.Notes, state.ProgramName);
            return;
        }
        if (!await Shell.RunAsync("Comparing", (progress, cancel) => Task.Run(() =>
        {
            before ??= ComputerSnapshot.Load(snapshotPath);
            var after = ComputerSnapshot.Take(scope, WorkProgress.Part(progress, 0, 0.9), cancel, before.FileCount);
            progress.Report(new("Finding the differences", 0.9));
            changes = CapturedChanges.Find(before, after);
        }, cancel))) return;
        Review(changes!.Groups, changes.Notes, changes.Program is { } p ? $"{p.Name} {p.Version}".Trim() : "");
    }

    private void Review(IReadOnlyList<CapturedGroup> found, IReadOnlyList<string> notes, string program)
    {
        groups = found;
        Rows = [.. found.Select(g => new CaptureRow(g))];
        Notes = notes;
        Summary = program.Length > 0 ? program : found.Count > 0 ? "What the setup added" : "Nothing changed. Did the setup finish?";
        OnPropertyChanged(nameof(MachineNote));
        // On this computer the comparison can be repeated. A machine compares once.
        (IsInstalling, IsReviewing) = (found.Count == 0 && machine is null, found.Count > 0 || machine is not null);
        if (found.Count == 0) Status = Summary;
    }

    [RelayCommand]
    private async Task Restart()
    {
        Reset();
        if (await EndMachine() is { Length: > 0 } left) Shell.Notify(left);
    }

    private void Reset()
    {
        File.Delete(snapshotPath);
        (before, changes, IsInstalling, IsReviewing) = (null, null, false, false);
    }

    private string machineName = "";

    /// <summary>Puts the virtual machine back and waits for it. Returns how it was left.</summary>
    private async Task<string> EndMachine()
    {
        if (machine is not { } ending) return "";
        machine = null;
        var left = "";
        if (machineName.Length == 0) return await ending.EndAsync(default);
        return await Shell.RunAsync($"Putting {machineName} back", async (_, cancel) => left = await ending.EndAsync(cancel)) ? left : "";
    }

    /// <summary>The machine has to stay on while the user chooses, which nobody would guess.</summary>
    public string MachineNote => machine is null ? "" : machineName.Length > 0 ? $"{machineName} is still running, because it has the files. It goes back to how it was when you create the project or start over." : "Leave Windows Sandbox open until the project is created. It has the files.";

    public override async Task<bool> CanCloseAsync() => machine is null || await Shell.AskAsync("Stop capturing?", $"What was captured so far is lost.{(machineName.Length > 0 ? $" {machineName} goes back to how it was." : "")}", "Stop capturing", "Go on") == 0;

    public override async void Closed()
    {
        if (machine is not { } ending) return;
        machine = null;
        if (machineName.Length > 0) Shell.Notify($"Putting {machineName} back");
        try { if (await ending.EndAsync(default) is { Length: > 0 } left) Shell.Notify(left); }
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException) { await Shell.AskAsync("The virtual machine", ex.Message, "OK"); }
    }

    [RelayCommand]
    private async Task CreateProject()
    {
        if (await Shell.PickFolderAsync("Choose a folder for the project and its files") is not { } folder) return;
        if (Directory.EnumerateFileSystemEntries(folder).Any() && await Shell.AskAsync("This folder is not empty", "Files with the same names will be replaced.", "Use this folder", "Cancel") != 0) return;
        var (path, notes) = ("", new List<string>());
        if (!await Shell.RunAsync("Creating the project", async (progress, cancel) =>
        {
            if (machine is null) { path = await Task.Run(() => CaptureProject.Save(changes!, folder, notes, progress, cancel), cancel); return; }
            machine.Choose(groups);
            var done = await machine.WaitAsync(s => s.Step == CaptureStep.Done, progress, cancel);
            path = await Task.Run(() => machine.Extract(done, folder), cancel);
            notes.AddRange(done.Notes);
        })) return;
        Reset();
        var left = await EndMachine();
        if (notes.Count > 0) await Shell.AskAsync("Project created", $"{(left.Length > 0 ? left + "\n\n" : "")}Please check:\n\n{string.Join("\n\n", notes)}\n\nThis list is also in \"Capture notes.txt\" in the project's folder.", "OK");
        await Main.OpenAsync(path);
        if (notes.Count == 0 && left.Length > 0) Shell.Notify(left);
    }
}
