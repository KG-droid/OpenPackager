using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Testing;

namespace OpenPackager.App.ViewModels;

/// <summary>The questions before a test: where to install the package, and whether to show its setup.</summary>
public sealed partial class TestSetup : ObservableObject, IDialogContent
{
    private readonly IShell shell;

    public TestSetup(IShell shell, AppSettings settings, string package, bool? sandbox = null, bool? hyperV = null)
    {
        this.shell = shell;
        (IsSandboxAvailable, HasHyperV) = (sandbox ?? SandboxTest.IsAvailable, hyperV ?? MachinePicker.HasHyperV);
        PackageName = Path.GetFileName(package);
        CanShowSetup = Path.GetExtension(package).ToLowerInvariant() is ".msi" or ".exe";
        Picker = new(shell, settings);
        Picker.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Missing));
        IsHyperV = HasHyperV && (!IsSandboxAvailable || settings.TestInMachine);
    }

    public string PackageName { get; }
    public bool IsSandboxAvailable { get; }
    public bool HasHyperV { get; }
    public MachinePicker Picker { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSandbox), nameof(Missing))]
    public partial bool IsHyperV { get; set; }
    public bool IsSandbox { get => !IsHyperV; set { if (value) IsHyperV = false; } }
    partial void OnIsHyperVChanged(bool value) { if (value) _ = Picker.LoadAsync(); }

    /// <summary>An MSIX has no windows of its own.</summary>
    public bool CanShowSetup { get; }
    [ObservableProperty] public partial bool ShowSetup { get; set; }

    /// <summary>What still has to be chosen.</summary>
    public string Missing => IsHyperV ? Picker.IsChosen ? "" : "Choose a virtual machine first." : IsSandboxAvailable ? "" : "Turn on Windows Sandbox first.";
    public bool CanConfirm => Missing.Length == 0;

    [RelayCommand]
    private async Task TurnOnSandbox()
    {
        if (await shell.RunAsync("Turning on Windows Sandbox", (_, cancel) => SandboxTest.EnableAsync(cancel))) await shell.AskAsync("Restart Windows", "Windows Sandbox is ready to use after a restart.", "OK");
    }
}

/// <summary>A package that is installed in a virtual machine, until the user is done with it.</summary>
/// <param name="end">Ends the test. The first argument says whether the program stays installed.</param>
public sealed partial class OpenMachineTest(MainWindowViewModel main, string package, string machine, string checkpoint, bool failed, Func<bool, CancellationToken, Task<string>> end) : ObservableObject
{
    public string Text => failed ? $"{package} could not be installed in {machine}. You can look for the reason there." : $"{package} is installed in {machine}. You can try it there.";
    public string PutBackTip => checkpoint.Length > 0 ? $"Goes back to the checkpoint {checkpoint}. This also happens when you close OpenPackager." : "Goes back to how it was before the test. This also happens when you close OpenPackager.";

    [RelayCommand] public Task<bool> PutBack() => End(false);
    [RelayCommand] private Task<bool> Keep() => End(true);

    private async Task<bool> End(bool keep)
    {
        main.MachineTest = null;
        var left = "";
        if (!await main.Shell.RunAsync(keep ? "Ending the test" : $"Putting {machine} back", async (_, cancel) => left = await end(keep, cancel))) return false;
        if (left.Length > 0) main.Shell.Notify(left);
        return true;
    }
}
