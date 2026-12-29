using OpenPackager.Core.Distribution;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

/// <summary>One MSI for everyone or for one person. tests/scope-test.ps1 installs such packages.</summary>
public class ScopeChoiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static Sample Create()
    {
        var sample = new Sample(true);
        (sample.Project.Msi.Scope, sample.Project.Msi.Ui) = (InstallScope.Choice, InstallerUi.Wizard);
        sample.Project.Registry.Add(new() { Id = "Either", Root = RegistryRoot.MachineOrUser, Key = "Software\\Contoso\\Either", KeyAction = "+" });
        sample.Project.FileAssociations.Add(new() { Id = "Doc", Extension = "cnote", FileId = "NotesExe" });
        return sample;
    }

    [Fact]
    public async Task One_package_serves_everyone_or_one_person()
    {
        using var sample = Create();
        var path = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: Token)).Path;
        using var db = MsiDatabase.Open(path);
        var properties = db.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        Assert.Equal("2", properties["ALLUSERS"]);
        Assert.DoesNotContain("MSIINSTALLPERUSER", properties.Keys);
        // Bit 8 would keep Windows from asking for an administrator.
        Assert.Equal(2, Convert.ToInt32(db.GetSummary(SummaryProperty.WordCount)) & 10);

        var conditions = db.ReadTable("Component").ToDictionary(r => r.Text("Component"), r => r.Text("Condition"));
        var registry = db.ReadTable("Registry");
        Assert.All(registry.Where(r => r.Int("Root") == 2), r => Assert.Equal("ALLUSERS=1", conditions[r.Text("Component_")]));
        Assert.All(registry.Where(r => r.Int("Root") == -1), r => Assert.Equal("", conditions[r.Text("Component_")]));
        Assert.Contains(registry, r => r.Int("Root") == -1 && r.Text("Key") == "Software\\Classes\\.cnote");
        // The program itself is in both.
        Assert.Equal("", conditions[db.ReadTable("File").Single(f => f.Text("File") == "NotesExe").Text("Component_")]);
        // A system variable is one of the person's own when it is only for them.
        var paths = db.ReadTable("Environment").Where(e => e.Text("Name").EndsWith("PATH")).Select(e => conditions[e.Text("Component_")]).Order().ToArray();
        Assert.Equal(["ALLUSERS=1", "NOT ALLUSERS=1"], paths);

        var steps = db.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Text("Condition"));
        Assert.Contains("ALLUSERS=1", steps["InstallServices"]);
        Assert.All(steps.Where(s => s.Key.StartsWith("user_") || s.Key.StartsWith("cert_") || s.Key.StartsWith("group_")), s => Assert.Contains("ALLUSERS=1", s.Value));

        var events = db.ReadTable("ControlEvent").Where(e => e.Text("Dialog_") == "ScopeDlg" && e.Text("Control_") == "Next").OrderBy(e => e.Int("Ordering")).Select(e => e.Text("Event") + "=" + e.Text("Argument")).ToList();
        Assert.True(events.IndexOf("DoAction=FindRelatedProducts") > events.IndexOf("[MSIINSTALLPERUSER]=1"));
        Assert.StartsWith("NewDialog", events[^1]);
        var folders = db.ReadTable("CustomAction").Where(a => a.Text("Action").StartsWith("ScopeChoiceFolder")).Select(a => a.Text("Target")).Order().ToArray();
        Assert.Equal([@"[%ProgramW6432]\Contoso Notes\", @"[LocalAppDataFolder]Programs\Contoso Notes\"], folders);
    }

    [Fact]
    public async Task Opening_and_importing_it_keeps_the_choice()
    {
        using var sample = Create();
        sample.Project.Msi.SuggestPerUser = true;
        var path = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: Token)).Path;
        using var document = MsiDocument.Open(path);
        Assert.Equal((InstallScope.Choice, true), (document.Model.Msi.Scope, document.Model.Msi.SuggestPerUser));
        var folder = Path.Combine(sample.Folder, "imported");
        var project = document.ConvertToProject(folder, Token, []);
        Assert.Equal((InstallScope.Choice, true), (project.Msi.Scope, project.Msi.SuggestPerUser));
        Assert.DoesNotContain(project.CustomActions, a => a.Name.StartsWith("ScopeChoice"));
        Assert.DoesNotContain(project.Properties, p => p.Name is "INSTALLFOR" or "MSIINSTALLPERUSER");
        Assert.Empty(project.Searches.Where(s => s.Property.StartsWith("SCOPE")));
        Assert.Single(project.Environment, e => e.Name == "PATH");
        Assert.DoesNotContain(project.Registry, r => r.Name == "InstalledFor");
    }

    [Fact]
    public void Older_projects_get_the_page_and_it_stays_near_the_top()
    {
        var project = PackageProject.CreateNew("A", "B");
        project.SetupPages.Remove(project.SetupPages.Single(p => p.Kind == SetupPageKind.Scope));
        project = ProjectSerializer.Clone(project);
        (project.Msi.Scope, project.Msi.Ui, project.Msi.LicensePath) = (InstallScope.Choice, InstallerUi.Wizard, "x");
        Assert.Equal([SetupPageKind.Welcome, SetupPageKind.Scope, SetupPageKind.License], SetupLayout.Steps(project).Take(3).Select(p => p.Kind));
        project.Msi.Scope = InstallScope.PerMachine;
        Assert.DoesNotContain(SetupLayout.Steps(project), p => p.Kind == SetupPageKind.Scope);
    }

    [Fact]
    public async Task The_check_says_what_one_person_does_not_get_and_when_nobody_is_asked()
    {
        using var sample = Create();
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Message.Contains("services, values under HKEY_LOCAL_MACHINE"));
        Assert.DoesNotContain(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Severity == Severity.Error);
        sample.Project.Msi.Ui = InstallerUi.None;
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Message.StartsWith("Nobody is asked"));

        var path = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: Token)).Path;
        using var document = new Core.ProjectDocument(sample.Project);
        Assert.Contains(" ALLUSERS=1", IntunePackage.Describe(new(path, document), "x").ToString());
    }

    [Fact]
    public async Task Winget_lists_the_package_for_either_choice()
    {
        using var sample = Create();
        var path = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: Token)).Path;
        using var document = MsiDocument.Open(path);
        var folder = WingetManifest.Create(new(path, document), new() { DownloadUrl = "https://example.com/a.msi", License = "MIT", ShortDescription = "Notes" }, Path.Combine(sample.Folder, "winget"));
        var text = File.ReadAllText(Directory.GetFiles(folder, "*.installer.yaml")[0]).Replace("\"", "");
        Assert.Equal(2, text.Split("InstallerSha256").Length - 1);
        Assert.Contains("  Scope: machine\n  InstallerSwitches:\n    Custom: ALLUSERS=1", text.ReplaceLineEndings("\n"));
        Assert.Contains("  Scope: user\n  InstallerSwitches:\n    Custom: ALLUSERS=2 MSIINSTALLPERUSER=1", text.ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(false, "Setup will update it to version")]
    [InlineData(true, "Setup will replace it with version")]
    public async Task The_wizard_says_what_it_updates(bool allowDowngrade, string says)
    {
        using var sample = new Sample();
        sample.Project.Msi.Ui = InstallerUi.Wizard;
        sample.Project.Msi.AllowDowngrade = allowDowngrade;
        var path = Path.Combine(sample.Folder, "notice.msi");
        await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = path }, cancellationToken: TestContext.Current.CancellationToken);
        using (var db = MsiDatabase.Open(path))
        {
            var order = db.ReadTable("InstallUISequence").Where(r => r.Int("Sequence") > 0).OrderBy(r => r.Int("Sequence")).Select(r => r.Text("Action")).ToList();
            string[] wanted = ["FindRelatedProducts", "AppSearch", "SetupNoticeUpdate", "SetupNoticeReplace", "WelcomeDlg"];
            Assert.Equal(wanted, order.Where(wanted.Contains));
            Assert.Contains(says, db.ReadTable("CustomAction").First(r => r.Text("Action") == "SetupNoticeUpdate").Text("Target"));
            Assert.StartsWith("[SetupNotice]", db.ReadTable("Control").First(r => r.Text("Dialog_") == "WelcomeDlg" && r.Text("Control") == "Intro").Text("Text"));
            Assert.Contains(db.ReadTable("Control"), r => r.Text("Dialog_") == "ReadyDlg" && r.Text("Text") == "[SetupNotice]");
        }
        // Making a project of it leaves none of this behind.
        using var document = MsiDocument.Open(path);
        var project = document.ConvertToProject(Path.Combine(sample.Folder, "again"), TestContext.Current.CancellationToken, []);
        Assert.DoesNotContain(project.CustomActions, a => a.Name.StartsWith("SetupNotice"));
        Assert.DoesNotContain(project.Searches, s => s.Property == "SETUPFOUNDVERSION");
    }
}
