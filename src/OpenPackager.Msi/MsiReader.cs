using System.Runtime.Versioning;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Building;

namespace OpenPackager.Msi;

/// <summary>Reads an MSI database into the editable model.</summary>
[SupportedOSPlatform("windows")]
public static partial class MsiReader
{
    public static PackageProject Read(MsiDatabase database)
    {
        var project = new PackageProject { Formats = PackageFormats.Msi };
        project.Msi.DisableModify = false;
        project.Msi.EmbedCabinets = database.ExternalCabinets().Count == 0;
        var components = database.ReadTable("Component").ToDictionary(r => r.Text("Component"));
        var featureOf = database.ReadTable("FeatureComponents").GroupBy(r => r.Text("Component_")).ToDictionary(g => g.Key, g => g.First().Text("Feature_"));
        string Feature(string component) => featureOf.GetValueOrDefault(component, "");

        ReadProperties(database, project);
        project.Product.Architecture = (database.GetSummary(SummaryProperty.Template) as string ?? "").Split(';')[0].ToLowerInvariant() switch
        {
            var t when t.Contains("arm64") => PackageArchitecture.Arm64,
            var t when t.Contains("x64") || t.Contains("amd64") => PackageArchitecture.X64,
            _ => PackageArchitecture.X86
        };

        foreach (var r in database.ReadTable("Directory"))
        {
            var id = r.Text("Directory");
            project.Directories.Add(new() { Id = id, IsImported = true, ParentId = r.TextOrNull("Directory_Parent"), Name = LongName(r.Text("DefaultDir").Split(':')[0]) });
        }

        var installLevel = int.TryParse(project.Properties.FirstOrDefault(p => p.Name == "INSTALLLEVEL")?.Value, out var configured) ? configured : 1;
        foreach (var r in database.ReadTable("Feature").OrderBy(r => r.Int("Display", int.MaxValue)))
        {
            var level = r.Int("Level");
            var attributes = r.Int("Attributes");
            var installed = level > 0 && level <= installLevel;
            project.Features.Add(new()
            {
                Id = r.Text("Feature"), IsImported = true, ParentId = r.TextOrNull("Feature_Parent"), Title = r.Text("Title"), Description = r.Text("Description"), Level = level, InstallByDefault = installed,
                ImportedDefault = installed, Display = r.IntOrNull("Display"), Required = (attributes & 0x10) != 0, ExtraAttributes = attributes & ~0x10, ConfigurableDirectory = r.TextOrNull("Directory_") ?? ""
            });
        }

        foreach (var r in database.ReadTable("File"))
        {
            var component = r.Text("Component_");
            var attributes = r.Int("Attributes");
            project.Files.Add(new()
            {
                Id = r.Text("File"), IsImported = true, ComponentId = component, FeatureId = Feature(component), DirectoryId = components.GetValueOrDefault(component)?.Text("Directory_") ?? "", Name = LongName(r.Text("FileName")),
                Size = r.Int("FileSize"), Version = r.TextOrNull("Version"), AlwaysOverwrite = r.Text("Version") == MsiGenerator.HighestVersion, Language = r.TextOrNull("Language"), Sequence = r.Int("Sequence"),
                ReadOnly = (attributes & 1) != 0, Hidden = (attributes & 2) != 0, Vital = (attributes & 0x200) != 0, ExtraAttributes = attributes & ~0x203
            });
        }
        var fileIds = project.Files.Select(f => f.Id).ToHashSet();
        string KeyFile(string component) => components.GetValueOrDefault(component)?.Text("KeyPath") is { } key && fileIds.Contains(key) ? key : "";

        foreach (var r in database.ReadTable("Registry"))
        {
            var component = r.Text("Component_");
            var item = new RegistryItem
            {
                Id = r.Text("Registry"), IsImported = true, ComponentId = component, FeatureId = Feature(component), Key = r.Text("Key"),
                Root = r.Int("Root") switch { 0 => RegistryRoot.ClassesRoot, 1 => RegistryRoot.CurrentUser, 2 => RegistryRoot.LocalMachine, 3 => RegistryRoot.Users, _ => RegistryRoot.MachineOrUser }
            };
            if (r.Text("Name") is "+" or "-" or "*" && r["Value"] is null) item.KeyAction = r.Text("Name");
            else { item.Name = r.Text("Name"); MsiEncoding.DecodeRegistry(item, r.TextOrNull("Value")); }
            project.Registry.Add(item);
        }

        foreach (var r in database.ReadTable("Shortcut"))
        {
            var component = r.Text("Component_");
            var target = r.Text("Target");
            var item = new ShortcutItem
            {
                Id = r.Text("Shortcut"), IsImported = true, ComponentId = component, FeatureId = Feature(component), Name = LongName(r.Text("Name")), DirectoryId = r.Text("Directory_"), Arguments = r.Text("Arguments"),
                Description = r.Text("Description"), WorkingDirectoryId = r.Text("WkDir"), IconIndex = r.IntOrNull("IconIndex"), ShowCommand = r.IntOrNull("ShowCmd"), Hotkey = r.IntOrNull("Hotkey")
            };
            if (target.StartsWith("[#") && fileIds.Contains(target[2..].TrimEnd(']'))) item.TargetFileId = target[2..].TrimEnd(']');
            else if (project.Features.Any(f => f.Id == target)) item.TargetFileId = KeyFile(component); // Advertised: the target is a feature and opens the key file.
            else item.CustomTarget = target;
            item.ImportedTarget = target;
            // An address or path this program stored in a property.
            var prefix = $"[{MsiGenerator.ShortcutTargetPrefix}{item.Id}]";
            if (target.StartsWith(prefix, StringComparison.Ordinal) && project.Properties.FirstOrDefault(p => p.Name == prefix[1..^1]) is { } stored)
            {
                item.CustomTarget = stored.Value + target[prefix.Length..]; // Also clears ImportedTarget, so the property is written again.
                project.Properties.Remove(stored);
            }
            item.ImportedIcon = r.TextOrNull("Icon_");
            project.Shortcuts.Add(item);
        }

        ReadServices(database, project, Feature, KeyFile);

        foreach (var r in database.ReadTable("Environment"))
        {
            var item = MsiEncoding.DecodeEnvironment(r.Text("Name"), r.TextOrNull("Value"));
            (item.Id, item.IsImported, item.ComponentId, item.FeatureId) = (r.Text("Environment"), true, r.Text("Component_"), Feature(r.Text("Component_")));
            project.Environment.Add(item);
        }

        foreach (var r in database.ReadTable("MsiLockPermissionsEx"))
        {
            PermissionTarget? target = r.Text("Table") switch { "CreateFolder" => PermissionTarget.Folder, "File" => PermissionTarget.File, "Registry" => PermissionTarget.RegistryKey, "ServiceInstall" => PermissionTarget.Service, _ => null };
            if (target is null) continue;
            var item = new PermissionItem { Id = r.Text("MsiLockPermissionsEx"), IsImported = true, Target = target.Value, TargetId = r.Text("LockObject"), Condition = r.Text("Condition") };
            foreach (var entry in Sddl.Read(item, r.Text("SDDLText"))) project.PermissionEntries.Add(entry);
            project.Permissions.Add(item);
        }

        foreach (var r in database.ReadTable("LaunchCondition"))
            project.LaunchConditions.Add(new() { Id = "lc_" + Names.Hash(r.Text("Condition")), IsImported = true, Condition = r.Text("Condition"), Message = r.Text("Description") });

        var locators = database.ReadTable("RegLocator").ToDictionary(r => r.Text("Signature_"));
        foreach (var r in database.ReadTable("AppSearch"))
            if (locators.TryGetValue(r.Text("Signature_"), out var l) && !project.Searches.Any(s => s.Id == l.Text("Signature_")))
                project.Searches.Add(new()
                {
                    Id = l.Text("Signature_"), IsImported = true, Property = r.Text("Property"), Key = l.Text("Key"), Name = l.Text("Name"), LocatorType = l.Int("Type", 1) & ~0x10, Search64Bit = (l.Int("Type") & 0x10) != 0,
                    Root = l.Int("Root") switch { 0 => RegistryRoot.ClassesRoot, 1 => RegistryRoot.CurrentUser, 2 => RegistryRoot.LocalMachine, 3 => RegistryRoot.Users, _ => RegistryRoot.MachineOrUser }
                });

        foreach (var r in database.ReadTable("SelfReg"))
            if (project.Files.FirstOrDefault(f => f.Id == r.Text("File_")) is { } file) project.ComLibraries.Add(new() { Id = "com_" + file.Id, IsImported = true, FileId = file.Id, FeatureId = file.FeatureId, Method = ComRegistration.SelfRegister, Cost = r.IntOrNull("Cost") });

        ReadCustomActions(database, project);
        ReadWarning(database, project);
        ReadClosing(project);
        ReadLinks();
        ReadOtherWays(database, project, Feature, KeyFile);
        return project;

        void ReadLinks()
        {
            foreach (var r in database.ReadTable(MsiGenerator.LinkTable).OrderBy(r => r.Int("Sequence")))
            {
                var (component, attributes) = (r.Text("Component_"), r.Int("Attributes"));
                project.Links.Add(new()
                {
                    Id = r.Text("Link"), IsImported = true, ComponentId = component, FeatureId = Feature(component), DirectoryId = r.Text("Directory_"), Name = r.Text("Name"), Target = r.Text("Target"), Kind = (LinkKind)(attributes & MsiGenerator.LinkKindMask),
                    CreateTarget = (attributes & MsiGenerator.LinkCreatesTarget) != 0, KeepExisting = (attributes & MsiGenerator.LinkKeepsExisting) != 0, RemoveOnUninstall = (attributes & MsiGenerator.LinkStays) == 0
                });
            }
            if (project.Links.Count > 0) foreach (var action in project.CustomActions.Where(a => a.Name.StartsWith(MsiGenerator.LinksName, StringComparison.Ordinal)).ToList()) project.CustomActions.Remove(action);
        }
    }

