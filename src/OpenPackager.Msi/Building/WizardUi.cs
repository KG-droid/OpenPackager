using System.Text;
using OpenPackager.Core.Models;

namespace OpenPackager.Msi.Building;

/// <summary>Writes the setup wizard: welcome, licence, features, folder, confirm, progress, finish and maintenance pages.</summary>
internal static class WizardUi
{
    private const int Visible = 1, Enabled = 2, Sunken = 4, Transparent = 0x10000;

    private sealed class Dialog(RowSet rows, string name)
    {
        private readonly List<(string Name, object?[] Row)> controls = [];
        private static readonly HashSet<string> Interactive = ["PushButton", "CheckBox", "PathEdit", "SelectionTree", "DirectoryCombo", "DirectoryList", "ScrollableText", "ListBox"];
        public string Name => name;

        public Dialog Add(string type, string control, int x, int y, int w, int h, string? text = null, int attributes = Visible | Enabled, string? property = null)
        {
            controls.Add((control, [name, control, type, x, y, w, h, attributes, property, text, null, null]));
            return this;
        }

        public Dialog On(string control, string @event, string argument, string? condition = null)
        {
            var order = rows.Rows("ControlEvent").Count(r => (string)r[0]! == name && (string)r[1]! == control) + 1;
            rows.Set("ControlEvent", name, control, @event, argument, condition ?? "1", order);
            return this;
        }

        public Dialog When(string control, string action, string condition) { rows.Set("ControlCondition", name, control, action, condition); return this; }
        public Dialog Map(string control, string @event, string attribute) { rows.Set("EventMapping", name, control, @event, attribute); return this; }

        public void Finish(string title, string first, string? defaultControl, string? cancel, int width = 370, int height = 270, int attributes = 7)
        {
            var chain = controls.Where(c => Interactive.Contains((string)c.Row[2]!)).ToList();
            for (var i = 0; i < chain.Count && chain.Count > 1; i++) chain[i].Row[10] = chain[(i + 1) % chain.Count].Name;
            foreach (var (_, row) in controls) rows.Set("Control", row);
            rows.Set("Dialog", name, 50, 50, width, height, attributes, title, first, defaultControl, cancel);
        }
    }

