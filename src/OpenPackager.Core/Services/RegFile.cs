using System.Text;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Imports files exported by the Registry Editor.</summary>
public static partial class RegFile
{
    [GeneratedRegex("^(?:@|\"((?:[^\"\\\\]|\\\\.)*)\")=(.*)$", RegexOptions.Singleline)] private static partial Regex ValueLine();

    private static readonly Dictionary<string, RegistryRoot> Roots = new(StringComparer.OrdinalIgnoreCase)
    {
        ["HKEY_LOCAL_MACHINE"] = RegistryRoot.LocalMachine, ["HKLM"] = RegistryRoot.LocalMachine,
        ["HKEY_CURRENT_USER"] = RegistryRoot.CurrentUser, ["HKCU"] = RegistryRoot.CurrentUser,
        ["HKEY_CLASSES_ROOT"] = RegistryRoot.ClassesRoot, ["HKCR"] = RegistryRoot.ClassesRoot,
        ["HKEY_USERS"] = RegistryRoot.Users, ["HKU"] = RegistryRoot.Users
    };

    /// <summary>Reads the entries. Lines that MSI cannot represent are described in <paramref name="skipped"/>.</summary>
    public static List<RegistryItem> Parse(string text, out List<string> skipped)
    {
        var items = new List<RegistryItem>();
        skipped = [];
        RegistryRoot root = default;
        string? key = null;
        // A trailing backslash continues hexadecimal data on the next line.
        text = Regex.Replace(text.ReplaceLineEndings("\n"), @",\\\n\s*", ",");
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == ';' || line.StartsWith("Windows Registry Editor") || line == "REGEDIT4") continue;
            if (line[0] == '[')
            {
                var path = line.Trim('[', ']');
                key = null;
                if (path.StartsWith('-')) { skipped.Add($"Key deletion: {path[1..]}"); continue; }
                var slash = path.IndexOf('\\');
                if (slash < 0 || !Roots.TryGetValue(path[..slash], out root)) { skipped.Add($"Unsupported root: {path}"); continue; }
                key = path[(slash + 1)..];
                continue;
            }
            if (key is null) continue;
            var match = ValueLine().Match(line);
            if (!match.Success) { skipped.Add(line); continue; }
            var name = Unescape(match.Groups[1].Value);
            var data = match.Groups[2].Value.Trim();
            var item = new RegistryItem { Root = root, Key = key, Name = name };
            if (data.StartsWith('"')) item.Value = EscapeFormatted(Unescape(data[1..data.LastIndexOf('"')]));
            else if (data.StartsWith("dword:")) { item.Type = RegistryValueType.DWord; item.Value = Convert.ToUInt32(data[6..], 16).ToString(); }
            else if (data.StartsWith("hex(2):")) { item.Type = RegistryValueType.ExpandString; item.Value = EscapeFormatted(Decode(data).TrimEnd('\0')); }
            else if (data.StartsWith("hex(7):")) { item.Type = RegistryValueType.MultiString; item.Value = EscapeFormatted(Decode(data).TrimEnd('\0').Replace('\0', '\n')); }
            else if (data.StartsWith("hex:")) { item.Type = RegistryValueType.Binary; item.Value = Convert.ToHexString(Bytes(data)); }
            else { skipped.Add($"{key}\\{name}: {data.Split(':')[0]} values are not supported"); continue; }
            items.Add(item);
        }
        return items;
    }

    /// <summary>Registry data is formatted text in MSI, where square brackets mean a property.</summary>
    private static string EscapeFormatted(string value) => value.Contains('[') || value.Contains('{') ? MsiText.Escape(value) : value;
    private static string Unescape(string value) => Regex.Replace(value, @"\\(.)", "$1");
    private static byte[] Bytes(string data) => Convert.FromHexString(data[(data.IndexOf(':') + 1)..].Replace(",", "").Replace(" ", ""));
    private static string Decode(string data) => Encoding.Unicode.GetString(Bytes(data));
}

/// <summary>Helpers for MSI "Formatted" text.</summary>
public static class MsiText
{
    /// <summary>Makes text appear literally, so brackets and braces are not treated as properties.</summary>
    public static string Escape(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value) _ = c is '[' or ']' or '{' or '}' ? builder.Append("[\\").Append(c).Append(']') : builder.Append(c);
        return builder.ToString();
    }
}
