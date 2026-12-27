using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Services;

/// <summary>Plain-language names for values, and the lists offered in combo boxes.</summary>
public static class Text
{
    private static readonly Dictionary<Enum, string> Names = new()
    {
        [PackageArchitecture.X86] = "32-bit (x86)", [PackageArchitecture.X64] = "64-bit (x64)", [PackageArchitecture.Arm64] = "ARM (Arm64)",
        [InstallScope.PerMachine] = "Everyone on the computer", [InstallScope.PerUser] = "Only the user who installs it", [InstallScope.Choice] = "Whoever installs it chooses",
        [InstallerUi.None] = "Progress window only", [InstallerUi.Wizard] = "Full setup wizard",
        [CabCompression.High] = "Smallest file", [CabCompression.MsZip] = "Faster build", [CabCompression.None] = "No compression",
        [UpgradeBehavior.MajorUpgrade] = "Replace older versions automatically", [UpgradeBehavior.None] = "Do not detect other versions",
        [FileReplacement.Default] = "Only replace older versions", [FileReplacement.Always] = "Always replace",
        [RestartBehavior.Default] = "Ask, or restart without asking when silent", [RestartBehavior.Never] = "Never restart", [RestartBehavior.NotAtTheEnd] = "No restart at the end", [RestartBehavior.Always] = "Always restart at the end",
        [LinkKind.Junction] = "Folder junction", [LinkKind.FolderLink] = "Symbolic link to a folder", [LinkKind.FileLink] = "Symbolic link to a file",
        [ComRegistration.Package] = "By the package (recommended)", [ComRegistration.SelfRegister] = "By the file itself, like regsvr32",
        [RegistryRoot.LocalMachine] = "HKEY_LOCAL_MACHINE", [RegistryRoot.CurrentUser] = "HKEY_CURRENT_USER", [RegistryRoot.ClassesRoot] = "HKEY_CLASSES_ROOT", [RegistryRoot.Users] = "HKEY_USERS", [RegistryRoot.MachineOrUser] = "Machine or user, by install scope",
        [RegistryValueType.String] = "Text", [RegistryValueType.ExpandString] = "Expandable text", [RegistryValueType.MultiString] = "Multiple lines", [RegistryValueType.DWord] = "Number (DWORD)", [RegistryValueType.Binary] = "Binary (hex)",
        [EnvironmentAction.Set] = "Set the value", [EnvironmentAction.Append] = "Add to the end", [EnvironmentAction.Prepend] = "Add to the beginning", [EnvironmentAction.Remove] = "Delete the variable",
        [ServiceStart.Automatic] = "Automatic", [ServiceStart.AutomaticDelayed] = "Automatic, delayed", [ServiceStart.Manual] = "Manual", [ServiceStart.Disabled] = "Disabled",
        [ServiceAccount.LocalSystem] = "Local System", [ServiceAccount.LocalService] = "Local Service", [ServiceAccount.NetworkService] = "Network Service", [ServiceAccount.Custom] = "Specific account",
        [TaskTrigger.Daily] = "Daily", [TaskTrigger.Weekly] = "Weekly", [TaskTrigger.Monthly] = "Monthly", [TaskTrigger.Hourly] = "Hourly", [TaskTrigger.Minutes] = "Every few minutes", [TaskTrigger.AtLogon] = "When a user signs in", [TaskTrigger.AtStartup] = "When the computer starts", [TaskTrigger.Once] = "Once",
        [TaskAccount.System] = "Local System", [TaskAccount.LocalService] = "Local Service", [TaskAccount.NetworkService] = "Network Service", [TaskAccount.InteractiveUser] = "The user who installs it", [TaskAccount.Custom] = "Specific account",
        [CertificateStore.TrustedRoot] = "Trusted Root Authorities", [CertificateStore.IntermediateAuthorities] = "Intermediate Authorities", [CertificateStore.TrustedPublishers] = "Trusted Publishers", [CertificateStore.TrustedPeople] = "Trusted People", [CertificateStore.Personal] = "Personal",
        [CustomActionKind.RunCommand] = "Run a command", [CustomActionKind.RunInstalledFile] = "Run an installed program", [CustomActionKind.RunEmbeddedExe] = "Run a program without installing it", [CustomActionKind.CallEmbeddedDll] = "Call a function in a DLL",
        [CustomActionKind.PowerShell] = "Run a PowerShell script", [CustomActionKind.SetProperty] = "Set a property", [CustomActionKind.SetDirectory] = "Set a folder", [CustomActionKind.ShowError] = "Stop with a message", [CustomActionKind.Other] = "Other type",
        [CustomActionTiming.Deferred] = "While making changes", [CustomActionTiming.Immediate] = "While preparing", [CustomActionTiming.Rollback] = "Only if setup fails", [CustomActionTiming.Commit] = "After setup succeeds",
        [CustomActionSequence.Execute] = "Every install", [CustomActionSequence.UserInterface] = "Only when the wizard is shown", [CustomActionSequence.Both] = "Both", [CustomActionSequence.NotScheduled] = "Never (not scheduled)",
        [ActionPosition.After] = "After", [ActionPosition.Before] = "Before",
        [FirewallDirection.Inbound] = "Incoming", [FirewallDirection.Outbound] = "Outgoing", [FirewallAction.Allow] = "Allow", [FirewallAction.Block] = "Block", [FirewallProtocol.Any] = "Any", [FirewallProtocol.Tcp] = "TCP", [FirewallProtocol.Udp] = "UDP",
        [ExtensionSource.ChromeWebStore] = "Chrome Web Store", [ExtensionSource.EdgeAddons] = "Edge Add-ons", [ExtensionSource.File] = "A file in this package", [ClosingKind.Program] = "Close a program", [ClosingKind.Service] = "Stop a service",
        [PrerequisiteCheck.Registry] = "In the registry", [PrerequisiteCheck.VersionFolder] = "A folder named after its version", [PrerequisiteCheck.File] = "A file", [PrerequisiteSource.Download] = "Download it when needed", [PrerequisiteSource.Include] = "Put it into the setup .exe", [PrerequisiteSource.Beside] = "Put it next to the setup .exe",
        [SetupQuestionKind.TextBox] = "Text box", [SetupQuestionKind.Password] = "Password", [SetupQuestionKind.CheckBox] = "Check box", [SetupQuestionKind.RadioButtons] = "Options", [SetupQuestionKind.DropDown] = "Drop-down list", [SetupQuestionKind.Text] = "Text only",
        [PermissionTarget.Folder] = "Folder", [PermissionTarget.File] = "File", [PermissionTarget.RegistryKey] = "Registry key", [PermissionTarget.Service] = "Service",
        [WarningFallback.Continue] = "Install anyway", [WarningFallback.Stop] = "Stop, and try again later",
        [SigningSource.None] = "Do not sign", [SigningSource.SelfSigned] = "Sign it myself, for testing", [SigningSource.PfxFile] = "Certificate file (.pfx)", [SigningSource.CertificateStore] = "Certificate installed on this computer",
        [FixupKind.SaveFiles] = "It cannot save files in its folder", [FixupKind.StartFolder] = "It starts in the wrong folder", [FixupKind.Libraries] = "It does not find its libraries", [FixupKind.Registry] = "It has trouble with the registry", [FixupKind.Variable] = "It misses an environment variable",
        [RegistryFix.ReadAndWrite] = "Read and write instead of full control", [RegistryFix.ReadOnly] = "Only read", [RegistryFix.AsMuchAsAllowed] = "Everything that Windows allows", [RegistryFix.IgnoreDelete] = "Say that deleting worked", [RegistryFix.Hide] = "Hide the key",
        [PackageFormats.Both] = "Both", [PackageFormats.Msi] = "MSI", [PackageFormats.Msix] = "MSIX"
    };

