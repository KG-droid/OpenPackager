using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenPackager.Core.Services;

/// <summary>Creates identifiers that satisfy MSI and MSIX naming rules.</summary>
public static partial class Names
{
    [GeneratedRegex("[^A-Za-z0-9_.]")] private static partial Regex NotIdentifier();
    [GeneratedRegex("[^A-Za-z0-9.-]")] private static partial Regex NotMsixName();
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*$")] private static partial Regex Identifier();

    public static bool IsMsiIdentifier(string value) => value.Length <= 72 && Identifier().IsMatch(value);

    /// <summary>A valid MSI identifier of at most 60 characters, leaving room for a suffix.</summary>
    public static string MsiIdentifier(string value)
    {
        var id = NotIdentifier().Replace(value, "_");
        if (id.Length == 0 || !(char.IsAsciiLetter(id[0]) || id[0] == '_')) id = "_" + id;
        return id.Length <= 60 ? id : id[..51] + "_" + Hash(value)[..8];
    }

    public static string UniqueId(string value, IEnumerable<string> existing)
    {
        var used = existing as ISet<string> ?? existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = MsiIdentifier(value);
        if (!used.Contains(id)) return id;
        for (var i = 2; ; i++) if (!used.Contains($"{id}_{i}")) return $"{id}_{i}";
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    /// <summary>
    /// A GUID that is always the same for the same input (RFC 4122 version 5). Component codes must not change
    /// between versions while the installed path stays the same.
    /// </summary>
    public static string StableGuid(string scope, string value)
    {
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(scope.ToUpperInvariant() + "|" + value.ToUpperInvariant())).AsSpan(0, 16);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("B").ToUpperInvariant();
    }

    public static string MsixIdentity(string manufacturer, string name)
    {
        var id = $"{NotMsixName().Replace(manufacturer, "")}.{NotMsixName().Replace(name, "")}".Trim('.');
        return id.Length switch { < 3 => id.PadRight(3, 'x'), > 50 => id[..50].TrimEnd('.', '-'), _ => id };
    }

    public static string FileSystemSafe(string value)
    {
        var invalid = "\\/:*?\"<>|".ToHashSet();
        var safe = new string([.. value.Select(c => invalid.Contains(c) || c < 32 ? '_' : c)]).Trim().TrimEnd('.');
        return safe.Length == 0 ? "App" : safe;
    }

    /// <summary>MSI compares the first three version fields only; each has its own maximum.</summary>
    public static bool IsMsiVersion(string value, out string? problem)
    {
        problem = null;
        if (!Version.TryParse(value, out var v)) problem = "Use a version such as 1.2.3.";
        else if (v.Major > 255 || v.Minor > 255 || v.Build > 65535) problem = "MSI versions allow at most 255.255.65535.";
        return problem is null;
    }

    /// <summary>MSIX versions always have four fields and the last one is reserved for the Store.</summary>
    public static string MsixVersion(string value)
    {
        if (!Version.TryParse(value, out var v)) return "1.0.0.0";
        return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}.{Math.Max(0, v.Revision)}";
    }
}