    public static void Write(RowSet rows, PackageProject project, SequenceBuilder ui)
    {
        var hasLicense = project.Msi.LicensePath.Length > 0;
        var hasFeatures = project.Features.Count > 1;
        const string title = "[ProductName] Setup";

        rows.Set("TextStyle", "Body", "Segoe UI", 9, null, null);
        rows.Set("TextStyle", "Heading", "Segoe UI", 13, null, null);
        rows.Set("TextStyle", "Strong", "Segoe UI", 9, null, 1);
        rows.Set("Property", "DefaultUIFont", "Body");
        rows.Set("Property", "ErrorDialog", "ErrorDlg");
        // One-pixel bitmaps stretched to size give the wizard flat panels without shipping artwork.
        rows.Set("Binary", "PanelWhite", new StreamFile(Pixel("white", 255, 255, 255)));
        rows.Set("Binary", "PanelAccent", new StreamFile(Pixel("accent", 0x25, 0x5F, 0xD9)));

        Dialog Page(string name, string heading, string text, bool cancel = true)
        {
            var d = new Dialog(rows, name);
            d.Add("Bitmap", "Panel", 0, 0, 370, 234, "PanelWhite", Visible);
            d.Add("Bitmap", "Accent", 0, 0, 6, 234, "PanelAccent", Visible);
            d.Add("Text", "Heading", 26, 18, 320, 22, "{\\Heading}" + heading, Visible | Enabled | Transparent);
            d.Add("Text", "Intro", 26, 44, 318, 30, text, Visible | Enabled | Transparent);
            d.Add("Line", "Rule", 0, 234, 370, 0, null, Visible);
            return d;
        }
        void Buttons(Dialog d, string? back, string next, bool nextEnabled = true)
        {
            d.Add("PushButton", "Next", 236, 243, 56, 17, next, nextEnabled ? 3 : 1);
            d.Add("PushButton", "Cancel", 304, 243, 56, 17, "Cancel").On("Cancel", "SpawnDialog", "CancelDlg");
            d.Add("PushButton", "Back", 180, 243, 56, 17, "&Back", back is null ? 1 : 3);
            if (back is not null) d.On("Back", "NewDialog", back);
        }

        List<string> pages = ["WelcomeDlg"];
        if (hasLicense) pages.Add("LicenseDlg");
        if (hasFeatures) pages.Add("FeaturesDlg");
        pages.AddRange(["FolderDlg", "ReadyDlg"]);
        string? Before(string page) => pages.IndexOf(page) is > 0 and var i ? pages[i - 1] : null;
        string After(string page) => pages[pages.IndexOf(page) + 1];

        var welcome = Page("WelcomeDlg", "Welcome to [ProductName]", "This wizard installs [ProductName] [ProductVersion] on your computer. Select Next to continue, or Cancel to leave.");
        Buttons(welcome, null, "&Next");
        welcome.On("Next", "NewDialog", After("WelcomeDlg")).Finish(title, "Next", "Next", "Cancel");

        if (hasLicense)
        {
            var license = Page("LicenseDlg", "Licence agreement", "Please read the agreement below before you continue.");
            license.Add("ScrollableText", "Agreement", 26, 72, 320, 130, ReadLicense(project.Msi.LicensePath), Visible | Enabled | Sunken);
            license.Add("CheckBox", "Accept", 26, 210, 320, 16, "I &accept the terms of the licence agreement", 3, "LicenseAccepted");
            rows.Set("CheckBox", "LicenseAccepted", "1");
            Buttons(license, Before("LicenseDlg"), "&Next", false);
            license.When("Next", "Disable", "LicenseAccepted <> \"1\"").When("Next", "Enable", "LicenseAccepted = \"1\"");
            license.On("Next", "NewDialog", After("LicenseDlg"), "LicenseAccepted = \"1\"").Finish(title, "Accept", "Next", "Cancel");
        }

        if (hasFeatures)
        {
            var features = Page("FeaturesDlg", "Choose features", "Select the icons to change what is installed.");
            features.Add("SelectionTree", "Tree", 26, 72, 186, 150, "Tree of features", Visible | Enabled | Sunken, "_BrowseProperty");
            features.Add("Text", "Description", 222, 76, 126, 90, "", Visible | Enabled | Transparent).Map("Description", "SelectionDescription", "Text");
            features.Add("Text", "Size", 222, 170, 126, 40, "", Visible | Enabled | Transparent).Map("Size", "SelectionSize", "Text");
            Buttons(features, Before("FeaturesDlg"), "&Next");
            features.On("Next", "NewDialog", After("FeaturesDlg")).Finish(title, "Tree", "Next", "Cancel");
        }

        var folder = Page("FolderDlg", "Choose where to install", "Select Next to use this folder, or Change to pick a different one.");
        folder.Add("PathEdit", "Path", 26, 92, 248, 18, null, 3, PackageProject.InstallDirId);
        folder.Add("PushButton", "Change", 284, 92, 60, 18, "C&hange...").On("Change", "[_BrowseProperty]", PackageProject.InstallDirId).On("Change", "SpawnDialog", "BrowseDlg");
        Buttons(folder, Before("FolderDlg"), "&Next");
        folder.On("Next", "SetTargetPath", PackageProject.InstallDirId).On("Next", "NewDialog", After("FolderDlg")).Finish(title, "Next", "Next", "Cancel");

        new Dialog(rows, "BrowseDlg")
            .Add("Text", "Label", 16, 14, 340, 14, "{\\Strong}Choose a folder")
            .Add("DirectoryCombo", "Combo", 16, 34, 250, 80, null, 393227, "_BrowseProperty")
            .Add("PushButton", "Up", 272, 34, 40, 17, "&Up").On("Up", "DirectoryListUp", "0")
            .Add("PushButton", "New", 316, 34, 40, 17, "Ne&w").On("New", "DirectoryListNew", "0")
            .Add("DirectoryList", "List", 16, 56, 340, 130, null, Visible | Enabled | Sunken | 8, "_BrowseProperty")
            .Add("PathEdit", "Path", 16, 196, 340, 18, null, 11, "_BrowseProperty")
            .Add("Line", "Rule", 0, 234, 370, 0, null, Visible)
            .Add("PushButton", "OK", 236, 243, 56, 17, "OK").On("OK", "SetTargetPath", "[_BrowseProperty]").On("OK", "EndDialog", "Return")
            .Add("PushButton", "Cancel", 304, 243, 56, 17, "Cancel").On("Cancel", "Reset", "0").On("Cancel", "EndDialog", "Return")
            .Finish(title, "Path", "OK", "Cancel", attributes: 3);

        var ready = Page("ReadyDlg", "Ready to install", "Select Install to begin. Select Back to review or change any of your settings.");
        Buttons(ready, Before("ReadyDlg"), "&Install");
        ready.On("Next", "EndDialog", "Return").Finish(title, "Next", "Next", "Cancel");

        var maintenance = Page("MaintenanceDlg", "[ProductName] is already installed", "Choose what you want to do.");
        maintenance.Add("PushButton", "Repair", 26, 88, 90, 20, "&Repair", project.Msi.DisableRepair ? 1 : 3).On("Repair", "ReinstallMode", "ecmus").On("Repair", "Reinstall", "ALL").On("Repair", "EndDialog", "Return");
        maintenance.Add("Text", "RepairText", 128, 91, 216, 24, "Fix missing files, shortcuts and settings.", Visible | Enabled | Transparent);
        maintenance.Add("PushButton", "Remove", 26, 124, 90, 20, "Re&move").On("Remove", "Remove", "ALL").On("Remove", "EndDialog", "Return");
        maintenance.Add("Text", "RemoveText", 128, 127, 216, 24, "Uninstall [ProductName] from this computer.", Visible | Enabled | Transparent);
        maintenance.Add("PushButton", "Cancel", 304, 243, 56, 17, "Cancel").On("Cancel", "SpawnDialog", "CancelDlg");
        maintenance.Finish(title, project.Msi.DisableRepair ? "Remove" : "Repair", null, "Cancel");

        // Modeless, so it stays up while the installation runs.
        var progress = Page("ProgressDlg", "Working on it", "Please wait while [ProductName] is being set up. This can take a few minutes.");
        progress.Add("Text", "ActionText", 26, 96, 318, 14, "", Visible | Enabled | Transparent).Map("ActionText", "ActionText", "Text");
        progress.Add("ProgressBar", "Bar", 26, 114, 318, 10, "Progress", Visible | 0x10000).Map("Bar", "SetProgress", "Progress");
        progress.Add("PushButton", "Cancel", 304, 243, 56, 17, "Cancel").On("Cancel", "SpawnDialog", "CancelDlg");
        progress.Finish(title, "Cancel", null, "Cancel", attributes: 5);

        foreach (var (name, heading, text, result, number) in new[]
        {
            ("ExitDlg", "All done", "[ProductName] setup finished successfully.", "Return", -1),
            ("CancelledDlg", "Setup was cancelled", "Your computer has not been changed. Run setup again whenever you are ready.", "Exit", -2),
            ("FailedDlg", "Setup did not finish", "Something went wrong and your computer has been put back the way it was.", "Exit", -3)
        })
        {
            var end = Page(name, heading, text);
            end.Add("PushButton", "Finish", 304, 243, 56, 17, "&Finish").On("Finish", "EndDialog", result);
            end.Finish(title, "Finish", "Finish", "Finish");
            ui.AddFixed(name, null, number);
        }

        new Dialog(rows, "CancelDlg")
            .Add("Text", "Text", 20, 16, 220, 24, "Do you want to cancel the setup of [ProductName]?")
            .Add("PushButton", "No", 132, 52, 56, 17, "&No").On("No", "EndDialog", "Return")
            .Add("PushButton", "Yes", 72, 52, 56, 17, "&Yes").On("Yes", "EndDialog", "Exit")
            .Finish(title, "No", "No", "No", 260, 82, 3);

        var error = new Dialog(rows, "ErrorDlg").Add("Text", "ErrorText", 16, 14, 238, 60, "", Visible | Enabled | 0x20000);
        foreach (var (button, text, argument) in new[] { ("Y", "&Yes", "ErrorYes"), ("A", "Cancel", "ErrorAbort"), ("C", "Cancel", "ErrorCancel"), ("I", "&Ignore", "ErrorIgnore"), ("N", "&No", "ErrorNo"), ("O", "OK", "ErrorOk"), ("R", "&Retry", "ErrorRetry") })
            error.Add("PushButton", button, 100, 80, 56, 17, text).On(button, "EndDialog", argument);
        error.Finish(title, "ErrorText", null, null, 270, 105, 65539);

        new Dialog(rows, "FilesInUse")
            .Add("Text", "Text", 16, 14, 338, 30, "These applications are using files that setup needs to update. Close them, then select Retry.")
            .Add("ListBox", "List", 16, 50, 338, 170, null, Visible | Enabled | Sunken, "FileInUseProcess")
            .Add("PushButton", "Retry", 304, 243, 56, 17, "&Retry").On("Retry", "EndDialog", "Retry")
            .Add("PushButton", "Ignore", 240, 243, 56, 17, "&Ignore").On("Ignore", "EndDialog", "Ignore")
            .Add("PushButton", "Exit", 176, 243, 56, 17, "E&xit").On("Exit", "EndDialog", "Exit")
            .Finish(title, "Retry", "Retry", "Retry", attributes: 19);

        ui.Add("WelcomeDlg", "NOT Installed", "MigrateFeatureStates");
        ui.Add("MaintenanceDlg", "Installed AND NOT RESUME AND NOT Preselected", "WelcomeDlg");
        ui.Add("ProgressDlg", null, "MaintenanceDlg");

        foreach (var (key, text) in new[]
        {
            ("bytes", "bytes"), ("KB", "KB"), ("MB", "MB"), ("GB", "GB"), ("NewFolder", "New|New Folder"), ("AbsentPath", null), ("MenuAbsent", "Do not install"), ("MenuLocal", "Install on this computer"),
            ("MenuAllLocal", "Install with all parts"), ("SelAbsentAbsent", "Will not be installed"), ("SelAbsentLocal", "Will be installed"), ("SelLocalLocal", "Will stay installed"), ("SelLocalAbsent", "Will be removed"),
            ("SelChildCostPos", "Needs [1] on your drive."), ("SelParentCostPosPos", "Needs [1] on your drive. [2] of [3] parts are selected and need [4].")
        }) rows.Set("UIText", key, text);
        foreach (var (action, text) in new[]
        {
            ("InstallValidate", "Checking the installation"), ("CostFinalize", "Calculating disk space"), ("RemoveExistingProducts", "Removing the previous version"), ("StopServices", "Stopping services"),
            ("DeleteServices", "Removing services"), ("RemoveFiles", "Removing files"), ("InstallFiles", "Copying files"), ("CreateShortcuts", "Creating shortcuts"), ("WriteRegistryValues", "Writing settings"),
            ("InstallServices", "Installing services"), ("StartServices", "Starting services"), ("RegisterProduct", "Registering the product"), ("InstallFinalize", "Finishing up"), ("Rollback", "Undoing changes")
        }) rows.Set("ActionText", action, text, null);
    }