    public static string Of(Enum value) => Names.GetValueOrDefault(value, value.ToString());

    public static PackageArchitecture[] Architectures { get; } = [PackageArchitecture.X64, PackageArchitecture.Arm64, PackageArchitecture.X86];
    public static InstallScope[] Scopes { get; } = System.Enum.GetValues<InstallScope>();
    public static InstallerUi[] Uis { get; } = System.Enum.GetValues<InstallerUi>();
    public static CabCompression[] Compressions { get; } = [CabCompression.High, CabCompression.MsZip, CabCompression.None];
    public static UpgradeBehavior[] Upgrades { get; } = System.Enum.GetValues<UpgradeBehavior>();
    public static FileReplacement[] Replacements { get; } = [FileReplacement.Default, FileReplacement.Always];
    public static RestartBehavior[] Restarts { get; } = [RestartBehavior.Default, RestartBehavior.Never, RestartBehavior.NotAtTheEnd, RestartBehavior.Always];
    public static LinkKind[] LinkKinds { get; } = System.Enum.GetValues<LinkKind>();
    public static ComRegistration[] ComRegistrations { get; } = [ComRegistration.Package, ComRegistration.SelfRegister];
    public static RegistryRoot[] Roots { get; } = [RegistryRoot.LocalMachine, RegistryRoot.CurrentUser, RegistryRoot.ClassesRoot, RegistryRoot.Users, RegistryRoot.MachineOrUser];
    public static RegistryValueType[] ValueTypes { get; } = System.Enum.GetValues<RegistryValueType>();
    public static EnvironmentAction[] EnvironmentActions { get; } = System.Enum.GetValues<EnvironmentAction>();
    public static ServiceStart[] ServiceStarts { get; } = System.Enum.GetValues<ServiceStart>();
    public static ServiceAccount[] ServiceAccounts { get; } = System.Enum.GetValues<ServiceAccount>();
    public static TaskTrigger[] Triggers { get; } = System.Enum.GetValues<TaskTrigger>();
    public static TaskAccount[] TaskAccounts { get; } = System.Enum.GetValues<TaskAccount>();
    public static CertificateStore[] Stores { get; } = System.Enum.GetValues<CertificateStore>();
    public static CustomActionKind[] ActionKinds { get; } = [CustomActionKind.RunCommand, CustomActionKind.RunInstalledFile, CustomActionKind.PowerShell, CustomActionKind.RunEmbeddedExe, CustomActionKind.CallEmbeddedDll, CustomActionKind.SetProperty, CustomActionKind.SetDirectory, CustomActionKind.ShowError, CustomActionKind.Other];
    public static CustomActionTiming[] Timings { get; } = [CustomActionTiming.Deferred, CustomActionTiming.Immediate, CustomActionTiming.Rollback, CustomActionTiming.Commit];
    public static CustomActionSequence[] Sequences { get; } = System.Enum.GetValues<CustomActionSequence>();
    public static ActionPosition[] Positions { get; } = System.Enum.GetValues<ActionPosition>();
    public static SigningSource[] SigningSources { get; } = [SigningSource.None, SigningSource.SelfSigned, SigningSource.PfxFile, SigningSource.CertificateStore];

