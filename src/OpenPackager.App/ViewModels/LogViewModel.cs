using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Services;
using OpenPackager.Core.Testing;

namespace OpenPackager.App.ViewModels;

/// <summary>A step as the list shows it.</summary>
public sealed record StepRow(LogStep Step)
{
    public string Title => Names.GetValueOrDefault(Step.Name, Step.Name);
    public string Detail => Names.ContainsKey(Step.Name) ? Step.Name : "Custom action";
    public string Time => Step.Duration is { TotalSeconds: >= 1 } d ? d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes} min {d.Seconds} s" : $"{d.Seconds} s" : "";
    public bool Failed => Step.Failed;

    private static readonly Dictionary<string, string> Names = new()
    {
        ["INSTALL"] = "The whole installation", ["ExecuteAction"] = "Start making changes", ["InstallValidate"] = "Check disk space and files in use", ["InstallInitialize"] = "Begin changing the computer", ["InstallFinalize"] = "Carry out the changes",
        ["LaunchConditions"] = "Check the requirements", ["FindRelatedProducts"] = "Look for older versions", ["RemoveExistingProducts"] = "Remove the older version", ["AppSearch"] = "Search the computer", ["CostInitialize"] = "Begin working out disk space", ["FileCost"] = "Add up file sizes", ["CostFinalize"] = "Finish working out disk space",
        ["InstallFiles"] = "Copy files", ["RemoveFiles"] = "Delete files", ["OpenPackagerLinksCreate"] = "Plan junctions and symlinks", ["OpenPackagerLinksRemove"] = "Plan the removal of junctions and symlinks", ["OpenPackagerLinksRun"] = "Create or remove a link", ["OpenPackagerLinksUndo"] = "Undo a link", ["CreateFolders"] = "Create folders", ["RemoveFolders"] = "Delete folders", ["MoveFiles"] = "Move files", ["DuplicateFiles"] = "Duplicate files", ["PatchFiles"] = "Patch files", ["CreateShortcuts"] = "Create shortcuts", ["RemoveShortcuts"] = "Delete shortcuts",
        ["WriteRegistryValues"] = "Write the registry", ["RemoveRegistryValues"] = "Clean the registry", ["WriteEnvironmentStrings"] = "Set environment variables", ["RemoveEnvironmentStrings"] = "Remove environment variables", ["WriteIniValues"] = "Write .ini files", ["RemoveIniValues"] = "Clean .ini files",
        ["InstallServices"] = "Install services", ["StartServices"] = "Start services", ["StopServices"] = "Stop services", ["DeleteServices"] = "Delete services", ["RegisterProduct"] = "Register the product", ["RegisterUser"] = "Register the user", ["PublishFeatures"] = "Register features", ["PublishProduct"] = "Announce the product", ["ProcessComponents"] = "Register components", ["UnpublishFeatures"] = "Unregister features",
        ["MsiPublishAssemblies"] = "Publish assemblies", ["RegisterClassInfo"] = "Register COM classes", ["RegisterExtensionInfo"] = "Register file types", ["RegisterProgIdInfo"] = "Register program IDs", ["SelfRegModules"] = "Register modules", ["ValidateProductID"] = "Check the product ID", ["MigrateFeatureStates"] = "Keep the chosen features", ["ProcessAdvertisedShortcuts"] = "Create shortcuts",
    };
}

/// <summary>Shows an installation log with the reason for a failure on top.</summary>
public sealed partial class LogViewModel(MainWindowViewModel main) : ToolViewModel(main)
{
    public override string Title => "Installation log";
    public override string GuideKey => "log";
    public override string Description => Path.Length > 0 ? Path : "Open a Windows Installer log to see what happened, and why it failed.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    public partial string Path { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog), nameof(Failed), nameof(Succeeded), nameof(HasMessage), nameof(Steps), nameof(HasSteps))]
    public partial InstallLog? Log { get; set; }
    [ObservableProperty] public partial StepRow? SelectedStep { get; set; }
    public bool HasLog => Log is not null;
    public bool Failed => Log?.Outcome == InstallOutcome.Failed;
    public bool Succeeded => Log?.Outcome == InstallOutcome.Succeeded;
    public bool HasMessage => Log?.Message.Length > 0;
    public IReadOnlyList<StepRow> Steps => Log is null ? [] : [.. Log.Steps.Select(s => new StepRow(s))];
    public bool HasSteps => Log?.Steps.Count > 0;

    /// <summary>Asks the view to show a line of the log.</summary>
    public event Action<int>? LineRequested;
    partial void OnSelectedStepChanged(StepRow? value) { if (value is not null) LineRequested?.Invoke(value.Failed ? value.Step.EndLine : value.Step.Line); }
    [RelayCommand] private void ShowProblem() { if (Log is { KeyLine: > 0 } log) LineRequested?.Invoke(log.KeyLine); }

    [RelayCommand]
    private async Task Open()
    {
        if ((await Shell.PickFilesAsync("Choose a log", false, new FileKind("Logs", "*.log", "*.txt"), FileKind.Any)).FirstOrDefault() is { } path) await LoadAsync(path);
    }

