using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenPackager.Core.Models;

/// <summary>What the installation does when nobody can answer, or nobody does.</summary>
public enum WarningFallback
{
    Continue,
    /// <summary>End with exit code 1602. Whatever started the installation then tries again in its own time.</summary>
    Stop
}

/// <summary>
/// A message that the signed-in person sees before an MSI that runs as SYSTEM changes anything, with the choice to delay it.
/// The names of the properties are also read by the popup, see WarningSettings in OpenPackager.Popup.
/// </summary>
public sealed partial class UserWarning : ObservableObject
{
    public const int MaxMinutes = 55, MaxDays = 60;

    [ObservableProperty] public partial bool Enabled { get; set; }
    /// <summary>May contain **bold** and *italic* text, [ProductName] and [ProductVersion].</summary>
    [ObservableProperty] public partial string Message { get; set; } = "[ProductName] is about to be updated, which can interrupt your work or a call. Please save your work before you continue.";
    /// <summary>What is about to happen in one word.</summary>
    [ObservableProperty] public partial string Action { get; set; } = "Update";
    /// <summary>One of WarningIcons.Names.</summary>
    [ObservableProperty] public partial string Icon { get; set; } = "Update";
    [ObservableProperty] public partial string LogoPath { get; set; } = "";
    /// <summary>The logo is already in the opened MSI.</summary>
    [ObservableProperty] public partial bool LogoInPackage { get; set; }
    [ObservableProperty] public partial string Accent { get; set; } = SetupDesign.DefaultAccent;
    /// <summary>How long the message waits for an answer.</summary>
    [ObservableProperty] public partial int Minutes { get; set; } = 15;
    /// <summary>For how many days after the first message it can be delayed. 0 for not at all.</summary>
    [ObservableProperty] public partial int DelayDays { get; set; } = 3;
    [ObservableProperty] public partial WarningFallback WhenTimeIsUp { get; set; }
    [ObservableProperty] public partial WarningFallback WhenNobodyIsSignedIn { get; set; }
    [ObservableProperty] public partial WarningFallback WhenLocked { get; set; }
    /// <summary>While Windows is being set up, such as with Autopilot.</summary>
    [ObservableProperty] public partial WarningFallback DuringDeviceSetup { get; set; }
    /// <summary>Wait with the message, for up to four hours, while the microphone is in use.</summary>
    [ObservableProperty] public partial bool WaitForCalls { get; set; } = true;
    /// <summary>File names such as teams.exe, separated by semicolons. The message shows the ones that are running.</summary>
    [ObservableProperty] public partial string Programs { get; set; } = "";
    /// <summary>No message when none of the programs is running.</summary>
    [ObservableProperty] public partial bool OnlyWhenRunning { get; set; } = true;
    /// <summary>Close the programs when the installation goes ahead.</summary>
    [ObservableProperty] public partial bool ClosePrograms { get; set; }
}
