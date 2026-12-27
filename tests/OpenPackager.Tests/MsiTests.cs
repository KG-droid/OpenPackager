using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Tests;

public class MsiTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, string name = "out.msi")
    {
        var result = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token);
        return result.Path;
    }

    [Theory]
    [InlineData(Cabinet.CompressNone)]
    [InlineData(Cabinet.CompressMsZip)]
    public void Cabinet_round_trips(ushort compression)
    {
        using var sample = new Sample(true);
        var cab = Path.Combine(sample.Folder, "x.cab");
        var big = sample.Write("big.txt", string.Concat(Enumerable.Range(0, 200000).Select(i => i.ToString())));
        Cabinet.Create(cab, [new(big, "one"), new(Path.Combine(sample.Folder, "bin/Notes.exe"), "two")], compression);
        Cabinet.Extract(cab, name => Path.Combine(sample.Folder, "out", name));
        Assert.Equal(File.ReadAllText(big), File.ReadAllText(Path.Combine(sample.Folder, "out", "one")));
        Assert.Equal("not really a program", File.ReadAllText(Path.Combine(sample.Folder, "out", "two")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Installed_apps_buttons_can_be_disabled(bool disabled)
    {
        using var sample = new Sample();
        var msi = sample.Project.Msi;
        (msi.Ui, msi.DisableRemove, msi.DisableModify, msi.DisableRepair, msi.HideFromInstalledApps) = (InstallerUi.Wizard, disabled, disabled, disabled, disabled);
        using var document = MsiDocument.Open(await Build(sample));
        var read = document.Model.Msi;
        Assert.Equal((disabled, disabled, disabled, disabled), (read.DisableRemove, read.DisableModify, read.DisableRepair, read.HideFromInstalledApps));
        var rows = document.Database.ReadTable("Property").Where(r => r.Text("Property").StartsWith("ARPNO") || r.Text("Property") == "ARPSYSTEMCOMPONENT").Select(r => r.Text("Property") + r.Text("Value")).Order();
        Assert.Equal(disabled ? ["ARPNOMODIFY1", "ARPNOREMOVE1", "ARPNOREPAIR1", "ARPSYSTEMCOMPONENT1"] : [], rows);
        Assert.DoesNotContain(document.Model.Properties, p => p.Name.StartsWith("ARPNO"));
        var button = document.Database.ReadTable("Control").Single(r => r.Text("Dialog_") == "MaintenanceDlg" && r.Text("Control") == "Remove");
        Assert.Equal(disabled ? 1 : 3, button.Int("Attributes"));
    }

    [Theory]
    [InlineData("https://example.com/a?b=1", "https://example.com/a?b=1", "")]
    [InlineData("https://[SERVER]/start", "https://", "[SERVER]/start")]
    [InlineData(@"C:\Tools\[int]\[ProductName].exe", @"C:\Tools\[int]\", "[ProductName].exe")]
    [InlineData("[SystemFolder]notepad.exe", null, "[SystemFolder]notepad.exe")]
    public async Task A_shortcut_to_an_address_fills_in_properties(string target, string? stored, string rest)
    {
        using var sample = new Sample();
        sample.Project.Properties.Add(new() { Id = "SERVER", Name = "SERVER", Value = "example.com" });
        sample.Project.Shortcuts.Add(new() { Id = "web", Name = "Web", DirectoryId = sample.Project.GetOrAddDirectory("ProgramMenuFolder").Id, CustomTarget = target });
        using var document = MsiDocument.Open(await Build(sample));
        Assert.Equal(stored, document.Database.ReadTable("Property").SingleOrDefault(r => r.Text("Property") == "ShortcutTarget_web")?.Text("Value"));
        Assert.Equal((stored is null ? "" : "[ShortcutTarget_web]") + rest, document.Database.ReadTable("Shortcut").Single(r => r.Text("Shortcut") == "web").Text("Target"));
        Assert.Equal(target, document.Model.Shortcuts.Single(s => s.Id == "web").CustomTarget);
        Assert.DoesNotContain(document.Model.Properties, p => p.Name.StartsWith("ShortcutTarget_"));
    }

    [Fact]
    public void The_output_folder_can_name_the_version()
    {
        using var sample = new Sample();
        (sample.Project.Output.Folder, sample.Project.Output.FileName) = (@"dist\${Name}\${Version}", "${Name}");
        Assert.Equal(Path.Combine(sample.Folder, @"dist\Contoso Notes\1.2.3\Contoso Notes.msi"), OutputPaths.For(sample.Project, sample.Paths, PackageFormats.Msi));
        sample.Project.Product.Manufacturer = "Contoso A/S";
        (sample.Project.Output.Folder, sample.Project.Output.FileName) = (@"dist\${Manufacturer}", "${Manufacturer} ${Name}");
        Assert.Equal(Path.Combine(sample.Folder, @"dist\Contoso A_S\Contoso A_S Contoso Notes.msi"), OutputPaths.For(sample.Project, sample.Paths, PackageFormats.Msi));
    }

    [Fact]
    public async Task A_package_can_be_closed_while_its_tables_are_being_updated()
    {
        using var sample = new Sample();
        var path = Path.Combine(sample.Folder, "closing.msi");
        MsiBuilder.BuildPreview(sample.Project, sample.Paths, path);
        for (var i = 0; i < 25; i++)
        {
            var document = MsiDocument.Open(path);
            document.Model.Product.Name = $"Name {i}";
            var updating = Task.Run(() => { try { while (true) { document.Synchronize(); _ = document.Database.ReadTable("Property"); } } catch (ObjectDisposedException) { } }, TestContext.Current.CancellationToken);
            await Task.Delay(i * 3, TestContext.Current.CancellationToken);
            document.Dispose();
            await updating.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Failures_bring_everything_back()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.Services[0].RestartOnFailure = true;
        p.Users.Add(new() { Id = "extra", Name = "extra", RemoveOnUninstall = true });
        for (var i = 0; i < 200; i++) p.Registry.Add(new() { Id = "key" + i, Key = $"Software\\Contoso\\Empty\\Key number {i} [1]", KeyAction = "+" });
        using var document = MsiDocument.Open(await Build(sample));
        var order = document.Database.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        var actions = document.Database.ReadTable("CustomAction").ToDictionary(r => r.Text("Action"), r => (Type: r.Int("Type"), Command: r.Text("Target")));
        // The older version goes first of all, and inside the transaction.
        var inside = order.Where(o => o.Value > order["InstallInitialize"]).OrderBy(o => o.Value).First().Key;
        Assert.Equal("RemoveExistingProducts", inside);
        // Rollback actions only help when they come before what they take back.
        foreach (var id in new[] { "task_t1_rm" }.Concat(actions.Keys.Where(k => k.StartsWith("emptykeys_") && !k.EndsWith("_back"))))
        {
            Assert.True(order[id + "_back"] < order[id], id);
            Assert.Equal(0x100, actions[id + "_back"].Type & 0x300);
        }
        Assert.True(order["svc_delayed_back"] < order["DeleteServices"] && order["svc_recovery_back"] < order["DeleteServices"]);
        Assert.Equal(0x200, actions["user_extra_rm"].Type & 0x300);
        Assert.Equal((0x100, 0, 0x200), (actions["user_extra_undo"].Type & 0x300, actions["user_extra"].Type & 0x300, actions["user_extra_done"].Type & 0x300));
        Assert.InRange(actions.Count(c => c.Key.StartsWith("emptykeys_")), 4, 8);
        Assert.All(actions.Values, c => Assert.True(c.Command.Length < 8000));
    }

    [Fact]
    public async Task Simple_project_builds()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        using var db = MsiDatabase.Open(path);
        Assert.Equal("Contoso Notes", db.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'ProductName'"));
        Assert.Equal(2, db.ReadTable("File").Count);
        Assert.Equal("x64;1033", db.GetSummary(SummaryProperty.Template));
        Assert.Equal("#files1.cab", db.ReadTable("Media").Single().Text("Cabinet"));
        Assert.False(File.Exists(path + ".building"));
    }

    [Fact]
    public async Task There_is_one_top_folder_even_when_the_project_leaves_it_out()
    {
        using var sample = new Sample();
        sample.Project.Directories.First(d => WellKnownFolders.Find(d.Id) is not null).ParentId = null;
        using var db = MsiDatabase.Open(await Build(sample));
        Assert.Equal("TARGETDIR", db.ReadTable("Directory").Single(r => r.TextOrNull("Directory_Parent") is null).Text("Directory"));
    }

    [Fact]
    public async Task A_file_that_is_never_replaced_stays_during_upgrades_only()
    {
        using var sample = new Sample();
        var file = sample.Project.Files[0];
        file.NeverOverwrite = true;
        var path = await Build(sample);
        using (var db = MsiDatabase.Open(path))
        {
            var component = db.ReadTable("File").Single(r => r.Text("File") == file.Id).Text("Component_");
            Assert.Equal(0x90, db.ReadTable("Component").Single(r => r.Text("Component") == component).Int("Attributes") & 0x90);
            var row = db.ReadTable("RemoveFile").Single(r => r.Text("DirProperty").StartsWith("UninstallFolder_"));
            Assert.NotEqual(component, row.Text("Component_"));
            var sequence = db.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"));
            Assert.Contains("NOT UPGRADINGPRODUCTCODE", sequence[row.Text("DirProperty")].Text("Condition"));
            Assert.InRange(sequence[row.Text("DirProperty")].Int("Sequence"), sequence["CostFinalize"].Int("Sequence") + 1, sequence["RemoveFiles"].Int("Sequence") - 1);
        }
        using var document = MsiDocument.Open(path);
        var project = document.ConvertToProject(Path.Combine(sample.Folder, "imported"), Token);
        Assert.Equal((true, false), project.Files.Where(f => f.Name == file.Name).Select(f => (f.NeverOverwrite, f.KeepOnUninstall)).Single());
        Assert.DoesNotContain(project.CustomActions, a => a.Name.StartsWith("UninstallFolder_"));
    }

    [Fact]
    public async Task Every_item_type_reaches_its_table()
    {
        using var sample = new Sample(true);
        using var db = MsiDatabase.Open(await Build(sample));
        // Without this table Windows stops at the search. Wine does not mind.
        Assert.True(db.HasTable("AppSearch") && db.HasTable("Signature"));
        var registry = db.ReadTable("Registry").ToDictionary(r => r.Text("Registry"), r => r.TextOrNull("Value"));
        Assert.Equal("#-1", registry["r2"]);
        Assert.Equal("one[~]two[~]three", registry["r3"]);
        Assert.Equal("#x0102AB", registry["r4"]);
        Assert.Equal("##tag", registry["r5"]);
        Assert.Equal("#%%TEMP%\\x", registry["r6"]);
        Assert.Contains(db.ReadTable("Environment"), r => r.Text("Name") == "=-*PATH" && r.Text("Value") == "[~];[INSTALLDIR]");
        Assert.Equal("Tcpip[~]Dnscache[~][~]", db.ReadTable("ServiceInstall").Single().Text("Dependencies"));
        var actions = db.ReadTable("CustomAction").ToDictionary(r => r.Text("Action"), r => r.Text("Target"));
        Assert.Contains("-addstore -f TrustedPeople \"[#cert_c1]\"", actions["cert_c1_add"]);
        Assert.Contains("/TR \"\\\"[#NotesExe]\\\" --clean \\\"x y\\\"\"", actions["task_t1"]);
        Assert.Contains("'[USERPASSWORD]'", actions["user_u1"]);
        Assert.Contains("USERPASSWORD", db.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'MsiHiddenProperties'"));
        Assert.Equal(3, db.ReadTable("File").Count(r => r.Text("File").StartsWith("drv_")));

        // Accounts must exist before files, whose permissions can name them, and services, and every scheduled action must exist.
        var order = db.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        Assert.True(order["InstallInitialize"] < order["group_g1"] && order["group_g1"] < order["user_u1"] && order["user_u1"] < order["CreateFolders"]);
        Assert.True(order["cert_c1_rm"] < order["RemoveFiles"]);
        Assert.Equal(order.Count, order.Values.Distinct().Count());
        foreach (var name in actions.Keys) Assert.Contains(name, order.Keys);
    }

    [Fact]
    public async Task References_between_tables_are_complete()
    {
        using var sample = new Sample(true);
        sample.Project.Msi.Ui = InstallerUi.Wizard;
        sample.Project.Msi.LicensePath = sample.Write("licence.txt", "Be nice.\nThat is {all}.");
        using var db = MsiDatabase.Open(await Build(sample));
        var problems = MsiChecker.Check(db);
        Assert.Empty(problems.Select(p => p.Message));
    }

    [Fact]
    public async Task A_designed_wizard_reaches_the_msi()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.Msi.Ui = InstallerUi.Wizard;
        p.SetupDesign.RunFileId = "NotesExe";
        p.SetupPages.Insert(4, new() { Id = "Server", Title = "Server", Text = "Where is it?" });
        p.SetupPages.Insert(5, new() { Id = "More", Title = "More", Condition = "EDITION=\"pro\"" });
        p.SetupQuestions.Add(new() { Id = "q1", PageId = "Server", Label = "R&D server", Property = "SERVER", IsRequired = true });
        p.SetupQuestions.Add(new() { Id = "q2", PageId = "Server", Label = "Edition", Property = "EDITION", Kind = SetupQuestionKind.RadioButtons, Choices = "Standard | std\nProfessional | pro" });
        p.SetupQuestions.Add(new() { Id = "q3", PageId = "More", Label = "Updates", Property = "UPDATES", Kind = SetupQuestionKind.CheckBox, IsChecked = true, CheckedValue = "yes" });
        p.SetupQuestions.Add(new() { Id = "q4", PageId = "More", Label = "Region", Property = "REGION", Kind = SetupQuestionKind.DropDown, Choices = "Europe\nAsia", DefaultValue = "Asia" });
        p.SetupQuestions.Add(new() { Id = "q5", PageId = "More", Label = "Secret", Property = "SECRET", Kind = SetupQuestionKind.Password });
        Assert.DoesNotContain(ProjectValidator.Validate(p, sample.Paths), d => d.Section == "setup-ui");

        using var db = MsiDatabase.Open(await Build(sample));
        Assert.Empty(MsiChecker.Check(db).Select(x => x.Message));
        string? Value(string name) => db.ReadTable("Property").FirstOrDefault(r => r.Text("Property") == name)?.Text("Value");
        Assert.Equal((null, "std", "yes", "Asia"), (Value("SERVER"), Value("EDITION"), Value("UPDATES"), Value("REGION")));
        Assert.All(["SERVER", "EDITION", "UPDATES", "REGION", "SECRET"], n => Assert.Contains(n, Value("SecureCustomProperties")!.Split(';')));
        Assert.Contains("SECRET", Value("MsiHiddenProperties")!.Split(';'));

        // Steps: Welcome, Features, Server, More (sometimes), Folder, Ready.
        var events = db.ReadTable("ControlEvent").Where(r => r.Text("Dialog_") == "Page3Dlg" && r.Text("Control_") == "Next").OrderBy(r => r.Int("Ordering")).Select(r => $"{r.Text("Event")} {r.Text("Argument")} {r.Text("Condition")}");
        Assert.Equal(["SpawnDialog MissingDlg NOT (SERVER)", "NewDialog Page4Dlg (SERVER) AND (EDITION=\"pro\")", "NewDialog FolderDlg (SERVER) AND (NOT (EDITION=\"pro\"))"], events);
        var back = db.ReadTable("ControlEvent").Where(r => r.Text("Dialog_") == "FolderDlg" && r.Text("Control_") == "Back").Select(r => r.Text("Argument"));
        Assert.Equal(["Page3Dlg", "Page4Dlg"], back.Order());
        Assert.Contains(db.ReadTable("ControlEvent"), r => r.Text("Dialog_") == "ExitDlg" && r.Text("Argument") == "RunAfterSetup");
    }

    [Fact]
    public void Wizard_mistakes_are_reported()
    {
        using var sample = new Sample();
        var p = sample.Project;
        p.Msi.Ui = InstallerUi.Wizard;
        p.SetupPages.Add(new() { Id = "Q", Title = "Q" });
        p.SetupQuestions.Add(new() { Id = "a", PageId = "Q", Label = "A", Property = "server" });
        p.SetupQuestions.Add(new() { Id = "b", PageId = "Q", Label = "B", Property = "MODE", Kind = SetupQuestionKind.DropDown, Choices = "One" });
        for (var i = 0; i < 8; i++) p.SetupQuestions.Add(new() { Id = "c" + i, PageId = "Q", Label = "C", Property = "SAME" });
        p.SetupDesign.LogoPath = sample.Write("logo.png", "x");
        var messages = ProjectValidator.Validate(p, sample.Paths).Where(d => d.Section == "setup-ui").Select(d => d.Message).ToList();
        foreach (var part in new[] { "capitals", "two choices", "more questions than fit", "in SAME", "BMP and JPEG" }) Assert.Contains(messages, m => m.Contains(part));
    }

    [Fact]
    public async Task Scripts_pass_properties_without_touching_powershell_brackets()
    {
        using var sample = new Sample(true);
        sample.Project.CustomActions.Add(new() { Id = "ps", Name = "Script", Kind = CustomActionKind.PowerShell, Target = "[int]$n = $list[0]; [XML]$x = Get-Content \"[INSTALLDIR]a.xml\"" });
        sample.Project.CustomActions.Add(new() { Id = "plain", Name = "Plain", Kind = CustomActionKind.PowerShell, Target = "[int]1" });
        using var db = MsiDatabase.Open(await Build(sample));
        var actions = db.ReadTable("CustomAction").ToDictionary(r => r.Text("Action"), r => r.Text("Target"));
        Assert.EndsWith("#~0~[INSTALLDIR]~1~\"", actions["Script"]);
        Assert.DoesNotContain('\n', actions["Script"]); // Windows Installer would cut the command off there.
        Assert.DoesNotContain("[int]", actions["Script"]);
        Assert.DoesNotContain("[XML]", actions["Script"]);
        Assert.Contains("-EncodedCommand", actions["Plain"]);
    }

    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern uint MsiDoActionW(uint install, string action);
    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern uint MsiGetPropertyW(uint install, string name, char[] value, ref uint length);

    [Fact]
    public async Task Scripts_read_and_set_properties()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        const string script = "$x = Get-MsiProperty 'INPUT'\nSet-MsiProperty RESULT \"$($x.ToUpper()) é [ProductName] [int]\"\nSet-MsiProperty -Name Quiet -Value ('a' * 5000)";
        CustomActionItem Add(string name, string text, CustomActionTiming timing = CustomActionTiming.Immediate)
        {
            var action = new CustomActionItem { Id = name, Name = name, Kind = CustomActionKind.PowerShell, Target = text, Timing = timing, Anchor = "CostFinalize", Sequence = CustomActionSequence.Both };
            p.CustomActions.Add(action);
            return action;
        }
        p.Properties.Add(new() { Id = "i", Name = "INPUT", Value = "héllo 'you' \"there\"" });
        Add("Work", script).HideFromLog = true;
        Add("Fail", "Set-MsiProperty BEFORE 1; throw 'no'");
        Add("Code", "$null = Get-MsiProperty A; exit 3");
        var late = Add("Late", "Set-MsiProperty A 1", CustomActionTiming.Deferred);
        Assert.Contains(ProjectValidator.Validate(p, sample.Paths), d => d.Severity == Severity.Error && d.Message.Contains("While preparing"));
        p.CustomActions.Remove(late);
        var path = await Build(sample);

        using (var db = MsiDatabase.Open(path))
        {
            Assert.Empty(MsiChecker.Check(db).Select(x => x.Message));
            Assert.Single(db.ReadTable("Binary"), r => r.Text("Name") == "OpenPackagerScripts");
            Assert.Contains("RESULT", db.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'SecureCustomProperties'")!.Split(';'));
            Assert.Contains("OpenPackagerScript00", db.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'MsiHiddenProperties'")!.Split(';'));
        }

        // Opening the MSI shows the scripts again, and adding one leaves the others alone.
        var before = Dump(path);
        var copy = Path.Combine(sample.Folder, "copy.msi");
        using (var document = MsiDocument.Open(path))
        {
            Assert.Equal([(CustomActionKind.PowerShell, script)], document.Model.CustomActions.Where(a => a.Name == "Work").Select(a => (a.Kind, a.Target)));
            Assert.DoesNotContain(document.Model.Properties, x => x.Name.StartsWith("OpenPackagerScript"));
            document.Save(copy, CabCompression.MsZip, cancellationToken: Token);
            Assert.Equal(before, Dump(copy));
            document.Model.CustomActions.Insert(0, new() { Id = "new", Name = "Extra", Kind = CustomActionKind.PowerShell, Target = "Set-MsiProperty C 1", Timing = CustomActionTiming.Immediate, Anchor = "CostFinalize" });
            document.Save(copy, CabCompression.MsZip, cancellationToken: Token);
        }
        using (var db = MsiDatabase.Open(copy))
        {
            var targets = db.ReadTable("CustomAction").ToDictionary(r => r.Text("Action"), r => r.Text("Target"));
            Assert.Equal(("Script00", "Script03"), (targets["Work"], targets["Extra"]));
        }

        Assert.SkipWhen(Sample.IsWine, "Wine has no PowerShell.");
        // A package opened without regard for the state of the machine cannot run custom actions.
        Assert.Equal(0u, MsiOpenPackageExW(copy, 0, out var product));
        try
        {
            string Get(string name) { var length = 10000u; var value = new char[length]; Assert.Equal(0u, MsiGetPropertyW(product, name, value, ref length)); return new(value, 0, (int)length); }
            Assert.Equal(0u, MsiDoActionW(product, "Work"));
            Assert.Equal("HÉLLO 'YOU' \"THERE\" é " + p.Product.Name + " [int]", Get("RESULT"));
            Assert.Equal(5000, Get("Quiet").Length);
            Assert.NotEqual(0u, MsiDoActionW(product, "Fail"));
            Assert.Equal("1", Get("BEFORE"));
            Assert.NotEqual(0u, MsiDoActionW(product, "Code"));
        }
        finally { MsiCloseHandle(product); }
    }

    [Fact]
    public async Task Work_done_by_other_means_is_found()
    {
        using var sample = new Sample(true);
        void Command(string name, string text) => sample.Project.CustomActions.Add(new() { Id = name, Name = name, Kind = CustomActionKind.RunCommand, Target = text });
        Command("Drv", "\"[SystemFolder]pnputil.exe\" /add-driver a.inf");
        Command("Task", "schtasks /create /tn A /tr b");
        Command("RunTask", "schtasks.exe /run /tn A");
        Command("Cert", "certutil -f -addstore Root a.cer");
        sample.Project.CustomActions.Add(new() { Id = "Ps", Name = "Ps", Kind = CustomActionKind.PowerShell, Target = "Register-ScheduledTask -TaskName B" });
        var path = await Build(sample);
        using (var db = MsiDatabase.Open(path, MsiOpenMode.Transact))
        {
            db.Execute("CREATE TABLE `Wix4User` (`User` CHAR(72) NOT NULL PRIMARY KEY `User`)");
            db.Execute("INSERT INTO `Wix4User` (`User`) VALUES ('one')");
            db.Execute("CREATE TABLE `AI_ScheduledTasks` (`Id` CHAR(72) NOT NULL PRIMARY KEY `Id`)");
            db.Commit();
        }
        using var document = MsiDocument.Open(path);
        // The empty table and the action that only starts a task do not count. Neither do our own actions for certificates.
        var found = RelatedContent.Find(document.Database, document.Model).Where(r => r.ActionId is null || sample.Project.CustomActions.Any(a => a.Name == r.ActionId));
        Assert.Equal(["accounts:Wix4User", "certificates:Cert", "drivers:Drv", "tasks:Ps", "tasks:Task"], found.Select(r => $"{r.Section}:{r.Table ?? r.ActionId}").Order());
    }

    [Fact]
    public async Task Comparing_two_versions_lists_only_what_changed()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        var old = Path.Combine(sample.Folder, "old.msi");
        File.Move(path, old);
        using (var a = MsiDocument.Open(old)) using (var b = MsiDocument.Open(old)) Assert.Empty(PackageComparer.Compare(a, b));
        var p = sample.Project;
        p.Product.Version = "1.3.0";
        p.Directories.Single(d => d.Id == "INSTALLDIR").Name = "Contoso Notes 1.3";
        sample.Write("data/set0/file0.dat", new string('z', 5000));
        File.Delete(Path.Combine(sample.Folder, "data/set1/file1.dat"));
        p.Registry.Single(r => r.Name == "Count").Value = "5";
        p.Services[0].Start = ServiceStart.Disabled;
        p.Environment.RemoveAt(1);
        p.Properties.Add(new() { Id = "NEW", Name = "NEW", Value = "1" });
        p.Msi.ProductCode = "";
        var now = await Build(sample);
        using var before = MsiDocument.Open(old);
        using var after = MsiDocument.Open(now);
        var changes = PackageComparer.Compare(before, after);
        PackageChange One(string section, ChangeKind kind, string name) => Assert.Single(changes, c => c.Section == section && c.Kind == kind && c.Name.EndsWith(name, StringComparison.Ordinal));
        Assert.Equal(new("Version", "1.2.3", "1.3.0"), One("general", ChangeKind.Changed, "Version").Details[0]);
        Assert.Contains(One("files", ChangeKind.Changed, "file0.dat").Details, d => d is { Name: "Contents", After: "different" });
        One("files", ChangeKind.Removed, "file1.dat");
        // The install folder was renamed, which is not the same as every file being new.
        Assert.DoesNotContain(changes, c => c.Section == "files" && c.Kind == ChangeKind.Added);
        Assert.Equal(new("Value", "-1", "5"), One("registry", ChangeKind.Changed, "Count").Details.Single());
        Assert.Equal("Start", One("services", ChangeKind.Changed, "ContosoNotes").Details.Single().Name);
        One("environment", ChangeKind.Removed, "CONTOSO_HOME");
        One("properties", ChangeKind.Added, "NEW");
        Assert.DoesNotContain("Password", PackageComparer.ToText(changes, old, now));
    }

    [Fact]
    public async Task Firewall_rules_of_wix_packages_are_imported()
    {
        using var sample = new Sample(true);
        sample.Project.FirewallRules.Clear();
        var path = await Build(sample);
        using (var db = MsiDatabase.Open(path, MsiOpenMode.Transact))
        {
            db.Execute("CREATE TABLE `WixFirewallException` (`WixFirewallException` CHAR(72) NOT NULL, `Name` CHAR(255), `RemoteAddresses` CHAR(0), `Port` CHAR(0), `Protocol` SHORT, `Program` CHAR(255), `Attributes` LONG, `Profile` LONG NOT NULL PRIMARY KEY `WixFirewallException`)");
            db.Execute("INSERT INTO `WixFirewallException` (`WixFirewallException`, `Name`, `RemoteAddresses`, `Port`, `Protocol`, `Program`, `Attributes`, `Profile`) VALUES ('a', 'Notes', '*', '22', 6, '[#NotesExe]', 0, 2)");
            db.Commit();
        }
        using var document = MsiDocument.Open(path);
        Assert.DoesNotContain(RelatedContent.Find(document.Database, document.Model), r => r is { Section: "firewall", Table: "WixFirewallException" });
        Assert.Equal("NotesExe", document.Model.FirewallRules.Single(r => r.Id == "a").FileId);
        var project = document.ConvertToProject(Path.Combine(sample.Folder, "imported"), Token);
        var rule = Assert.Single(project.FirewallRules);
        Assert.Equal(("Notes", "NotesExe", "22", "", FirewallProtocol.Tcp, false, true, false), (rule.Name, rule.FileId, rule.Ports, rule.RemoteAddresses, rule.Protocol, rule.OnDomain, rule.OnPrivate, rule.OnPublic));
        Assert.DoesNotContain(ProjectValidator.Validate(project, new(Path.Combine(sample.Folder, "imported"))), d => d.Section == "firewall" && d.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("80, 443,5000-5010", "80,443,5000-5010")]
    [InlineData("", "")]
    [InlineData("0", null)]
    [InlineData("90-80", null)]
    [InlineData("70000", null)]
    [InlineData("http", null)]
    [InlineData("[HTTP_PORT], 90", "[HTTP_PORT],90")]
    [InlineData("[A] & del", null)]
    public void Port_lists_are_checked(string text, string? expected) => Assert.Equal(expected, FirewallPorts.Normalize(text));

    [Fact]
    public async Task Scripts_from_an_opened_msi_can_be_edited()
    {
        using var sample = new Sample(true);
        const string script = "Copy-Item \"[INSTALLDIR]a.xml\" 'C:\\b'\n[int]$n = 1";
        sample.Project.CustomActions.Add(new() { Id = "ps", Name = "Filled", Kind = CustomActionKind.PowerShell, Target = script });
        sample.Project.CustomActions.Add(new() { Id = "plain", Name = "Plain", Kind = CustomActionKind.PowerShell, Target = "[int]1" });
        var path = await Build(sample);
        using var document = MsiDocument.Open(path);
        Assert.Equal([script, "[int]1"], document.Model.CustomActions.Where(a => a.Kind == CustomActionKind.PowerShell).OrderBy(a => a.Name).Select(a => a.Target));
        document.Model.CustomActions.Single(a => a.Name == "Plain").Target = "[int]2";
        var copy = Path.Combine(sample.Folder, "copy.msi");
        document.Save(copy, CabCompression.MsZip, cancellationToken: Token);
        using var again = MsiDocument.Open(copy);
        Assert.Equal([script, "[int]2"], again.Model.CustomActions.Where(a => a.Kind == CustomActionKind.PowerShell).OrderBy(a => a.Name).Select(a => a.Target));
    }

    [Fact]
    public async Task Permissions_for_new_accounts_are_set_after_the_accounts_exist()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        p.Permissions.Add(new() { Id = "own", Target = PermissionTarget.Service, TargetId = "svc" });
        p.Permissions.Add(new() { Id = "file", Target = PermissionTarget.File, TargetId = "NotesExe", KeepInherited = false });
        p.PermissionEntries.Add(new() { Id = "e1", PermissionId = "own", Account = p.Groups[0].Name, Level = PermissionLevel.ReadAndRun });
        p.PermissionEntries.Add(new() { Id = "e2", PermissionId = "file", Account = "[ComputerName]\\" + p.Groups[0].Name, Level = PermissionLevel.Read });
        using var db = MsiDatabase.Open(await Build(sample));
        Assert.Equal("D:PAI(A;;FA;;;SY)(A;;FA;;;BA)", Assert.Single(db.ReadTable("MsiLockPermissionsEx")).Text("SDDLText"));
        var order = db.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        Assert.True(order["group_g1"] < order["perm_file_1"] && order["InstallFiles"] < order["perm_file_1"]);
        Assert.True(order["InstallServices"] < order["perm_own_1"]);
        Assert.Contains("'(A;;FR;;;@)'", db.ReadTable("CustomAction").Single(r => r.Text("Action") == "perm_file_1").Text("Target"));
    }

    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern uint MsiOpenPackageExW(string path, uint options, out uint product);
    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern uint MsiSetPropertyW(uint install, string name, string value);
    [System.Runtime.InteropServices.DllImport("msi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int MsiEvaluateConditionW(uint install, string condition);
    [System.Runtime.InteropServices.DllImport("msi.dll")] private static extern uint MsiCloseHandle(uint handle);

    [Fact]
    public async Task Conditions_agree_with_Windows_Installer()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        Assert.Equal(0u, MsiOpenPackageExW(path, 1, out var product));
        try
        {
            var values = new Dictionary<string, string> { ["A"] = "5", ["B"] = "Hello", ["C"] = "65539", ["D"] = "0", ["E"] = "5.1" };
            foreach (var (name, value) in values) Assert.Equal(0u, MsiSetPropertyW(product, name, value));
            string[] conditions =
            [
                "A", "NOT A", "MISSING", "D", "0", "1", "A = 5", "A = \"5\"", "A <> 5", "A > 4", "A >= 6", "A < 10", "A <= 5", "B = 5", "B <> 5", "B > 5", "MISSING = 5", "MISSING <> 5", "MISSING < 5", "MISSING = \"\"", "E = 5", "E >= 5",
                "B = \"Hello\"", "B = \"hello\"", "B ~= \"hello\"", "B >< \"ell\"", "B >< \"ELL\"", "B ~>< \"ELL\"", "B << \"He\"", "B >> \"lo\"", "B >> \"He\"", "B ~<< \"he\"", "A >< 4", "A >< 2", "C << 1", "C >> 3", "A = B", "A = A",
                "A AND MISSING", "A OR MISSING", "MISSING OR A AND MISSING", "NOT MISSING AND A", "NOT (MISSING AND A)", "A XOR B", "A EQV B", "MISSING IMP A", "A IMP MISSING", "NOT A = 5", "NOT NOT A", "a", "A and not MISSING",
                "A AND", "(A", "A B", "[A]", "A = 'x'", "A = 5 = 5"
            ];
            var differences = new List<string>();
            foreach (var condition in conditions)
            {
                var expected = MsiEvaluateConditionW(product, condition);   // 0 false, 1 true, 2 none, 3 error
                var actual = MsiCondition.Check(condition) is null ? MsiCondition.Parse(condition)!.Evaluate(n => values.GetValueOrDefault(n)) ? 1 : 0 : 3;
                if (expected != actual) differences.Add($"{condition}: Windows {expected}, ours {actual}");
            }
            Assert.Empty(differences);
        }
        finally { _ = MsiCloseHandle(product); }
    }

    [Fact]
    public async Task Permissions_survive_a_round_trip()
    {
        using var sample = new Sample(true);
        var p = sample.Project;
        void Add(PermissionTarget target, string id, bool keep, params (string Account, PermissionLevel Level, bool Deny)[] entries)
        {
            var item = new PermissionItem { Id = "p" + p.Permissions.Count, Target = target, TargetId = id, KeepInherited = keep };
            p.Permissions.Add(item);
            foreach (var e in entries) p.PermissionEntries.Add(new() { Id = $"{item.Id}e{p.PermissionEntries.Count}", PermissionId = item.Id, Account = e.Account, Level = e.Level, Deny = e.Deny });
        }
        Add(PermissionTarget.Folder, p.GetOrAddDirectory("INSTALLDIR\\data").Id, true, ("BU", PermissionLevel.Modify, false));
        Add(PermissionTarget.File, "NotesExe", false, ("CONTOSO\\Editors", PermissionLevel.FullControl, false), ("WD", PermissionLevel.Write, true));
        Add(PermissionTarget.RegistryKey, "r1", true, ("AU", PermissionLevel.Modify, false));
        Add(PermissionTarget.Service, "svc", true, ("IU", PermissionLevel.ReadAndRun, false));
        p.Permissions.Add(new() { Id = "raw", Target = PermissionTarget.File, TargetId = "Readme", CustomSddl = "D:P(A;;GR;;;WD)" });
        Assert.DoesNotContain(ProjectValidator.Validate(p, sample.Paths), d => d.Section == "permissions" && d.Severity == Severity.Error);

        var path = await Build(sample);
        using (var db = MsiDatabase.Open(path))
        {
            Assert.Empty(MsiChecker.Check(db).Select(x => x.Message));
            var text = db.ReadTable("MsiLockPermissionsEx").ToDictionary(r => r.Text("LockObject"), r => r.Text("SDDLText"));
            Assert.Equal("D:PAI(D;;FW;;;WD)(A;;FA;;;<CONTOSO\\Editors>)(A;;FA;;;SY)(A;;FA;;;BA)", text["NotesExe"]);
        }
        var before = Dump(path);
        using var document = MsiDocument.Open(path);
        Assert.Equal(3, document.Model.Permissions.Count); // Those that add to the usual permissions are custom actions.
        Assert.Contains(document.Model.CustomActions, a => a.Name.StartsWith("perm_p0") && a.Target.Contains("SecurityIdentifier 'BU'"));
        Assert.Equal("D:P(A;;GR;;;WD)", Assert.Single(document.Model.Permissions, x => x.CustomSddl.Length > 0).CustomSddl);
        Assert.Equal(5, document.Model.PermissionEntries.Count);
        var copy = Path.Combine(sample.Folder, "copy.msi");
        document.Save(copy, CabCompression.MsZip, cancellationToken: Token);
        Assert.Equal(before, Dump(copy));
    }

    [Fact]
    public async Task Component_codes_are_stable_across_builds()
    {
        using var sample = new Sample(true);
        string[] Codes(string path) { using var db = MsiDatabase.Open(path); return [.. db.ReadTable("Component").Select(r => r.Text("ComponentId")).Order()]; }
        var first = Codes(await Build(sample, "a.msi"));
        sample.Project.Product.Version = "2.0.0";
        Assert.Equal(first, Codes(await Build(sample, "b.msi")));
        Assert.Equal(first.Length, first.Distinct().Count());
    }

    [Fact]
    public async Task Table_edits_are_applied_on_every_build()
    {
        using var sample = new Sample();
        sample.Project.TableEdits.Add(new() { Table = "Property", Keys = new() { ["Property"] = "MANUAL" }, Values = new() { ["Value"] = "yes" } });
        sample.Project.TableEdits.Add(new() { Table = "IniFile", Keys = new() { ["IniFile"] = "ini1" }, Values = new() { ["FileName"] = "a.ini", ["Section"] = "s", ["Key"] = "k", ["Value"] = "v", ["Action"] = "0", ["Component_"] = "c_NotesExe" } });
        sample.Project.TableEdits.Add(new() { Table = "InstallExecuteSequence", Action = TableEditAction.Delete, Keys = new() { ["Action"] = "RegisterUser" } });
        using var db = MsiDatabase.Open(await Build(sample));
        Assert.Equal("yes", db.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'MANUAL'"));
        Assert.Single(db.ReadTable("IniFile"));
        Assert.DoesNotContain(db.ReadTable("InstallExecuteSequence"), r => r.Text("Action") == "RegisterUser");
    }

    [Fact]
    public async Task Opening_and_saving_without_edits_changes_no_rows()
    {
        using var sample = new Sample(true);
        sample.Project.Msi.Ui = InstallerUi.Wizard;
        var path = await Build(sample);
        var before = Dump(path);
        var copy = Path.Combine(sample.Folder, "copy.msi");
        using (var document = MsiDocument.Open(path)) document.Save(copy, CabCompression.MsZip, cancellationToken: Token);
        Assert.Equal(before, Dump(copy));
    }

    [Fact]
    public async Task Editing_an_msi_changes_only_what_was_edited()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        var before = Dump(path).ToHashSet();
        using (var document = MsiDocument.Open(path))
        {
            document.Model.Product.Name = "Renamed";
            document.Model.Registry.First(r => r.Id == "r1").Value = "changed";
            document.Model.Services[0].Start = ServiceStart.Manual;
            document.Save(path, CabCompression.MsZip, cancellationToken: Token);
        }
        var after = Dump(path).ToHashSet();
        Assert.Equal(["MsiServiceConfig", "Property", "Registry", "ServiceInstall"], before.Except(after).Concat(after.Except(before)).Select(l => l.Split('\t')[0]).Where(t => t != "_Validation").Distinct().Order());
    }

    [Fact]
    public async Task Files_can_be_added_replaced_removed_and_extracted()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        var added = sample.Write("new.txt", "brand new");
        var replacement = sample.Write("replacement.exe", "version two");
        using (var document = MsiDocument.Open(path))
        {
            document.Model.Files.First(f => f.Id == "NotesExe").SourcePath = replacement;
            document.Model.Files.Remove(document.Model.Files.First(f => f.Id == "Readme"));
            document.Model.Files.Add(new() { Id = "Added", SourcePath = added, Name = "new.txt", DirectoryId = "INSTALLDIR" });
            document.Save(path, CabCompression.MsZip, cancellationToken: Token);
        }
        using (var document = MsiDocument.Open(path))
        {
            Assert.Equal(["Added", "NotesExe"], document.Model.Files.Select(f => f.Id).Order());
            document.ExtractFiles(f => Path.Combine(sample.Folder, "x", f.Name), Token);
            Assert.Equal("version two", File.ReadAllText(Path.Combine(sample.Folder, "x", "Notes.exe")));
            Assert.Equal("brand new", File.ReadAllText(Path.Combine(sample.Folder, "x", "new.txt")));
            Assert.Empty(MsiChecker.Check(document.Database).Select(p => p.Message));
        }
    }

    [Fact]
    public async Task Table_edits_do_not_lose_files_that_were_just_added()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        using (var document = MsiDocument.Open(path))
        {
            document.Model.Files.Add(new() { Id = "Added", SourcePath = sample.Write("new.txt", "brand new"), Name = "new.txt", DirectoryId = "INSTALLDIR" });
            document.Synchronize();
            document.Database.Insert("Property", document.Database.GetColumns("Property"), [["DIRECT", "1"]]);
            document.Reload();
            document.Save(path, CabCompression.MsZip, cancellationToken: Token);
            Assert.Contains(document.Model.Properties, p => p.Name == "DIRECT");
            document.ExtractFiles(f => f.Id == "Added" ? Path.Combine(sample.Folder, "x.txt") : null, Token);
        }
        Assert.Equal("brand new", File.ReadAllText(Path.Combine(sample.Folder, "x.txt")));
    }

    [Fact]
    public async Task High_compression_makes_a_smaller_package()
    {
        Assert.SkipWhen(Sample.IsWine, "Wine stores the files without compressing them.");
        using var sample = new Sample();
        sample.Write("bin/Notes.exe", string.Concat(Enumerable.Range(0, 200_000).Select(i => $"line {i % 977}\n")));
        sample.Project.Msi.Compression = CabCompression.None;
        var plain = new FileInfo(await Build(sample)).Length;
        sample.Project.Msi.Compression = CabCompression.High;
        var path = await Build(sample);
        Assert.True(new FileInfo(path).Length < plain / 4);
        using var document = MsiDocument.Open(path);
        document.ExtractFiles(f => f.Id == "NotesExe" ? Path.Combine(sample.Folder, "out.exe") : null, Token);
        Assert.Equal(File.ReadAllBytes(Path.Combine(sample.Folder, "bin/Notes.exe")), File.ReadAllBytes(Path.Combine(sample.Folder, "out.exe")));
    }

    [Fact]
    public async Task Transform_reproduces_the_edits_on_the_original()
    {
        Assert.SkipWhen(Sample.IsWine, "Wine does not implement MsiDatabaseGenerateTransform.");
        using var sample = new Sample();
        var path = await Build(sample);
        var original = File.ReadAllBytes(path);
        var mst = Path.Combine(sample.Folder, "custom.mst");
        using (var document = MsiDocument.OpenTransform(path))
        {
            Assert.Throws<BuildException>(() => document.Save(mst, cancellationToken: Token));
            document.Model.Properties.Add(new() { Id = "LICENSEKEY", Name = "LICENSEKEY", Value = "abc" });
            document.Model.Registry.Add(new() { Id = "extra", Key = "Software\\Contoso", Name = "Managed", Type = RegistryValueType.DWord, Value = "1" });
            document.Save(mst, cancellationToken: Token);
        }
        Assert.Equal(original, File.ReadAllBytes(path));
        using (var plain = MsiDocument.Open(path)) Assert.DoesNotContain(plain.Model.Properties, p => p.Name == "LICENSEKEY");
        using (var again = MsiDocument.OpenTransform(path, mst))
        {
            Assert.Equal("abc", again.Model.Properties.Single(p => p.Name == "LICENSEKEY").Value);
            Assert.Equal("1", again.Model.Registry.Single().Value);
            Assert.Empty(MsiChecker.Check(again.Database).Select(p => p.Message));
        }
    }

    [Fact]
    public async Task Items_added_to_an_existing_msi_are_scheduled()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        using var document = MsiDocument.Open(path);
        document.Model.CustomActions.Add(new() { Id = "n", Name = "NewAction", Target = "cmd.exe /c rem", Anchor = "InstallFiles" });
        document.Model.ScheduledTasks.Add(new() { Id = "t", Name = "Job", FileId = "NotesExe" });
        document.Synchronize();
        var order = document.Database.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        Assert.True(order["InstallFiles"] < order["NewAction"] && order["NewAction"] < order["CreateShortcuts"]);
        Assert.Contains("task_t", order.Keys);
        // Undoing the edits removes every trace.
        document.Model.CustomActions.RemoveAt(document.Model.CustomActions.Count - 1);
        document.Model.ScheduledTasks.Clear();
        document.Synchronize();
        Assert.DoesNotContain(document.Database.ReadTable("CustomAction"), r => r.Text("Action") is "NewAction" or "task_t");
    }

    [Fact]
    public async Task Msi_converts_to_a_project_that_builds_again()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        var folder = Directory.CreateDirectory(Path.Combine(sample.Folder, "converted")).FullName;
        PackageProject project;
        using (var document = MsiDocument.Open(path)) project = document.ConvertToProject(folder, Token);
        project.Msi.Compression = CabCompression.MsZip;
        var result = await new MsiBuilder().BuildAsync(project, new PathResolver(folder), new BuildOptions { OutputPath = Path.Combine(folder, "again.msi") }, cancellationToken: Token);
        using var db = MsiDatabase.Open(result.Path);
        using var first = MsiDatabase.Open(path);
        Assert.Equal(first.ReadTable("File").Count, db.ReadTable("File").Count);
        Assert.Equal(first.ReadTable("ServiceInstall").Count, db.ReadTable("ServiceInstall").Count);
        Assert.Empty(MsiChecker.Check(db).Select(p => p.Message));
    }

    internal static List<string> Dump(string path)
    {
        using var db = MsiDatabase.Open(path);
        return [.. db.GetTables().SelectMany(t => db.ReadTable(t).Select(r => t + "\t" + string.Join('\t', r.Values.Select(v => v ?? "<null>")))).Order(StringComparer.Ordinal)];
    }
}
