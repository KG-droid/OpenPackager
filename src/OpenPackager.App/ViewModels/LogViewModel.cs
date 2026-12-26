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
        ["InstallFiles"] = "Copy files", ["RemoveFiles"] = "Delete files", ["CreateFolders"] = "Create folders", ["RemoveFolders"] = "Delete folders", ["MoveFiles"] = "Move files", ["DuplicateFiles"] = "Duplicate files", ["PatchFiles"] = "Patch files", ["CreateShortcuts"] = "Create shortcuts", ["RemoveShortcuts"] = "Delete shortcuts",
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

/// <summary>Waits for a test in Windows Sandbox and then shows its log.</summary>
public sealed partial class SandboxViewModel(MainWindowViewModel main, SandboxTest test) : ToolViewModel(main)
{
    private readonly CancellationTokenSource stop = new();
    public override string Title => "Test in Windows Sandbox";
    public override string GuideKey => "sandbox";
    public override string Description => test.PackageName;
    [ObservableProperty] public partial string Status { get; set; } = "Windows Sandbox is starting. The result appears here when the installation has finished.";
    [ObservableProperty] public partial bool IsWaiting { get; set; } = true;
    public override void Closed() => stop.Cancel();

    public async Task WaitAsync()
    {
        try
        {
            var result = await test.WaitAsync(stop.Token);
            if (result is null) { (Status, IsWaiting) = ("The sandbox was closed before the installation finished.", false); return; }
            if (File.Exists(result.LogPath)) { await Main.ShowTool(new LogViewModel(Main)).LoadAsync(result.LogPath, result.ExitCode); return; }
            var text = InstallLog.Parse("", result.ExitCode);
            (Status, IsWaiting) = ($"{text.Summary} Exit code {result.ExitCode}. {string.Join(" ", text.Explanations.Select(e => e.Meaning + " " + e.Advice))}", false);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Asks how to test and starts the sandbox.</summary>
    public static async Task RunAsync(MainWindowViewModel main, string package, string transform = "")
    {
        var shell = main.Shell;
        if (!SandboxTest.IsAvailable)
        {
            if (await shell.AskAsync("Turn on Windows Sandbox?", "Windows Sandbox is a part of Windows that is off on this computer. It opens a clean copy of Windows in a window and throws it away when you close it. It needs Windows Pro, Enterprise or Education, and a restart after turning it on.", "Turn on", "Cancel") != 0) return;
            if (await shell.RunAsync("Turning on Windows Sandbox", (_, cancel) => SandboxTest.EnableAsync(cancel))) await shell.AskAsync("Restart Windows", "Windows Sandbox is ready to use after a restart.", "OK");
            return;
        }
        var options = new SandboxOptions { TransformPath = transform };
        if (package.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || package.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var answer = await shell.AskAsync("Test in Windows Sandbox", $"{System.IO.Path.GetFileName(package)} is installed in a clean copy of Windows. Nothing on this computer changes.", "Install silently", "Show the setup windows", "Cancel");
            if (answer is not (0 or 1)) return;
            options.ShowSetup = answer == 1;
        }
        SandboxTest? test = null;
        if (!await shell.RunAsync("Preparing the sandbox", (_, _) => Task.Run(() => { SandboxTest.CleanUp(); test = SandboxTest.Prepare(package, options); test.Start(); }))) return;
        await main.ShowTool(new SandboxViewModel(main, test!)).WaitAsync();
    }
}
