using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Msi;

/// <summary>Something a package does in a way that has no editor of its own, for example a driver installed by a command.</summary>
/// <param name="Section">The page it belongs to, for example "drivers".</param>
/// <param name="Table">The table that holds it, or null when a custom action does it.</param>
/// <param name="ActionId">The custom action that does it, or null when it is in a table.</param>
public sealed partial record RelatedContent(string Section, string? Table, string? ActionId, string Text)
{
    // Tables of Windows Installer itself and of the WiX extensions.
    private static readonly (string Section, string What, string[] Tables)[] Known =
    [
        ("associations", "file association|file associations", ["Extension"]), ("associations", "registered file type name|registered file type names", ["ProgId"]),
        ("com", "COM class|COM classes", ["Class"]), ("com", "type library|type libraries", ["TypeLib"]),
        ("permissions", "permission|permissions", ["LockPermissions", "SecureObjects", "Wix4SecureObject"]),
        ("accounts", "user account|user accounts", ["User", "Wix4User"]), ("accounts", "group|groups", ["Group", "Wix4Group"]),
        ("certificates", "certificate|certificates", ["Certificate", "Wix4Certificate"]), ("drivers", "driver|drivers", ["MsiDriverPackages"]), ("firewall", "firewall rule|firewall rules", ["WixFirewallException", "Wix4FirewallException", "Wix5FirewallException"]),
        ("shortcuts", "web shortcut|web shortcuts", ["WixInternetShortcut", "Wix4InternetShortcut"]), ("registry", "removal of registry keys|removals of registry keys", ["RemoveRegistry"]),
        ("files", "INI file change|INI file changes", ["IniFile"]), ("files", "copied or moved file|copied or moved files", ["DuplicateFile", "MoveFile"]), ("files", "XML file change|XML file changes", ["XmlFile", "XmlConfig", "Wix4XmlFile", "Wix4XmlConfig"])
    ];

    private static readonly (string Section, string What, Regex Pattern)[] Commands =
    [
        ("drivers", "drivers", Of(@"\bpnputil\b|\bdpinst(64|32|x64|x86)?(\.exe|\b)|\bdevcon\b[^\r\n]*\binstall\b")),
        ("certificates", "certificates", Of(@"\bcertutil\b[^\r\n]*[-/](addstore|importpfx)|\bcertmgr(\.exe)?\b[^\r\n]*[-/]add\b|\bImport-(Pfx)?Certificate\b")),
        ("tasks", "scheduled tasks", Of(@"\bschtasks\b[^\r\n]*/create\b|\b(Register-ScheduledTask|New-ScheduledTask)\b")),
        ("firewall", "firewall rules", Of(@"\badvfirewall\b[^\r\n]*\badd\b|\bfirewall\s+(add|set)\b|\bNew-NetFirewallRule\b")),
        ("accounts", "user accounts or groups", Of(@"\bnet1?(\.exe)?""?\s+(user|localgroup)\b[^\r\n]*/add\b|\b(New-LocalUser|New-LocalGroup|Add-LocalGroupMember)\b")),
        ("permissions", "permissions", Of(@"\bicacls\b|\bcacls\b|\bSet-Acl\b")),
        ("services", "services", Of(@"\bsc(\.exe)?""?\s+(create|config)\b|\bNew-Service\b")),
        ("environment", "environment variables", Of(@"\bsetx\b|SetEnvironmentVariable\b")),
        ("extensions", "browser extensions", Of(@"\\ExtensionSettings\b|\\ExtensionInstallForcelist\b")),
        ("links", "junctions or symlinks", Of(@"\bmklink\b|\bNew-Item\b[^\r\n]*\b(Junction|SymbolicLink)\b|\bjunction(64)?\.exe\b")),
        ("com", "COM libraries", Of(@"\bregsvr32\b|\bregasm\b|[/-]regserver\b")),
        ("registry", "registry values", Of(@"\breg(\.exe)?""?\s+(add|import)\b|\bregedit\b"))
    ];

    [GeneratedRegex(@"^SOFTWARE\\Policies\\(Google\\Chrome|Microsoft\\Edge)\\Extension(Settings|InstallForcelist)", RegexOptions.IgnoreCase)] private static partial Regex ExtensionPolicy();
    private static Regex Of(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The rows of other ways to do something that the model has as items of its own.</summary>
    internal static HashSet<string> Held(PackageProject model) => [.. model.AllCollections().SelectMany(c => c.Cast<PackageItem>()).SelectMany(i => i.Imported?.Rows ?? [])
        .Select(r => r.Table + '\t' + MsiRow.KeyOf(r.Columns.Index().Where(c => c.Item[0] == '*').Select(c => (object?)r.Values[c.Index])))];
    internal static string KeyOf(string table, MsiRow row) => table + '\t' + MsiRow.KeyOf(row.Keys);

    public static IReadOnlyList<RelatedContent> Find(MsiDatabase database, PackageProject model)
    {
        var found = new List<RelatedContent>();
        var held = Held(model);
        foreach (var table in database.GetTables().Order(StringComparer.Ordinal))
        {
            var (section, what, _) = Known.FirstOrDefault(k => k.Tables.Contains(table));
            // Every authoring tool has tables of its own. Their names usually say what they are for.
            if (section is null && !MsiSchema.Tables.ContainsKey(table) && !table.StartsWith('_') && !table.StartsWith("Msi", StringComparison.Ordinal))
                (section, what) = table switch
                {
                    _ when table.Contains("Firewall", StringComparison.OrdinalIgnoreCase) => ("firewall", "firewall setting|firewall settings"),
                    _ when table.Contains("ScheduledTask", StringComparison.OrdinalIgnoreCase) => ("tasks", "scheduled task|scheduled tasks"),
                    _ when table.Contains("Certificate", StringComparison.OrdinalIgnoreCase) => ("certificates", "certificate setting|certificate settings"),
                    _ when table.Contains("Driver", StringComparison.OrdinalIgnoreCase) => ("drivers", "driver setting|driver settings"),
                    _ => (null!, null!)
                };
            if (section is null) continue;
            var count = database.ReadTable(table).Count(r => !held.Contains(KeyOf(table, r)));
            if (count > 0) found.Add(new(section, table, null, $"{count} {what.Split('|')[count == 1 ? 0 : 1]} in the table {table}"));
        }
        if (model.Registry.Count(r => r.IsImported && ExtensionPolicy().IsMatch(r.Key)) is > 0 and var policies) found.Add(new("extensions", "Registry", null, $"{policies} registry {(policies == 1 ? "value installs a browser extension" : "values install browser extensions")}"));
        foreach (var action in model.CustomActions.Where(a => a.IsImported))
            foreach (var (section, what, pattern) in Commands)
                if (pattern.IsMatch(action.Target) || pattern.IsMatch(action.Source)) found.Add(new(section, null, action.Id, $"The custom action {action.Name} works with {what}"));
        return found;
    }
}
