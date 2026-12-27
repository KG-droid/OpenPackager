using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

/// <summary>What a package has when whoever installs it decides between everyone and only themselves.</summary>
internal static class ScopeNames
{
    /// <summary>Windows gives ALLUSERS its final value before the first action, so this holds in the whole installation and also when the package is removed.</summary>
    public const string IsForEveryone = "ALLUSERS=1";
    public const string OwnVariable = "_own", Prefix = "ScopeChoice", Memory = "ScopeChoiceMemory";
    /// <summary>What the windows start from, and where an installed version was put.</summary>
    public const string Current = "SCOPECURRENT", FoundForEveryone = "SCOPEFORALL", FoundForMe = "SCOPEFORME";
    public const string FolderForEveryone = Prefix + "FolderAll", FolderForMe = Prefix + "FolderMe";
    public static readonly string[] Properties = ["MSIINSTALLPERUSER", SetupLayout.ScopeProperty, Current, FoundForEveryone, FoundForMe];
}

public sealed partial class MsiGenerator
{
    /// <summary>Commands that need administrator rights.</summary>
    private readonly HashSet<string> forEveryone = [];
    private static readonly string[] ServiceActions = ["StopServices", "DeleteServices", "InstallServices", "MsiConfigureServices", "StartServices"];
    private static readonly string[] MachineFolders = ["WindowsFolder", "SystemFolder", "System64Folder", "FontsFolder"];

    /// <summary>Lets the page in the wizard take effect. Without that page, Windows only goes by the properties.</summary>
    private void WriteScopeChoice()
    {
        if (project.Msi.Ui != InstallerUi.Wizard || !SetupLayout.Steps(project).Any(p => p.Kind == SetupPageKind.Scope)) return;

        // An upgrade only finds the older version when it goes to the same place, so the installed one says where it is.
        var key = $"Software\\{MsiText.Escape(project.Product.Manufacturer)}\\{MsiText.Escape(project.Product.Name)}";
        const string value = "InstalledFor";
        Rows.Set("Component", ScopeNames.Memory, Names.StableGuid(scope, "scope"), RegistryDirectory(), 4 | BitnessFlag, null, ScopeNames.Memory);
        Rows.Set("FeatureComponents", DefaultFeature, ScopeNames.Memory);
        Rows.Set("Registry", ScopeNames.Memory, -1, key, value, "1", ScopeNames.Memory);
        Rows.Need("Signature");
        foreach (var (property, root) in new[] { (ScopeNames.FoundForMe, 1), (ScopeNames.FoundForEveryone, 2) })
        {
            Rows.Set("AppSearch", property, ScopeNames.Prefix + property);
            Rows.Set("RegLocator", ScopeNames.Prefix + property, root, $"Software\\{project.Product.Manufacturer}\\{project.Product.Name}", value, 2 | (BitnessFlag == 0 ? 0 : 0x10));
        }

        // First what Windows made of the package and the command line, then what is installed already.
        const string answer = SetupLayout.ScopeProperty;
        Rows.Set("Property", answer, SetupLayout.ForMe);
        Prepare("Everyone", answer, SetupLayout.ForEveryone, "ALLUSERS=1 OR (ALLUSERS=2 AND NOT MSIINSTALLPERUSER)", "AppSearch");
        Prepare("Current", ScopeNames.Current, $"[{answer}]", null, ScopeNames.Prefix + "Everyone");
        Prepare("KeepAll", answer, SetupLayout.ForEveryone, $"{ScopeNames.FoundForEveryone} AND NOT {ScopeNames.FoundForMe}", ScopeNames.Prefix + "Current");
        Prepare("KeepMe", answer, SetupLayout.ForMe, $"{ScopeNames.FoundForMe} AND NOT {ScopeNames.FoundForEveryone}", ScopeNames.Prefix + "KeepAll");
        void Prepare(string name, string property, string text, string? condition, string after)
        {
            Rows.Set("CustomAction", ScopeNames.Prefix + name, 51, property, text);
            ui.Add(ScopeNames.Prefix + name, condition, after);
        }

        // The windows know the folders of the first choice only. Windows itself finds the right ones when the installation starts.
        if (InstallFolders(project) is not { } folders) return;
        Rows.Set("CustomAction", ScopeNames.FolderForEveryone, 51, PackageProject.InstallDirId, folders.Everyone);
        Rows.Set("CustomAction", ScopeNames.FolderForMe, 51, PackageProject.InstallDirId, folders.Me);
    }

    /// <summary>Where the program goes for either choice, or null when that is the same place.</summary>
    internal static (string Everyone, string Me)? InstallFolders(PackageProject project)
    {
        var chain = project.GetDirectoryChain(PackageProject.InstallDirId);
        var at = chain.ToList().FindIndex(d => d.Id is "ProgramFiles64Folder" or "ProgramFilesFolder");
        if (at < 0) return null;
        // Windows gives [ProgramFiles64Folder] the folder of the user after that choice, so its other value comes from the environment.
        var everyone = chain[at].Id == "ProgramFiles64Folder" ? "[%ProgramW6432]" : "[%ProgramFiles(x86)]";
        var rest = string.Concat(chain.Skip(at + 1).Select(d => MsiText.Escape(d.Name) + "\\"));
        return (everyone + "\\" + rest, "[LocalAppDataFolder]Programs\\" + rest);
    }

    /// <summary>Leaves out what one person without administrator rights cannot install, such as services.</summary>
    private void LimitToEveryone()
    {
        foreach (var action in forEveryone) execute.Limit(action, ScopeNames.IsForEveryone);
        if (existing is not null) return;
        foreach (var action in ServiceActions) execute.Limit(action, ScopeNames.IsForEveryone);

        var withFiles = Rows.Rows("File").Select(r => (string)r[1]!).ToHashSet();
        foreach (var r in Rows.Rows("Registry").Where(r => r[1] is 2 && !withFiles.Contains((string)r[5]!)).ToList()) Limit((string)r[5]!, ScopeNames.IsForEveryone);
        foreach (var r in Rows.Rows("Environment").Where(r => ((string)r[1]!).TakeWhile(c => !char.IsLetterOrDigit(c)).Contains('*')).ToList()) Limit((string)r[3]!, ScopeNames.IsForEveryone);
        foreach (var r in Rows.Rows("Component").Where(r => project.GetDirectoryChain((string)r[2]!).Any(d => MachineFolders.Contains(d.Id))).ToList()) Limit((string)r[0]!, ScopeNames.IsForEveryone);
    }

    private void Limit(string component, string condition)
    {
        if (Rows.Find("Component", component) is not { } row) return;
        row[4] ??= condition;
    }
}