    /// <summary>Writes a small solid-colour bitmap to a temporary file and returns its path.</summary>
    private static string Pixel(string name, byte r, byte g, byte b)
    {
        const int size = 8, stride = size * 3, data = stride * size;
        var path = Path.Combine(Path.GetTempPath(), $"openpackager-{name}-{r:x2}{g:x2}{b:x2}.bmp");
        using var buffer = new MemoryStream();
        using (var w = new BinaryWriter(buffer, Encoding.ASCII, true))
        {
            w.Write("BM"u8); w.Write(54 + data); w.Write(0); w.Write(54);
            w.Write(40); w.Write(size); w.Write(size); w.Write((short)1); w.Write((short)24); w.Write(0); w.Write(data); w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
            for (var i = 0; i < size * size; i++) { w.Write(b); w.Write(g); w.Write(r); }
        }
        if (!File.Exists(path) || new FileInfo(path).Length != buffer.Length) File.WriteAllBytes(path, buffer.ToArray());
        return path;
    }

    private static string ReadLicense(string path)
    {
        var text = File.ReadAllText(path);
        if (text.StartsWith("{\\rtf", StringComparison.Ordinal)) return text;
        var body = new StringBuilder(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs18 ");
        foreach (var c in text.ReplaceLineEndings("\n"))
            _ = c switch { '\\' or '{' or '}' => body.Append('\\').Append(c), '\n' => body.Append("\\par\r\n"), > (char)127 => body.Append($"\\u{(short)c}?"), _ => body.Append(c) };
        return body.Append('}').ToString();
    }
}
