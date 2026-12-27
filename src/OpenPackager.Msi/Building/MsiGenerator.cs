using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

public sealed record FilePayload(string FileId, string SourcePath);

public sealed record SequenceRow(string Action, string? Condition, int Number);

/// <summary>Context for generating rows into an MSI that already exists.</summary>
public sealed record ExistingPackage(IReadOnlyDictionary<string, IReadOnlyList<SequenceRow>> Sequences, int LastFileSequence, int NextDiskId, string CabinetName, Func<string?> Icon, Func<string, string?> Picture);

/// <summary>
/// Turns a resolved project into MSI table rows. For an existing MSI the same code runs on the model before and after
/// editing, and only the difference is written, so anything the model does not describe is left alone.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class MsiGenerator
{
    private const string PowerShellPath = "\"[WindowsFolder]System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -NonInteractive -ExecutionPolicy Bypass";

    private readonly PackageProject project;
    private readonly ExistingPackage? existing;
    private readonly ShortNames shortNames = new();
    private readonly SequenceBuilder execute = new(), ui = new();
    private readonly HashSet<string> secure = new(StringComparer.Ordinal), hidden = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileItem> files;
    private readonly string scope;
    private string? installAnchor;

    public RowSet Rows { get; } = new();
    public List<FilePayload> Payloads { get; } = [];
    public List<Diagnostic> Diagnostics { get; } = [];

    private MsiGenerator(PackageProject project, ExistingPackage? existing)
    {
        this.project = project;
        this.existing = existing;
        files = project.Files.ToDictionary(f => f.Id);
        scope = project.Msi.UpgradeCode.Length > 0 ? project.Msi.UpgradeCode : project.Msi.ProductCode;
    }

    public static MsiGenerator Generate(PackageProject project, ExistingPackage? existing = null)
    {
        var generator = new MsiGenerator(project, existing);
        generator.Run();
        return generator;
    }

    private int BitnessFlag => project.Product.Architecture == PackageArchitecture.X86 ? 0 : 0x100;
    private string DefaultFeature => project.Features.FirstOrDefault()?.Id ?? throw new BuildException("The package has no features.");

    /// <summary>One package for everyone or for one person, as whoever installs it decides.</summary>
    private bool IsDual => project.Msi.Scope == InstallScope.Choice;

    private void Run()
    {
        PrepareSequences();
        WriteDirectories();
        WriteFeatures();
        WriteFiles();
        WriteLinks();
        WriteComLibraries();
        WriteRegistry();
        WriteShortcuts();
        WriteEnvironment();
        // Accounts come first so that services and tasks can use them.
        WriteAccounts();
        WriteCertificates();
        WriteDrivers();
        WriteServices();
        WriteTasks();
        WriteFirewallRules();
        WriteFonts();
        WriteBrowserExtensions();
        WriteAssociations();
        WriteEmptyFolders();
        WritePermissions();
        WriteConditions();
        WriteCustomActions();
        WriteClosing();
        WriteWarning();
        if (existing is null)
        {
            WriteUpgrades();
            if (project.Msi.Ui == InstallerUi.Wizard) WizardUi.Write(Rows, project, ui);
            if (IsDual) WriteScopeChoice();
        }
        if (IsDual) LimitToEveryone();
        WriteProperties();
        WriteSequence("InstallExecuteSequence", execute);
        WriteSequence("InstallUISequence", ui);
    }

    // ---- Sequences -------------------------------------------------------------------------------------------------

    // The older version is removed inside the transaction, so that it comes back when the new one cannot be installed.
    private static readonly (string Action, int Number, string? Condition)[] StandardExecute =
    [
        ("FindRelatedProducts", 25, null), ("AppSearch", 50, null), ("LaunchConditions", 100, null), ("ValidateProductID", 700, null),
        ("CostInitialize", 800, null), ("FileCost", 900, null), ("CostFinalize", 1000, null), ("MigrateFeatureStates", 1200, null),
        ("InstallValidate", 1400, null), ("InstallInitialize", 1500, null), ("RemoveExistingProducts", 1510, null), ("ProcessComponents", 1600, null),
        ("UnpublishFeatures", 1800, null), ("StopServices", 1900, "VersionNT"), ("DeleteServices", 2000, "VersionNT"), ("SelfUnregModules", 2200, null), ("UnregisterFonts", 2500, null), ("RemoveRegistryValues", 2600, null),
        ("RemoveShortcuts", 3200, null), ("RemoveEnvironmentStrings", 3300, null), ("RemoveFiles", 3500, null), ("RemoveFolders", 3600, null),
        ("CreateFolders", 3700, null), ("InstallFiles", 4000, null), ("CreateShortcuts", 4500, null), ("WriteRegistryValues", 5000, null),
        ("WriteEnvironmentStrings", 5200, null), ("RegisterFonts", 5300, null), ("SelfRegModules", 5600, null), ("InstallServices", 5800, "VersionNT"), ("MsiConfigureServices", 5850, "VersionMsi >= \"5.00\""),
        ("StartServices", 5900, "VersionNT"), ("RegisterUser", 6000, null), ("RegisterProduct", 6100, null), ("PublishFeatures", 6300, null),
        ("PublishProduct", 6400, null), ("InstallFinalize", 6600, null)
    ];

    private static readonly (string Action, int Number, string? Condition)[] StandardUi =
    [
        ("FindRelatedProducts", 25, null), ("AppSearch", 50, null), ("LaunchConditions", 100, null), ("ValidateProductID", 700, null),
        ("CostInitialize", 800, null), ("FileCost", 900, null), ("CostFinalize", 1000, null), ("MigrateFeatureStates", 1200, null), ("ExecuteAction", 1300, null)
    ];

    private void PrepareSequences()
    {
        if (existing is not null)
        {
            var imported = project.CustomActions.Where(a => a.IsImported).ToDictionary(a => a.Name);
            Fill(execute, "InstallExecuteSequence", a => a.ExecuteNumber);
            Fill(ui, "InstallUISequence", a => a.UiNumber);
            void Fill(SequenceBuilder builder, string table, Func<CustomActionItem, int?> number)
            {
                foreach (var row in existing.Sequences.GetValueOrDefault(table) ?? [])
                    // Custom actions are placed by WriteCustomActions, except the ones the model no longer has.
                    if (!existing.Sequences["CustomActions"].Any(c => c.Action == row.Action)) builder.AddFixed(row.Action, row.Condition, row.Number);
                foreach (var action in imported.Values.Where(a => a.Placement == a.ImportedPlacement))
                    if (number(action) is { } value) builder.AddFixed(action.Name, action.Condition, value);
            }
            foreach (var item in project.FirewallRules.Cast<PackageItem>().Concat(project.ScheduledTasks).Where(i => i.Imported?.IsUnchanged(i) == true))
                foreach (var row in item.Imported!.Rows.Where(r => r.Table == "InstallExecuteSequence")) execute.AddFixed(row["Action"]!, row["Condition"], int.Parse(row["Sequence"]!));
            return;
        }
        foreach (var (action, number, condition) in StandardExecute) execute.AddFixed(action, condition, number);
        foreach (var (action, number, condition) in StandardUi) ui.AddFixed(action, condition, number);
        foreach (var (table, actions) in new (string, (string, int)[])[]
        {
            ("AdminExecuteSequence", [("CostInitialize", 800), ("FileCost", 900), ("CostFinalize", 1000), ("InstallValidate", 1400), ("InstallInitialize", 1500), ("InstallAdminPackage", 3900), ("InstallFiles", 4000), ("InstallFinalize", 6600)]),
            ("AdminUISequence", [("CostInitialize", 800), ("FileCost", 900), ("CostFinalize", 1000), ("ExecuteAction", 1300)]),
            ("AdvtExecuteSequence", [("CostInitialize", 800), ("CostFinalize", 1000), ("InstallValidate", 1400), ("InstallInitialize", 1500), ("CreateShortcuts", 4500), ("PublishFeatures", 6300), ("PublishProduct", 6400), ("InstallFinalize", 6600)])
        })
            foreach (var (action, number) in actions) Rows.Set(table, action, null, number);
    }

    private void WriteSequence(string table, SequenceBuilder builder)
    {
        foreach (var (action, condition, number) in builder.Build()) Rows.Set(table, action, condition, number);
    }

    private void EnsureStandardAction(string action)
    {
        // Vendor packages often leave out actions they do not need. Add them when an edit starts to need them.
        if (existing is null || execute.Actions.Contains(action)) return;
        var (_, number, condition) = StandardExecute.First(a => a.Action == action);
        execute.AddFixed(action, condition, number);
    }

    // ---- Folders and features ----------------------------------------------------------------------------------------

    private void WriteDirectories()
    {
        if (project.Directories.All(d => d.Id != DirectoryExtensions.Root)) Rows.Set("Directory", DirectoryExtensions.Root, null, "SourceDir");
        foreach (var d in project.Directories)
        {
            // Windows cannot install into a second top folder, which is what a project written by hand easily gets.
            var parent = string.IsNullOrEmpty(d.ParentId) ? existing is null && d.Id != DirectoryExtensions.Root ? DirectoryExtensions.Root : null : d.ParentId;
            var name = parent is null || d.Name is "." or "SourceDir" || d.Id == d.ParentId ? d.Name : shortNames.Format("D|" + parent, d.Name);
            Rows.Set("Directory", d.Id, parent, name.Length == 0 ? "." : name);
        }
    }

    private void WriteFeatures()
    {
        var display = 1;
        foreach (var f in project.Features)
        {
            var level = f.Level is { } original && f.ImportedDefault == f.InstallByDefault ? original : f.InstallByDefault || f.Required ? 1 : 1000;
            var directory = f.ConfigurableDirectory ?? (existing is null && project.Directories.Any(d => d.Id == PackageProject.InstallDirId) ? PackageProject.InstallDirId : null);
            Rows.Set("Feature", f.Id, string.IsNullOrEmpty(f.ParentId) ? null : f.ParentId, f.Title, f.Description, f.Display ?? (existing is null ? display : null), level, directory, f.ExtraAttributes | (f.Required ? 0x10 : 0));
            display += 2;
        }
    }

    /// <summary>Adds a component for an item, or returns the one the item already belongs to.</summary>
    private string Component(PackageItem item, string prefix, string directory, string? keyPath, int attributes, string identity)
    {
        if (item.ComponentId is { } owner) return owner;
        var id = Names.MsiIdentifier(prefix + item.Id);
        Rows.Set("Component", id, Names.StableGuid(scope, identity), directory, attributes | BitnessFlag, null, keyPath);
        Rows.Set("FeatureComponents", item.FeatureId.Length > 0 ? item.FeatureId : DefaultFeature, id);
        return id;
    }

    // ---- Files ---------------------------------------------------------------------------------------------------------

    /// <summary>Stands in for a file's real version so that Windows Installer considers it newer than whatever is installed. There is no setting for single files.</summary>
    internal const string HighestVersion = "65535.65535.65535.65535";

    private void WriteFiles()
    {
        var sequence = existing?.LastFileSequence ?? 0;
        foreach (var f in project.Files.OrderBy(f => f.DirectoryId, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var directory = f.DirectoryId;
            var component = Component(f, "c_", directory, f.Id, (f.KeepOnUninstall || f.NeverOverwrite ? 0x10 : 0) | (f.NeverOverwrite ? 0x80 : 0), project.GetDisplayPath(directory) + "\\" + f.Name);
            if (f is { NeverOverwrite: true, KeepOnUninstall: false, ComponentId: null }) RemoveOnlyWhenUninstalling(f);
            var attributes = f.ExtraAttributes | (f.ReadOnly ? 1 : 0) | (f.Hidden ? 2 : 0) | (f.Vital ? 0x200 : 0);
            var name = shortNames.Format("F|" + directory, f.Name);
            if (f.SourcePath.Length == 0)
            {
                Rows.Set("File", f.Id, component, name, (int)f.Size, f.AlwaysOverwrite ? HighestVersion : f.Version, f.Language, attributes, f.Sequence);
                continue;
            }
            var facts = FileFacts.Read(f.SourcePath);
            if (facts.Size > int.MaxValue) throw new BuildException($"'{f.Name}' is larger than 2 GB, which MSI does not support.");
            // The new data is compressed regardless of how the original file was stored.
            Rows.Set("File", f.Id, component, name, (int)facts.Size, f.AlwaysOverwrite ? HighestVersion : facts.Version, facts.Language, (attributes & ~0x2000) | 0, ++sequence);
            if (facts.Hash is { } hash && !f.AlwaysOverwrite) Rows.Set("MsiFileHash", f.Id, 0, hash[0], hash[1], hash[2], hash[3]);
            Payloads.Add(new(f.Id, f.SourcePath));
        }
        if (Payloads.Count > 0) EnsureStandardAction("InstallFiles");
    }

    internal const string UninstallFolderPrefix = "UninstallFolder_";

    /// <summary>
    /// An upgrade decides that a file which is never replaced is already there, and only then removes the old version together with that file.
    /// So the file is permanent, and a row of its own removes it. That row does nothing without its folder, which is only filled in when the user uninstalls.
    /// </summary>
    private void RemoveOnlyWhenUninstalling(FileItem f)
    {
        var folder = Names.MsiIdentifier(UninstallFolderPrefix + f.Id);
        var component = Names.MsiIdentifier("cu_" + f.Id);
        Rows.Set("Component", component, Names.StableGuid(scope, "uninstall:" + project.GetDisplayPath(f.DirectoryId) + "\\" + f.Name), f.DirectoryId, BitnessFlag, null, null);
        Rows.Set("FeatureComponents", f.FeatureId.Length > 0 ? f.FeatureId : DefaultFeature, component);
        Rows.Set("RemoveFile", Names.MsiIdentifier("rmu_" + f.Id), component, shortNames.Format("F|" + f.DirectoryId, f.Name), folder, 2);
        Rows.Set("CustomAction", folder, 51, folder, $"[{f.DirectoryId}]");
        EnsureStandardAction("RemoveFiles");
        execute.Add(folder, "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE", "CostFinalize");
    }

    private void WriteEmptyFolders()
    {
        foreach (var d in project.Directories.Where(d => d.CreateIfEmpty && !d.IsImported))
        {
            var component = Component(d, "cd_", d.Id, null, 0, project.GetDisplayPath(d.Id) + "\\");
            Rows.Set("CreateFolder", d.Id, component);
            EnsureStandardAction("CreateFolders"); EnsureStandardAction("RemoveFolders");
        }
    }

    private void WritePermissions()
    {
        foreach (var p in project.Permissions)
        {
            if (p is { Target: PermissionTarget.Folder, IsImported: false } && project.Directories.Any(d => d.Id == p.TargetId))
            {
                // The folder is created first, so files installed later inherit from it.
                Rows.Set("CreateFolder", p.TargetId, Component(p, "cp_", p.TargetId, null, 0, $"perm:{project.GetDisplayPath(p.TargetId)}\\"));
                EnsureStandardAction("CreateFolders"); EnsureStandardAction("RemoveFolders");
            }
            // Windows Installer's own table replaces every permission an object has, including those of administrators, whatever the
            // text says about inheriting. So it only serves for limiting access. It also looks accounts up before it changes anything,
            // and only by their literal name. Everything else is granted once the object and the accounts are in place.
            var entries = project.PermissionEntries.Where(e => e.PermissionId == p.Id).ToList();
            var late = p.IsImported || p.CustomSddl.Length > 0 ? [] : entries.Where(e => p.KeepInherited && p.Target != PermissionTarget.Service || e.Account.Contains('[') || project.Groups.Any(g => g.Name.Equals(e.Account, StringComparison.OrdinalIgnoreCase)) || project.Users.Any(u => u.Name.Equals(e.Account, StringComparison.OrdinalIgnoreCase))).ToList();
            var number = 0;
            foreach (var account in late.GroupBy(e => e.Account).OrderBy(g => g.Any(e => e.Deny))) GrantLater(p, $"perm_{p.Id}_{++number}", account.Key, [.. account]);
            if (late.Count == entries.Count && !p.IsImported && p.CustomSddl.Length == 0 && (p.KeepInherited || p.Target == PermissionTarget.Service)) continue;
            var table = p.Target switch { PermissionTarget.Folder => "CreateFolder", PermissionTarget.File => "File", PermissionTarget.RegistryKey => "Registry", _ => "ServiceInstall" };
            Rows.Set("MsiLockPermissionsEx", Names.MsiIdentifier(p.IsImported ? p.Id : "perm_" + p.Id), p.TargetId, table, Sddl.Build(p, entries.Except(late)), p.Condition.Length > 0 ? p.Condition : null);
        }
    }

    private void GrantLater(PermissionItem item, string id, string account, IReadOnlyList<PermissionEntry> entries)
    {
        var aces = string.Concat(entries.OrderByDescending(e => e.Deny).Select(e => Sddl.Ace(item.Target, e, "@")));
        var service = project.Services.FirstOrDefault(s => s.Id == item.TargetId)?.Name ?? "";
        var registry = project.Registry.FirstOrDefault(r => r.Id == item.TargetId);
        var (path, anchor) = item.Target switch
        {
            PermissionTarget.Folder => ($"[{item.TargetId}]", "InstallFiles"), PermissionTarget.File => ($"[#{item.TargetId}]", "InstallFiles"), PermissionTarget.Service => (service, "InstallServices"),
            _ => (registry?.Key ?? "", "WriteRegistryValues")
        };
        // New entries go in front of the others. On a repair they are already there.
        var start = "$ErrorActionPreference='Stop'; $sid = " + (Sddl.WellKnown.Any(w => w.Alias == account) || account.StartsWith("S-1-", StringComparison.Ordinal)
            ? "(New-Object Security.Principal.SecurityIdentifier <1>).Value; " : "(New-Object Security.Principal.NTAccount <1>).Translate([Security.Principal.SecurityIdentifier]).Value; ");
        const string insert = " if ($s -notmatch ('\\((A|D);(?!\\w*ID)\\w*;[^;]*;;;' + $sid + '\\)')) { $s = $s -replace '^(D:[A-Z]*)', ('$1' + <2>.Replace('@', $sid)); ";
        // Get-Acl and Set-Acl are not dependable for registry keys in Windows PowerShell.
        var root = registry?.Root switch { RegistryRoot.ClassesRoot => "ClassesRoot", RegistryRoot.CurrentUser => "CurrentUser", RegistryRoot.Users => "Users", _ => "LocalMachine" };
        var script = item.Target == PermissionTarget.RegistryKey
            ? start + $"$k = [Microsoft.Win32.Registry]::{root}.OpenSubKey(<0>, [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, [Security.AccessControl.RegistryRights]'ReadPermissions,ChangePermissions'); "
                + "$a = $k.GetAccessControl('Access'); $s = $a.GetSecurityDescriptorSddlForm('Access');" + insert + "$a.SetSecurityDescriptorSddlForm($s, 'Access'); $k.SetAccessControl($a) }"
            : item.Target == PermissionTarget.Service
            ? start + "$s = (sc.exe sdshow <0> | Where-Object { $_ -like 'D:*' });" + insert + "sc.exe sdset <0> $s; exit $LASTEXITCODE }"
            : start + "$a = Get-Acl -LiteralPath <0>; $s = $a.GetSecurityDescriptorSddlForm('Access');" + insert + "$a.SetSecurityDescriptorSddlForm($s, 'Access'); Set-Acl -LiteralPath <0> -AclObject $a }";
        EnsureStandardAction(anchor);
        AddCommand(id, PowerShell(script, path, account, aces), "NOT REMOVE~=\"ALL\"" + (item.Condition.Length > 0 ? $" AND ({item.Condition})" : ""), anchor);
    }

    // ---- Registry, shortcuts, environment -------------------------------------------------------------------------------

    private static int RootNumber(RegistryRoot root) => root switch { RegistryRoot.ClassesRoot => 0, RegistryRoot.CurrentUser => 1, RegistryRoot.LocalMachine => 2, RegistryRoot.Users => 3, _ => -1 };

    private void WriteRegistry()
    {
        foreach (var r in project.Registry)
        {
            var component = Component(r, "c_", RegistryDirectory(), r.Id, 4 | (r.KeepOnUninstall ? 0x10 : 0), $"reg:{r.Root}\\{r.Key}\\{r.Name}");
            Rows.Set("Registry", r.Id, RootNumber(r.Root), r.Key, r.KeyAction ?? r.Name, r.KeyAction is null ? MsiEncoding.EncodeRegistry(r) : null, component);
        }
        if (project.Registry.Any(r => !r.IsImported)) { EnsureStandardAction("WriteRegistryValues"); EnsureStandardAction("RemoveRegistryValues"); }
        RemoveEmptyKeys();
    }

    /// <summary>Windows Installer removes a key with its last value, but never one that was made without values.</summary>
    private void RemoveEmptyKeys()
    {
        var isPerUser = project.Msi.Scope == InstallScope.PerUser;
        // Where these go is only known during the installation, so there is a command for either place. LimitToEveryone keeps them apart.
        IEnumerable<RegistryRoot> Places(RegistryItem r) => r.Root != RegistryRoot.MachineOrUser ? [r.Root] : IsDual ? [RegistryRoot.CurrentUser, RegistryRoot.LocalMachine] : [isPerUser ? RegistryRoot.CurrentUser : RegistryRoot.LocalMachine];
        foreach (var group in project.Registry.Where(r => r.KeyAction == "+" && !r.KeepOnUninstall && !r.IsImported).Concat(comKeys).SelectMany(r => Places(r).Select(p => (r.Key, Root: p))).GroupBy(r => r.Root))
        {
            // A command has a limited length.
            var (keys, length, number) = (new List<string>(), 0, 0);
            foreach (var key in group.Select(r => r.Key.Trim('\\')).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(k => k.Length))
            {
                if (length + key.Length > 3000) Flush();
                keys.Add(key);
                length += key.Length + 1;
            }
            Flush();
            void Flush()
            {
                if (keys.Count == 0) return;
                string[] arguments = [group.Key.ToString(), BitnessFlag == 0 ? "Registry32" : "Registry64", string.Join('|', keys), group.Key == RegistryRoot.LocalMachine || group.Key == RegistryRoot.CurrentUser ? "\\\\" : "."];
                const string open = "$b = [Microsoft.Win32.RegistryKey]::OpenBaseKey(<0>, <1>); foreach ($p in <2>.Split('|')) { ";
                // Keys above it that are empty now go too, as they do with values, but never the first level.
                AddRemoveCommand($"emptykeys_{group.Key}_{++number}", PowerShell(open + "while ($p -match <3>) { $k = $b.OpenSubKey($p); if ($k) { $n = $k.ValueCount + $k.SubKeyCount; $k.Close(); if ($n) { break }; $b.DeleteSubKey($p, $false) }; $p = $p -replace '\\\\?[^\\\\]*$', '' } }", arguments),
                    "REMOVE=\"ALL\"", PowerShell(open + "[void]$b.CreateSubKey($p) }", arguments), asUser: group.Key == RegistryRoot.CurrentUser);
                keys.Clear();
                length = 0;
            }
        }
    }

    private string RegistryDirectory() => project.Directories.Any(d => d.Id == PackageProject.InstallDirId) ? PackageProject.InstallDirId : DirectoryExtensions.Root;

    /// <summary>Per-user locations need a per-user registry value as key path so repairs work for every user.</summary>
    private string UserProfileComponent(PackageItem item, string directory, string identity)
    {
        if (item.ComponentId is { } owner) return owner;
        var key = Names.MsiIdentifier("reg_" + item.Id);
        var component = Component(item, "c_", directory, key, 4, identity);
        Rows.Set("Registry", key, 1, $"Software\\{MsiText.Escape(project.Product.Manufacturer)}\\{MsiText.Escape(project.Product.Name)}", item.Id, "#1", component);
        return component;
    }

    internal const string ShortcutTargetPrefix = "ShortcutTarget_";

    private void WriteShortcuts()
    {
        foreach (var s in project.Shortcuts)
        {
            if (Keep(s)) continue;
            var component = UserProfileComponent(s, s.DirectoryId, "lnk:" + project.GetDisplayPath(s.DirectoryId) + "\\" + s.Name);
            var icon = s.ImportedIcon;
            var target = s.ImportedTarget ?? (s.TargetFileId.Length > 0 ? $"[#{s.TargetFileId}]" : s.CustomTarget);
            if (s.ImportedTarget is null && !target.StartsWith('['))
            {
                // Windows Installer takes a target without brackets for the name of a feature.
                // A property is not filled in itself, so what follows from the first [Property] on stands behind it.
                var literal = PropertyReference().Matches(target).FirstOrDefault(m => IsReference(m.Value))?.Index ?? target.Length;
                Rows.Set("Property", ShortcutTargetPrefix + s.Id, target[..literal]);
                target = $"[{ShortcutTargetPrefix}{s.Id}]{target[literal..]}";
            }
            if (s.IconPath.Length > 0) icon = AddIcon(s.Id, s.IconPath);
            Rows.Set("Shortcut", s.Id, s.DirectoryId, shortNames.Format("L|" + s.DirectoryId, s.Name), component,
                target, s.Arguments, s.Description, s.Hotkey, icon, s.IconIndex ?? (s.IconPath.Length > 0 ? 0 : null), s.ShowCommand, s.WorkingDirectoryId);
            if (s is { IsImported: true, Imported: null }) continue;
            foreach (var d in project.GetDirectoryChain(s.DirectoryId).Where(d => WellKnownFolders.Find(d.Id) is null && !d.IsImported && d.Id != DirectoryExtensions.Root))
                Rows.Set("RemoveFile", Names.MsiIdentifier("rm_" + d.Id + "_" + s.Id), component, null, d.Id, 2);
            foreach (var action in (string[])["CreateShortcuts", "RemoveShortcuts", "WriteRegistryValues", "RemoveRegistryValues", "RemoveFiles"]) EnsureStandardAction(action);
        }
    }

    private string AddIcon(string id, string path)
    {
        var name = Names.MsiIdentifier(id) + Path.GetExtension(path).ToLowerInvariant();
        Rows.Set("Icon", name, new StreamFile(path));
        return name;
    }

    private void WriteEnvironment()
    {
        foreach (var e in project.Environment)
        {
            var component = e.IsSystem || e.ComponentId is not null
                ? Component(e, "c_", RegistryDirectory(), null, e.KeepOnUninstall ? 0x10 : 0, $"env:{e.IsSystem}:{e.Name}:{e.Value}")
                : UserProfileComponent(e, RegistryDirectory(), $"env:{e.Name}:{e.Value}");
            var (name, value) = MsiEncoding.EncodeEnvironment(e);
            Rows.Set("Environment", e.Id, name, value, component);
            if (!IsDual || !e.IsSystem || e.IsImported) continue;
            // Whoever installs it only for themselves gets the variable too, as one of their own.
            var own = ProjectSerializer.CloneItem(e);
            (own.Id, own.IsSystem) = (Names.MsiIdentifier(e.Id + ScopeNames.OwnVariable), false);
            (name, value) = MsiEncoding.EncodeEnvironment(own);
            var ownComponent = UserProfileComponent(own, RegistryDirectory(), $"env:{e.Name}:{e.Value}");
            Rows.Set("Environment", own.Id, name, value, ownComponent);
            Limit(ownComponent, "NOT " + ScopeNames.IsForEveryone);
        }
        if (project.Environment.Any(e => !e.IsImported)) { EnsureStandardAction("WriteEnvironmentStrings"); EnsureStandardAction("RemoveEnvironmentStrings"); }
    }

    // ---- Services -------------------------------------------------------------------------------------------------------

    private const string Recovery = "reset= 86400 actions= restart/60000/restart/60000/restart/60000";

    private void WriteServices()
    {
        foreach (var s in project.Services)
        {
            var component = s.ComponentId ?? FileComponent(s.FileId, $"Service '{s.Name}'");
            var dependencies = string.Concat(ProjectResolver.Split(s.Dependencies).Select(d => d + "[~]"));
            Rows.Set("ServiceInstall", s.Id, s.Name, s.DisplayName, s.ServiceType,
                s.Start switch { ServiceStart.Manual => 3, ServiceStart.Disabled => 4, _ => 2 }, s.ErrorControl, s.LoadOrderGroup, dependencies.Length > 0 ? dependencies + "[~]" : null,
                s.Account switch { ServiceAccount.LocalService => "NT AUTHORITY\\LocalService", ServiceAccount.NetworkService => "NT AUTHORITY\\NetworkService", ServiceAccount.Custom => s.UserName, _ => null },
                s.Password, s.Arguments, component, s.Description);
            var events = s.ExtraControlEvents | (s.StartOnInstall ? 1 : 0) | (s.StopOnUninstall ? s.IsImported ? 0x20 : 0x22 : 0) | (s.RemoveOnUninstall ? 0x80 : 0);
            if (events != 0) Rows.Set("ServiceControl", s.ControlId ?? s.Id, s.Name, events, null, 1, component);
            if (s.Start == ServiceStart.AutomaticDelayed) Rows.Set("MsiServiceConfig", s.Id, s.Name, 5, 3, "1", component);
            if (s.RestartOnFailure)
            {
                AddCommand(s.Id + "_recovery", $"\"[WindowsFolder]System32\\sc.exe\" failure \"{s.Name}\" {Recovery}", $"${component}=3", "InstallServices", ignoreExitCode: true);
                EnsureStandardAction("InstallServices");
            }
            if (s.IsImported) continue;
            // When a removal is taken back, Windows brings the service back without these.
            void Back(string id, string arguments) { EnsureStandardAction("DeleteServices"); AddCommand(s.Id + id, $"\"[WindowsFolder]System32\\sc.exe\" {arguments}", $"${component}=2", "DeleteServices", before: true, ignoreExitCode: true, extraType: 0x100); }
            if (s.RemoveOnUninstall && s.Start == ServiceStart.AutomaticDelayed) Back("_delayed_back", $"config \"{s.Name}\" start= delayed-auto");
            if (s.RemoveOnUninstall && s.RestartOnFailure) Back("_recovery_back", $"failure \"{s.Name}\" {Recovery}");
            foreach (var action in (string[])["StopServices", "DeleteServices", "InstallServices", "StartServices", "MsiConfigureServices"]) EnsureStandardAction(action);
        }
    }

    private string FileComponent(string fileId, string what)
    {
        if (!files.TryGetValue(fileId, out var file)) throw new BuildException($"{what} refers to a file that is not in the package.");
        return file.ComponentId ?? Names.MsiIdentifier("c_" + file.Id);
    }

    // ---- Things Windows Installer has no tables for: run the matching Windows tool as a deferred action. ----------------

    private void AddCommand(string id, string command, string condition, string anchor, bool before = false, bool ignoreExitCode = false, bool hide = false, int extraType = 0, bool asUser = false)
    {
        id = Names.MsiIdentifier(id);
        Rows.Set("CustomAction", id, 34 | 0x400 | (asUser ? 0 : 0x800) | (ignoreExitCode ? 0x40 : 0) | (hide ? 0x2000 : 0) | extraType, DirectoryExtensions.Root, command);
        if (!asUser) forEveryone.Add(id);
        if (!execute.Add(id, condition, anchor, before)) Diagnostics.Add(new(Severity.Warning, $"'{id}' could not be scheduled because the package has no {anchor} action.", "actions", null, PackageFormats.Msi));
    }

    /// <summary>Install-time commands run in the order they are added, after files are in place.</summary>
    private void AddInstallCommand(string id, string command, string condition, bool ignoreExitCode = false, bool hide = false, int extraType = 0)
    {
        EnsureStandardAction("InstallFiles");
        AddCommand(id, command, condition, installAnchor ?? "InstallFiles", false, ignoreExitCode, hide, extraType);
        installAnchor = Names.MsiIdentifier(id);
    }

    /// <param name="restore">Brings it back when the removal fails or is cancelled, also when a newer version cannot be installed after it.</param>
    private void AddRemoveCommand(string id, string command, string condition, string? restore = null, bool hide = false, int extraType = 0, bool asUser = false)
    {
        EnsureStandardAction("RemoveFiles");
        if (restore is not null) AddCommand(id + "_back", restore, condition, "RemoveFiles", before: true, ignoreExitCode: true, hide, extraType: 0x100, asUser);
        AddCommand(id, command, condition, "RemoveFiles", before: true, ignoreExitCode: true, extraType: extraType, asUser: asUser);
    }

    /// <summary>Builds a PowerShell command. {0} style arguments are quoted, and may contain MSI properties.</summary>
    private static string PowerShell(string script, params string[] arguments)
    {
        var text = MsiText.Escape(script);
        for (var i = 0; i < arguments.Length; i++) text = text.Replace($"<{i}>", "'" + arguments[i].Replace("'", "''").Replace("\"", "") + "'");
        return $"{PowerShellPath} -Command \"{text}\"";
    }

    private void WriteAccounts()
    {
        const string install = "NOT Installed", remove = "REMOVE=\"ALL\" AND NOT UPGRADINGPRODUCTCODE";
        // An account that was deleted cannot come back as it was, so that waits until everything else has worked.
        const int atTheEnd = 0x200;
        // Before any files, because permissions can name these accounts.
        string? anchor = null;
        void AddAccountCommand(string id, string command, string condition, bool ignoreExitCode = false, bool hide = false, int extraType = 0)
        {
            EnsureStandardAction("InstallInitialize");
            AddCommand(id, command, condition, anchor ?? "InstallInitialize", false, ignoreExitCode, hide, extraType);
            anchor = Names.MsiIdentifier(id);
        }
        // A failed installation takes its accounts back, but never one that was there before. The mark in the registry tells them apart.
        static string Mark(string id) => "HKLM:\\SOFTWARE\\OpenPackagerNew-" + Names.MsiIdentifier(id);
        void AddNewAccount(string id, string command, string remove, bool hide, params string[] arguments)
        {
            AddAccountCommand(id + "_undo", PowerShell("if (Test-Path <1>) { " + remove + "; Remove-Item <1> }", arguments[0], Mark(id)), install, ignoreExitCode: true, extraType: 0x100);
            AddAccountCommand(id, PowerShell("$ErrorActionPreference='Stop'; Remove-Item <9> -ErrorAction Ignore; " + command, [.. arguments, .. Enumerable.Repeat("", 9 - arguments.Length), Mark(id)]), install, hide: hide);
        }
        foreach (var g in project.Groups)
            AddNewAccount("group_" + g.Id, "if (-not (Get-LocalGroup -Name <0> -ErrorAction SilentlyContinue)) { New-LocalGroup -Name <0> -Description <1>; New-Item <9> }", "Remove-LocalGroup -Name <0>", false, g.Name, g.Description);
        foreach (var u in project.Users)
        {
            var password = u.Password.Length > 0 ? "-Password (ConvertTo-SecureString <1> -AsPlainText -Force)" + (u.PasswordNeverExpires ? " -PasswordNeverExpires" : "") : "-NoPassword";
            AddNewAccount("user_" + u.Id, "if (-not (Get-LocalUser -Name <0> -ErrorAction SilentlyContinue)) { New-LocalUser -Name <0> -FullName <2> -Description <3> " + password + "; New-Item <9> }", "Remove-LocalUser -Name <0>", u.Password.Length > 0, u.Name, u.Password, u.FullName, u.Description);
            var number = 0;
            foreach (var group in ProjectResolver.Split(u.Groups)) AddMember($"user_{u.Id}_{++number}", group, u.Name);
            if (u.RemoveOnUninstall) AddRemoveCommand("user_" + u.Id + "_rm", PowerShell("Remove-LocalUser -Name <0>", u.Name), remove, extraType: atTheEnd);
        }
        foreach (var g in project.Groups)
        {
            var number = 0;
            foreach (var member in ProjectResolver.Split(g.Members)) AddMember($"group_{g.Id}_{++number}", g.Name, member);
            if (g.RemoveOnUninstall) AddRemoveCommand("group_" + g.Id + "_rm", PowerShell("Remove-LocalGroup -Name <0>", g.Name), remove, extraType: atTheEnd);
        }
        foreach (var id in project.Groups.Select(g => "group_" + g.Id).Concat(project.Users.Select(u => "user_" + u.Id)))
            AddAccountCommand(id + "_done", PowerShell("Remove-Item <0> -ErrorAction Ignore", Mark(id)), install, ignoreExitCode: true, extraType: 0x200);
        void AddMember(string id, string group, string member) =>
            AddAccountCommand(id, PowerShell("Add-LocalGroupMember -Group <0> -Member <1>", group, member), install, ignoreExitCode: true);
    }

    /// <summary>Adds a supporting file to a hidden-from-the-user folder next to the product.</summary>
    private (string FileId, string Component) AddSupportFile(PackageItem item, string id, string folder, string source, int attributes = 0)
    {
        var baseFolder = RegistryDirectory();
        var directory = baseFolder;
        foreach (var name in folder.Split('\\'))
        {
            var child = project.Directories.FirstOrDefault(d => d.ParentId == directory && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id ?? Names.MsiIdentifier("dir_" + Names.Hash(directory + "|" + name));
            if (!Rows.Contains("Directory", child)) Rows.Set("Directory", child, directory, shortNames.Format("D|" + directory, name));
            directory = child;
        }
        var fileName = Path.GetFileName(source);
        var component = Names.MsiIdentifier("c_" + id);
        var facts = FileFacts.Read(source);
        Rows.Set("Component", component, Names.StableGuid(scope, "support:" + folder + "\\" + fileName), directory, BitnessFlag | attributes, null, id);
        Rows.Set("FeatureComponents", item.FeatureId.Length > 0 ? item.FeatureId : DefaultFeature, component);
        Rows.Set("File", id, component, shortNames.Format("F|" + directory, fileName), (int)facts.Size, facts.Version, facts.Language, 0x200, (existing?.LastFileSequence ?? 0) + Payloads.Count + 1);
        if (facts.Hash is { } hash) Rows.Set("MsiFileHash", id, 0, hash[0], hash[1], hash[2], hash[3]);
        Payloads.Add(new(id, source));
        return (id, component);
    }

    private void WriteCertificates()
    {
        foreach (var c in project.Certificates)
        {
            var (file, component) = AddSupportFile(c, Names.MsiIdentifier("cert_" + c.Id), "Certificates", c.SourcePath);
            var store = c.Store switch
            {
                CertificateStore.TrustedRoot => "Root", CertificateStore.IntermediateAuthorities => "CA", CertificateStore.TrustedPublishers => "TrustedPublisher",
                CertificateStore.TrustedPeople => "TrustedPeople", _ => "My"
            };
            const string tool = "\"[WindowsFolder]System32\\certutil.exe\"";
            var isPfx = Path.GetExtension(c.SourcePath).ToLowerInvariant() is ".pfx" or ".p12";
            using X509Certificate2 certificate = ProjectResolver.LoadCertificate(c.SourcePath, c.Password);
            var delete = $"{tool} -delstore {store} {certificate.Thumbprint}";
            AddInstallCommand(file + "_undo", delete, $"${component}=3 AND NOT Installed", ignoreExitCode: true, extraType: 0x100);
            var add = isPfx ? $"{tool} -f -p \"{MsiText.Escape(c.Password)}\" -importpfx {store} \"[#{file}]\"" : $"{tool} -addstore -f {store} \"[#{file}]\"";
            AddInstallCommand(file + "_add", add, $"${component}=3", hide: isPfx);
            if (c.RemoveOnUninstall) AddRemoveCommand(file + "_rm", delete, $"${component}=2", add, isPfx);
        }
    }

    private void WriteDrivers()
    {
        foreach (var d in project.Drivers)
        {
            var folder = Path.GetDirectoryName(d.InfPath)!;
            var name = Path.GetFileNameWithoutExtension(d.InfPath);
            (string FileId, string Component)? inf = null;
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(folder, path).Replace('/', '\\');
                var target = "Drivers\\" + name + (Path.GetDirectoryName(relative.Replace('\\', Path.DirectorySeparatorChar)) is { Length: > 0 } sub ? "\\" + sub.Replace('/', '\\') : "");
                var added = AddSupportFile(d, Names.MsiIdentifier($"drv_{Names.Hash(d.Id + relative)[..8]}_{Path.GetFileName(path)}"), target, path);
                if (string.Equals(path, d.InfPath, StringComparison.OrdinalIgnoreCase)) inf = added;
            }
            var (file, component) = inf ?? throw new BuildException($"Driver file not found: {d.InfPath}");
            var id = Names.MsiIdentifier("driver_" + d.Id);
            // pnputil returns 3010 when a restart is needed and 259 when no device is present; neither is a failure.
            var add = PowerShell("& ($env:SystemRoot + '\\System32\\pnputil.exe') /add-driver <0>" + (d.InstallOnDevices ? " /install" : "") + "; if ($LASTEXITCODE -in 0,259,3010) { exit 0 } else { exit $LASTEXITCODE }", $"[#{file}]");
            var delete = PowerShell("Get-WindowsDriver -Online | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -eq <0> -and $_.ProviderName -ne 'Microsoft' } | ForEach-Object { pnputil.exe /delete-driver $_.Driver /uninstall }", Path.GetFileName(d.InfPath));
            AddInstallCommand(id + "_undo", delete, $"${component}=3 AND NOT Installed", ignoreExitCode: true, extraType: 0x100);
            AddInstallCommand(id, add, $"${component}=3");
            if (d.RemoveOnUninstall) AddRemoveCommand(id + "_rm", delete, $"${component}=2", add);
        }
    }

    private void WriteTasks()
    {
        foreach (var t in project.ScheduledTasks)
        {
            if (Keep(t)) continue;
            var component = t.FileId.Length > 0 && t.CustomCommand.Length == 0 ? FileComponent(t.FileId, $"Task '{t.Name}'") : null;
            var program = component is not null ? $"[#{t.FileId}]" : t.CustomCommand;
            var run = $"\\\"{program}\\\"" + (t.Arguments.Length > 0 ? " " + t.Arguments.Replace("\"", "\\\"") : "");
            const string tool = "\"[WindowsFolder]System32\\schtasks.exe\"";
            var command = new StringBuilder($"{tool} /Create /F /TN \"{t.Name}\" /TR \"{run}\" ");
            command.Append(t.Trigger switch
            {
                TaskTrigger.Daily => $"/SC DAILY /MO {t.Interval}", TaskTrigger.Weekly => $"/SC WEEKLY /MO {t.Interval} /D {t.Days.Replace(" ", "")}",
                TaskTrigger.Monthly => $"/SC MONTHLY /MO {t.Interval} /D {(int.TryParse(t.Days, out var day) ? day : 1)}", TaskTrigger.Hourly => $"/SC HOURLY /MO {t.Interval}",
                TaskTrigger.Minutes => $"/SC MINUTE /MO {t.Interval}", TaskTrigger.AtLogon => "/SC ONLOGON", TaskTrigger.AtStartup => "/SC ONSTART", _ => "/SC ONCE"
            });
            if (t.Trigger is not (TaskTrigger.AtLogon or TaskTrigger.AtStartup)) command.Append($" /ST {t.StartTime}");
            command.Append(t.Account switch
            {
                TaskAccount.System => " /RU SYSTEM", TaskAccount.LocalService => " /RU \"NT AUTHORITY\\LOCALSERVICE\"", TaskAccount.NetworkService => " /RU \"NT AUTHORITY\\NETWORKSERVICE\"",
                TaskAccount.InteractiveUser => " /RU \"[LogonUser]\" /IT", _ => $" /RU \"{t.UserName}\"" + (t.Password.Length > 0 ? $" /RP \"{t.Password}\"" : "")
            });
            if (t.HighestPrivileges) command.Append(" /RL HIGHEST");
            var id = "task_" + t.Id;
            var delete = $"{tool} /Delete /F /TN \"{t.Name}\"";
            AddInstallCommand(id + "_undo", delete, "NOT Installed", ignoreExitCode: true, extraType: 0x100);
            AddInstallCommand(id, command.ToString(), component is null ? "NOT Installed OR REINSTALL" : $"${component}=3", hide: t.Password.Length > 0);
            if (t.RemoveOnUninstall) AddRemoveCommand(id + "_rm", delete, component is null ? "REMOVE=\"ALL\"" : $"${component}=2", command.ToString(), t.Password.Length > 0);
        }
    }

    private void WriteFirewallRules()
    {
        foreach (var r in project.FirewallRules)
        {
            if (Keep(r)) continue;
            var component = r.FileId.Length == 0 ? null : r is { Imported: not null, ComponentId: { } own } ? own : FileComponent(r.FileId, $"Firewall rule '{r.Name}'");
            var program = component is null ? "" : $" program=\"[#{r.FileId}]\"";
            const string tool = "\"[WindowsFolder]System32\\netsh.exe\" advfirewall firewall";
            var ports = FirewallPorts.Normalize(r.Ports) ?? "";
            var outbound = r.Direction == FirewallDirection.Outbound;
            var profiles = string.Join(',', new[] { (r.OnDomain, "domain"), (r.OnPrivate, "private"), (r.OnPublic, "public") }.Where(p => p.Item1).Select(p => p.Item2));
            var name = MsiText.Escape(r.Name);
            var add = $"{tool} add rule name=\"{name}\" dir={(outbound ? "out" : "in")} action={(r.Action == FirewallAction.Block ? "block" : "allow")}{program} enable=yes profile={profiles} protocol={r.Protocol.ToString().ToLowerInvariant()}"
                + (ports.Length > 0 ? $" {(outbound ? "remoteport" : "localport")}={ports}" : "") + (r.RemoteAddresses.Trim().Length > 0 ? $" remoteip={r.RemoteAddresses.Replace(" ", "")}" : "");
            // Naming the program too keeps rules of the same name that belong to something else.
            var delete = $"{tool} delete rule name=\"{name}\" dir={(outbound ? "out" : "in")}{program}";
            var id = "fw_" + r.Id;
            var condition = component is null ? "NOT Installed OR REINSTALL" : $"${component}=3";
            // Windows allows several rules of one name, so a repair would add another. Deleting fails when there is none yet.
            AddInstallCommand(id + "_old", delete, condition, ignoreExitCode: true);
            AddInstallCommand(id + "_undo", delete, "NOT Installed", ignoreExitCode: true, extraType: 0x100);
            AddInstallCommand(id, add, condition);
            if (r.RemoveOnUninstall) AddRemoveCommand(id + "_rm", delete, component is null ? "REMOVE=\"ALL\"" : $"${component}=2", add);
        }
    }

    private void WriteAssociations()
    {
        // An opened package keeps its values where they are, so that conditions of the package go on deciding about them.
        void Value(PackageItem item, string fileId, string suffix, string key, string? name, string? value, bool optional = false)
        {
            var from = item.Imported?.Rows.Where(r => r.Table == "Registry").ToList() ?? [];
            var row = from.FirstOrDefault(r => (r["Name"] ?? "").Equals(name ?? "", StringComparison.OrdinalIgnoreCase) && (r["Key"]!.Equals(key, StringComparison.OrdinalIgnoreCase) || r["Key"]!.EndsWith("\\" + key, StringComparison.OrdinalIgnoreCase)));
            if (optional && row is null && from.Count > 0) return;
            var root = from.Count > 0 ? int.Parse(from[0]["Root"]!) : project.Msi.Scope switch { InstallScope.PerUser => 1, InstallScope.Choice => -1, _ => 2 };
            Rows.Set("Registry", row?["Registry"] ?? Names.MsiIdentifier(item.Id + suffix), root, (root == 0 ? "" : "Software\\Classes\\") + key, name, value, row?["Component_"] ?? from.FirstOrDefault()?["Component_"] ?? FileComponent(fileId, "An association"));
        }

        // Types can share a program entry. What somebody changed counts, so it is written last.
        var ours = WriteImportedAssociations();
        static bool Changed(PackageItem item) => item.Imported?.IsUnchanged(item) != true;
        foreach (var a in project.FileAssociations.Where(ours.Contains).OrderBy(Changed))
        {
            var extension = a.Extension.Trim('.', ' ').ToLowerInvariant();
            var progId = a.ProgId.Length > 0 ? a.ProgId : Names.MsiIdentifier($"{project.Product.Name}.{extension}").Replace('_', '.');
            Value(a, a.FileId, "_ext", "." + extension, null, progId);
            // OpenWithProgids is what current Windows versions use to offer the app in "Open with".
            Value(a, a.FileId, "_open", $".{extension}\\OpenWithProgids", progId, "", optional: true);
            if (a.ContentType.Length > 0) Value(a, a.FileId, "_type", "." + extension, "Content Type", a.ContentType);
            Value(a, a.FileId, "_prog", progId, null, a.Description.Length > 0 ? a.Description : $"{extension.ToUpperInvariant()} file");
            Value(a, a.FileId, "_icon", progId + "\\DefaultIcon", null, $"\"[#{(a.IconFileId.Length > 0 ? a.IconFileId : a.FileId)}]\",{a.IconIndex}", optional: a is { IconFileId: "", IconIndex: 0 });
            Value(a, a.FileId, "_cmd", progId + "\\shell\\open\\command", null, $"\"[#{a.FileId}]\" {a.Arguments}".Trim());
        }
        foreach (var p in project.Protocols.Where(ours.Contains).OrderBy(Changed))
        {
            Value(p, p.FileId, "_name", p.Scheme, null, "URL:" + (p.Description.Length > 0 ? p.Description : p.Scheme));
            Value(p, p.FileId, "_url", p.Scheme, "URL Protocol", null);
            Value(p, p.FileId, "_icon", p.Scheme + "\\DefaultIcon", null, $"\"[#{(p.IconFileId.Length > 0 ? p.IconFileId : p.FileId)}]\",{p.IconIndex}", optional: p is { IconFileId: "", IconIndex: 0 });
            Value(p, p.FileId, "_cmd", p.Scheme + "\\shell\\open\\command", null, $"\"[#{p.FileId}]\" {p.Arguments}".Trim());
        }
        if (ours.Count > 0) { EnsureStandardAction("WriteRegistryValues"); EnsureStandardAction("RemoveRegistryValues"); }
    }

    // ---- Conditions, custom actions, upgrades and properties ---------------------------------------------------------------

    private void WriteConditions()
    {
        foreach (var c in project.LaunchConditions) Rows.Set("LaunchCondition", c.Condition, c.Message);
        foreach (var s in project.Searches)
        {
            Rows.Set("AppSearch", s.Property, s.Id);
            // Setup stops with error 2228 without it, although only searches for files have rows there.
            Rows.Need("Signature");
            Rows.Set("RegLocator", s.Id, RootNumber(s.Root), s.Key, s.Name, s.LocatorType | (s.Search64Bit ? 0x10 : 0));
            if (!s.IsImported) { secure.Add(s.Property); EnsureStandardAction("AppSearch"); }
        }
        if (project.LaunchConditions.Any(c => !c.IsImported)) EnsureStandardAction("LaunchConditions");
    }

    /// <summary>
    /// Builds the command for a user's script. The script is encoded, so its quotes and brackets need no care. Windows Installer
    /// cannot see into it, so the values of the properties it mentions are passed next to it and filled in when it runs.
    /// </summary>
    private string PowerShellScript(string script)
    {
        static string Encode(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
        var references = PropertyReference().Matches(script).Select(m => m.Value).Distinct().Where(IsReference).ToList();
        if (references.Count == 0) return $"{PowerShellPath} -EncodedCommand {Encode(script)}";
        // Windows Installer cuts a command off at the first line break, and a value can contain any quote. So the values go into a
        // comment at the end, where the script reads them from its own command line: #~0~first~1~second~2~
        static string Escape(string text) => string.Concat(text.Select(c => c is '[' or ']' ? $"[\\{c}]" : c.ToString()));
        var fill = string.Concat(references.Select((r, i) => $"$s=$s.Replace('{r}',[regex]::Match($c,'~{i}'+'~(.*?)~{i + 1}'+'~').Groups[1].Value);"));
        var values = string.Concat(references.Select((r, i) => $"{r}~{i + 1}~"));
        return $"{PowerShellPath} -Command \"{Escape($"$c=[Environment]::CommandLine;$s=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Encode(script)}'));{fill}& ([scriptblock]::Create($s))")} #~0~{values}\"";
    }

    internal const string ScriptHostName = "OpenPackagerScripts", ScriptPropertyPrefix = "OpenPackagerScript";
    private const int MaxHostedScripts = 50;
    private readonly HashSet<int> scriptNumbers = [];

    /// <summary>
    /// Stores a script that reads or sets properties and returns the entry point that runs it. Only a library can do that, so
    /// a small one is added to the package. See Native/ScriptHost.c.
    /// </summary>
    private string HostedScript(CustomActionItem action)
    {
        if (scriptNumbers.Count == 0) scriptNumbers.UnionWith(project.CustomActions.Select(a => a.ImportedScript).OfType<int>());
        var number = action.ImportedScript ?? Enumerable.Range(0, MaxHostedScripts).Except(scriptNumbers).Cast<int?>().FirstOrDefault() ?? throw new BuildException($"A package can have {MaxHostedScripts} scripts that read or set properties.");
        scriptNumbers.Add(number);
        var name = $"{ScriptPropertyPrefix}{number:00}";
        var references = PropertyReference().Matches(action.Target).Select(m => m.Value).Distinct().Where(IsReference);
        Rows.Set("Property", name, string.Join(' ', references.Prepend(Convert.ToBase64String(Encoding.Unicode.GetBytes(action.Target)))));
        if (action.HideFromLog) hidden.Add(name);
        // The wizard runs before setup asks for administrator rights. Only listed properties make it to the other side.
        if (action.Sequence is CustomActionSequence.UserInterface or CustomActionSequence.Both) secure.UnionWith(ScriptProperties.Assigned(action.Target).Where(n => n == n.ToUpperInvariant()));
        Rows.Set("Binary", ScriptHostName, new StreamFile(ScriptHost.Value));
        return $"Script{number:00}";
    }

    private static readonly Lazy<string> ScriptHost = new(() =>
    {
        using var source = typeof(MsiGenerator).Assembly.GetManifestResourceStream("ScriptHost.dll")!;
        using var memory = new MemoryStream();
        source.CopyTo(memory);
        var path = Path.Combine(Directory.CreateTempSubdirectory("opkg-").FullName, "ScriptHost.dll");
        File.WriteAllBytes(path, memory.ToArray());
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch (IOException) { } };
        return path;
    });

    /// <summary>Gets the script back out of a command that this class wrote, or null for any other command.</summary>
    internal static string? ReadPowerShellScript(string command)
    {
        const string plain = PowerShellPath + " -EncodedCommand ", filled = PowerShellPath + " -Command \"$c=[\\[]Environment[\\]]::CommandLine;$s=";
        var text = command.StartsWith(plain, StringComparison.Ordinal) ? command[plain.Length..]
            : command.StartsWith(filled, StringComparison.Ordinal) && command.Split("FromBase64String('") is [_, var rest] ? rest.Split('\'')[0] : null;
        return text is null ? null : DecodeScript(text);
    }

    internal static string? DecodeScript(string text)
    {
        try { return Encoding.Unicode.GetString(Convert.FromBase64String(text.Split(' ')[0])); }
        catch (FormatException) { return null; }
    }

    /// <summary>Tells [INSTALLDIR] from PowerShell's own brackets, such as [int] and $list[0].</summary>
    private bool IsReference(string text)
    {
        var name = text[1..^1];
        if (name[0] is '#' or '!') return files.ContainsKey(name[1..]);
        if (name[0] == '%') return true;
        if (project.Properties.Any(p => p.Name == name) || project.Directories.Any(d => d.Id == name) || project.SetupQuestions.Any(q => q.Property == name) || WellKnownFolders.Find(name) is not null) return true;
        return name is "ProductName" or "ProductVersion" or "ProductCode" or "Manufacturer" or "ComputerName" or "LogonUser" or "SourceDir" or "WindowsFolder" or "SystemFolder" or "System64Folder" or "TempFolder"
            || (name.Length > 1 && name == name.ToUpperInvariant() && name is not ("XML" or "ADSI" or "ADSISEARCHER" or "WMI" or "WMICLASS" or "GUID" or "INT" or "INT32" or "INT64" or "LONG" or "STRING" or "BOOL" or "CHAR" or "BYTE" or "ARRAY" or "HASHTABLE" or "REGEX" or "VOID" or "PSCUSTOMOBJECT" or "DATETIME" or "MATH" or "CONVERT"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[[#!%]?[A-Za-z_][A-Za-z0-9_.]*\]")]
    private static partial System.Text.RegularExpressions.Regex PropertyReference();

    private void WriteCustomActions()
    {
        // The generated commands share the "after InstallFiles" spot; user actions are placed relative to whatever they name.
        foreach (var a in project.CustomActions)
        {
            var source = a.Source;
            var target = a.Target;
            var type = MsiEncoding.EncodeType(a);
            switch (a.Kind)
            {
                case CustomActionKind.CallEmbeddedDll or CustomActionKind.RunEmbeddedExe:
                    source = a.ImportedBinary ?? Names.MsiIdentifier("bin_" + a.Id);
                    if (a.ImportedBinary is null) Rows.Set("Binary", source, new StreamFile(a.Source));
                    break;
                case CustomActionKind.RunCommand when source.Length == 0: source = DirectoryExtensions.Root; break;
                case CustomActionKind.PowerShell when a.Timing == CustomActionTiming.Immediate && ScriptProperties.UsesCommands(a.Target):
                    (source, target) = (ScriptHostName, HostedScript(a));
                    type = type & ~(0x3F | 0x80) | 1;
                    break;
                case CustomActionKind.PowerShell:
                    source = DirectoryExtensions.Root;
                    target = PowerShellScript(a.Target);
                    break;
                case CustomActionKind.ShowError: source = ""; break;
            }
            Rows.Set("CustomAction", a.Name, type, source, target);
            if (a.IsImported && a.Placement == a.ImportedPlacement) continue;
            var condition = a.Condition;
            if (a.Sequence is CustomActionSequence.Execute or CustomActionSequence.Both) Schedule(execute, "InstallExecuteSequence");
            if (a.Sequence is CustomActionSequence.UserInterface or CustomActionSequence.Both) Schedule(ui, "InstallUISequence");
            void Schedule(SequenceBuilder builder, string table)
            {
                if (builder.Add(a.Name, condition, a.Anchor, a.Position == ActionPosition.Before)) return;
                if (existing is null) throw new BuildException($"Custom action '{a.Name}' is placed {a.Position.ToString().ToLowerInvariant()} '{a.Anchor}', which is not in {table}.");
                Diagnostics.Add(new(Severity.Error, $"Custom action '{a.Name}' was not scheduled because '{a.Anchor}' is not in {table}.", "actions", a.Id, PackageFormats.Msi));
            }
        }
    }

    /// <summary>Shows a message to the person at the computer before anything changes. See Native/Warning.c.</summary>
    private void WriteWarning()
    {
        var warning = project.Warning;
        if (!warning.Enabled) return;
        Rows.Set("Property", WarningFiles.Name, ProjectSerializer.SerializeWarning(warning, [.. project.Closing.Where(c => c.Kind == ClosingKind.Program).Select(c => ProgramName(c.Name))]));
        Rows.Set("Binary", WarningFiles.Name, new StreamFile(WarningFiles.Library));
        Rows.Set("Binary", WarningFiles.Files, new StreamFile(WarningFiles.PopupCabinet));
        // A logo that came with an opened package stays where it is.
        if (warning.LogoPath.Length > 0 || warning.LogoInPackage) Rows.Set("Binary", WarningFiles.Logo, new StreamFile(warning.LogoPath.Length > 0 ? warning.LogoPath : Present(WarningFiles.Logo)));
        if (warning.AppLogoPath.Length > 0) Rows.Set("Binary", WarningFiles.Icon, new StreamFile(WarningFiles.Picture(warning.AppLogoPath)));
        else if (warning.AppLogoInPackage) Rows.Set("Binary", WarningFiles.Icon, new StreamFile(Present(WarningFiles.Icon)));
        // An icon that cannot be read is no reason to have no message.
        else if ((project.Product.IconPath.Length > 0 ? project.Product.IconPath : existing?.Icon()) is { } icon)
            try { Rows.Set("Binary", WarningFiles.Icon, new StreamFile(WarningFiles.Picture(icon))); }
            catch (Exception e) when (e is BuildException or IOException or ArgumentException) { Diagnostics.Add(new(Severity.Warning, $"The user warning has no app logo, because the icon could not be read: {e.Message}", "warning", null, PackageFormats.Msi)); }
        Rows.Set("CustomAction", WarningFiles.Name, 1, WarningFiles.Name, "Warn");
        // After the requirements, so that nobody is asked about an installation that cannot work. People who install by hand see the installer itself.
        const string condition = "NOT Installed AND NOT UPGRADINGPRODUCTCODE AND UILevel < 5";
        if (!execute.Add(WarningFiles.Name, condition, "LaunchConditions") && !execute.Add(WarningFiles.Name, condition, "CostInitialize", before: true))
            throw new BuildException("The user warning has no place in this package, because it has neither LaunchConditions nor CostInitialize.");
    }

    /// <summary>A picture as it was when the package was opened, so that it can also come back.</summary>
    private string Present(string name) => existing?.Picture(name) ?? "";

    private void WriteUpgrades()
    {
        if (project.Msi.Upgrade == UpgradeBehavior.None) return;
        const string older = "OLDPRODUCTFOUND", newer = "NEWERPRODUCTFOUND";
        var version = MsiVersion(project.Product.Version);
        if (project.Msi.AllowDowngrade) Rows.Set("Upgrade", project.Msi.UpgradeCode, "0.0.0", null, null, 0x101, null, older);
        else
        {
            Rows.Set("Upgrade", project.Msi.UpgradeCode, "0.0.0", version, null, 0x101 | (project.Msi.AllowSameVersion ? 0x200 : 0), null, older);
            Rows.Set("Upgrade", project.Msi.UpgradeCode, version, null, null, 2, null, newer);
            Rows.Set("LaunchCondition", $"NOT {newer} OR Installed", project.Msi.DowngradeMessage);
            secure.Add(newer);
        }
        secure.Add(older);
    }

    public static string MsiVersion(string value) => Version.TryParse(value, out var v) ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : value;

    /// <summary>Properties that have their own fields in the model.</summary>
    internal const string AlwaysReplaceMode = "amus";

    internal static readonly HashSet<string> ManagedProperties =
    [
        "ProductName", "Manufacturer", "ProductVersion", "ProductCode", "UpgradeCode", "ARPHELPLINK", "ARPHELPTELEPHONE", "ARPURLINFOABOUT", "ARPURLUPDATEINFO",
        "ARPCOMMENTS", "ARPNOREMOVE", "ARPNOMODIFY", "ARPNOREPAIR", "ARPSYSTEMCOMPONENT", "SecureCustomProperties", "MsiHiddenProperties"
    ];

    internal static readonly (RestartBehavior Choice, string Value)[] RestartValues = [(RestartBehavior.Never, "ReallySuppress"), (RestartBehavior.NotAtTheEnd, "Suppress"), (RestartBehavior.Always, "Force")];

    private void WriteProperties()
    {
        void Set(string name, string? value) { if (!string.IsNullOrEmpty(value)) Rows.Set("Property", name, value); }
        var (product, msi) = (project.Product, project.Msi);
        Set("ProductName", product.Name);
        Set("Manufacturer", product.Manufacturer);
        Set("ProductVersion", existing is null ? MsiVersion(product.Version) : product.Version);
        Set("ProductCode", msi.ProductCode);
        Set("UpgradeCode", msi.UpgradeCode);
        Set("ARPHELPLINK", product.HelpUrl);
        Set("ARPHELPTELEPHONE", product.SupportPhone);
        Set("ARPURLINFOABOUT", product.AboutUrl);
        Set("ARPURLUPDATEINFO", product.UpdateUrl);
        Set("ARPCOMMENTS", product.Comments.Length > 0 ? product.Comments : product.Description);
        // The usual "omus" with the rule for older files replaced by one for all files.
        if (msi.FileReplacement == FileReplacement.Always) Set("REINSTALLMODE", AlwaysReplaceMode);
        if (msi.Restart != RestartBehavior.Default) Set("REBOOT", RestartValues.First(r => r.Choice == msi.Restart).Value);
        if (msi.DisableRemove) Set("ARPNOREMOVE", "1");
        if (msi.DisableModify) Set("ARPNOMODIFY", "1");
        if (msi.DisableRepair) Set("ARPNOREPAIR", "1");
        if (msi.HideFromInstalledApps) Set("ARPSYSTEMCOMPONENT", "1");
        if (existing is null)
        {
            Set("ProductLanguage", msi.Language.ToString());
            if (msi.Scope == InstallScope.PerMachine) Set("ALLUSERS", "1");
            // Windows turns these two into the final answer when the installation starts.
            if (IsDual) { Set("ALLUSERS", "2"); if (msi.SuggestPerUser) Set("MSIINSTALLPERUSER", "1"); secure.Add("MSIINSTALLPERUSER"); }
            Rows.Set("CustomAction", "SetArpInstallLocation", 51, "ARPINSTALLLOCATION", $"[{PackageProject.InstallDirId}]");
            Rows.Set("InstallExecuteSequence", "SetArpInstallLocation", null, 1001);
            secure.Add(PackageProject.InstallDirId);
        }
        if (product.IconPath.Length > 0) Set("ARPPRODUCTICON", AddIcon(existing is null ? "ProductIcon" : "ProductIcon_" + Names.Hash(product.IconPath)[..8], product.IconPath));
        foreach (var p in project.Properties.Where(p => p.Name != "ARPPRODUCTICON" || product.IconPath.Length == 0))
        {
            Set(p.Name, p.Value);
            if (p.Secure) secure.Add(p.Name);
            if (p.Hidden) hidden.Add(p.Name);
        }
        if (existing is null && msi.Ui == InstallerUi.Wizard)
            foreach (var q in SetupLayout.Answers(project))
            {
                Set(q.Property, q.InitialValue);
                secure.Add(q.Property);
                if (q.Kind == SetupQuestionKind.Password) hidden.Add(q.Property);
            }
        foreach (var name in project.Users.Select(u => u.Password).Concat(project.Services.Select(s => s.Password)).Concat(project.ScheduledTasks.Select(t => t.Password)).Where(p => p.StartsWith('[') && p.EndsWith(']')).Select(p => p[1..^1])) { hidden.Add(name); if (name == name.ToUpperInvariant()) secure.Add(name); }
        Set("SecureCustomProperties", Join(secure, msi.ExtraSecureProperties));
        Set("MsiHiddenProperties", Join(hidden, msi.ExtraHiddenProperties));
        static string Join(IEnumerable<string> names, string extra) => string.Join(';', names.Concat(ProjectResolver.Split(extra)).Distinct().Order(StringComparer.Ordinal));
    }
}
