using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

/// <summary>Converts between the project model and the compact notations used in MSI tables.</summary>
internal static class MsiEncoding
{
    // ---- Registry values: #123 is a DWORD, #x0A binary, #%text expandable, [~] separates multi-strings. A lone string
    //      needs [~] on both sides to replace, rather than extend, what is already there. --------------------------------

    public static string? EncodeRegistry(RegistryItem item)
    {
        if (item.RawValue is not null) return item.RawValue;
        return item.Type switch
        {
            RegistryValueType.ExpandString => "#%" + item.Value,
            RegistryValueType.DWord => "#" + (ProjectValidator.TryParseDword(item.Value, out var number) ? unchecked((int)number).ToString() : item.Value),
            RegistryValueType.Binary => "#x" + item.Value.Replace(" ", "").Replace(",", "").Replace("-", ""),
            RegistryValueType.MultiString => string.Join("[~]", item.Value.ReplaceLineEndings("\n").Split('\n')) is var joined && joined.Contains("[~]") ? joined : "[~]" + joined + "[~]",
            _ => item.Value.StartsWith('#') ? "#" + item.Value : item.Value.Length == 0 ? null : item.Value
        };
    }

    public static void DecodeRegistry(RegistryItem item, string? raw)
    {
        raw ??= "";
        if (raw.StartsWith("#%")) (item.Type, item.Value) = (RegistryValueType.ExpandString, raw[2..]);
        else if (raw.StartsWith("#x")) (item.Type, item.Value) = (RegistryValueType.Binary, raw[2..]);
        else if (raw.StartsWith("##")) item.Value = raw[1..];
        else if (raw.StartsWith('#')) (item.Type, item.Value) = (RegistryValueType.DWord, raw[1..]);
        else if (raw.Contains("[~]"))
        {
            item.Type = RegistryValueType.MultiString;
            var body = raw.StartsWith("[~]") ? raw[3..] : raw;
            if (body.EndsWith("[~]")) body = body[..^3];
            item.Value = body.Replace("[~]", "\n");
        }
        else item.Value = raw;
        // Keep forms such as "append to the existing list" exactly as they are until the user edits them.
        if (EncodeRegistry(item) != (raw.Length == 0 ? null : raw)) item.RawValue = raw;
    }

    // ---- Environment variables: = set, - remove on uninstall, ! remove on install, * system. ----------------------

    public static (string Name, string? Value) EncodeEnvironment(EnvironmentItem item)
    {
        var prefix = item.ImportedPrefix ?? (item.Action == EnvironmentAction.Remove ? "!" : item.KeepOnUninstall ? "=" : "=-") + (item.IsSystem ? "*" : "");
        return (prefix + item.Name, item.Action switch
        {
            EnvironmentAction.Append => "[~];" + item.Value,
            EnvironmentAction.Prepend => item.Value + ";[~]",
            _ => item.Value.Length == 0 ? null : item.Value
        });
    }

    public static EnvironmentItem DecodeEnvironment(string name, string? value)
    {
        var start = name.TakeWhile(c => c is '=' or '+' or '-' or '!' or '*').Count();
        var prefix = name[..start];
        value ??= "";
        var item = new EnvironmentItem
        {
            Name = name[start..], IsSystem = prefix.Contains('*'), KeepOnUninstall = !prefix.Contains('-') && !prefix.Contains('!'),
            Action = prefix.Contains('!') ? EnvironmentAction.Remove : value.StartsWith("[~]") ? EnvironmentAction.Append : value.EndsWith("[~]") ? EnvironmentAction.Prepend : EnvironmentAction.Set
        };
        item.Value = item.Action switch
        {
            EnvironmentAction.Append when value.StartsWith("[~];") => value[4..],
            EnvironmentAction.Prepend when value.EndsWith(";[~]") => value[..^4],
            _ => value
        };
        // A separator other than ';' cannot be expressed, so show the raw text as a plain value.
        if (item.Action is EnvironmentAction.Append or EnvironmentAction.Prepend && item.Value.Contains("[~]")) item.Action = EnvironmentAction.Set;
        item.ImportedPrefix = prefix;
        return item;
    }

    // ---- Custom action types ---------------------------------------------------------------------------------------

    private const int Continue = 0x40, Async = 0x80, Rollback = 0x100, Commit = 0x200, InScript = 0x400, NoImpersonate = 0x800, HideTarget = 0x2000;

    public static int BaseType(CustomActionKind kind) => kind switch
    {
        CustomActionKind.CallEmbeddedDll => 1, CustomActionKind.RunEmbeddedExe => 2, CustomActionKind.RunInstalledFile => 18,
        CustomActionKind.ShowError => 19, CustomActionKind.SetDirectory => 35, CustomActionKind.SetProperty => 51, _ => 34
    };

    public static int EncodeType(CustomActionItem item)
    {
        if (item.Kind == CustomActionKind.Other) return item.RawType ?? 0;
        var type = BaseType(item.Kind);
        if (item.HideFromLog) type |= HideTarget;
        if (item.Kind is CustomActionKind.SetProperty or CustomActionKind.SetDirectory or CustomActionKind.ShowError) return type | (item.RawType & ~0x203F ?? 0);
        if (item.IgnoreExitCode) type |= Continue;
        if (item.DoNotWait) type |= Async;
        if (item.Timing != CustomActionTiming.Immediate)
        {
            type |= InScript | item.Timing switch { CustomActionTiming.Rollback => Rollback, CustomActionTiming.Commit => Commit, _ => 0 };
            if (item.RunAsSystem) type |= NoImpersonate;
        }
        // Bits without an editor (64-bit script, terminal server, run-once options) survive a round trip.
        var known = 0x3F | HideTarget | Continue | Async | InScript | NoImpersonate | ((item.RawType & InScript) != 0 || item.Timing != CustomActionTiming.Immediate ? Rollback | Commit : 0);
        return type | (item.RawType & ~known ?? 0);
    }

    public static void DecodeType(CustomActionItem item, int type)
    {
        item.RawType = type;
        item.Kind = (type & 0x3F) switch
        {
            1 => CustomActionKind.CallEmbeddedDll, 2 => CustomActionKind.RunEmbeddedExe, 18 => CustomActionKind.RunInstalledFile,
            19 => CustomActionKind.ShowError, 34 => CustomActionKind.RunCommand, 35 => CustomActionKind.SetDirectory, 51 => CustomActionKind.SetProperty,
            _ => CustomActionKind.Other
        };
        item.IgnoreExitCode = (type & Continue) != 0;
        item.DoNotWait = (type & Async) != 0;
        item.HideFromLog = (type & HideTarget) != 0;
        item.RunAsSystem = (type & NoImpersonate) != 0;
        item.Timing = (type & InScript) == 0 ? CustomActionTiming.Immediate : (type & Rollback) != 0 ? CustomActionTiming.Rollback : (type & Commit) != 0 ? CustomActionTiming.Commit : CustomActionTiming.Deferred;
        if (EncodeType(item) != type) item.Kind = CustomActionKind.Other;
    }

    /// <summary>Tells the user what a type without its own editor does.</summary>
    public static string DescribeType(int type) => (type & 0x3F) switch
    {
        5 or 21 or 37 or 53 => "JScript", 6 or 22 or 38 or 54 => "VBScript", 7 or 23 or 39 => "Nested installation (obsolete)",
        17 => "DLL installed with the product", 50 => "Program from a property", _ => "Windows Installer action"
    };
}