    public static PrerequisiteCheck[] PrerequisiteChecks { get; } = System.Enum.GetValues<PrerequisiteCheck>();
    public static PrerequisiteSource[] PrerequisiteSources { get; } = System.Enum.GetValues<PrerequisiteSource>();
    public static ExtensionSource[] ExtensionSources { get; } = System.Enum.GetValues<ExtensionSource>();
    public static ClosingKind[] ClosingKinds { get; } = System.Enum.GetValues<ClosingKind>();
    public static FirewallDirection[] FirewallDirections { get; } = System.Enum.GetValues<FirewallDirection>();
    public static FirewallAction[] FirewallActions { get; } = System.Enum.GetValues<FirewallAction>();
    public static FirewallProtocol[] FirewallProtocols { get; } = [FirewallProtocol.Tcp, FirewallProtocol.Udp, FirewallProtocol.Any];
    public static PermissionTarget[] PermissionTargets { get; } = System.Enum.GetValues<PermissionTarget>();
    public static WarningFallback[] WarningFallbacks { get; } = System.Enum.GetValues<WarningFallback>();
    public static SetupQuestionKind[] QuestionKinds { get; } = System.Enum.GetValues<SetupQuestionKind>();
    public static FixupKind[] FixupKinds { get; } = System.Enum.GetValues<FixupKind>();
    public static RegistryFix[] RegistryFixes { get; } = System.Enum.GetValues<RegistryFix>();
    public static RegistryRoot[] FixupRoots { get; } = [RegistryRoot.CurrentUser, RegistryRoot.LocalMachine];
    public static IMultiValueConverter FixupDetail { get; } = new FuncMultiValueConverter<object?, string>(values => values.ToArray() switch
    {
        [FixupKind.SaveFiles, var files, var folder, ..] => folder is string { Length: > 0 } ? $"{files} in {folder}" : $"{files}", [FixupKind.StartFolder, _, var folder, ..] => $"{folder}",
        [FixupKind.Registry, _, _, var key, ..] => $"{key}", [FixupKind.Variable, _, _, _, var name] => $"{name}", _ => ""
    });
    public static string[] Accents { get; } = [SetupDesign.DefaultAccent, "#0F766E", "#15803D", "#B45309", "#B91C1C", "#7C3AED", "#64748B"];

