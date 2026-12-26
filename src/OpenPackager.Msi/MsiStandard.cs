namespace OpenPackager.Msi;

/// <summary>Names and explanations of built-in actions, for editors.</summary>
public static class MsiStandard
{
    /// <summary>Useful places to put a custom action, in the order they run.</summary>
    public static IReadOnlyList<(string Action, string Description)> Anchors { get; } =
    [
        ("AppSearch", "Existing products and settings have been searched"), ("LaunchConditions", "Requirements have been checked"), ("CostFinalize", "Folders are known, nothing has changed yet"),
        ("InstallValidate", "Disk space has been checked"), ("RemoveExistingProducts", "The previous version has been removed"), ("InstallInitialize", "Changes are about to begin"),
        ("StopServices", "Services have been stopped"), ("RemoveFiles", "Old files have been removed"), ("InstallFiles", "Files have been copied"), ("CreateShortcuts", "Shortcuts have been created"),
        ("WriteRegistryValues", "Registry values have been written"), ("InstallServices", "Services have been installed"), ("StartServices", "Services have been started"),
        ("PublishProduct", "The product has been registered"), ("InstallFinalize", "All changes are done")
    ];

    private static readonly HashSet<string> Execute = [.. Anchors.Select(a => a.Action), "FindRelatedProducts", "CostInitialize", "FileCost", "MigrateFeatureStates", "ProcessComponents", "UnpublishFeatures", "DeleteServices",
        "RemoveRegistryValues", "RemoveShortcuts", "RemoveEnvironmentStrings", "RemoveFolders", "CreateFolders", "WriteEnvironmentStrings", "MsiConfigureServices", "RegisterUser", "RegisterProduct", "PublishFeatures"];

    public static bool IsExecuteAction(string name) => Execute.Contains(name);

    /// <summary>Standard actions that run before anything on the computer changes.</summary>
    internal static readonly HashSet<string> Preparation = ["AppSearch", "LaunchConditions", "FindRelatedProducts", "CostInitialize", "FileCost", "CostFinalize", "MigrateFeatureStates", "InstallValidate", "RemoveExistingProducts"];

    private static readonly HashSet<string> Other = ["ValidateProductID", "ExecuteAction", "ResolveSource", "AllocateRegistrySpace", "BindImage", "CCPSearch", "RMCCPSearch", "DisableRollback", "DuplicateFiles", "ForceReboot", "InstallAdminPackage",
        "InstallExecute", "InstallExecuteAgain", "InstallODBC", "InstallSFPCatalogFile", "IsolateComponents", "MoveFiles", "MsiPublishAssemblies", "MsiUnpublishAssemblies", "PatchFiles", "PublishComponents", "RegisterClassInfo",
        "RegisterComPlus", "RegisterExtensionInfo", "RegisterFonts", "RegisterMIMEInfo", "RegisterProgIdInfo", "RegisterTypeLibraries", "RemoveDuplicateFiles", "RemoveIniValues", "RemoveODBC", "ScheduleReboot", "SelfRegModules",
        "SelfUnregModules", "SetODBCFolders", "UnpublishComponents", "UnregisterClassInfo", "UnregisterComPlus", "UnregisterExtensionInfo", "UnregisterFonts", "UnregisterMIMEInfo", "UnregisterProgIdInfo", "UnregisterTypeLibraries", "WriteIniValues"];

    public static bool IsKnownAction(string name) => Execute.Contains(name) || Other.Contains(name);
}
