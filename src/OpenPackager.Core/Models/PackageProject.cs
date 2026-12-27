using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Models;

public sealed partial class ProductInfo : ObservableObject
{
    [ObservableProperty] public partial string Name { get; set; } = "My Application";
    [ObservableProperty] public partial string Manufacturer { get; set; } = "My Company";
    [ObservableProperty] public partial string Version { get; set; } = "1.0.0";
    [ObservableProperty] public partial string Description { get; set; } = "";
    /// <summary>Shown under Comments in Windows' list of installed programs. Without any, an MSI shows the description there.</summary>
    [ObservableProperty] public partial string Comments { get; set; } = "";
    [ObservableProperty] public partial PackageArchitecture Architecture { get; set; } = PackageArchitecture.X64;
    [ObservableProperty] public partial string IconPath { get; set; } = "";
    [ObservableProperty] public partial string HelpUrl { get; set; } = "";
    [ObservableProperty] public partial string SupportPhone { get; set; } = "";
    [ObservableProperty] public partial string AboutUrl { get; set; } = "";
    [ObservableProperty] public partial string UpdateUrl { get; set; } = "";
}

public sealed partial class MsiSettings : ObservableObject
{
    /// <summary>Leave empty to generate a new code for every build, which is what major upgrades need.</summary>
    [ObservableProperty] public partial string ProductCode { get; set; } = "";
    [ObservableProperty] public partial string UpgradeCode { get; set; } = "";
    [ObservableProperty] public partial InstallScope Scope { get; set; } = InstallScope.PerMachine;
    /// <summary>What is chosen at first when people can choose, and what an installation without windows does.</summary>
    [ObservableProperty] public partial bool SuggestPerUser { get; set; }
    [ObservableProperty] public partial InstallerUi Ui { get; set; } = InstallerUi.None;
    [ObservableProperty] public partial string LicensePath { get; set; } = "";
    [ObservableProperty] public partial UpgradeBehavior Upgrade { get; set; } = UpgradeBehavior.MajorUpgrade;
    [ObservableProperty] public partial bool AllowDowngrade { get; set; }
    [ObservableProperty] public partial bool AllowSameVersion { get; set; }
    [ObservableProperty] public partial FileReplacement FileReplacement { get; set; }
    [ObservableProperty] public partial RestartBehavior Restart { get; set; }
    /// <summary>An earlier version of the package. A build warns about files that an upgrade from it would not replace.</summary>
    [ObservableProperty] public partial string PreviousPackage { get; set; } = "";
    [ObservableProperty] public partial string DowngradeMessage { get; set; } = "A newer version of [ProductName] is already installed.";
    [ObservableProperty] public partial CabCompression Compression { get; set; } = CabCompression.High;
    [ObservableProperty] public partial bool EmbedCabinets { get; set; } = true;
    [ObservableProperty] public partial int Language { get; set; } = 1033;
    /// <summary>Takes away Uninstall in Windows' list of installed apps. Msiexec and management tools can still remove the product.</summary>
    [ObservableProperty] public partial bool DisableRemove { get; set; }
    [ObservableProperty] public partial bool DisableModify { get; set; } = true;
    [ObservableProperty] public partial bool DisableRepair { get; set; }
    /// <summary>Also puts the MSI into a setup .exe. Prerequisites need one anyway.</summary>
    [ObservableProperty] public partial bool SetupExe { get; set; }
    [ObservableProperty] public partial bool HideFromInstalledApps { get; set; }
    /// <summary>Names in SecureCustomProperties that have no row in the Property table.</summary>
    public string ExtraSecureProperties { get; set; } = "";
    public string ExtraHiddenProperties { get; set; } = "";
}

public sealed partial class MsixSettings : ObservableObject
{
    [ObservableProperty] public partial string IdentityName { get; set; } = "";
    /// <summary>Must match the signing certificate's subject exactly.</summary>
    [ObservableProperty] public partial string Publisher { get; set; } = "CN=My Company";
    [ObservableProperty] public partial string PublisherDisplayName { get; set; } = "";
    [ObservableProperty] public partial string DisplayName { get; set; } = "";
    /// <summary>The logo every size is made from. Also the icon of the MSI, unless that has its own.</summary>
    [ObservableProperty] public partial string LogoPath { get; set; } = "";
    /// <summary>Space around the logo on tiles, as a percentage of the tile on each side.</summary>
    [ObservableProperty] public partial int LogoSpacing { get; set; } = 17;
    [ObservableProperty] public partial string MinVersion { get; set; } = "10.0.19041.0";
    [ObservableProperty] public partial string MaxVersionTested { get; set; } = "10.0.26100.0";
    [ObservableProperty] public partial string Language { get; set; } = "en-us";
    /// <summary>What the manifest builder changed, on top of the manifest that the project makes. The list is replaced, never changed.</summary>
    [ObservableProperty] public partial IReadOnlyList<ManifestEdit> ManifestEdits { get; set; } = [];
}

