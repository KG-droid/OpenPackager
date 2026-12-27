namespace OpenPackager.Core.Models;

/// <summary>The package formats a project, page or item applies to.</summary>
[Flags]
public enum PackageFormats { None = 0, Msi = 1, Msix = 2, Both = Msi | Msix }

public enum PackageArchitecture { X86, X64, Arm64 }
/// <summary>With Choice, whoever installs the package decides. Windows calls that a dual-purpose package.</summary>
public enum InstallScope { PerMachine, PerUser, Choice }
public enum InstallerUi { None, Wizard }
public enum CabCompression { None, MsZip, High }
public enum UpgradeBehavior { MajorUpgrade, None }

/// <summary>What happens when Windows can only finish the installation with a restart, because a file is in use.</summary>
public enum RestartBehavior
{
    /// <summary>Windows Installer asks, and a silent installation restarts the computer by itself.</summary>
    Default,
    /// <summary>Never asks and never restarts. The exit code still says that a restart is needed.</summary>
    Never,
    /// <summary>No restart at the end. Only an action of the package that asks for one in the middle still gets it.</summary>
    NotAtTheEnd,
    /// <summary>Always at the end, needed or not.</summary>
    Always
}

/// <summary>The kinds of links that Windows keeps in a folder.</summary>
public enum LinkKind
{
    /// <summary>A folder that leads to another folder on the same computer.</summary>
    Junction,
    /// <summary>Like a junction, but it can also lead to a network share, or to a place relative to its own.</summary>
    FolderLink,
    FileLink
}

/// <summary>Who writes the registration of a COM library.</summary>
public enum ComRegistration
{
    /// <summary>What it registers is read when the package is built, and becomes part of the package.</summary>
    Package,
    /// <summary>The library's own code runs on every computer.</summary>
    SelfRegister
}

/// <summary>What happens when a file to install is already on the computer.</summary>
public enum FileReplacement
{
    /// <summary>The Windows Installer rule: a newer version stays, and a file without a version is replaced unless the user changed it. For a file: whatever the package does.</summary>
    Default,
    Always,
    /// <summary>For single files only.</summary>
    Never
}

public enum RegistryRoot { ClassesRoot, CurrentUser, LocalMachine, Users, MachineOrUser }
public enum RegistryValueType { String, ExpandString, MultiString, DWord, Binary }

public enum EnvironmentAction { Set, Append, Prepend, Remove }

public enum ServiceStart { Automatic, AutomaticDelayed, Manual, Disabled }
public enum ServiceAccount { LocalSystem, LocalService, NetworkService, Custom }

public enum TaskTrigger { Daily, Weekly, Monthly, Hourly, Minutes, AtLogon, AtStartup, Once }
public enum TaskAccount { System, LocalService, NetworkService, InteractiveUser, Custom }

public enum CertificateStore { TrustedRoot, IntermediateAuthorities, TrustedPublishers, TrustedPeople, Personal }

public enum CustomActionKind
{
    /// <summary>Run an executable installed by this package.</summary>
    RunInstalledFile,
    /// <summary>Run any command line, for example a Windows tool.</summary>
    RunCommand,
    /// <summary>Run an executable stored in the MSI but not installed.</summary>
    RunEmbeddedExe,
    /// <summary>Call an exported function in a DLL stored in the MSI.</summary>
    CallEmbeddedDll,
    /// <summary>Run an inline Windows PowerShell script.</summary>
    PowerShell,
    SetProperty,
    SetDirectory,
    /// <summary>Stop the installation with a message.</summary>
    ShowError,
    /// <summary>A type read from an existing MSI that has no dedicated editor.</summary>
    Other
}
public enum CustomActionTiming { Immediate, Deferred, Rollback, Commit }
public enum CustomActionSequence { Execute, UserInterface, Both, NotScheduled }
public enum ActionPosition { After, Before }

/// <summary>SelfSigned makes a certificate on this computer when it is needed, for testing.</summary>
public enum SigningSource { None, PfxFile, CertificateStore, SelfSigned }

/// <summary>Where a browser gets an extension from, and its updates.</summary>
public enum ExtensionSource
{
    ChromeWebStore, EdgeAddons,
    /// <summary>A .crx file that is part of the package.</summary>
    File
}

public enum ClosingKind { Program, Service }

public enum FirewallDirection { Inbound, Outbound }
public enum FirewallAction { Allow, Block }
public enum FirewallProtocol { Any, Tcp, Udp }

public enum PrerequisiteCheck { Registry, VersionFolder, File }
public enum PrerequisiteSource { Download, Include, Beside }

public enum TableEditAction { Set, Delete }
