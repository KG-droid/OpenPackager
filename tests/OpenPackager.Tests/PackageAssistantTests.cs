using OpenPackager.Assistant;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using Xunit;

namespace OpenPackager.Tests;

/// <summary>Questions about a package and changes to it, with a stand-in for the model.</summary>
public sealed class PackageAssistantTests
{
    private sealed class StandIn(params string[] answers) : ITextModel
    {
        private int next;
        public string Prompt = "", Grammar = "";
        public async IAsyncEnumerable<string> WriteAsync(string system, string user, string grammar, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            (Prompt, Grammar) = (system + "\n" + user, grammar);
            await Task.Yield();
            yield return answers[next++];
        }
    }

    private static PackageProject Desk()
    {
        var p = PackageProject.CreateNew("Desk", "Contoso");
        p.Files.Add(new() { Id = "app", Name = "Desk.exe", DirectoryId = PackageProject.InstallDirId, SourcePath = "Desk.exe" });
        p.Files.Add(new() { Id = "sync", Name = "Sync.exe", DirectoryId = PackageProject.InstallDirId, SourcePath = "Sync.exe" });
        p.Services.Add(new() { Id = "s", Name = "DeskSync", FileId = "sync" });
        p.Shortcuts.Add(new() { Id = "c", Name = "Desk", TargetFileId = "app", DirectoryId = p.GetOrAddDirectory("ProgramMenuFolder").Id });
        p.Registry.Add(new() { Id = "r", Key = @"Software\Contoso", Name = "Server", Value = "old" });
        p.Properties.Add(new() { Id = "x", Name = "DBPASSWORD", Value = "geheim" });
        return p;
    }
    private static PackageFacts Facts(PackageProject p, DocumentKind kind = DocumentKind.Project) => new(p, kind, PackageFacts.ProgramsOf(p, new PathResolver("")));
    private static async Task<(PackageAnswer Answer, PackageProject Project, StandIn Model)> Ask(string text, string answer, DocumentKind kind = DocumentKind.Project)
    {
        var (project, model) = (Desk(), new StandIn(answer));
        return (await new PackageAssistant(model).AskAsync(text, Facts(project, kind), TestContext.Current.CancellationToken), project, model);
    }

    [Fact]
    public async Task Facts_have_what_the_question_is_about_and_no_passwords()
    {
        var (answer, _, model) = await Ask("Which services does it have?", "{\"topic\":\"question\",\"page\":\"services\"}\nOne, DeskSync. It runs C:\\Desk\\Sync.exe with \"-s\".");
        Assert.Equal(new("One, DeskSync. It runs C:\\Desk\\Sync.exe with \"-s\".", "services"), answer);
        Assert.Contains("DeskSync runs", model.Prompt);
        Assert.Contains("It has none of these:", model.Prompt);
        Assert.Contains("DBPASSWORD = (hidden)", model.Prompt);
        Assert.DoesNotContain("geheim", model.Prompt);
    }

    [Fact]
    public void Large_packages_give_short_texts_with_the_right_entries()
    {
        var p = Desk();
        for (var i = 0; i < 20000; i++) p.Files.Add(new() { Id = "f" + i, Name = $"part{i}.dll", DirectoryId = PackageProject.InstallDirId });
        var text = Facts(p).About("What is part12345.dll?");
        Assert.True(text.Length < 3000, text.Length.ToString());
        Assert.Contains("part12345.dll", text);
        Assert.Contains("that are not listed here", text);
    }

    [Fact]
    public async Task Changes_wait_for_a_yes()
    {
        var (answer, project, _) = await Ask("Put Desk.exe on the desktop, remove the service, set Server in Software\\Contoso to srv1, and nobody may uninstall it",
            """{"topic":"change","changes":{"addShortcuts":[{"program":"PROGRAM","name":"","place":"desktop"}],"addRegistry":[{"root":"HKLM","key":"HKLM\\Software\\Contoso","name":"Server","type":"text","value":"srv1"}],"removeServices":["DeskSync"],"disableUninstall":true,"done":true}}""".Replace("PROGRAM", Facts(Desk()).Programs[0].Path.Replace("\\", "\\\\")));
        Assert.Single(project.Services);
        Assert.Contains("Remove the service: DeskSync", answer.Text);
        Assert.Contains("old \u2192 srv1", answer.Text);
        var done = answer.Edit!.Apply(project);
        Assert.Equal(4, done.Count);
        Assert.Empty(project.Services);
        Assert.Equal("srv1", Assert.Single(project.Registry).Value);
        Assert.True(project.Msi.DisableRemove);
        Assert.Equal("DesktopFolder", project.Directories.Single(d => d.Id == project.Shortcuts.Last().DirectoryId).Id);
        // Asked again, there is nothing left to do.
        Assert.Empty(answer.Edit.Apply(project));
    }

