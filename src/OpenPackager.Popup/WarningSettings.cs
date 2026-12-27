using System.Text.Json.Serialization;

namespace OpenPackager.Popup;

public enum WarningFallback { Continue, Stop }

/// <summary>The settings that OpenPackager stored in the MSI. They have the names of UserWarning in OpenPackager.Core.</summary>
public sealed record WarningSettings
{
    public string Message { get; init; } = "";
    public string Action { get; init; } = "Update";
    public string Icon { get; init; } = "";
    public string Accent { get; init; } = "";
    public int Minutes { get; init; } = 15;
    public bool CanDelay { get; init; }
    /// <summary>On how many days in a row, counted from the first message.</summary>
    public int DaysToDelay { get; init; } = 1;
    public WarningFallback WhenTimeIsUp { get; init; }
    public WarningFallback WhenNobodyIsSignedIn { get; init; }
    public WarningFallback WhenLocked { get; init; }
    public WarningFallback DuringDeviceSetup { get; init; }
    public bool WaitForCalls { get; init; }
    public string Programs { get; init; } = "";
    public bool OnlyWhenRunning { get; init; }
    public bool ClosePrograms { get; init; }
    /// <summary>Programs that the installation itself closes afterwards.</summary>
    public string AlsoCloses { get; init; } = "";

    /// <summary>Process names, without .exe.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> ProgramNames => field ??= Split(Programs + ";" + AlsoCloses);

    public static IReadOnlyList<string> Split(string programs) =>
        [.. programs.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>What the message needs to know. Written by the part that runs as SYSTEM, read by the part that runs as the person.</summary>
public sealed record Question
{
    public WarningSettings Settings { get; init; } = new();
    public string ProductName { get; init; } = "";
    public string ProductVersion { get; init; } = "";
    /// <summary>On how many days it can still be delayed, with today.</summary>
    public int DaysLeft { get; init; }
}

/// <summary>How to start the installation again.</summary>
public sealed record Resumption
{
    public string Package { get; init; } = "";
    public string Transforms { get; init; } = "";
    public Dictionary<string, string> Properties { get; init; } = [];
    public string ProductName { get; init; } = "";
    public string Key { get; init; } = "";
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true, WriteIndented = true)]
[JsonSerializable(typeof(WarningSettings)), JsonSerializable(typeof(WarningState)), JsonSerializable(typeof(Question)), JsonSerializable(typeof(Resumption))]
internal sealed partial class Json : JsonSerializerContext;
