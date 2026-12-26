using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Writes permissions in the text form Windows Installer expects, and reads the ones it wrote.</summary>
public static partial class Sddl
{
    /// <summary>Groups that exist on every computer, with names that do not depend on the Windows language.</summary>
    public static readonly IReadOnlyList<(string Alias, string Name)> WellKnown =
    [
        ("BU", "Users"), ("AU", "Authenticated Users"), ("WD", "Everyone"), ("BA", "Administrators"), ("SY", "SYSTEM"), ("LS", "Local Service"), ("NS", "Network Service"), ("CO", "Creator Owner"), ("IU", "Signed-in users"), ("AC", "All app packages")
    ];

    // What Windows gives a service. Services inherit nothing, so leaving these out would lock everybody out.
    private const string ServiceDefaults = "(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)";

    public static string AccountName(string account) => WellKnown.FirstOrDefault(w => w.Alias == account).Name ?? account;

    private static string Rights(PermissionTarget target, PermissionLevel level) => target switch
    {
        PermissionTarget.RegistryKey => level switch { PermissionLevel.FullControl => "KA", PermissionLevel.Modify => "0x3001f", PermissionLevel.Write => "KW", _ => "KR" },
        // Modify starts, stops and configures; read and run starts and stops.
        PermissionTarget.Service => level switch { PermissionLevel.FullControl => "0xf01ff", PermissionLevel.Modify => "0x201ff", PermissionLevel.ReadAndRun => "0x201fd", PermissionLevel.Write => "0x20002", _ => "0x2008d" },
        _ => level switch { PermissionLevel.FullControl => "FA", PermissionLevel.Modify => "0x1301bf", PermissionLevel.ReadAndRun => "0x1200a9", PermissionLevel.Read => "FR", _ => "FW" }
    };

    /// <summary>The levels that mean something for a kind of object.</summary>
    public static IReadOnlyList<PermissionLevel> Levels(PermissionTarget target) => target switch
    {
        PermissionTarget.RegistryKey => [PermissionLevel.FullControl, PermissionLevel.Modify, PermissionLevel.Read],
        PermissionTarget.Service => [PermissionLevel.FullControl, PermissionLevel.Modify, PermissionLevel.ReadAndRun, PermissionLevel.Read],
        _ => Enum.GetValues<PermissionLevel>()
    };

    public static string Build(PermissionItem item, IEnumerable<PermissionEntry> entries)
    {
        if (item.CustomSddl.Length > 0) return item.CustomSddl;
        var list = entries.Where(e => e.Account.Length > 0).ToList();
        string Ace(PermissionEntry e) => Sddl.Ace(item.Target, e, WellKnown.Any(w => w.Alias == e.Account) ? e.Account : $"<{e.Account}>");
        // Windows expects denials first.
        var text = string.Concat(list.OrderByDescending(e => e.Deny).Select(Ace));
        if (item.Target == PermissionTarget.Service) return "D:" + text + ServiceDefaults;
        if (item.KeepInherited) return "D:AI" + text;
        // Setup itself, repairs and uninstall need these two.
        foreach (var account in new[] { "SY", "BA" })
            if (!list.Any(e => e.Account == account)) text += Ace(new() { Account = account, Level = PermissionLevel.FullControl });
        return "D:PAI" + text;
    }

    /// <summary>One entry of a security descriptor.</summary>
    public static string Ace(PermissionTarget target, PermissionEntry entry, string account) =>
        $"({(entry.Deny ? "D" : "A")};{target switch { PermissionTarget.Folder => "OICI", PermissionTarget.RegistryKey => "CI", _ => "" }};{Rights(target, entry.Level)};;;{account})";

    /// <summary>Fills an item from a security descriptor. One that this class would not write itself is kept as it is.</summary>
    public static IReadOnlyList<PermissionEntry> Read(PermissionItem item, string sddl)
    {
        var entries = new List<PermissionEntry>();
        item.KeepInherited = !sddl.StartsWith("D:P", StringComparison.Ordinal);
        var body = item.Target == PermissionTarget.Service && sddl.EndsWith(ServiceDefaults, StringComparison.Ordinal) ? sddl[..^ServiceDefaults.Length] : sddl;
        foreach (Match m in AcePattern().Matches(body))
        {
            var level = Levels(item.Target).Cast<PermissionLevel?>().FirstOrDefault(l => Rights(item.Target, l!.Value).Equals(m.Groups["rights"].Value, StringComparison.OrdinalIgnoreCase));
            if (level is null) break;
            entries.Add(new() { Id = $"{item.Id}_{entries.Count + 1}", PermissionId = item.Id, Account = m.Groups["account"].Value.Trim('<', '>'), Level = level.Value, Deny = m.Groups["type"].Value == "D" });
        }
        item.CustomSddl = "";
        if (Build(item, entries) == sddl) return entries;
        item.CustomSddl = sddl;
        return [];
    }

    [GeneratedRegex(@"\((?<type>[AD]);[A-Z]*;(?<rights>\w+);;;(?<account><[^>]+>|\w+)\)")]
    private static partial Regex AcePattern();
}