    [Fact]
    public async Task What_the_user_did_not_say_is_left_out()
    {
        var (answer, _, _) = await Ask("Open the firewall for Sync.exe on port 8080, and open .desk files",
            """{"topic":"change","changes":{"version":"9.0.0","addFirewall":[{"program":"PROGRAM","protocol":"tcp","ports":"443"}],"removeServices":["DeskSync"],"done":true}}""".Replace("PROGRAM", Facts(Desk()).Programs[1].Path.Replace("\\", "\\\\")));
        Assert.Null(answer.Edit);
        Assert.Contains("port 443", answer.Text);
        Assert.Contains("removing DeskSync", answer.Text);
        Assert.Contains(".desk and port 8080", answer.Text);
    }

    [Theory]
    [InlineData("""{"topic":"other"}""", PackageAssistant.OffTopic)]
    [InlineData("nonsense", "I could not work that out. Please say it in other words.")]
    public async Task Other_answers_are_the_programs_own(string written, string expected) => Assert.Equal(new(expected), (await Ask("How tall is a giraffe?", written)).Answer);

    [Fact]
    public async Task Answers_end_with_a_whole_sentence()
    {
        Assert.Equal("Two files.", (await Ask("What?", "{\"topic\":\"question\",\"page\":\"\"}\nTwo files.\n</think>\nThe tw")).Answer.Text);
        Assert.Equal("Two files:\n\n- a.exe\n- b.dll", (await Ask("What?", "{\"topic\":\"question\",\"page\":\"\"}\nTwo files:\n\n- a.exe\n- b.dll\n\nThere is more to say.")).Answer.Text);
        Assert.EndsWith("word.", (await Ask("What?", "{\"topic\":\"question\",\"page\":\"\"}\n" + string.Concat(Enumerable.Repeat("One word. ", 70)) + "and a half")).Answer.Text);
        Assert.EndsWith("- a value of the package\nThis list may go on. The pages show everything.", (await Ask("What?", "{\"topic\":\"question\",\"page\":\"\"}\nIt has:\n" + string.Concat(Enumerable.Repeat("- a value of the package\n", 40)))).Answer.Text);
    }

    [Fact]
    public async Task No_comes_with_a_warning_when_scripts_can_do_more()
    {
        const string written = "{\"topic\":\"question\",\"page\":\"\"}\nIt has no scheduled tasks.";
        var project = Desk();
        project.CustomActions.Add(new() { Id = "a", Name = "Setup", Kind = CustomActionKind.RunCommand, Target = "setup.cmd" });
        Assert.EndsWith(PackageAssistant.CustomActionsHint, (await new PackageAssistant(new StandIn(written)).AskAsync("Any tasks?", Facts(project, DocumentKind.Msi), TestContext.Current.CancellationToken)).Text);
        Assert.Equal("It has no scheduled tasks.", (await Ask("Any tasks?", written, DocumentKind.Msi)).Answer.Text);
    }

    [Theory]
    [InlineData("add a registry value Site", true)]
    [InlineData("How do I install this silently?", true)]
    [InlineData("How tall is the Eiffel tower?", false)]
    [InlineData("Write a poem about a Windows service", false)]
    public void Packaging_words_leave_no_room_for_a_refusal(string text, bool isAbout) => Assert.Equal(!isAbout, PackageEdit.Grammar(Facts(Desk()), text).Contains("other"));

    [Theory]
    [InlineData("What does this package install?", "\u2022 Windows services: DeskSync runs")]
    [InlineData("what is in it", "\u2022 Files: 2")]
    [InlineData("How do I install it silently?", "msiexec /i")]
    [InlineData("How can I install this silently?", "msiexec /i")]
    public async Task What_the_program_knows_it_says_itself(string text, string expected)
    {
        // Without an answer, the stand-in would fail.
        var answer = await new PackageAssistant(new StandIn()).AskAsync(text, Facts(Desk(), DocumentKind.Msi), TestContext.Current.CancellationToken);
        Assert.Contains(expected, answer.Text);
        Assert.DoesNotContain("geheim", answer.Text);
    }