public sealed partial class SigningSettings : ObservableObject
{
    [ObservableProperty] public partial SigningSource Source { get; set; } = SigningSource.None;
    [ObservableProperty] public partial string PfxPath { get; set; } = "";
    [ObservableProperty] public partial string Thumbprint { get; set; } = "";
    [ObservableProperty] public partial string TimestampUrl { get; set; } = "http://timestamp.digicert.com";
    /// <summary>Never saved. Supplied by the user or the OPENPACKAGER_PFX_PASSWORD variable.</summary>
    [property: System.Text.Json.Serialization.JsonIgnore]
    public string? PfxPassword { get; set; }
}

/// <summary>How a finished package reaches people: Intune, winget, or updates from an address.</summary>
public sealed partial class DistributionSettings : ObservableObject
{
    /// <summary>More to put on the install command in Intune, such as NAME=VALUE.</summary>
    [ObservableProperty] public partial string IntuneArguments { get; set; } = "";
    /// <summary>Such as Contoso.Notes. Empty to make one from the manufacturer and the name.</summary>
    [ObservableProperty] public partial string WingetId { get; set; } = "";
    /// <summary>Where people download the package. ${File} and ${Version} are filled in.</summary>
    [ObservableProperty] public partial string DownloadUrl { get; set; } = "";
    [ObservableProperty] public partial string License { get; set; } = "";
    [ObservableProperty] public partial string LicenseUrl { get; set; } = "";
    [ObservableProperty] public partial string ShortDescription { get; set; } = "";
    /// <summary>The web folder or share where Windows looks for new versions of the MSIX.</summary>
    [ObservableProperty] public partial string UpdateLocation { get; set; } = "";
    /// <summary>Hours between checks when the app starts. 0 checks every time.</summary>
    [ObservableProperty] public partial int UpdateCheckHours { get; set; } = 24;
    [ObservableProperty] public partial bool UpdatePrompt { get; set; }
    /// <summary>The app does not start until it is up to date.</summary>
    [ObservableProperty] public partial bool UpdateRequired { get; set; }
    [ObservableProperty] public partial bool UpdateInBackground { get; set; } = true;
    [ObservableProperty] public partial bool UpdateAllowsOlder { get; set; }
}

public sealed partial class OutputSettings : ObservableObject
{
    [ObservableProperty] public partial string Folder { get; set; } = "output";
    /// <summary>File name without extension. Here and in the folder, ${Name}, ${Manufacturer}, ${Version} and ${Architecture} are replaced.</summary>
    [ObservableProperty] public partial string FileName { get; set; } = "${Name}-${Version}-${Architecture}";
}

/// <summary>Everything that goes into a package. Saved as an .opkg JSON file.</summary>
public sealed partial class PackageProject : ObservableObject
{
    public int FormatVersion { get; set; } = 1;

    [ObservableProperty] public partial PackageFormats Formats { get; set; } = PackageFormats.Both;

    public ProductInfo Product { get; set; } = new();
    public MsiSettings Msi { get; set; } = new();
    public MsixSettings Msix { get; set; } = new();
    public SigningSettings Signing { get; set; } = new();
    public OutputSettings Output { get; set; } = new();
    public DistributionSettings Distribution { get; set; } = new();
    public SetupDesign SetupDesign { get; set; } = new();
    public UserWarning Warning { get; set; } = new();

