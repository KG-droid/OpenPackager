using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenPackager.Core.Models;

/// <summary>Base class for everything that can be added to a package.</summary>
public abstract partial class PackageItem : ObservableObject
{
    /// <summary>Stable key. For items read from an MSI this is the row's primary key.</summary>
    public string Id { get; set; } = "";

    /// <summary>True when the item was read from an existing package rather than added by the user.</summary>
    public bool IsImported { get; set; }

    /// <summary>The MSI component that already owns the item, or null when a component should be generated.</summary>
    public string? ComponentId { get; set; }

    /// <summary>Feature that installs the item. Empty means the first feature.</summary>
    [ObservableProperty] public partial string FeatureId { get; set; } = "";

    /// <summary>The rows of an opened MSI the item was read from, when the package does it in another way than OpenPackager would.</summary>
    public ImportedContent? Imported { get; set; }
}

public sealed partial class DirectoryItem : PackageItem
{
    [ObservableProperty] public partial string? ParentId { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>Create the folder even when nothing is installed in it.</summary>
    [ObservableProperty] public partial bool CreateIfEmpty { get; set; }
}

public sealed partial class FileItem : PackageItem
{
    /// <summary>File on disk. Empty for files that are still inside an opened package.</summary>
    [ObservableProperty] public partial string SourcePath { get; set; } = "";
    [ObservableProperty] public partial string DirectoryId { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool ReadOnly { get; set; }
    [ObservableProperty] public partial bool Hidden { get; set; }
    [ObservableProperty] public partial bool Vital { get; set; } = true;
    [ObservableProperty] public partial bool KeepOnUninstall { get; set; }
    [ObservableProperty] public partial bool NeverOverwrite { get; set; }
    /// <summary>Install the file even over a newer version.</summary>
    [ObservableProperty] public partial bool AlwaysOverwrite { get; set; }
    [ObservableProperty] public partial long Size { get; set; }
    [ObservableProperty] public partial string? Version { get; set; }
    public string? Language { get; set; }
    public int Sequence { get; set; }
    /// <summary>Attribute bits read from an MSI that have no dedicated property.</summary>
    public int ExtraAttributes { get; set; }
}

/// <summary>A folder on disk whose contents are collected each time the package is built.</summary>
public sealed partial class FolderSource : PackageItem
{
    [ObservableProperty] public partial string SourceFolder { get; set; } = "";
    [ObservableProperty] public partial string DirectoryId { get; set; } = "";
    /// <summary>Glob patterns separated by semicolons.</summary>
    [ObservableProperty] public partial string Include { get; set; } = "**/*";
    [ObservableProperty] public partial string Exclude { get; set; } = "**/*.pdb";
    [ObservableProperty] public partial bool NeverOverwrite { get; set; }
    [ObservableProperty] public partial bool AlwaysOverwrite { get; set; }
}

/// <summary>An image to use for one of the MSIX logo sizes instead of the one made from the main logo.</summary>
public sealed partial class LogoImage : PackageItem
{
    /// <summary>The size's key, see <see cref="Services.LogoSize"/>.</summary>
    public string Size { get; set; } = "";
    [ObservableProperty] public partial string SourcePath { get; set; } = "";
}

public sealed partial class FeatureItem : PackageItem
{
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string? ParentId { get; set; }
    [ObservableProperty] public partial bool InstallByDefault { get; set; } = true;
    [ObservableProperty] public partial bool Required { get; set; }
    public int? Level { get; set; }
    public int? Display { get; set; }
    /// <summary>InstallByDefault as read from the MSI; while unchanged the original level is kept.</summary>
    public bool? ImportedDefault { get; set; }
    public int ExtraAttributes { get; set; }
    public string? ConfigurableDirectory { get; set; }
}

public sealed partial class RegistryItem : PackageItem
{
    [ObservableProperty] public partial RegistryRoot Root { get; set; } = RegistryRoot.LocalMachine;
    [ObservableProperty] public partial string Key { get; set; } = "";
    /// <summary>Value name. Empty is the key's default value.</summary>
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial RegistryValueType Type { get; set; } = RegistryValueType.String;
    [ObservableProperty] public partial string Value { get; set; } = "";
    [ObservableProperty] public partial bool KeepOnUninstall { get; set; }
    /// <summary>MSI name flags (+, - or *) that create or remove a whole key instead of writing a value.</summary>
    public string? KeyAction { get; set; }
    /// <summary>The MSI value when it uses a form the editor cannot express. Cleared as soon as the value is edited.</summary>
    public string? RawValue { get; set; }