    [Theory]
    [InlineData("warn people before it installs", "change")]
    [InlineData("Please could you add a desktop shortcut?", "change")]
    [InlineData("people should not be able to uninstall it", "change")]
    [InlineData("Which services does it have?", "question")]
    [InlineData("Should it have a service?", "question change")]
    [InlineData("Wie hei\u00dft das Programm?", "other question change")]
    public void Wishes_and_questions_are_told_apart(string text, string expected)
    {
        var form = PackageEdit.Grammar(Facts(Desk()), text).Split('\n').Single(l => l.StartsWith("root ::="));
        Assert.Equal(expected, string.Join(' ', new[] { "other", "question", "change" }.Where(form.Contains)));
    }

    [Theory]
    [InlineData("change the version to 2.1.0 and the publisher to Contoso", "publisher version")]
    [InlineData("people should not be able to uninstall it", "disableUninstall")]
    [InlineData("add a registry value Site = Berlin under Software\\Contoso", "addRegistry")]
    [InlineData("set SERVER to srv1", "setProperties")]
    [InlineData("open .abc files with Desk.exe and allow port 80", "addFileTypes addFirewall")]
    [InlineData("warn people before it installs", "warnUsers")]
    [InlineData("start Desk.exe when someone signs in", "addShortcuts")]
    public void Only_what_the_words_are_about_is_on_offer(string text, string expected)
    {
        var form = PackageEdit.Grammar(Facts(Desk()), text).Split('\n').Single(l => l.StartsWith("changes ::="));
        Assert.Equal(expected.Split(' '), System.Text.RegularExpressions.Regex.Matches(form, @"\\""(\w+)\\"":").Select(m => m.Groups[1].Value));
    }

    [Theory]
    [InlineData("remove the shortcuts from the start menu", false, true)]
    [InlineData("add a shortcut on the desktop", true, false)]
    [InlineData("remove the Open log shortcut", false, true)]
    [InlineData("delete the Open log shortcut, put one on the desktop", true, true)]
    [InlineData("add one on the desktop and remove the one in the start menu", true, true)]
    [InlineData("Verkn\u00fcpfung vom Desktop entfernen", true, true)]
    public void Adding_and_removing_are_not_mixed_up(string text, bool adds, bool removes)
    {
        var form = PackageEdit.Grammar(Facts(Desk()), text);
        Assert.Equal((adds, removes), (form.Contains("addShortcuts"), form.Contains("removeShortcuts")));
    }

    [Fact]
    public async Task The_form_only_has_what_the_package_can_hold()
    {
        var msi = (await Ask("x", """{"topic":"other"}""")).Model.Grammar;
        var msix = (await Ask("x", """{"topic":"other"}""", DocumentKind.Msix)).Model.Grammar;
        Assert.Contains("removeServices", msi);
        Assert.Contains("disableUninstall", msi);
        Assert.DoesNotContain("removeTasks", msi);
        Assert.DoesNotContain("disableUninstall", msix);
        Assert.DoesNotContain("addShortcuts", msix);
        Assert.Contains("addFirewall", msix);
    }

    [Fact]
    public void Every_change_makes_a_package_that_builds()
    {
        using var sample = new Sample();
        var p = sample.Project;
        var facts = Facts(p);
        var program = facts.Programs[0].Path;
        const string said = "tcp 8080 .desk SITE abc PATH Software\\Contoso Port 5 MYPROP hello 3.1.0";
        var edit = new PackageEdit(new()
        {
            Name = "New name", Version = "3.1.0", Description = "Text", AddShortcuts = [new(program, "On desk", "desktop"), new(program, "", "startup")], AddFileTypes = [new("desk", program)], AddFirewall = [new(program, "tcp", "8080")],
            AddEnvironment = [new("SITE", "abc")], AddToPath = true, AddRegistry = [new("HKLM", "Software\\Contoso", "Port", "number", "5")], SetProperties = [new("MYPROP", "hello")], DisableRepair = true, HideFromList = true
        }, facts, said);
        Assert.Empty(edit.LeftOut);
        Assert.Equal(13, edit.Apply(p).Count);
        Assert.DoesNotContain(ProjectValidator.Validate(p, sample.Paths), d => d.Severity == Severity.Error);
    }
}