    public static string LongName(string name) => name[(name.IndexOf('|') + 1)..];

    private static void ReadProperties(MsiDatabase database, PackageProject project)
    {
        var values = database.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        string Get(string name) => values.GetValueOrDefault(name, "");
        var (p, m) = (project.Product, project.Msi);
        p.Name = Get("ProductName"); p.Manufacturer = Get("Manufacturer"); p.Version = Get("ProductVersion"); p.Comments = Get("ARPCOMMENTS");
        p.HelpUrl = Get("ARPHELPLINK"); p.SupportPhone = Get("ARPHELPTELEPHONE"); p.AboutUrl = Get("ARPURLINFOABOUT"); p.UpdateUrl = Get("ARPURLUPDATEINFO");
        m.ProductCode = Get("ProductCode"); m.UpgradeCode = Get("UpgradeCode");
        m.DisableRemove = Get("ARPNOREMOVE").Length > 0; m.DisableModify = Get("ARPNOMODIFY").Length > 0; m.DisableRepair = Get("ARPNOREPAIR").Length > 0; m.HideFromInstalledApps = Get("ARPSYSTEMCOMPONENT").Length > 0;
        m.SuggestPerUser = Get("ALLUSERS") == "2" && Get("MSIINSTALLPERUSER") == "1";
        // The windows of a package with a choice set one of these.
        var asks = database.HasTable("ControlEvent") && database.ReadTable("ControlEvent").Any(e => e.Text("Event") is "[MSIINSTALLPERUSER]" or "[ALLUSERS]");
        m.Scope = asks || m.SuggestPerUser ? InstallScope.Choice : Get("ALLUSERS") is "1" or "2" ? InstallScope.PerMachine : InstallScope.PerUser;
        m.Language = int.TryParse(Get("ProductLanguage"), out var language) ? language : 1033;
        // Any other value stays an ordinary property.
        if (Get("REINSTALLMODE") == MsiGenerator.AlwaysReplaceMode) { m.FileReplacement = FileReplacement.Always; values.Remove("REINSTALLMODE"); }
        if (MsiGenerator.RestartValues.FirstOrDefault(r => r.Value == Get("REBOOT")) is { Value: not null } restart) { m.Restart = restart.Choice; values.Remove("REBOOT"); }
        var secure = ProjectResolver.Split(Get("SecureCustomProperties")).ToHashSet();
        var hidden = ProjectResolver.Split(Get("MsiHiddenProperties")).ToHashSet();
        foreach (var (name, value) in values.Where(v => !MsiGenerator.ManagedProperties.Contains(v.Key)).OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
            project.Properties.Add(new() { Id = name, IsImported = true, Name = name, Value = value, Secure = secure.Remove(name), Hidden = hidden.Remove(name) });
        m.ExtraSecureProperties = string.Join(';', secure);
        m.ExtraHiddenProperties = string.Join(';', hidden);
    }

    private static void ReadServices(MsiDatabase database, PackageProject project, Func<string, string> feature, Func<string, string> keyFile)
    {
        var controls = database.ReadTable("ServiceControl");
        var delayed = database.ReadTable("MsiServiceConfig").Where(r => r.Int("ConfigType") == 3 && r.Text("Argument") == "1").Select(r => r.Text("Name")).ToHashSet();
        foreach (var r in database.ReadTable("ServiceInstall"))
        {
            var component = r.Text("Component_");
            var control = controls.FirstOrDefault(c => c.Text("Name") == r.Text("Name") && c.Text("Component_") == component);
            var events = control?.Int("Event") ?? 0;
            var account = r.Text("StartName");
            project.Services.Add(new()
            {
                Id = r.Text("ServiceInstall"), IsImported = true, ComponentId = component, FeatureId = feature(component), Name = r.Text("Name"), DisplayName = r.Text("DisplayName"), Description = r.Text("Description"),
                FileId = keyFile(component), Arguments = r.Text("Arguments"), ServiceType = r.Int("ServiceType"), ErrorControl = r.Int("ErrorControl"), LoadOrderGroup = r.TextOrNull("LoadOrderGroup"),
                Start = r.Int("StartType") switch { 3 => ServiceStart.Manual, 4 => ServiceStart.Disabled, _ => delayed.Contains(r.Text("Name")) ? ServiceStart.AutomaticDelayed : ServiceStart.Automatic },
                Account = account.ToUpperInvariant() switch { "" or "LOCALSYSTEM" => ServiceAccount.LocalSystem, "NT AUTHORITY\\LOCALSERVICE" => ServiceAccount.LocalService, "NT AUTHORITY\\NETWORKSERVICE" => ServiceAccount.NetworkService, _ => ServiceAccount.Custom },
                UserName = account, Password = r.Text("Password"), Dependencies = string.Join(';', r.Text("Dependencies").Split("[~]", StringSplitOptions.RemoveEmptyEntries)), ControlId = control?.Text("ServiceControl"),
                StartOnInstall = (events & 1) != 0, StopOnUninstall = (events & 0x20) != 0, RemoveOnUninstall = (events & 0x80) != 0, ExtraControlEvents = events & ~0xA1
            });
        }
    }

    private static void ReadCustomActions(MsiDatabase database, PackageProject project)
    {
        var execute = ReadSequence(database, "InstallExecuteSequence");
        var ui = ReadSequence(database, "InstallUISequence");
        foreach (var r in database.ReadTable("CustomAction"))
        {
            var name = r.Text("Action");
            var item = new CustomActionItem { Id = name, IsImported = true, Name = name, Source = r.Text("Source"), Target = r.Text("Target") };
            MsiEncoding.DecodeType(item, r.Int("Type"));
            if (item.Kind == CustomActionKind.RunCommand && MsiGenerator.ReadPowerShellScript(item.Target) is { } script) (item.Kind, item.Source, item.Target) = (CustomActionKind.PowerShell, "", script);
            else if (item is { Kind: CustomActionKind.CallEmbeddedDll, Source: MsiGenerator.ScriptHostName } && item.Target.StartsWith("Script", StringComparison.Ordinal) && int.TryParse(item.Target.AsSpan(6), out var number)
                && project.Properties.FirstOrDefault(p => p.Name == $"{MsiGenerator.ScriptPropertyPrefix}{number:00}") is { } stored && MsiGenerator.DecodeScript(stored.Value) is { } hosted)
            {
                (item.Kind, item.Source, item.Target, item.ImportedScript) = (CustomActionKind.PowerShell, "", hosted, number);
                project.Properties.Remove(stored);
            }
            if (item.Kind is CustomActionKind.CallEmbeddedDll or CustomActionKind.RunEmbeddedExe) item.ImportedBinary = item.Source;
            var inExecute = execute.FirstOrDefault(s => s.Action == name);
            var inUi = ui.FirstOrDefault(s => s.Action == name);
            item.ExecuteNumber = inExecute?.Number;
            item.UiNumber = inUi?.Number;
            item.Sequence = (inExecute, inUi) switch { (not null, not null) => CustomActionSequence.Both, (not null, null) => CustomActionSequence.Execute, (null, not null) => CustomActionSequence.UserInterface, _ => CustomActionSequence.NotScheduled };
            item.Condition = (inExecute ?? inUi)?.Condition ?? "";
            var sequence = inExecute is not null ? execute : ui;
            var index = sequence.FindIndex(s => s.Action == name);
            item.Position = index == 0 ? ActionPosition.Before : ActionPosition.After;
            item.Anchor = index < 0 ? "" : index > 0 ? sequence[index - 1].Action : sequence.ElementAtOrDefault(1)?.Action ?? "";
            item.ImportedPlacement = item.Placement;
            project.CustomActions.Add(item);
        }
    }

    private static void ReadWarning(MsiDatabase database, PackageProject project)
    {
        if (project.CustomActions.FirstOrDefault(a => a.Name == WarningFiles.Name) is not { } action || project.Properties.FirstOrDefault(p => p.Name == WarningFiles.Name) is not { } settings) return;
        if (ProjectSerializer.DeserializeWarning(settings.Value) is not { } warning) return;
        (warning.Enabled, warning.LogoInPackage) = (true, database.ReadTable("Binary").Any(r => r.Text("Name") == WarningFiles.Logo));
        project.Warning = warning;
        project.CustomActions.Remove(action);
        project.Properties.Remove(settings);
    }

    private static void ReadClosing(PackageProject project)
    {
        if (project.Properties.FirstOrDefault(p => p.Name == MsiGenerator.ClosingName) is not { } settings || ProjectSerializer.DeserializeClosing(settings.Value) is not { } items) return;
        foreach (var item in items) project.Closing.Add(item);
        project.Properties.Remove(settings);
        foreach (var action in project.CustomActions.Where(a => a.Name.StartsWith(MsiGenerator.ClosingName, StringComparison.Ordinal)).ToList()) project.CustomActions.Remove(action);
    }

    internal static List<SequenceRow> ReadSequence(MsiDatabase database, string table) =>
        [.. database.ReadTable(table).Select(r => new SequenceRow(r.Text("Action"), r.TextOrNull("Condition"), r.Int("Sequence"))).OrderBy(s => s.Number)];
}