    partial void OnValueChanged(string value) => RawValue = null;
    partial void OnTypeChanged(RegistryValueType value) => RawValue = null;
}

public sealed partial class ShortcutItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string DirectoryId { get; set; } = "";
    /// <summary>The installed file the shortcut opens. Leave empty to use <see cref="CustomTarget"/>.</summary>
    [ObservableProperty] public partial string TargetFileId { get; set; } = "";
    [ObservableProperty] public partial string CustomTarget { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string WorkingDirectoryId { get; set; } = "";
    [ObservableProperty] public partial string IconPath { get; set; } = "";
    public string? ImportedIcon { get; set; }
    /// <summary>The MSI target (for example an advertised feature). Cleared when the target is edited.</summary>
    public string? ImportedTarget { get; set; }
    public int? IconIndex { get; set; }
    public int? ShowCommand { get; set; }
    public int? Hotkey { get; set; }

    partial void OnTargetFileIdChanged(string value) => ImportedTarget = null;
    partial void OnCustomTargetChanged(string value) => ImportedTarget = null;
    partial void OnIconPathChanged(string value) { if (value.Length > 0) ImportedIcon = null; }
}

public sealed partial class ServiceItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial ServiceStart Start { get; set; } = ServiceStart.Automatic;
    [ObservableProperty] public partial ServiceAccount Account { get; set; } = ServiceAccount.LocalSystem;
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    /// <summary>Service names separated by semicolons.</summary>
    [ObservableProperty] public partial string Dependencies { get; set; } = "";
    [ObservableProperty] public partial bool StartOnInstall { get; set; } = true;
    [ObservableProperty] public partial bool StopOnUninstall { get; set; } = true;
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
    [ObservableProperty] public partial bool RestartOnFailure { get; set; }
    public int ServiceType { get; set; } = 0x10;
    public int ErrorControl { get; set; } = 1;
    public string? LoadOrderGroup { get; set; }
    /// <summary>Key of the ServiceControl row that belongs to this service.</summary>
    public string? ControlId { get; set; }
    public int ExtraControlEvents { get; set; }
}

public sealed partial class EnvironmentItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Value { get; set; } = "";
    [ObservableProperty] public partial EnvironmentAction Action { get; set; } = EnvironmentAction.Set;
    [ObservableProperty] public partial bool IsSystem { get; set; } = true;
    [ObservableProperty] public partial bool KeepOnUninstall { get; set; }
    /// <summary>Name prefix read from the MSI. Cleared when an option it encodes is edited.</summary>
    public string? ImportedPrefix { get; set; }

    partial void OnActionChanged(EnvironmentAction value) => ImportedPrefix = null;
    partial void OnIsSystemChanged(bool value) => ImportedPrefix = null;
    partial void OnKeepOnUninstallChanged(bool value) => ImportedPrefix = null;
}