    public ObservableCollection<DirectoryItem> Directories { get; set; } = [];
    public ObservableCollection<FeatureItem> Features { get; set; } = [];
    public ObservableCollection<FileItem> Files { get; set; } = [];
    public ObservableCollection<FolderSource> FolderSources { get; set; } = [];
    public ObservableCollection<RegistryItem> Registry { get; set; } = [];
    public ObservableCollection<ShortcutItem> Shortcuts { get; set; } = [];
    public ObservableCollection<ServiceItem> Services { get; set; } = [];
    public ObservableCollection<EnvironmentItem> Environment { get; set; } = [];
    public ObservableCollection<ScheduledTaskItem> ScheduledTasks { get; set; } = [];
    public ObservableCollection<CertificateItem> Certificates { get; set; } = [];
    public ObservableCollection<DriverItem> Drivers { get; set; } = [];
    public ObservableCollection<FirewallRuleItem> FirewallRules { get; set; } = [];
    public ObservableCollection<BrowserExtensionItem> BrowserExtensions { get; set; } = [];
    public ObservableCollection<ComLibraryItem> ComLibraries { get; set; } = [];
    public ObservableCollection<LinkItem> Links { get; set; } = [];
    /// <summary>Programs and services that are out of the way during the installation.</summary>
    public ObservableCollection<ClosingItem> Closing { get; set; } = [];
    public ObservableCollection<PrerequisiteItem> Prerequisites { get; set; } = [];
    public ObservableCollection<UserItem> Users { get; set; } = [];
    public ObservableCollection<GroupItem> Groups { get; set; } = [];
    public ObservableCollection<PropertyItem> Properties { get; set; } = [];
    public ObservableCollection<RegistrySearchItem> Searches { get; set; } = [];
    public ObservableCollection<LaunchConditionItem> LaunchConditions { get; set; } = [];
    public ObservableCollection<CustomActionItem> CustomActions { get; set; } = [];
    public ObservableCollection<TableEdit> TableEdits { get; set; } = [];
    public ObservableCollection<FileAssociationItem> FileAssociations { get; set; } = [];
    public ObservableCollection<ProtocolItem> Protocols { get; set; } = [];
    public ObservableCollection<MsixApplication> Applications { get; set; } = [];
    public ObservableCollection<MsixCapability> Capabilities { get; set; } = [];
    public ObservableCollection<AppFixup> Fixups { get; set; } = [];
    public ObservableCollection<LogoImage> LogoImages { get; set; } = [];
    public ObservableCollection<PermissionItem> Permissions { get; set; } = [];
    public ObservableCollection<PermissionEntry> PermissionEntries { get; set; } = [];
    public ObservableCollection<SetupLanguage> SetupLanguages { get; set; } = [];
    public ObservableCollection<SetupTranslation> SetupTranslations { get; set; } = [];
    public ObservableCollection<SetupPage> SetupPages { get; set; } = SetupPage.CreateDefaults();
    public ObservableCollection<SetupQuestion> SetupQuestions { get; set; } = [];

    /// <summary>Creates a project with sensible folders, one feature and fresh identifiers.</summary>
    public static PackageProject CreateNew(string name = "My Application", string manufacturer = "My Company", PackageFormats formats = PackageFormats.Both)
    {
        var project = new PackageProject { Formats = formats };
        project.Product.Name = name;
        project.Product.Manufacturer = manufacturer;
        project.Msi.UpgradeCode = NewGuid();
        project.Msix.IdentityName = Names.MsixIdentity(manufacturer, name);
        project.Msix.Publisher = "CN=" + manufacturer.Replace(",", "").Replace("\"", "");
        project.Features.Add(new FeatureItem { Id = "Main", Title = name, Description = "The main application.", Required = true });
        project.ResetInstallFolder();
        return project;
    }

    /// <summary>The key of the folder the user can choose during setup.</summary>
    public const string InstallDirId = "INSTALLDIR";

    /// <summary>Places INSTALLDIR under the usual program folder for the chosen scope and architecture.</summary>
    public void ResetInstallFolder()
    {
        var root = Msi.Scope == InstallScope.PerUser ? "LocalAppDataFolder\\Programs"
            : Product.Architecture == PackageArchitecture.X86 ? "ProgramFilesFolder" : "ProgramFiles64Folder";
        var parent = this.GetOrAddDirectory(root);
        var install = Directories.FirstOrDefault(d => d.Id == InstallDirId);
        if (install is null) Directories.Add(new DirectoryItem { Id = InstallDirId, ParentId = parent.Id, Name = Names.FileSystemSafe(Product.Name) });
        else install.ParentId = parent.Id;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsSetupExe => Msi.SetupExe || Prerequisites.Count > 0;

    public static string NewGuid() => Guid.NewGuid().ToString("B").ToUpperInvariant();

    /// <summary>Every item collection, for operations that apply to all of them.</summary>
    public IEnumerable<System.Collections.IList> AllCollections() =>
    [
        Directories, Features, Files, FolderSources, Registry, Shortcuts, Services, Environment, ScheduledTasks, Certificates,
        Drivers, Users, Groups, Properties, Searches, LaunchConditions, CustomActions, TableEdits, FileAssociations, Protocols,
        Applications, Capabilities, Fixups, SetupPages, SetupQuestions, Permissions, PermissionEntries, LogoImages, FirewallRules, BrowserExtensions, ComLibraries, Links, Closing, Prerequisites, SetupLanguages, SetupTranslations
    ];

    public IEnumerable<ObservableObject> SettingsObjects() => [this, Product, Msi, Msix, Signing, Output, Distribution, SetupDesign, Warning];
}
