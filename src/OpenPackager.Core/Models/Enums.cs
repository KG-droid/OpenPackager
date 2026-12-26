namespace OpenPackager.Core.Models;

/// <summary>The package formats a project, page or item applies to.</summary>
[Flags]
public enum PackageFormats { None = 0, Msi = 1, Msix = 2, Both = Msi | Msix }

public enum PackageArchitecture { X86, X64, Arm64 }
public enum InstallScope { PerMachine, PerUser }
public enum InstallerUi { None, Wizard }
public enum CabCompression { None, MsZip, High }
public enum UpgradeBehavior { MajorUpgrade, None }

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

public enum SigningSource { None, PfxFile, CertificateStore }

public enum TableEditAction { Set, Delete }