public sealed partial class ScheduledTaskItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial string CustomCommand { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial TaskTrigger Trigger { get; set; } = TaskTrigger.Daily;
    /// <summary>Repeat interval, in the trigger's own unit (days, weeks, hours or minutes).</summary>
    [ObservableProperty] public partial int Interval { get; set; } = 1;
    /// <summary>24-hour start time, HH:mm.</summary>
    [ObservableProperty] public partial string StartTime { get; set; } = "09:00";
    /// <summary>For weekly tasks: MON,TUE,... For monthly tasks: day of month.</summary>
    [ObservableProperty] public partial string Days { get; set; } = "MON";
    [ObservableProperty] public partial TaskAccount Account { get; set; } = TaskAccount.System;
    [ObservableProperty] public partial string UserName { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool HighestPrivileges { get; set; } = true;
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
}

public sealed partial class CertificateItem : PackageItem
{
    [ObservableProperty] public partial string SourcePath { get; set; } = "";
    [ObservableProperty] public partial CertificateStore Store { get; set; } = CertificateStore.TrustedRoot;
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
}

public sealed partial class DriverItem : PackageItem
{
    /// <summary>The driver's .inf file. Everything in the same folder is packaged with it.</summary>
    [ObservableProperty] public partial string InfPath { get; set; } = "";
    [ObservableProperty] public partial bool InstallOnDevices { get; set; } = true;
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
}

public sealed partial class FirewallRuleItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>The program the rule is about. Empty for every program.</summary>
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial FirewallDirection Direction { get; set; } = FirewallDirection.Inbound;
    [ObservableProperty] public partial FirewallAction Action { get; set; } = FirewallAction.Allow;
    [ObservableProperty] public partial FirewallProtocol Protocol { get; set; } = FirewallProtocol.Tcp;
    /// <summary>Ports such as "80,443,5000-5010": this computer's for incoming connections, the other computer's for outgoing ones. Empty for all.</summary>
    [ObservableProperty] public partial string Ports { get; set; } = "";
    /// <summary>Addresses, ranges or LocalSubnet, separated by commas. Empty for any.</summary>
    [ObservableProperty] public partial string RemoteAddresses { get; set; } = "";
    [ObservableProperty] public partial bool OnDomain { get; set; } = true;
    [ObservableProperty] public partial bool OnPrivate { get; set; } = true;
    [ObservableProperty] public partial bool OnPublic { get; set; }
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
    /// <summary>Why an MSIX cannot contain the rule, or null when it can.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? MsixProblem => Action == FirewallAction.Block ? "it blocks connections" : FileId.Length == 0 ? "it is not for one program" : RemoteAddresses.Trim().Length > 0 ? "it is limited to certain addresses" : Ports.Contains('[') ? "its ports are chosen during setup" : null;
}

/// <summary>An extension that Chrome or Edge installs by itself, because a policy says so.</summary>
public sealed partial class BrowserExtensionItem : PackageItem
{
    /// <summary>Only for the list. Browsers show the extension's own name.</summary>
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>32 letters from a to p, the last part of the address in the store.</summary>
    [ObservableProperty] public partial string ExtensionId { get; set; } = "";
    [ObservableProperty] public partial ExtensionSource Source { get; set; }
    /// <summary>The .crx file.</summary>
    [ObservableProperty] public partial string SourcePath { get; set; } = "";
    [ObservableProperty] public partial bool InChrome { get; set; } = true;
    [ObservableProperty] public partial bool InEdge { get; set; } = true;
    [ObservableProperty] public partial bool CanBeTurnedOff { get; set; }
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
}

/// <summary>A folder junction or a symbolic link.</summary>
public sealed partial class LinkItem : PackageItem
{
    [ObservableProperty] public partial LinkKind Kind { get; set; }
    /// <summary>The folder that the link is in.</summary>
    [ObservableProperty] public partial string DirectoryId { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>The path that it leads to, which can have properties such as [INSTALLDIR].</summary>
    [ObservableProperty] public partial string Target { get; set; } = "";
    /// <summary>Makes the folder that it leads to when it is missing. Files are never made.</summary>
    [ObservableProperty] public partial bool CreateTarget { get; set; } = true;
    /// <summary>Goes ahead without the link when a file or a folder with files has its place, rather than stopping the installation.</summary>
    [ObservableProperty] public partial bool KeepExisting { get; set; }
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; } = true;
}

/// <summary>A file of the package that other programs find through the registry: an ActiveX control, an automation library, an add-in.</summary>
public sealed partial class ComLibraryItem : PackageItem
{
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial ComRegistration Method { get; set; }
    /// <summary>How much disk space the package said that it needs for this. Kept as it was.</summary>
    public int? Cost { get; set; }
}

