using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>What the installation may not close. Closing.exe has the same lists, and leaves them alone whatever a package says.</summary>
public static class ClosingLimits
{
    /// <summary>For each of the two kinds.</summary>
    public const int Most = 64;

    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        "csrss", "dwm", "explorer", "fontdrvhost", "logonui", "lsass", "lsaiso", "msiexec", "rundll32", "services", "sihost", "smss", "svchost", "userinit", "wininit", "winlogon", "consent", "taskhostw", "schtasks"
    };
    private static readonly HashSet<string> Services = new(StringComparer.OrdinalIgnoreCase)
    {
        "BFE", "BrokerInfrastructure", "CcmExec", "CoreMessagingRegistrar", "CryptSvc", "DcomLaunch", "EventLog", "gpsvc", "IntuneManagementExtension", "LSM", "msiserver", "PlugPlay", "Power", "ProfSvc", "RpcEptMapper", "RpcSs", "SamSs",
        "Schedule", "SENS", "SystemEventsBroker", "TermService", "TrustedInstaller", "UserManager", "WinDefend", "Winmgmt"
    };

    public static string Plain(string name) => name.Trim().ToLowerInvariant() is var plain && plain.EndsWith(".exe", StringComparison.Ordinal) ? plain[..^4] : plain;
    public static bool IsNeeded(ClosingItem item) => item.Kind == ClosingKind.Program ? Programs.Contains(Plain(item.Name)) : Services.Contains(item.Name.Trim());
}
