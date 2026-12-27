using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Finds problems before Windows does. Works on the unresolved project so it can run while the user types.</summary>
public static class ProjectValidator
{
    public static IReadOnlyList<Diagnostic> Validate(PackageProject project, PathResolver paths, PackageFormats? formats = null)
    {
        var target = formats ?? project.Formats;
        var list = new List<Diagnostic>();
        void Error(string message, string section, string? id = null, PackageFormats f = PackageFormats.Both, string field = "") { if ((target & f) != 0) list.Add(new(Severity.Error, message, section, id, f & target, field)); }
        void Warn(string message, string section, string? id = null, PackageFormats f = PackageFormats.Both, string field = "") { if ((target & f) != 0) list.Add(new(Severity.Warning, message, section, id, f & target, field)); }
        const PackageFormats msi = PackageFormats.Msi, msix = PackageFormats.Msix;

        if (target == PackageFormats.None) list.Add(new(Severity.Error, "Choose at least one package format.", "general"));

        // Product
        if (string.IsNullOrWhiteSpace(project.Product.Name)) Error("The product needs a name.", "general", field: "Name");
        if (string.IsNullOrWhiteSpace(project.Product.Manufacturer)) Error("The product needs a manufacturer.", "general", field: "Manufacturer");
        if (!Names.IsMsiVersion(paths.Expand(project.Product.Version, project), out var problem)) Error(problem!, "general", null, msi, field: "Version");
        if (!Guid.TryParse(project.Msi.UpgradeCode, out _)) Error("The upgrade code must be a GUID.", "general", null, msi, field: "Upgrade code");
        if (project.Msi.ProductCode.Length > 0 && !Guid.TryParse(project.Msi.ProductCode, out _)) Error("The product code must be a GUID or empty.", "general", null, msi, field: "Product code");
        CheckSource(project.Product.IconPath, "Product icon", "logo", null, PackageFormats.Both);
        CheckLanguages();
        if (project.Msi.Restart != RestartBehavior.Default && project.Properties.FirstOrDefault(p => p.Name == "REBOOT") is { } reboot) Warn("The property REBOOT is used instead of the choice under 'When a restart is needed'.", "properties", reboot.Id, msi);
        if (project.Msi.Ui == InstallerUi.Wizard) CheckWizard();
        if (project.Warning.Enabled) CheckWarning();

        // References
        var features = project.Features.Select(f => f.Id).ToHashSet();
        if (features.Count == 0) Error("Add at least one feature.", "features", null, msi);
        var directories = project.Directories.Select(d => d.Id).ToHashSet();
        var files = project.Files.Select(f => f.Id).ToHashSet();
        var mirrored = new Dictionary<string, string>();
        foreach (var source in project.FolderSources)
        {
            var folder = paths.Resolve(source.SourceFolder);
            if (!Directory.Exists(folder)) Error($"Folder not found: {folder}", "files", source.Id);
            else
            {
                foreach (var relative in ProjectResolver.EnumerateFiles(source, folder)) { var id = ProjectResolver.FolderFileId(source, relative); files.Add(id); mirrored[id] = Path.Combine(folder, relative); }
                if ((target & msix) != 0 && ProjectResolver.EnumerateEmptyFolders(source, folder) is { Count: > 0 } empty) Warn($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))} has {(empty.Count == 1 ? $"an empty folder, {empty[0].Replace('/', '\\')}" : $"{empty.Count} empty folders")}. An MSIX cannot contain empty folders.", "files", source.Id, msix);
            }
        }
        foreach (var item in project.AllCollections().SelectMany(c => c.Cast<PackageItem>()))
            if (item.FeatureId.Length > 0 && !features.Contains(item.FeatureId)) Error($"'{item.Id}' belongs to a feature that no longer exists.", "features", item.Id, msi);
        foreach (var feature in project.Features)
        {
            if (!Names.IsMsiIdentifier(feature.Id) || feature.Id.Length > 38) Error($"Feature ID '{feature.Id}' must start with a letter and use up to 38 letters, digits, _ or .", "features", feature.Id, msi);
            var seen = new HashSet<string>();
            for (var f = feature; f is not null; f = project.Features.FirstOrDefault(x => x.Id == f.ParentId))
                if (!seen.Add(f.Id)) { Error($"Feature '{feature.Title}' is its own parent.", "features", feature.Id, msi); break; }
        }
        Duplicates(project.Features.Select(f => f.Id), "feature ID", "features", msi);

        // Files
        var perUser = project.Msi.Scope == InstallScope.PerUser;
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in project.Files)
        {
            if (!file.IsImported || file.SourcePath.Length > 0) CheckSource(file.SourcePath, $"File '{file.Name}'", "files", file.Id, PackageFormats.Both, required: true);
            if (!directories.Contains(file.DirectoryId)) Error($"'{file.Name}' has no destination folder.", "files", file.Id);
            else if (!file.IsImported && !destinations.Add(file.DirectoryId + "|" + file.Name)) Error($"'{file.Name}' is added to the same folder twice.", "files", file.Id);
        }
        foreach (var directory in project.Files.Select(f => f.DirectoryId).Concat(project.FolderSources.Select(f => f.DirectoryId)).Distinct().Where(directories.Contains))
        {
            if (project.GetMsixPath(directory) is null)
                Warn($"Files in '{project.GetDisplayPath(directory)}' are left out of the MSIX because it has no equivalent folder.", "files", null, msix);
            if (perUser && WellKnownFolders.Find(project.GetDirectoryChain(directory).FirstOrDefault()?.Id) is { PerUser: false } root)
                Warn($"A per-user install usually cannot write to {root.DisplayName}.", "files", null, msi);
        }
        if (project.Files.Count == 0 && project.FolderSources.Count == 0) Warn("The package contains no files yet.", "files");

        // Registry
        foreach (var item in project.Registry)
        {
            if (string.IsNullOrWhiteSpace(item.Key)) Error("A registry entry has no key.", "registry", item.Id);
            if (item.Type == RegistryValueType.DWord && item.RawValue is null && !item.Value.Contains('[') && !TryParseDword(item.Value, out _)) Error($"'{item.Value}' is not a valid DWORD.", "registry", item.Id);
            if (item.Type == RegistryValueType.Binary && item.Value.Any(c => !Uri.IsHexDigit(c) && c is not (' ' or ',' or '-'))) Error($"'{item.Name}' has a binary value that is not hexadecimal.", "registry", item.Id);
            if (item.Root == RegistryRoot.Users) Warn($"MSIX cannot write to HKEY_USERS ({item.Key}).", "registry", item.Id, msix);
            if (item.Root == RegistryRoot.LocalMachine && !item.Key.StartsWith("SOFTWARE", StringComparison.OrdinalIgnoreCase)) Warn($"MSIX only supports HKLM\\Software, so '{item.Key}' is left out.", "registry", item.Id, msix);
            if (perUser && item.Root == RegistryRoot.LocalMachine) Warn($"A per-user install cannot write to HKLM\\{item.Key}.", "registry", item.Id, msi);
            if (item.Value.Contains('[') && item.Type is RegistryValueType.String or RegistryValueType.ExpandString && HasProperty(item.Value)) Warn($"'{item.Name}' uses an MSI property. MSIX only replaces [INSTALLDIR].", "registry", item.Id, msix);
        }

        foreach (var item in project.Shortcuts.Where(s => !s.IsImported))
        {
            if (item.Name.Length == 0) Error("A shortcut has no name.", "shortcuts", item.Id, msi, field: "Name");
            if (item.TargetFileId.Length == 0 && item.CustomTarget.Length == 0) Error($"Shortcut '{item.Name}' has no target.", "shortcuts", item.Id, msi, field: "Opens");
            if (item.TargetFileId.Length > 0 && !files.Contains(item.TargetFileId)) Error($"Shortcut '{item.Name}' points to a file that is not in the package.", "shortcuts", item.Id, msi, field: "Opens");
            if (!directories.Contains(item.DirectoryId)) Error($"Shortcut '{item.Name}' has no location.", "shortcuts", item.Id, msi, field: "Place");
            CheckSource(item.IconPath, $"Icon for '{item.Name}'", "shortcuts", item.Id, msi, field: "Icon");
        }

        foreach (var item in project.Services.Where(s => !s.IsImported))
        {
            if (item.Name.Length == 0 || item.Name.IndexOfAny(['/', '\\']) >= 0) Error("A service needs a name without slashes.", "services", item.Id, field: "Service name");
            if (!files.Contains(item.FileId)) Error($"Service '{item.Name}' needs an executable from this package.", "services", item.Id, field: "Program");
            if (item.Account == ServiceAccount.Custom && item.UserName.Length == 0) Error($"Service '{item.Name}' needs a user name.", "services", item.Id, field: "Account");
            if (item.Account == ServiceAccount.Custom) Warn($"MSIX services cannot use a custom account, so '{item.Name}' would run as LocalSystem.", "services", item.Id, msix);
            if (LooksLikePlainPassword(item.Password)) Warn($"The password for service '{item.Name}' is readable by anyone who opens the MSI. Use a property such as [SERVICEPASSWORD].", "services", item.Id, msi, field: "Password");
            if (perUser) Error("Per-user installs cannot create services.", "services", item.Id, msi);
        }

        foreach (var item in project.Environment)
        {
            if (item.Name.Length == 0) Error("An environment variable has no name.", "environment", item.Id, msi, field: "Name");
            if (item.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase) && item.Action == EnvironmentAction.Set && !item.IsImported)
                Error("Setting PATH would erase the existing value. Use Append or Prepend.", "environment", item.Id, msi, field: "Do this");
            if (perUser && item.IsSystem) Warn($"A per-user install cannot set the system variable '{item.Name}'.", "environment", item.Id, msi);
        }

        foreach (var item in project.ScheduledTasks)
        {
            if (item.Name.Length == 0 || item.Name.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0) Error("A scheduled task needs a valid name.", "tasks", item.Id, msi, field: "Name");
            if (item.CustomCommand.Length == 0 && !files.Contains(item.FileId)) Error($"Task '{item.Name}' has nothing to run.", "tasks", item.Id, msi, field: "Program");
            if (item.CustomCommand.Length + item.Arguments.Length > 258) Error($"What task '{item.Name}' runs is too long. Windows allows 261 characters for the program and its arguments together.", "tasks", item.Id, msi, field: "Arguments");
            if (!TimeOnly.TryParseExact(item.StartTime, "HH:mm", out _) && item.Trigger is not (TaskTrigger.AtLogon or TaskTrigger.AtStartup)) Error($"Task '{item.Name}' needs a start time such as 09:00.", "tasks", item.Id, msi, field: "Start time");
            if (item.Account == TaskAccount.Custom && item.UserName.Length == 0) Error($"Task '{item.Name}' needs a user name.", "tasks", item.Id, msi, field: "Account");
            if (LooksLikePlainPassword(item.Password)) Warn($"The password for task '{item.Name}' is readable by anyone who opens the MSI. Use a property such as [TASKPASSWORD].", "tasks", item.Id, msi, field: "Password");
        }

        foreach (var item in project.Certificates)
        {
            CheckSource(item.SourcePath, "Certificate", "certificates", item.Id, msi, required: true, field: "Certificate file");
            var isPfx = Path.GetExtension(item.SourcePath).ToLowerInvariant() is ".pfx" or ".p12";
            if (isPfx) Warn($"'{Path.GetFileName(item.SourcePath)}' includes a private key that anyone with the MSI can extract.", "certificates", item.Id, msi);
            if (item.Store == CertificateStore.TrustedRoot) Warn($"'{Path.GetFileName(item.SourcePath)}' will be trusted for everything on the computer.", "certificates", item.Id, msi);
        }
        foreach (var item in project.Drivers)
        {
            CheckSource(item.InfPath, "Driver", "drivers", item.Id, msi, required: true, field: "Driver .inf file");
            if (item.InfPath.Length > 0 && !item.InfPath.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) Error("Choose the driver's .inf file.", "drivers", item.Id, msi, field: "Driver .inf file");
            var path = paths.Resolve(item.InfPath);
            if (File.Exists(path) && Directory.GetFiles(Path.GetDirectoryName(path)!, "*.cat").Length == 0) Warn($"'{Path.GetFileName(path)}' has no .cat file. Windows refuses unsigned drivers.", "drivers", item.Id, msi);
        }
        foreach (var item in project.FirewallRules)
        {
            var name = item.Name.Length > 0 ? item.Name : "without a name";
            if (item.Name.Length == 0 && !item.IsImported || item.Name.Contains('"') || item.Name.Equals("all", StringComparison.OrdinalIgnoreCase)) Error("A firewall rule needs a name without quotation marks, and not the word 'all'.", "firewall", item.Id, msi, field: "Name");
            if (item.FileId.Length > 0 && !files.Contains(item.FileId)) Error($"Firewall rule '{name}' needs a program from this package.", "firewall", item.Id, field: "Program");
            if (FirewallPorts.Normalize(item.Ports) is not { } ports) Error($"The ports of firewall rule '{name}' are not valid. Use numbers and ranges such as 80,443,5000-5010.", "firewall", item.Id, field: "Ports");
            else if (ports.Length > 0 && item.Protocol == FirewallProtocol.Any) Error($"Firewall rule '{name}' has ports, so it needs TCP or UDP.", "firewall", item.Id, field: "Protocol");
            else if (ports.Length == 0 && item is { FileId: "", Action: FirewallAction.Allow, Direction: FirewallDirection.Inbound }) Warn($"Firewall rule '{name}' lets every program receive connections. Choose a program or ports.", "firewall", item.Id, field: "Program");
            if (!item.OnDomain && !item.OnPrivate && !item.OnPublic) Error($"Firewall rule '{name}' needs at least one kind of network.", "firewall", item.Id, field: "Networks");
            if (item.RemoteAddresses.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or ':' or '/' or '-' or ',' or ' '))) Error($"The addresses of firewall rule '{name}' are not valid. Use addresses, ranges or LocalSubnet.", "firewall", item.Id, msi, field: "Other computers");
            if (item.MsixProblem is { } reason) Warn($"Firewall rule '{name}' is left out of the MSIX because {reason}.", "firewall", item.Id, msix);
        }
        foreach (var item in project.Prerequisites)
        {
            var name = item.Name.Length > 0 ? item.Name : "without a name";
            if (item.Name.Length == 0) Error("A prerequisite has no name.", "prerequisites", item.Id, msi, field: "Name");
            if (item.Location.Length == 0) Error($"Prerequisite '{name}' needs a place to look, so that setup knows whether it is installed.", "prerequisites", item.Id, msi);
            if (item.Check == PrerequisiteCheck.VersionFolder && item.MinVersion.Length == 0) Error($"Prerequisite '{name}' needs a version to look for.", "prerequisites", item.Id, msi, field: "Lowest version");
            if (item.MinVersion.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(item.MinVersion, @"^\d+(\.\d+){0,3}$")) Error($"The version of prerequisite '{name}' must be numbers such as 14.40.33810.", "prerequisites", item.Id, msi, field: "Lowest version");
            if (item.SuccessCodes.Split(',').Any(c => !int.TryParse(c, out _))) Error($"The success codes of prerequisite '{name}' must be numbers separated by commas.", "prerequisites", item.Id, msi, field: "Exit codes that mean success");
            if (new[] { item.Name, item.Location, item.ValueName, item.Url, item.Arguments, item.Signer }.Any(t => t.Any(char.IsControl))) Error($"Prerequisite '{name}' contains a line break or another character that cannot be used.", "prerequisites", item.Id, msi);
            if (item.Source != PrerequisiteSource.Download)
            {
                CheckSource(item.SourcePath, $"Prerequisite '{name}'", "prerequisites", item.Id, msi, required: true, field: "File");
                if (item.SourcePath.Length > 0 && Path.GetExtension(item.SourcePath).ToLowerInvariant() is not (".exe" or ".msi")) Error($"Prerequisite '{name}' must be an .exe or .msi.", "prerequisites", item.Id, msi, field: "File");
            }
            else if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var url) || url.Scheme != "https") Error($"Prerequisite '{name}' needs an address that starts with https://.", "prerequisites", item.Id, msi, field: "Address");
            else if (item.Sha256.Length == 0 ? item.Signer.Length == 0 : item.Sha256.Length != 64 || !item.Sha256.All(char.IsAsciiHexDigit)) Error($"Setup runs the download of '{name}' as administrator, so it needs the name of its signer or its SHA-256 hash.", "prerequisites", item.Id, msi, field: "Signed by");
        }
        if (project.Prerequisites.Count > 0) Warn("Only the setup .exe installs the prerequisites. The MSI and the MSIX do not.", "prerequisites");
        foreach (var item in project.Users)
        {
            if (item.Name.Length is 0 or > 20) Error("A user name needs 1 to 20 characters.", "users", item.Id, msi, field: "User name");
            if (item.Password.Length == 0) Warn($"User '{item.Name}' has no password, which most security policies reject.", "users", item.Id, msi, field: "Password");
            if (LooksLikePlainPassword(item.Password)) Warn($"The password for user '{item.Name}' is readable by anyone who opens the MSI. Use a property such as [USERPASSWORD].", "users", item.Id, msi, field: "Password");
        }
        foreach (var item in project.Groups) if (item.Name.Length == 0) Error("A group has no name.", "users", item.Id, msi, field: "Group name");
        if (perUser && project.Certificates.Count + project.Drivers.Count + project.Users.Count + project.Groups.Count + project.ScheduledTasks.Count + project.FirewallRules.Count + project.BrowserExtensions.Count + project.Closing.Count > 0)
            Error("Certificates, drivers, accounts, firewall rules, scheduled tasks, browser extensions and closing programs need a per-machine install.", "general", null, msi, field: "Install for");

        if (project.Msi.Scope == InstallScope.Choice)
        {
            if (project.Msi.Ui == InstallerUi.None || !SetupLayout.Steps(project).Any(p => p.Kind == SetupPageKind.Scope))
                Warn("Nobody is asked who to install for, because setup does not show that page. Only a command with ALLUSERS=1 or MSIINSTALLPERUSER=1 can choose.", project.Msi.Ui == InstallerUi.None ? "general" : "setup-ui", null, msi, field: project.Msi.Ui == InstallerUi.None ? "Setup window" : "");
            var left = new (bool Has, string Name)[]
            {
                (project.Services.Count > 0, "services"), (project.Registry.Any(r => r.Root == RegistryRoot.LocalMachine), "values under HKEY_LOCAL_MACHINE"), (project.ScheduledTasks.Count > 0, "scheduled tasks"), (project.FirewallRules.Count > 0, "firewall rules"),
                (project.Certificates.Count > 0, "certificates"), (project.Drivers.Count > 0, "drivers"), (project.Users.Count + project.Groups.Count > 0, "accounts"), (project.BrowserExtensions.Count > 0, "browser extensions"), (project.Closing.Count > 0, "closing programs"),
                (project.Files.Any(f => project.GetDirectoryChain(f.DirectoryId).Any(d => d.Id is "WindowsFolder" or "SystemFolder" or "System64Folder" or "FontsFolder")), "files in the Windows folder, such as fonts")
            }.Where(l => l.Has).Select(l => l.Name).ToList();
            if (left.Count > 0) Warn($"Someone who installs this only for themselves does not get these parts, because they need an administrator: {string.Join(", ", left)}.", "general", null, msi, field: "Install for");
        }

        CheckExtensions();
        CheckComLibraries();
        CheckLinks();
        CheckClosing();
        foreach (var file in Fonts.Of(project))
        {
            if (perUser) Error($"A per-user install cannot add the font '{file.Name}'.", "fonts", file.Id, msi);
            if (Path.GetExtension(file.Name).Equals(".fon", StringComparison.OrdinalIgnoreCase)) Warn($"An MSIX cannot share '{file.Name}', because it is not a TrueType or OpenType font.", "fonts", file.Id, msix);
            else if (paths.Resolve(file.SourcePath) is var path && file.SourcePath.Length > 0 && File.Exists(path) && Fonts.ReadNames(path).Count == 0) Error($"'{file.Name}' is not a font that Windows can use.", "fonts", file.Id);
        }

        foreach (var item in project.Properties)
        {
            if (!Names.IsMsiIdentifier(item.Name)) Error($"'{item.Name}' is not a valid property name.", "properties", item.Id, msi, field: "Name");
            if (item.Secure && item.Name != item.Name.ToUpperInvariant()) Error($"'{item.Name}' must be all capitals to be passed to the elevated install.", "properties", item.Id, msi, field: "Name");
        }
        Duplicates(project.Properties.Select(p => p.Name), "property", "properties", msi);
        foreach (var item in project.LaunchConditions) if (item.Condition.Length == 0 || item.Message.Length == 0) Error("A requirement needs both a condition and a message.", "requirements", item.Id, msi);
        foreach (var item in project.Searches)
            if (item.Property != item.Property.ToUpperInvariant() || !Names.IsMsiIdentifier(item.Property)) Error($"Search property '{item.Property}' must be a name in capitals.", "requirements", item.Id, msi, field: "Store the value in property");

        foreach (var item in project.CustomActions.Where(a => !a.IsImported))
        {
            if (!Names.IsMsiIdentifier(item.Name)) Error($"Custom action '{item.Name}' needs a name made of letters, digits, _ or .", "actions", item.Id, msi, field: "Name");
            if (item.Kind is CustomActionKind.CallEmbeddedDll or CustomActionKind.RunEmbeddedExe) CheckSource(item.Source, $"Custom action '{item.Name}'", "actions", item.Id, msi, required: true, field: "Program file");
            if (item.Kind == CustomActionKind.RunInstalledFile && !files.Contains(item.Source)) Error($"Custom action '{item.Name}' needs a file from this package.", "actions", item.Id, msi);
            if (item.Kind is CustomActionKind.SetProperty or CustomActionKind.SetDirectory && item.Source.Length == 0) Error($"Custom action '{item.Name}' has nothing to set.", "actions", item.Id, msi);
            if (item.Kind is CustomActionKind.RunCommand or CustomActionKind.PowerShell && item.Target.Length == 0) Error($"Custom action '{item.Name}' has nothing to run.", "actions", item.Id, msi);
            if (item.Kind == CustomActionKind.PowerShell && ScriptProperties.UsesCommands(item.Target))
            {
                if (item.Timing != CustomActionTiming.Immediate) Error($"Custom action '{item.Name}' uses Get-MsiProperty or Set-MsiProperty. Those only work when it runs While preparing.", "actions", item.Id, msi, field: "Runs during");
                else if (item.DoNotWait) Warn($"Setup waits for custom action '{item.Name}' anyway, because it reads or sets properties.", "actions", item.Id, msi);
            }
            if (item.Sequence is CustomActionSequence.UserInterface or CustomActionSequence.Both && item.Timing != CustomActionTiming.Immediate && !IsSetter(item)) Error($"Custom action '{item.Name}' runs with the wizard, so its timing must be Immediate.", "actions", item.Id, msi, field: "Runs during");
        }
        Duplicates(project.CustomActions.Select(a => a.Name), "custom action", "actions", msi);

        foreach (var item in project.FileAssociations)
        {
            if (item.Extension.Trim('.').Length == 0) Error("A file association has no extension.", "associations", item.Id, field: "Extension");
            if (!files.Contains(item.FileId) && !(item.FileId.Length == 0 && item.Imported?.Has("Extension") == true)) Error($"The .{item.Extension.Trim('.')} association needs an app from this package.", "associations", item.Id, field: "Opens with");
            if (item.IconFileId.Length > 0 && !files.Contains(item.IconFileId)) Error($"The file with the icon of the .{item.Extension.Trim('.')} files is no longer in the package.", "associations", item.Id, field: "Icon");
        }
        foreach (var item in project.Protocols)
        {
            if (item.Scheme.Length < 2 || item.Scheme.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('+' or '-' or '.'))) Error($"'{item.Scheme}' is not a valid link scheme. Use lower-case letters and digits.", "associations", item.Id, field: "Link starts with");
            if (!files.Contains(item.FileId)) Error($"The {item.Scheme}: link needs an app from this package.", "associations", item.Id, field: "Opens with");
            if (item.IconFileId.Length > 0 && !files.Contains(item.IconFileId)) Error($"The file with the icon of the {item.Scheme}: links is no longer in the package.", "associations", item.Id, field: "Icon");
        }

        // Permissions
        foreach (var item in project.Permissions)
        {
            var found = item.Target switch
            {
                PermissionTarget.Folder => directories.Contains(item.TargetId), PermissionTarget.File => files.Contains(item.TargetId),
                PermissionTarget.RegistryKey => project.Registry.Any(r => r.Id == item.TargetId), _ => project.Services.Any(s => s.Id == item.TargetId)
            };
            if (!found && !item.IsImported) Error("A permission applies to something that is no longer in the package.", "permissions", item.Id, msi);
            var entries = project.PermissionEntries.Where(e => e.PermissionId == item.Id).ToList();
            if (item.CustomSddl.Length > 0)
            {
                if (!item.IsImported && !System.Text.RegularExpressions.Regex.IsMatch(item.CustomSddl, @"^([OG]:[^:]+)*D:\w*(\([^()]+\))*")) Error("The security descriptor must look like D:PAI(A;OICI;FA;;;BA).", "permissions", item.Id, msi);
            }
            else if (entries.Count == 0) Error("Choose who gets the permission.", "permissions", item.Id, msi);
            if (entries.Any(e => string.IsNullOrWhiteSpace(e.Account) || e.Account.IndexOfAny(['<', '>', '(', ')', ';']) >= 0)) Error("A permission needs the name of a user or group.", "permissions", item.Id, msi);
            if (!item.IsImported && item.Target is PermissionTarget.Folder && WellKnownFolders.Find(item.TargetId) is { } system) Error($"Changing the permissions of {system.DisplayName} itself would affect other programs. Choose a folder of your own.", "permissions", item.Id, msi);
            if (perUser) Error("Per-user installs cannot change permissions.", "permissions", item.Id, msi);
        }
        foreach (var group in project.Permissions.Where(p => p.Condition.Length == 0).GroupBy(p => (p.Target, p.TargetId)).Where(g => g.Count() > 1)) Error("The same item has two sets of permissions. Combine them.", "permissions", group.Last().Id, msi);

        // Conditions. Those already in an MSI are taken as they are.
        foreach (var (item, condition, name, section) in project.CustomActions.Select(a => ((PackageItem)a, a.Condition, $"custom action '{a.Name}'", "actions"))
            .Concat(project.LaunchConditions.Select(c => ((PackageItem)c, c.Condition, $"requirement '{c.Message}'", "requirements")))
            .Concat(project.Permissions.Select(p => ((PackageItem)p, p.Condition, "a permission", "permissions")))
            .Concat(project.SetupPages.Select(p => ((PackageItem)p, p.Condition, $"wizard page '{(p.Title.Length > 0 ? p.Title : p.Id)}'", "setup-ui"))))
            if (!item.IsImported && MsiCondition.Check(condition) is { } wrong) Error($"The condition of {name} is not valid. {wrong}", section, item.Id, msi);

        // MSIX
        if (project.Msix.IdentityName.Length is < 3 or > 50 || project.Msix.IdentityName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-'))) Error("The MSIX identity needs 3 to 50 letters, digits, dots or dashes.", "general", null, msix, field: "Package identity");
        if (!project.Msix.Publisher.Contains('=')) Error("The MSIX publisher must be a certificate subject such as CN=Contoso.", "general", null, msix, field: "Publisher");
        if (project.Applications.Count == 0) Error("An MSIX needs at least one application.", "applications", null, msix);
        foreach (var app in project.Applications)
        {
            if (!files.Contains(app.FileId) && app.ExecutablePath.Length == 0) Error($"Application '{app.DisplayName}' needs an executable from this package.", "applications", app.Id, msix, field: "Program");
            if (app.ExecutionAlias.Length > 0 && !app.ExecutionAlias.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Error($"The alias '{app.ExecutionAlias}' must end in .exe.", "applications", app.Id, msix, field: "Command name");
        }
        foreach (var fixup in project.Fixups)
        {
            if (fixup.ApplicationId.Length > 0 && project.Applications.All(a => a.Id != fixup.ApplicationId)) Error("A fixup is for an application that is not there any more.", "fixups", fixup.Id, msix, field: "For");
            if (fixup.Kind == FixupKind.SaveFiles && fixup.Files.Trim(' ', ';').Length == 0) Error("Say which files the program saves, such as *.log.", "fixups", fixup.Id, msix, field: "Files");
            if (fixup.Kind == FixupKind.Registry && fixup.Key.Trim('\\', ' ').Length == 0) Error("A fixup for the registry needs a key.", "fixups", fixup.Id, msix, field: "Key");
            if (fixup.Kind == FixupKind.Variable && fixup.Name.Trim().Length == 0) Error("A fixup for an environment variable needs its name.", "fixups", fixup.Id, msix, field: "Name");
        }
        if (project.Fixups.Count > 0 && project.Files.FirstOrDefault(f => !f.IsImported && f.Name.Equals("config.json", StringComparison.OrdinalIgnoreCase) && project.GetMsixPath(f.DirectoryId) == "") is { } config)
            Error("Fixups need the name config.json at the top of the MSIX, and a file of the program has it. Move the program into a folder below.", "files", config.Id, msix);
        CheckSource(project.Msix.LogoPath, "Logo", "logo", null, PackageFormats.Both);
        foreach (var image in project.LogoImages) CheckSource(image.SourcePath, "Logo image", "logo", image.Id, msix);
        CheckSource(project.Msi.PreviousPackage, "Previous version", "general", null, msi, field: "Previous version");
        Skipped(project.Environment.Count, "environment variable", "environment");
        Skipped(project.ScheduledTasks.Count, "scheduled task", "tasks");
        Skipped(project.Certificates.Count, "certificate", "certificates");
        Skipped(project.Drivers.Count, "driver", "drivers");
        Skipped(project.BrowserExtensions.Count, "browser extension", "extensions");
        Skipped(project.Links.Count, "file system link", "links");
        Skipped(project.ComLibraries.Count, "COM library registration", "com");
        Skipped(project.Users.Count + project.Groups.Count, "account", "users");
        Skipped(project.Permissions.Count, "permission", "permissions");
        Skipped(project.CustomActions.Count, "custom action", "actions");

        // Signing
        if (project.Signing.Source == SigningSource.PfxFile) CheckSource(project.Signing.PfxPath, "Signing certificate", "signing", null, PackageFormats.Both, required: true, field: "Certificate file");
        if (project.Signing.Source == SigningSource.CertificateStore && project.Signing.Thumbprint.Length == 0) Error("Choose a signing certificate.", "signing", field: "Certificate");
        if (project.Signing.Source == SigningSource.SelfSigned) Warn("The packages are signed for testing only. Choose a real certificate before you give them to others.", "signing");
        if (project.Signing.Source == SigningSource.None) Warn("Windows will not install an unsigned MSIX outside developer mode.", "signing", null, msix, field: "Sign packages with");
        return list;

        void Skipped(int count, string noun, string section)
        {
            if (count > 0) Warn($"{count} {noun}{(count == 1 ? " is" : "s are")} left out of the MSIX because the format does not support {(count == 1 ? "it" : "them")}.", section, null, msix);
        }
        void Duplicates(IEnumerable<string> names, string noun, string section, PackageFormats f)
        {
            foreach (var group in names.GroupBy(n => n).Where(g => g.Count() > 1)) Error($"The {noun} '{group.Key}' is used more than once.", section, null, f);
        }
        void CheckLanguages()
        {
            const string section = "languages";
            foreach (var group in project.SetupLanguages.GroupBy(l => l.Code).Where(g => g.Count() > 1 || g.Key == project.Msi.Language)) Error($"{SetupTexts.NameOf(group.Key)} is there twice.", section, group.Last().Id, msi);
            foreach (var language in project.SetupLanguages)
            {
                CheckSource(language.LicensePath, $"Licence in {SetupTexts.NameOf(language.Code)}", section, language.Id, msi);
                if (SetupTexts.Missing(project, language.Code) is { Count: > 0 } missing) Warn($"{missing.Count} {(missing.Count == 1 ? "text has" : "texts have")} no translation in {SetupTexts.NameOf(language.Code)}: {missing[0].Split('\n')[0]}{(missing.Count > 1 ? " and others" : "")}", section, language.Id, msi);
            }
        }
        void CheckExtensions()
        {
            const string section = "extensions";
            foreach (var item in project.BrowserExtensions)
            {
                var name = item.Name.Length > 0 ? item.Name : item.ExtensionId.Length > 0 ? item.ExtensionId : "The extension";
                if (!item.InChrome && !item.InEdge) Error($"{name}: choose a browser.", section, item.Id, msi, field: "Browsers");
                if (item.Source == ExtensionSource.File)
                {
                    CheckSource(item.SourcePath, name, section, item.Id, msi, required: true, field: "Extension file");
                    var path = paths.Resolve(item.SourcePath);
                    if (File.Exists(path)) try { BrowserExtensions.Read(path); } catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException) { Error(ex.Message, section, item.Id, msi, field: "Extension file"); }
                    Warn($"{name}: Chrome and Edge only install extensions from a file on computers that an organization manages.", section, item.Id, msi, field: "Extension file");
                }
                else if (!BrowserExtensions.IsId(item.ExtensionId)) Error($"{name} needs the ID or the address of its page in the store.", section, item.Id, msi, field: "ID or address");
                else if (item.Source == ExtensionSource.EdgeAddons && item.InChrome) Error($"{name}: Chrome cannot install extensions from Edge Add-ons. Use the one in the Chrome Web Store.", section, item.Id, msi, field: "Browsers");
                else if (item.Source == ExtensionSource.ChromeWebStore && item.InEdge) Warn($"{name}: on computers that no organization manages, Edge only installs extensions from Edge Add-ons this way.", section, item.Id, msi, field: "Browsers");
            }
            foreach (var group in project.BrowserExtensions.Where(e => e.Source != ExtensionSource.File && e.ExtensionId.Length > 0).GroupBy(e => e.ExtensionId).Where(g => g.Count() > 1)) Error($"The extension '{group.Key}' is there twice.", section, group.Last().Id, msi);
        }
        void CheckLinks()
        {
            const string section = "links";
            foreach (var item in project.Links.Where(i => !i.IsImported))
            {
                if (Links.FindProblem(project, item) is { } problem) { Error(problem.Text, section, item.Id, msi, field: problem.Field); continue; }
                if (item.Kind == LinkKind.FileLink && project.Files.Any(f => f.DirectoryId == item.DirectoryId && f.Name.Equals(item.Name.Trim(), StringComparison.OrdinalIgnoreCase))) Error($"The package also has a file with the name of the link '{item.Name}', in the same folder.", section, item.Id, msi, field: "Name");
                if (perUser && item.Kind != LinkKind.Junction) Warn($"Windows only lets administrators make the symbolic link '{item.Name}', except in developer mode. A per-user install works with a junction.", section, item.Id, msi, field: "Kind");
            }
            foreach (var group in project.Links.Where(i => i.Name.Length > 0).GroupBy(i => Links.Place(project, i), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) Error($"The link '{group.Key}' is there twice.", section, group.Last().Id, msi, field: "Name");
        }
        void CheckComLibraries()
        {
            const string section = "com";
            foreach (var item in project.ComLibraries.Where(i => i.Imported is { } from ? !from.IsUnchanged(i) : !i.IsImported))
            {
                var file = project.Files.FirstOrDefault(f => f.Id == item.FileId);
                if (!files.Contains(item.FileId)) { Error("Choose a file from this package.", section, item.Id, msi, field: "File"); continue; }
                var path = file is null ? mirrored[item.FileId] : file.SourcePath.Length > 0 ? paths.Resolve(file.SourcePath) : null;
                if (ComLibraries.FindProblem(item, file?.Name ?? Path.GetFileName(path!), path, project.Product.Architecture) is { } reason) Error(reason, section, item.Id, msi, field: "File");
            }
            foreach (var group in project.ComLibraries.Where(i => i.FileId.Length > 0).GroupBy(i => i.FileId).Where(g => g.Count() > 1)) Error($"'{project.Files.FirstOrDefault(f => f.Id == group.Key)?.Name ?? group.Key}' is there twice.", section, group.Last().Id, msi);
        }
        void CheckClosing()
        {
            const string section = "closing";
            foreach (var item in project.Closing)
            {
                var name = item.Name.Trim();
                var isProgram = item.Kind == ClosingKind.Program;
                if (name.Length == 0) Error(isProgram ? "Choose which program to close." : "Choose which service to stop.", section, item.Id, msi, field: "Name");
                else if (name.AsSpan().ContainsAny("\\/:*?\"<>|")) Error(isProgram ? $"'{name}' is not the file name of a program, such as winword.exe." : $"'{name}' is not the short name of a service.", section, item.Id, msi, field: "Name");
                else if (ClosingLimits.IsNeeded(item)) Error($"Windows or the installation itself needs '{name}', so it cannot be {(isProgram ? "closed" : "stopped")}.", section, item.Id, msi, field: "Name");
                else if (isProgram && name.Contains('.') && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) Warn($"'{name}' does not end in .exe, so '{name}.exe' is closed.", section, item.Id, msi, field: "Name");
            }
            foreach (var group in project.Closing.Where(c => c.Name.Trim().Length > 0).GroupBy(c => (c.Kind, ClosingLimits.Plain(c.Name))).Where(g => g.Count() > 1)) Error($"'{group.First().Name}' is there twice.", section, group.Last().Id, msi);
            if (project.Closing.Count > ClosingLimits.Most) Error($"An installation can close up to {ClosingLimits.Most} programs and services.", section, null, msi);
            if (project.Closing.Any(c => c.Kind == ClosingKind.Program) && !project.Warning.Enabled) Warn("People are not told before their programs are closed. Turn on the user warning, so that they can save their work first.", section, null, msi);
        }
        void CheckWarning()
        {
            const string section = "warning";
            var warning = project.Warning;
            var company = new CompanySettings();
            try { company = CompanySettings.Shared; } catch (BuildException ex) { Error(ex.Message, section, null, msi); }
            if (string.IsNullOrWhiteSpace(warning.Message)) Error("The user warning needs a message.", section, null, msi, field: "Text");
            if (string.IsNullOrWhiteSpace(warning.Action)) Error("The user warning needs a word for what is about to happen, such as Update.", section, null, msi, field: "What happens, in a word");
            if (warning.Minutes is < 1 or > UserWarning.MaxMinutes) Error($"The user warning can wait for 1 to {UserWarning.MaxMinutes} minutes.", section, null, msi, field: "Minutes to answer");
            if (warning.CanDelay && warning.DaysToDelay is < 1 or > UserWarning.MaxDays) Error($"The installation can be delayed on 1 to {UserWarning.MaxDays} days.", section, null, msi, field: "On how many days");
            CheckSource(warning.AppLogoPath, "App logo", section, null, msi, field: "App logo");
            if (!company.HasAccent && !SetupLayout.TryParseColor(warning.Accent, out _)) Error($"'{warning.Accent}' is not a colour such as {SetupDesign.DefaultAccent}.", section, null, msi, field: "Colour");
            if (!company.HasLogo) CheckSource(warning.LogoPath, "Company logo", section, null, msi, field: "Company logo");
            var programs = warning.Programs.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (programs.FirstOrDefault(p => p.AsSpan().ContainsAny("\\/:*?\"<>|")) is { } wrong) Error($"'{wrong}' is not the name of a program, such as teams.exe.", section, null, msi, field: "Programs");
            if (warning.ClosePrograms && programs.Length == 0) Warn("There are no programs to close.", section, null, msi, field: "Programs");
            if (project.Msi.Scope == InstallScope.PerUser) Warn("The user warning only appears when the system installs the package, and a package for one person is not installed that way.", section, null, msi);
        }
        void CheckWizard()
        {
            const string section = "setup-ui";
            var design = project.SetupDesign;
            CheckSource(project.Msi.LicensePath, "Licence file", section, "License", msi, field: "Licence file");
            foreach (var (path, what) in new[] { (design.SideImagePath, "Side picture"), (design.LogoPath, "Logo") })
            {
                CheckSource(path, what, section, null, msi);
                if (path.Length > 0 && Path.GetExtension(path).ToLowerInvariant() is not (".bmp" or ".jpg" or ".jpeg")) Error($"{what}: Windows Installer only shows BMP and JPEG pictures.", section, null, msi);
            }
            if (!SetupLayout.TryParseColor(design.AccentColor, out _)) Error($"'{design.AccentColor}' is not a colour such as {SetupDesign.DefaultAccent}.", section, null, msi, field: "Colour");
            if (design.RunFileId.Length > 0 && !project.Files.Any(f => f.Id == design.RunFileId) && !project.FolderSources.Any(s => Directory.Exists(paths.Resolve(s.SourceFolder)) && ProjectResolver.EnumerateFiles(s, paths.Resolve(s.SourceFolder)).Any(p => ProjectResolver.FolderFileId(s, p) == design.RunFileId)))
                Error("The program to start after setup is not in the package.", section, "Finish", msi);
            foreach (var page in project.SetupPages.Where(p => p.Kind == SetupPageKind.Questions && p.IsShown))
            {
                var name = page.Title.Length > 0 ? page.Title : "Questions";
                if (!SetupLayout.IsUsed(project, page)) { Warn($"Wizard page '{name}' has no questions, so it is not shown.", section, page.Id, msi); continue; }
                if (SetupLayout.Build(project, page).Overflows) Error($"Wizard page '{name}' has more questions than fit. Move some to another page.", section, page.Id, msi);
                // The condition is combined with others in columns that hold 255 characters.
                if (page.Condition.Length > 100) Error($"The condition of wizard page '{name}' is too long.", section, page.Id, msi);
                if (SetupLayout.RequiredCondition(project, page) is { Length: > 140 }) Error($"Wizard page '{name}' has too many required questions. Move some to another page.", section, page.Id, msi);
            }
            foreach (var group in SetupLayout.Answers(project).GroupBy(q => q.Property))
            {
                var q = group.First();
                var label = q.Label.Length > 0 ? q.Label : q.Property;
                if (!Names.IsMsiIdentifier(q.Property) || q.Property != q.Property.ToUpperInvariant() || q.Property.Length > 72) Error($"'{label}' needs a property name in capitals, such as SERVER_NAME.", section, q.Id, msi, field: "Property");
                else if (group.Count() > 1) Error($"Two questions store their answer in {q.Property}.", section, group.Last().Id, msi, field: "Property");
                foreach (var item in group)
                {
                    var choices = item.ParseChoices();
                    if (item.HasChoices && choices.Count < 2) Error($"'{label}' needs at least two choices.", section, item.Id, msi, field: "Choices");
                    if (item.HasChoices && (choices.Any(c => c.Value.Length is 0 or > 64) || choices.DistinctBy(c => c.Value).Count() != choices.Count)) Error($"The choices of '{label}' need different values of up to 64 characters.", section, item.Id, msi, field: "Choices");
                    if (item.HasChoices && choices.Count > 1 && choices.All(c => c.Value != item.InitialValue)) Error($"The starting value of '{label}' is not one of its choices.", section, item.Id, msi, field: "Starting value");
                    if (item.Kind == SetupQuestionKind.CheckBox && item.CheckedValue.Length is 0 or > 64) Error($"'{label}' needs a value to store when it is ticked.", section, item.Id, msi, field: "Value when ticked");
                    if (item.Kind == SetupQuestionKind.Password && item.DefaultValue.Length > 0) Warn($"The starting password for '{label}' is readable by anyone who opens the MSI.", section, item.Id, msi, field: "Starting value");
                }
            }
        }

        void CheckSource(string path, string what, string section, string? id, PackageFormats f, bool required = false, string field = "")
        {
            if (path.Length == 0) { if (required) Error($"{what} has no source file.", section, id, f, field); }
            else if (!File.Exists(paths.Resolve(path))) Error($"{what} not found: {paths.Resolve(path)}", section, id, f, field);
        }
    }

    private static bool IsSetter(CustomActionItem a) => a.Kind is CustomActionKind.SetProperty or CustomActionKind.SetDirectory or CustomActionKind.ShowError;
    private static bool HasProperty(string value) => value.Replace("[INSTALLDIR]", "") is var v && v.Contains('[') && v.Contains(']');
    private static bool LooksLikePlainPassword(string value) => value.Length > 0 && !(value.StartsWith('[') && value.EndsWith(']'));

    public static bool TryParseDword(string text, out uint value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return uint.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out value);
        if (uint.TryParse(text, out value)) return true;
        if (!int.TryParse(text, out var signed)) return false;
        value = unchecked((uint)signed);
        return true;
    }
}