/// <summary>A program that is closed, or a service that is stopped, while the package is being installed.</summary>
public sealed partial class ClosingItem : PackageItem
{
    [ObservableProperty] public partial ClosingKind Kind { get; set; }
    /// <summary>A file name such as winword.exe, or the short name of a service.</summary>
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>The program cannot be opened, or the service is disabled, until the installation has finished.</summary>
    [ObservableProperty] public partial bool KeepClosed { get; set; } = true;
    [ObservableProperty] public partial bool WhenUninstalling { get; set; } = true;
}

/// <summary>Something that has to be on the computer before the MSI is installed. The setup .exe takes care of it.</summary>
public sealed partial class PrerequisiteItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial PrerequisiteCheck Check { get; set; }
    [ObservableProperty] public partial RegistryRoot Root { get; set; } = RegistryRoot.LocalMachine;
    /// <summary>The registry key, the folder with subfolders named after versions, or the file. Folders and files can use %ProgramFiles% and the like.</summary>
    [ObservableProperty] public partial string Location { get; set; } = "";
    [ObservableProperty] public partial string ValueName { get; set; } = "";
    /// <summary>The lowest version that is good enough. Empty when any will do.</summary>
    [ObservableProperty] public partial string MinVersion { get; set; } = "";
    [ObservableProperty] public partial PrerequisiteSource Source { get; set; }
    [ObservableProperty] public partial string Url { get; set; } = "";
    [ObservableProperty] public partial string SourcePath { get; set; } = "";
    /// <summary>The company whose signature a download must have. The file behind the address may change then.</summary>
    [ObservableProperty] public partial string Signer { get; set; } = "";
    /// <summary>The exact contents a download must have, for files without a signature.</summary>
    [ObservableProperty] public partial string Sha256 { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "/install /quiet /norestart";
    /// <summary>Exit codes that mean success. 3010 and 1641, which ask for a restart, always do.</summary>
    [ObservableProperty] public partial string SuccessCodes { get; set; } = "0,1638";
    /// <summary>The package works without it, so setup shows a check box with its size.</summary>
    [ObservableProperty] public partial bool Optional { get; set; }
    [ObservableProperty] public partial bool ChosenByDefault { get; set; } = true;
}

public sealed partial class UserItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string FullName { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    /// <summary>Password, or a property reference such as [USERPASSWORD].</summary>
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial bool PasswordNeverExpires { get; set; } = true;
    /// <summary>Group names separated by semicolons.</summary>
    [ObservableProperty] public partial string Groups { get; set; } = "";
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; }
}

public sealed partial class GroupItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    /// <summary>Account names separated by semicolons.</summary>
    [ObservableProperty] public partial string Members { get; set; } = "";
    [ObservableProperty] public partial bool RemoveOnUninstall { get; set; }
}

public sealed partial class PropertyItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Value { get; set; } = "";
    /// <summary>Pass the value to the elevated part of the install (SecureCustomProperties).</summary>
    [ObservableProperty] public partial bool Secure { get; set; }
    /// <summary>Keep the value out of log files (MsiHiddenProperties).</summary>
    [ObservableProperty] public partial bool Hidden { get; set; }
}

