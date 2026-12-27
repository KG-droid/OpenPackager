using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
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
    public const int MaxMinutes = 55, MaxDays = 90;

    [ObservableProperty] public partial bool Enabled { get; set; }
    /// <summary>May contain [b], [i], [size=14] and [color=#C42B1C] with an end such as [/b], and [ProductName] and [ProductVersion]. See RichText in OpenPackager.Popup.Ui.</summary>
    [ObservableProperty] public partial string Message { get; set; } = "[ProductName] is about to be updated, which can interrupt your work or a call. Please save your work before you continue.";
    /// <summary>What is about to happen in one word.</summary>
    [ObservableProperty] public partial string Action { get; set; } = "Update";
    /// <summary>One of WarningIcons.Names.</summary>
    [ObservableProperty] public partial string Icon { get; set; } = "Update";
    [ObservableProperty] public partial string LogoPath { get; set; } = "";
    /// <summary>The logo is already in the opened MSI.</summary>
    [ObservableProperty] public partial bool LogoInPackage { get; set; }
    /// <summary>Shown beside the name. When it is empty, that is the icon of the package.</summary>
    [ObservableProperty] public partial string AppLogoPath { get; set; } = "";
    /// <summary>A logo that was chosen for the message is already in the opened MSI.</summary>
    [ObservableProperty] public partial bool AppLogoInPackage { get; set; }
    [ObservableProperty] public partial string Accent { get; set; } = SetupDesign.DefaultAccent;
    /// <summary>How long the message waits for an answer.</summary>
    [ObservableProperty] public partial int Minutes { get; set; } = 15;
    /// <summary>Whether it can be delayed until later on the same day.</summary>
    [ObservableProperty] public partial bool CanDelay { get; set; } = true;
    /// <summary>On how many days in a row, counted from the first message. After that the installation goes ahead.</summary>
    [ObservableProperty] public partial int DaysToDelay { get; set; } = 7;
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

    /// <summary>Only read. Before, this was the number of days, 0 for none, and stars marked **bold** and *italic* text.</summary>
    [JsonPropertyName("DelayDays")]
    public int? OldDelayDays
    {
        get => null;
        set
        {
            if (value is null) return;
            CanDelay = value > 0;
            if (CanDelay) DaysToDelay = Math.Min(value.Value, MaxDays);
            Message = Stars().Replace(Message, m => m.Groups["both"] is { Success: true } both ? $"[b][i]{both}[/i][/b]" : m.Groups["bold"] is { Success: true } bold ? $"[b]{bold}[/b]" : $"[i]{m.Groups["italic"]}[/i]");
        }
    }
    [GeneratedRegex(@"\*\*\*(?<both>[^*]+)\*\*\*|\*\*(?<bold>[^*]+)\*\*|\*(?<italic>[^*]+)\*")] private static partial Regex Stars();
}