    public async Task LoadAsync(string path, int? exitCode = null)
    {
        InstallLog? log = null;
        if (!await Shell.RunAsync("Reading the log", (_, _) => Task.Run(() => log = InstallLog.Load(path, exitCode)))) return;
        (Path, Log) = (path, log);
        ShowProblem();
    }
}

/// <summary>Waits for a test in Windows Sandbox or in a virtual machine and then shows its log.</summary>
public sealed partial class SandboxViewModel(MainWindowViewModel main, SandboxTest test, MachineTest? machine = null) : ToolViewModel(main)
{
    private readonly CancellationTokenSource stop = new();
    public override string Title => machine is null ? "Test in Windows Sandbox" : $"Test in {machine.MachineName}";
    public override string GuideKey => "sandbox";
    public override string Description => test.PackageName;
    public string Hint => machine is null ? "The sandbox stays open so you can try the program. Uninstall.cmd on its desktop removes an MSI again. Everything in it is deleted when you close its window."
        : "The program stays installed in the machine so you can try it. Uninstall.cmd on the desktop there removes an MSI again. When you are done, OpenPackager puts the machine back. Leaving this page stops the test.";
    [ObservableProperty] public partial string Status { get; set; } = machine is null ? "Windows Sandbox is starting. The result appears here when the installation has finished." : $"Starting {machine.MachineName}";
    [ObservableProperty] public partial bool IsWaiting { get; set; } = true;
    public override void Closed()
    {
        // Once it is installed, the user decides when the machine goes back.
        stop.Cancel();
        if (IsWaiting && machine is not null) { Shell.Notify($"Putting {machine.MachineName} back"); _ = End(true); }
    }

    /// <summary>Waits until the machine is back, and says how it was left.</summary>
    private async Task<string> End(bool tell)
    {
        var left = "";
        try { left = await machine!.EndAsync(false, default); }
        catch (Exception ex) when (ex is Core.Services.BuildException or IOException or UnauthorizedAccessException) { if (!tell) return ex.Message; await Shell.AskAsync("The virtual machine", ex.Message, "OK"); }
        if (tell && left.Length > 0) Shell.Notify(left);
        return left;
    }

    public async Task WaitAsync()
    {
        try
        {
            var result = machine is null ? await test.WaitAsync(stop.Token) : await machine.WaitAsync(new Progress<Core.Services.BuildProgress>(p => { if (IsWaiting) Status = p.Message; }), stop.Token);
            IsWaiting = false;
            if (result is null) { Status = "The sandbox was closed before the installation finished."; return; }
            if (machine is not null) Main.MachineTest = new(Main, machine.PackageName, machine.MachineName, machine.Checkpoint, result.ExitCode is not (0 or 3010 or 1641), machine.EndAsync);
            if (File.Exists(result.LogPath)) { await Main.ShowTool(new LogViewModel(Main)).LoadAsync(result.LogPath, result.ExitCode); return; }
            var text = InstallLog.Parse("", result.ExitCode);
            Status = $"{text.Summary} Exit code {result.ExitCode}. {string.Join(" ", text.Explanations.Select(e => e.Meaning + " " + e.Advice))}";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        // The user did not want to sign in.
        catch (OperationCanceledException) { IsWaiting = false; Status = $"The test was stopped. Putting {machine!.MachineName} back"; Status = $"The test was stopped. {await End(false)}"; }
        catch (Core.Services.BuildException ex)
        {
            (IsWaiting, Status) = (false, ex.Message);
            if (machine is not null) Status = $"{ex.Message}\n\n{await End(false)}";
        }
    }

    /// <summary>Asks how to test and starts it.</summary>
    public static async Task RunAsync(MainWindowViewModel main, string package, string transform = "")
    {
        var (shell, settings) = (main.Shell, main.Settings);
        var setup = new TestSetup(shell, settings, package);
        if (!await shell.ShowAsync($"Test {setup.PackageName}", setup, "Test")) return;
        settings.TestInMachine = setup.IsHyperV;
        if (setup.IsHyperV) setup.Picker.Remember(); else settings.Save();
        // The machine may be the same one.
        if (setup.IsHyperV && main.MachineTest is { } open && !await open.PutBack()) return;
        var options = new SandboxOptions { TransformPath = transform, ShowSetup = setup.ShowSetup };
        var (test, machine) = ((SandboxTest?)null, (MachineTest?)null);
        if (!await shell.RunAsync("Preparing the test", (_, _) => Task.Run(() =>
        {
            SandboxTest.CleanUp();
            test = SandboxTest.Prepare(package, options);
            if (setup.IsHyperV) machine = MachineTest.Start(test, setup.Picker.Use, options, true); else test.Start();
        }))) return;
        machine?.AskToSignIn = setup.Picker.AskToSignIn;
        await main.ShowTool(new SandboxViewModel(main, test!, machine)).WaitAsync();
    }
}