    /// <summary>A colour as text such as #255FD9, for a picker.</summary>
    public static IValueConverter ColorText { get; } = new ColorTextConverter();
    private sealed class ColorTextConverter : IValueConverter
    {
        public object? Convert(object? value, Type type, object? parameter, System.Globalization.CultureInfo culture) => Avalonia.Media.Color.TryParse(value as string ?? "", out var color) ? color : Avalonia.Data.BindingOperations.DoNothing;
        public object? ConvertBack(object? value, Type type, object? parameter, System.Globalization.CultureInfo culture) => value is Avalonia.Media.Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : Avalonia.Data.BindingOperations.DoNothing;
    }
    /// <summary>Whether text is a colour that is hard to see on a light or a dark message.</summary>
    public static IValueConverter HardToSee { get; } = new FuncValueConverter<string?, bool>(v => Avalonia.Media.Color.TryParse(v ?? "", out var color) && !OpenPackager.Popup.Ui.ReadableColors.StandsOut(color));

    /// <summary>100000 as 100k. Rounded down, so it never promises more than there is.</summary>
    public static string ShortCount(int count) => count switch { < 10_000 => $"{count}", < 1_000_000 => $"{count / 1000}k", _ => $"{Math.Floor(count / 100_000.0) / 10:0.#}M" };
    public static IValueConverter Brush { get; } = new FuncValueConverter<string?, Avalonia.Media.IBrush?>(v => Avalonia.Media.Color.TryParse(v ?? "", out var color) ? new Avalonia.Media.SolidColorBrush(color) : null);
    public static IValueConverter Dim { get; } = new FuncValueConverter<bool, double>(on => on ? 1 : 0.5);
    public static IValueConverter Enum { get; } = new FuncValueConverter<Enum?, string>(v => v is null ? "" : Of(v));
    public static IValueConverter Size { get; } = new FuncValueConverter<long, string>(v => v switch { <= 0 => "", < 1024 => $"{v} B", < 1 << 20 => $"{v / 1024.0:0.#} KB", < 1 << 30 => $"{v / 1048576.0:0.#} MB", _ => $"{v / 1073741824.0:0.##} GB" });
    public static IValueConverter FileName { get; } = new FuncValueConverter<string?, string>(v => string.IsNullOrEmpty(v) ? "Not chosen" : v[(v.LastIndexOfAny(['\\', '/']) + 1)..]);
    public static IValueConverter KeyName { get; } = new FuncValueConverter<string?, string>(v => string.IsNullOrEmpty(v) ? "(Default)" : v);
    public static IValueConverter OneLine { get; } = new FuncValueConverter<string?, string>(v => v is null ? "" : v.ReplaceLineEndings(" | "));
    public static IValueConverter OrNothing { get; } = new FuncValueConverter<string?, string>(v => string.IsNullOrEmpty(v) ? "(nothing)" : v);
    public static IValueConverter SeverityIcon { get; } = new FuncValueConverter<Severity, object?>(v => Avalonia.Application.Current!.FindResource(v == Severity.Error ? "Icon.Error" : v == Severity.Warning ? "Icon.Warning" : "Icon.Check"));
    public static IValueConverter Icon { get; } = new FuncValueConverter<string?, object?>(v => v is null ? null : Avalonia.Application.Current!.FindResource("Icon." + v));
    /// <summary>Scripts get a taller box than single lines.</summary>
    public static IValueConverter EditorHeight { get; } = new FuncValueConverter<bool, double>(tall => tall ? 180 : 32);
    /// <summary>True when the value equals the parameter (compared as text).</summary>
    /// <summary>Whether all bound values are the same.</summary>
    public static IMultiValueConverter Same { get; } = new FuncMultiValueConverter<object?, bool>(values => values.Distinct().Count() == 1);
    public static IValueConverter Is { get; } = new EqualsConverter(false);
    public static IValueConverter IsNot { get; } = new EqualsConverter(true);

    private sealed class EqualsConverter(bool negate) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => (parameter?.ToString()?.Split('|').Contains(value?.ToString() ?? "") ?? false) != negate;
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
