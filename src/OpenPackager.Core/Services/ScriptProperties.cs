using System.Text.RegularExpressions;

namespace OpenPackager.Core.Services;

/// <summary>Finds out how a PowerShell script uses Windows Installer properties.</summary>
public static partial class ScriptProperties
{
    /// <summary>Whether the script calls Get-MsiProperty or Set-MsiProperty, which only work before setup starts making changes.</summary>
    public static bool UsesCommands(string script) => Command().IsMatch(script);

    /// <summary>The properties the script sets by a literal name.</summary>
    public static IReadOnlyList<string> Assigned(string script) => [.. Assignment().Matches(script).Select(m => m.Groups["name"].Value).Distinct()];

    [GeneratedRegex(@"(?<![\w-])[GS]et-MsiProperty(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex Command();

    [GeneratedRegex(@"(?<![\w-])Set-MsiProperty\s+(?:-Name\s+)?['""]?(?<name>[A-Za-z_][\w.]*)", RegexOptions.IgnoreCase)]
    private static partial Regex Assignment();
}