public sealed partial class RegistrySearchItem : PackageItem
{
    [ObservableProperty] public partial string Property { get; set; } = "";
    [ObservableProperty] public partial RegistryRoot Root { get; set; } = RegistryRoot.LocalMachine;
    [ObservableProperty] public partial string Key { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool Search64Bit { get; set; } = true;
    public int LocatorType { get; set; } = 2;
}

public sealed partial class LaunchConditionItem : PackageItem
{
    [ObservableProperty] public partial string Condition { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
}

public sealed partial class CustomActionItem : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial CustomActionKind Kind { get; set; } = CustomActionKind.RunCommand;
    /// <summary>File key, property name, directory key or path of the embedded binary, depending on the kind.</summary>
    [ObservableProperty] public partial string Source { get; set; } = "";
    /// <summary>Command line, arguments, value, DLL entry point, script or message, depending on the kind.</summary>
    [ObservableProperty] public partial string Target { get; set; } = "";
    [ObservableProperty] public partial CustomActionTiming Timing { get; set; } = CustomActionTiming.Deferred;
    [ObservableProperty] public partial bool RunAsSystem { get; set; } = true;
    [ObservableProperty] public partial bool IgnoreExitCode { get; set; }
    [ObservableProperty] public partial bool DoNotWait { get; set; }
    [ObservableProperty] public partial bool HideFromLog { get; set; }
    [ObservableProperty] public partial CustomActionSequence Sequence { get; set; } = CustomActionSequence.Execute;
    [ObservableProperty] public partial ActionPosition Position { get; set; } = ActionPosition.After;
    [ObservableProperty] public partial string Anchor { get; set; } = "InstallFiles";
    [ObservableProperty] public partial string Condition { get; set; } = "NOT Installed";
    /// <summary>Type value exactly as read from the MSI.</summary>
    public int? RawType { get; set; }
    /// <summary>Binary table key when the binary is already in the MSI.</summary>
    public string? ImportedBinary { get; set; }
    /// <summary>Number of the script when it is one that can set properties and is already in the MSI.</summary>
    public int? ImportedScript { get; set; }
    public int? ExecuteNumber { get; set; }
    public int? UiNumber { get; set; }
    /// <summary>Position as imported, used to tell whether the user moved the action.</summary>
    public string? ImportedPlacement { get; set; }
    public string Placement => $"{Sequence}|{Position}|{Anchor}";
}

/// <summary>A raw change to one MSI table row, applied after the rest of the project has been built.</summary>
public sealed partial class TableEdit : PackageItem
{
    public string Table { get; set; } = "";
    public TableEditAction Action { get; set; }
    /// <summary>Primary key column values.</summary>
    public Dictionary<string, string?> Keys { get; set; } = [];
    /// <summary>Column values to set. Columns left out keep their built value.</summary>
    public Dictionary<string, string?> Values { get; set; } = [];
}

public sealed partial class FileAssociationItem : PackageItem
{
    /// <summary>Extension without the leading dot.</summary>
    [ObservableProperty] public partial string Extension { get; set; } = "";
    [ObservableProperty] public partial string ProgId { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string ContentType { get; set; } = "";
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "\"%1\"";
    /// <summary>The file with the icon of the documents. Empty for the program itself.</summary>
    [ObservableProperty] public partial string IconFileId { get; set; } = "";
    /// <summary>Which of the icons in that file it is.</summary>
    [ObservableProperty] public partial int IconIndex { get; set; }
}

public sealed partial class ProtocolItem : PackageItem
{
    [ObservableProperty] public partial string Scheme { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string FileId { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "\"%1\"";
    /// <summary>The file with the icon. Empty for the program itself.</summary>
    [ObservableProperty] public partial string IconFileId { get; set; } = "";
    [ObservableProperty] public partial int IconIndex { get; set; }
}

/// <summary>An MSIX application entry: one tile in the Start menu.</summary>
public sealed partial class MsixApplication : PackageItem
{
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";
    [ObservableProperty] public partial string FileId { get; set; } = "";
    /// <summary>Package-relative path, used when the executable was read from an existing MSIX.</summary>
    [ObservableProperty] public partial string ExecutablePath { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    [ObservableProperty] public partial string BackgroundColor { get; set; } = "transparent";
    [ObservableProperty] public partial bool ShowInStart { get; set; } = true;
    /// <summary>Command name that starts the app from a terminal, for example contoso.exe.</summary>
    [ObservableProperty] public partial string ExecutionAlias { get; set; } = "";
    [ObservableProperty] public partial bool RunAtLogon { get; set; }
}

public sealed partial class MsixCapability : PackageItem
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    /// <summary>Manifest prefix: empty, uap, rescap or device.</summary>
    [ObservableProperty] public partial string Kind { get; set; } = "";
}
