using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenPackager.Core.Models;

/// <summary>What a program does that an MSIX does not allow, or misses.</summary>
public enum FixupKind { SaveFiles, StartFolder, Libraries, Registry, Variable }

/// <summary>What happens when a program asks for more than it may do with a registry key.</summary>
public enum RegistryFix { ReadAndWrite, ReadOnly, AsMuchAsAllowed, IgnoreDelete, Hide }

/// <summary>Helps a program that breaks a rule of MSIX. Microsoft's Package Support Framework in the package does the work.</summary>
public sealed partial class AppFixup : PackageItem
{
    /// <summary>The <see cref="MsixApplication"/> it is for. Empty for all of them.</summary>
    [ObservableProperty] public partial string ApplicationId { get; set; } = "";
    [ObservableProperty] public partial FixupKind Kind { get; set; }
    /// <summary>Folder in the package. Empty is the folder of the program, and a backslash the package itself.</summary>
    [ObservableProperty] public partial string Folder { get; set; } = "";
    /// <summary>Names of the files that the program saves, such as *.log; *.ini. They also match in folders below.</summary>
    [ObservableProperty] public partial string Files { get; set; } = "*";
    [ObservableProperty] public partial string ExceptFiles { get; set; } = "";
    [ObservableProperty] public partial string Arguments { get; set; } = "";
    /// <summary>CurrentUser or LocalMachine.</summary>
    [ObservableProperty] public partial RegistryRoot Root { get; set; } = RegistryRoot.CurrentUser;
    /// <summary>The key, which includes the keys below it.</summary>
    [ObservableProperty] public partial string Key { get; set; } = "";
    [ObservableProperty] public partial RegistryFix RegistryFix { get; set; }
    /// <summary>Name and value of an environment variable.</summary>
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Value { get; set; } = "";
}
