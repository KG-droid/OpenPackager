using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Capture;

namespace OpenPackager.App.ViewModels;

/// <summary>Chooses a Hyper-V virtual machine and the state it starts from.</summary>
public sealed partial class MachinePicker(IShell shell, AppSettings settings) : ObservableObject
{
    public const string AsItIs = "As it is now";
    /// <summary>What was found before, because looking can ask for administrator rights every time.</summary>
    private static IReadOnlyList<VirtualMachine> known = [];

    public static bool HasHyperV => CaptureMachine.HasHyperV;

    [ObservableProperty] public partial IReadOnlyList<VirtualMachine> Machines { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Warning))]
    public partial VirtualMachine? Machine { get; set; }
    public IReadOnlyList<string> Checkpoints => [.. Machine?.Checkpoints.Distinct() ?? [], AsItIs];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Warning))]
    public partial string? Checkpoint { get; set; }
    [ObservableProperty] public partial bool NeedsRights { get; set; }
    /// <summary>For an account without a password.</summary>
    [ObservableProperty] public partial bool SignInMyself { get; set; } = settings.SignInMyself;
    [ObservableProperty] public partial bool TurnOff { get; set; } = settings.StopMachine;

    public bool IsChosen => Machine is not null && Checkpoint is not null;
    /// <summary>The checkpoint as the engine wants it.</summary>
    public string CheckpointName => Checkpoint is null or AsItIs ? "" : Checkpoint;
    public MachineUse Use => new(Machine?.Name ?? "", CheckpointName, SignInMyself, TurnOff);
    public string Warning => Machine is null || CheckpointName.Length == 0 ? "" : $"Everything done in {Machine.Name} since the checkpoint {Checkpoint} is lost.";

    partial void OnMachineChanged(VirtualMachine? value)
    {
        // The list first, because it clears the choice.
        OnPropertyChanged(nameof(Checkpoints));
        Checkpoint = value?.Name == settings.LastMachine && Checkpoints.Contains(settings.LastCheckpoint) ? settings.LastCheckpoint : Checkpoints[0];
    }

    /// <summary>Looks without asking for rights, unless the machines are known already.</summary>
    public Task LoadAsync()
    {
        if (Machines.Count > 0) return Task.CompletedTask;
        if (known.Count == 0) return FindAsync(false);
        Show(known);
        return Task.CompletedTask;
    }

    [RelayCommand] private Task Find() => FindAsync(true);

    private async Task FindAsync(bool elevate)
    {
        try
        {
            var found = await CaptureMachine.ListAsync(elevate, default);
            NeedsRights = found is null;
            if (found is not null) Show(known = found);
            if (elevate && found is { Count: 0 }) shell.Notify("There are no virtual machines on this computer.");
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or System.Text.Json.JsonException) { NeedsRights = Machines.Count == 0; }
    }

    private void Show(IReadOnlyList<VirtualMachine> machines)
    {
        var name = Machine?.Name ?? settings.LastMachine;
        Machines = machines;
        Machine = machines.FirstOrDefault(m => m.Name == name) ?? machines.FirstOrDefault();
    }

    public void Remember()
    {
        (settings.LastMachine, settings.LastCheckpoint) = (Machine?.Name ?? "", Checkpoint ?? "");
        (settings.SignInMyself, settings.StopMachine) = (SignInMyself, TurnOff);
        settings.Save();
    }

    /// <summary>Asks how to go on when the machine did not accept the password.</summary>
    public async Task<MachineAnswer> AskToSignIn(string problem)
    {
        var answer = await shell.AskAsync($"{Machine?.Name} did not let OpenPackager in", $"{problem}\n\nWindows normally refuses an account without a password here. If yours has none, sign in to the machine yourself. You then open one file on its desktop, and the capture or test goes on.", "Try again", "Sign in myself", "Cancel");
        if (answer == 1) { SignInMyself = true; Remember(); }
        return answer switch { 0 => MachineAnswer.TryAgain, 1 => MachineAnswer.SignInMyself, _ => MachineAnswer.Cancel };
    }
}
