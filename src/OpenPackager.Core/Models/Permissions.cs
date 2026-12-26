using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenPackager.Core.Models;

public enum PermissionTarget { Folder, File, RegistryKey, Service }

public enum PermissionLevel { FullControl, Modify, ReadAndRun, Read, Write }

/// <summary>Who may do what with one folder, file, registry key or service. Its entries are in <see cref="PackageProject.PermissionEntries"/>.</summary>
public sealed partial class PermissionItem : PackageItem
{
    [ObservableProperty] public partial PermissionTarget Target { get; set; } = PermissionTarget.Folder;
    /// <summary>The ID of the folder, file, registry entry or service.</summary>
    [ObservableProperty] public partial string TargetId { get; set; } = "";
    /// <summary>Add to the permissions of the folder or key above, rather than replacing them.</summary>
    [ObservableProperty] public partial bool KeepInherited { get; set; } = true;
    /// <summary>A security descriptor in SDDL, used instead of the entries when it is not empty.</summary>
    [ObservableProperty] public partial string CustomSddl { get; set; } = "";
    [ObservableProperty] public partial string Condition { get; set; } = "";
}

public sealed partial class PermissionEntry : PackageItem
{
    [ObservableProperty] public partial string PermissionId { get; set; } = "";
    /// <summary>A two-letter SDDL alias such as BU for well-known groups, otherwise an account name such as CONTOSO\Editors.</summary>
    [ObservableProperty] public partial string Account { get; set; } = "BU";
    [ObservableProperty] public partial PermissionLevel Level { get; set; } = PermissionLevel.Modify;
    [ObservableProperty] public partial bool Deny { get; set; }
}
