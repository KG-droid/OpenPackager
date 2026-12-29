using System.Text;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Msi.Building;

/// <summary>What the wizard uses to say that an installed version is about to be replaced.</summary>
internal static class NoticeNames
{
    public const string Prefix = "SetupNotice", Text = Prefix, Update = Prefix + "Update", Replace = Prefix + "Replace", Version = "SETUPFOUNDVERSION";
}

/// <summary>Writes the setup wizard as designed in the project, plus the maintenance, cancel and error windows it needs.</summary>
internal static class WizardUi
{
    private const int Visible = 1, Enabled = 2, Sunken = 4, Transparent = 0x10000;

    private sealed class Dialog(RowSet rows, string name)
    {
        private readonly List<(string Name, object?[] Row)> controls = [];
        private static readonly HashSet<string> Interactive = ["PushButton", "CheckBox", "PathEdit", "SelectionTree", "DirectoryCombo", "DirectoryList", "ScrollableText", "ListBox", "Edit", "ComboBox", "RadioButtonGroup"];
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

    private const int NoPrefix = 0x20000;

    /// <summary>Text for controls that would treat an ampersand as a keyboard shortcut.</summary>
    private static string Plain(string text) => text.Replace("&", "&&");

    public static void Write(RowSet rows, PackageProject project, SequenceBuilder ui)
    {
        var design = project.SetupDesign;
        var title = design.WindowTitle;
        string T(string text) => SetupTexts.Get(project, project.Msi.Language, text);

        rows.Set("TextStyle", "Body", design.FontName, 9, null, null);
        rows.Set("TextStyle", "Heading", design.FontName, 13, null, null);
        rows.Set("TextStyle", "Strong", design.FontName, 9, null, 1);
        rows.Set("Property", "DefaultUIFont", "Body");
        rows.Set("Property", "ErrorDialog", "ErrorDlg");
        // Small bitmaps stretched to size give the wizard flat panels without shipping artwork.
        var (r, g, b) = SetupLayout.TryParseColor(design.AccentColor, out var color) ? color : ((byte)0x25, (byte)0x5F, (byte)0xD9);
        rows.Set("Binary", "PanelWhite", new StreamFile(Pixel("white", 255, 255, 255)));
        rows.Set("Binary", "PanelAccent", new StreamFile(Pixel("accent", r, g, b)));
        if (design.SideImagePath.Length > 0) rows.Set("Binary", "SideImage", new StreamFile(design.SideImagePath));
        if (design.LogoPath.Length > 0) rows.Set("Binary", "HeaderLogo", new StreamFile(design.LogoPath));

        void Place(Dialog d, IEnumerable<SetupElement> elements)
        {
            foreach (var e in elements)
            {
                var question = e.ItemId is null ? null : project.SetupQuestions.First(q => q.Id == e.ItemId);
                var initial = question?.InitialValue ?? "";
                void Put(string type, string? text, int attributes, string? property = null) => d.Add(type, e.Name, e.X, e.Y, e.Width, e.Height, text, attributes, property);
                switch (e.Kind)
                {
                    case SetupElementKind.Panel: Put("Bitmap", "PanelWhite", Visible); break;
                    case SetupElementKind.Accent: Put("Bitmap", "PanelAccent", Visible); break;
                    case SetupElementKind.SideImage: Put("Bitmap", "SideImage", Visible); break;
                    case SetupElementKind.Logo: Put("Bitmap", "HeaderLogo", Visible); break;
                    case SetupElementKind.Heading: Put("Text", "{\\Heading}" + e.Text, Visible | Enabled | Transparent | NoPrefix); break;
                    case SetupElementKind.Text: Put("Text", e.Text, Visible | Enabled | Transparent | NoPrefix); break;
                    case SetupElementKind.FeatureText: Put("Text", "", Visible | Enabled | Transparent | NoPrefix); break;
                    case SetupElementKind.Line: Put("Line", null, Visible); break;
                    case SetupElementKind.Button: Put("PushButton", Plain(e.Text), e.IsEnabled ? Visible | Enabled : Visible); break;
                    case SetupElementKind.TextBox when e.Property == PackageProject.InstallDirId: Put("PathEdit", null, Visible | Enabled, e.Property); break;
                    case SetupElementKind.TextBox: Put("Edit", null, Visible | Enabled, e.Property); break;
                    case SetupElementKind.Password: Put("Edit", null, Visible | Enabled | 0x200000, e.Property); break;
                    case SetupElementKind.CheckBox:
                        Put("CheckBox", Plain(e.Text), Visible | Enabled, e.Property);
                        rows.Set("CheckBox", e.Property, question?.CheckedValue ?? "1");
                        break;
                    case SetupElementKind.RadioButtons:
                        Put("RadioButtonGroup", null, Visible | Enabled, e.Property);
                        foreach (var (i, choice) in (e.Choices ?? question!.ParseChoices()).Index()) rows.Set("RadioButton", e.Property, i + 1, choice.Value, 0, i * SetupLayout.RadioHeight, e.Width, SetupLayout.RadioHeight, Plain(choice.Text), null);
                        break;
                    case SetupElementKind.DropDown:
                        // A fixed list in the given order. The height covers the opened list.
                        d.Add("ComboBox", e.Name, e.X, e.Y, e.Width, 17 + 13 * Math.Min(8, question!.ParseChoices().Count), null, Visible | Enabled | 0x10000 | 0x20000, e.Property);
                        foreach (var (i, choice) in question.ParseChoices().Index()) rows.Set("ComboBox", e.Property, i + 1, choice.Value, choice.Text);
                        break;
                    case SetupElementKind.License: Put("ScrollableText", ReadLicense(project.Msi.LicensePath), Visible | Enabled | Sunken); break;
                    case SetupElementKind.FeatureTree: Put("SelectionTree", "Tree of features", Visible | Enabled | Sunken, e.Property); break;
                    case SetupElementKind.Progress: Put("ProgressBar", "Progress", Visible | 0x10000); break;
                }
            }
        }
        Dialog Page(string name, string heading, string text, bool full = false)
        {
            var d = new Dialog(rows, name);
            Place(d, SetupLayout.Frame(design, heading, text, full));
            return d;
        }

        // ---- An installed version that this one replaces ----

        var upgrades = project.Msi.Upgrade != UpgradeBehavior.None;
        const string isOther = $"OLDPRODUCTFOUND AND {NoticeNames.Version}<>ProductVersion", isSame = $"OLDPRODUCTFOUND AND {NoticeNames.Version}=ProductVersion";
        if (upgrades)
        {
            // Windows keeps the version with the product code, for everyone (as a 64 or 32-bit program) or for one person.
            rows.Need("Signature");
            foreach (var (i, (root, type)) in new[] { (2, 0x12), (2, 2), (1, 2) }.Index())
            {
                rows.Set("AppSearch", NoticeNames.Version, $"{NoticeNames.Prefix}{i + 1}");
                rows.Set("RegLocator", $"{NoticeNames.Prefix}{i + 1}", root, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\[OLDPRODUCTFOUND]", "DisplayVersion", type);
            }
            // The part in braces disappears when the version is not known.
            string Notice(string text) => T(text).Replace("{0}", $"[ProductName]{{ [{NoticeNames.Version}]}}") + "\r\n\r\n";
            var replaces = Notice("{0} is already installed. Setup will replace it with version [ProductVersion].");
            rows.Set("CustomAction", NoticeNames.Update, 51, NoticeNames.Text, project.Msi.AllowDowngrade ? replaces : Notice("{0} is already installed. Setup will update it to version [ProductVersion]."));
            rows.Set("CustomAction", NoticeNames.Replace, 51, NoticeNames.Text, replaces);
            ui.Add(NoticeNames.Update, isOther, "AppSearch");
            ui.Add(NoticeNames.Replace, isSame, NoticeNames.Update);
        }

        // ---- The pages before the installation ----

        var steps = SetupLayout.Steps(project);
        string NameOf(SetupPage page) => page.Kind == SetupPageKind.Questions ? $"Page{steps.Index().First(s => s.Item == page).Index + 1}Dlg" : page.Id + "Dlg";
        static string? Both(params string?[] conditions) => conditions.Where(c => !string.IsNullOrEmpty(c)).ToList() is { Count: > 0 } used ? string.Join(" AND ", used.Select(c => used.Count > 1 ? $"({c})" : c)) : null;

        // Moves to the nearest page whose condition holds, so exactly one event applies.
        void GoTo(Dialog d, string button, IEnumerable<SetupPage> candidates, string? required)
        {
            string? skipped = null;
            foreach (var target in candidates)
            {
                d.On(button, "NewDialog", NameOf(target), Both(required, skipped, target.Condition));
                if (target.Condition.Length == 0) return;
                skipped = Both(skipped, $"NOT ({target.Condition})");
            }
        }

        void AddScope(Dialog d)
        {
            const string answer = SetupLayout.ScopeProperty, everyone = $"{answer}=\"{SetupLayout.ForEveryone}\"", me = $"{answer}=\"{SetupLayout.ForMe}\"", changed = $"{answer}<>{ScopeNames.Current}";
            foreach (var (name, text, found, other) in new[]
            {
                ("FoundAll", T("It is already installed for everyone. Keep this choice to update it."), ScopeNames.FoundForEveryone, ScopeNames.FoundForMe),
                ("FoundMe", T("It is already installed for you. Keep this choice to update it."), ScopeNames.FoundForMe, ScopeNames.FoundForEveryone)
            })
                d.Add("Text", name, 20, 116, 330, 24, text, Enabled | Transparent | NoPrefix).When(name, "Show", $"{found} AND NOT {other}");
            // Without ALLUSERS, Windows looks for the older versions of the person. The 2 in the package then counts again when the installation starts.
            d.On("Next", "[ALLUSERS]", "1", everyone).On("Next", "[MSIINSTALLPERUSER]", "{}", everyone).On("Next", "[ALLUSERS]", "{}", me).On("Next", "[MSIINSTALLPERUSER]", "1", me);
            if (MsiGenerator.InstallFolders(project) is not null)
                d.On("Next", "DoAction", ScopeNames.FolderForEveryone, $"{everyone} AND {changed}").On("Next", "DoAction", ScopeNames.FolderForMe, $"{me} AND {changed}").On("Next", "SetTargetPath", PackageProject.InstallDirId, changed);
            // Windows looks for older versions only where this one goes.
            if (project.Msi.Upgrade != UpgradeBehavior.None)
                d.On("Next", "[OLDPRODUCTFOUND]", "{}", changed).On("Next", "[NEWERPRODUCTFOUND]", "{}", changed).On("Next", "DoAction", "FindRelatedProducts", changed)
                    .On("Next", $"[{NoticeNames.Text}]", "{}", changed).On("Next", $"[{NoticeNames.Version}]", "{}", changed).On("Next", "DoAction", NoticeNames.Update, $"{changed} AND OLDPRODUCTFOUND");
            d.On("Next", $"[{ScopeNames.Current}]", $"[{answer}]", changed);
        }

        var needsMissing = false;
        foreach (var (index, page) in steps.Index())
        {
            var d = new Dialog(rows, NameOf(page));
            // The first page tells it before its own text. The last one has room for it.
            Place(d, SetupLayout.Build(project, page).Elements.Select(e => upgrades && page.Kind == SetupPageKind.Welcome && e.Name == "Intro" ? e with { Text = $"[{NoticeNames.Text}]{e.Text}" } : e));
            if (upgrades && page.Kind == SetupPageKind.Ready) d.Add("Text", "Notice", 20, 72, 330, 36, $"[{NoticeNames.Text}]", Visible | Enabled | Transparent | NoPrefix);
            string? required = SetupLayout.RequiredCondition(project, page);
            var first = "Next";
            switch (page.Kind)
            {
                case SetupPageKind.Scope:
                    first = "Choice";
                    AddScope(d);
                    break;
                case SetupPageKind.License:
                    required = "LicenseAccepted = \"1\"";
                    d.When("Next", "Disable", "LicenseAccepted <> \"1\"").When("Next", "Enable", required);
                    first = "Accept";
                    break;
                case SetupPageKind.Features:
                    d.Map("Description", "SelectionDescription", "Text").Map("Size", "SelectionSize", "Text");
                    first = "Tree";
                    break;
                case SetupPageKind.Folder:
                    d.On("Change", "[_BrowseProperty]", PackageProject.InstallDirId).On("Change", "SpawnDialog", "BrowseDlg").On("Next", "SetTargetPath", PackageProject.InstallDirId);
                    break;
                case SetupPageKind.Questions:
                    if (required is not null) { d.On("Next", "SpawnDialog", "MissingDlg", $"NOT ({required})"); needsMissing = true; }
                    first = SetupLayout.Build(project, page).Elements.FirstOrDefault(e => e.Property.Length > 0)?.Name ?? "Next";
                    break;
            }
            if (index == steps.Count - 1) d.On("Next", "EndDialog", "Return", required); else GoTo(d, "Next", steps.Skip(index + 1), required);
            if (index > 0) GoTo(d, "Back", steps.Take(index).Reverse(), null);
            d.On("Cancel", "SpawnDialog", "CancelDlg").Finish(title, first, "Next", "Cancel");
        }

        if (needsMissing)
            new Dialog(rows, "MissingDlg")
                .Add("Text", "Text", 20, 16, 220, 24, T("Please fill in all the required details before you continue."))
                .Add("PushButton", "OK", 102, 52, 56, 17, T("OK")).On("OK", "EndDialog", "Return")
                .Finish(title, "OK", "OK", "OK", 260, 82, 3);

        new Dialog(rows, "BrowseDlg")
            .Add("Text", "Label", 16, 14, 340, 14, "{\\Strong}" + T("Choose a folder"))
            .Add("DirectoryCombo", "Combo", 16, 34, 200, 80, null, 393227, "_BrowseProperty")
            .Add("PushButton", "Up", 224, 34, 62, 17, T("&Up")).On("Up", "DirectoryListUp", "0")
            .Add("PushButton", "New", 294, 34, 62, 17, T("Ne&w")).On("New", "DirectoryListNew", "0")
            .Add("DirectoryList", "List", 16, 56, 340, 130, null, Visible | Enabled | Sunken | 8, "_BrowseProperty")
            .Add("PathEdit", "Path", 16, 196, 340, 18, null, 11, "_BrowseProperty")
            .Add("Line", "Rule", 0, 234, 370, 0, null, Visible)
            .Add("PushButton", "OK", 236, 243, 56, 17, T("OK")).On("OK", "SetTargetPath", "[_BrowseProperty]").On("OK", "EndDialog", "Return")
            .Add("PushButton", "Cancel", 304, 243, 56, 17, T("Cancel")).On("Cancel", "Reset", "0").On("Cancel", "EndDialog", "Return")
            .Finish(title, "Path", "OK", "Cancel", attributes: 3);

        var maintenance = Page("MaintenanceDlg", T("[ProductName] is already installed"), T("Choose what you want to do."));
        maintenance.Add("PushButton", "Repair", 26, 88, 90, 20, T("&Repair"), project.Msi.DisableRepair ? 1 : 3).On("Repair", "ReinstallMode", "ecmus").On("Repair", "Reinstall", "ALL").On("Repair", "EndDialog", "Return");
        maintenance.Add("Text", "RepairText", 128, 91, 216, 24, T("Fix missing files, shortcuts and settings."), Visible | Enabled | Transparent);
        maintenance.Add("PushButton", "Remove", 26, 124, 90, 20, T("Re&move"), project.Msi.DisableRemove ? 1 : 3).On("Remove", "Remove", "ALL").On("Remove", "EndDialog", "Return");
        maintenance.Add("Text", "RemoveText", 128, 127, 216, 24, T("Uninstall [ProductName] from this computer."), Visible | Enabled | Transparent);
        maintenance.Add("PushButton", "Cancel", 304, 243, 56, 17, Plain(design.CancelText)).On("Cancel", "SpawnDialog", "CancelDlg");
        maintenance.Finish(title, !project.Msi.DisableRepair ? "Repair" : project.Msi.DisableRemove ? "Cancel" : "Remove", null, "Cancel");

        SetupPage Fixed(SetupPageKind kind) => project.SetupPages.FirstOrDefault(p => p.Kind == kind) ?? SetupPage.CreateDefaults().First(p => p.Kind == kind);

        // Modeless, so it stays up while the installation runs.
        var progress = new Dialog(rows, "ProgressDlg");
        Place(progress, SetupLayout.Build(project, Fixed(SetupPageKind.Progress)).Elements);
        progress.Map("ActionText", "ActionText", "Text").Map("Bar", "SetProgress", "Progress").On("Cancel", "SpawnDialog", "CancelDlg").Finish(title, "Cancel", null, "Cancel", attributes: 5);

        var exit = new Dialog(rows, "ExitDlg");
        Place(exit, SetupLayout.Build(project, Fixed(SetupPageKind.Finish)).Elements);
        if (design.RunFileId.Length > 0)
        {
            // Started from the wizard, so it runs as the user rather than with administrator rights. Setup does not wait for it.
            rows.Set("CustomAction", "RunAfterSetup", 18 | 64 | 128, design.RunFileId, "");
            if (design.RunByDefault) rows.Set("Property", "RUNAFTERSETUP", "1");
            exit.When("Run", "Hide", "Installed").On("Finish", "DoAction", "RunAfterSetup", "RUNAFTERSETUP = \"1\" AND NOT Installed");
        }
        exit.On("Finish", "EndDialog", "Return").Finish(title, "Finish", "Finish", "Finish");
        ui.AddFixed("ExitDlg", null, -1);

        foreach (var (name, heading, text, number) in new[]
        {
            ("CancelledDlg", T("Setup was cancelled"), T("Your computer has not been changed. Run setup again whenever you are ready."), -2),
            ("FailedDlg", T("Setup did not finish"), T("Something went wrong and your computer has been put back the way it was."), -3)
        })
        {
            Page(name, heading, text, true).Add("PushButton", "Finish", 304, 243, 56, 17, Plain(design.FinishText)).On("Finish", "EndDialog", "Exit").Finish(title, "Finish", "Finish", "Finish");
            ui.AddFixed(name, null, number);
        }

        new Dialog(rows, "CancelDlg")
            .Add("Text", "Text", 20, 16, 220, 24, T("Do you want to cancel the setup of [ProductName]?"))
            .Add("PushButton", "No", 132, 52, 56, 17, T("&No")).On("No", "EndDialog", "Return")
            .Add("PushButton", "Yes", 72, 52, 56, 17, T("&Yes")).On("Yes", "EndDialog", "Exit")
            .Finish(title, "No", "No", "No", 260, 82, 3);

        var error = new Dialog(rows, "ErrorDlg").Add("Text", "ErrorText", 16, 14, 238, 60, "", Visible | Enabled | 0x20000);
        foreach (var (button, text, argument) in new[] { ("Y", T("&Yes"), "ErrorYes"), ("A", T("Cancel"), "ErrorAbort"), ("C", T("Cancel"), "ErrorCancel"), ("I", T("&Ignore"), "ErrorIgnore"), ("N", T("&No"), "ErrorNo"), ("O", T("OK"), "ErrorOk"), ("R", T("&Retry"), "ErrorRetry") })
            error.Add("PushButton", button, 100, 80, 56, 17, text).On(button, "EndDialog", argument);
        error.Finish(title, "ErrorText", null, null, 270, 105, 65539);

        new Dialog(rows, "FilesInUse")
            .Add("Text", "Text", 16, 14, 338, 30, T("These applications are using files that setup needs to update. Close them, then select Retry."))
            .Add("ListBox", "List", 16, 50, 338, 170, null, Visible | Enabled | Sunken, "FileInUseProcess")
            .Add("PushButton", "Retry", 304, 243, 56, 17, T("&Retry")).On("Retry", "EndDialog", "Retry")
            .Add("PushButton", "Ignore", 240, 243, 56, 17, T("&Ignore")).On("Ignore", "EndDialog", "Ignore")
            .Add("PushButton", "Exit", 176, 243, 56, 17, T("E&xit")).On("Exit", "EndDialog", "Exit")
            .Finish(title, "Retry", "Retry", "Retry", attributes: 19);

        ui.Add(NameOf(steps[0]), "NOT Installed", "MigrateFeatureStates");
        ui.Add("MaintenanceDlg", "Installed AND NOT RESUME AND NOT Preselected", NameOf(steps[0]));
        ui.Add("ProgressDlg", null, "MaintenanceDlg");

        foreach (var (key, text) in new[]
        {
            ("bytes", "bytes"), ("KB", "KB"), ("MB", "MB"), ("GB", "GB"), ("NewFolder", "New|" + T("New Folder")), ("AbsentPath", null), ("MenuAbsent", "Do not install"), ("MenuLocal", "Install on this computer"),
            ("MenuAllLocal", "Install with all parts"), ("SelAbsentAbsent", "Will not be installed"), ("SelAbsentLocal", "Will be installed"), ("SelLocalLocal", "Will stay installed"), ("SelLocalAbsent", "Will be removed"),
            ("SelChildCostPos", "Needs [1] on your drive."), ("SelParentCostPosPos", "Needs [1] on your drive. [2] of [3] parts are selected and need [4].")
        }) rows.Set("UIText", key, text is null ? null : T(text));
        foreach (var (action, text) in new[]
        {
            ("InstallValidate", "Checking the installation"), ("CostFinalize", "Calculating disk space"), ("RemoveExistingProducts", "Removing the previous version"), ("StopServices", "Stopping services"),
            ("DeleteServices", "Removing services"), ("RemoveFiles", "Removing files"), ("InstallFiles", "Copying files"), ("CreateShortcuts", "Creating shortcuts"), ("WriteRegistryValues", "Writing settings"),
            ("InstallServices", "Installing services"), ("StartServices", "Starting services"), ("RegisterProduct", "Registering the product"), ("InstallFinalize", "Finishing up"), ("Rollback", "Undoing changes")
        }) rows.Set("ActionText", action, T(text), null);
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
