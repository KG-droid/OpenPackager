using System.Text;
using System.Text.Json;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Popup;
using Xunit;
using Fallback = OpenPackager.Popup.WarningFallback;

namespace OpenPackager.Tests;

public class UserWarningTests
{
    private sealed class FakeComputer : IComputer
    {
        public DateTime Now { get; set; } = new(2026, 3, 2, 14, 0, 0);
        public bool IsBeingSetUp { get; set; }
        public int? ActiveSession { get; set; } = 1;
        public bool Locked, Call, Running = true;
        public Reply Reply = new(Answer.Continue);
        public List<bool> Asked = [];
        public List<string> Lines = [];
        public bool IsLocked(int session) => Locked;
        public bool IsInCall(int session) => Call;
        public bool AnyRunning(IReadOnlyList<string> programs) => Running;
        public Reply Ask(int session, bool canDelay) { Asked.Add(canDelay); return Reply; }
        public void Log(string text) => Lines.Add(text);
    }

    private static readonly WarningSettings Settings = new() { CanDelay = true, WaitForCalls = true };
    private readonly FakeComputer computer = new();
    private Outcome Decide(WarningSettings? settings = null, WarningState? state = null, string product = "{A}") => Decision.Make(settings ?? Settings, state, product, computer);

    [Fact]
    public void Later_waits_until_the_chosen_time_and_then_asks_again()
    {
        var until = computer.Now.AddHours(3);
        computer.Reply = new(Answer.Later, until);
        var first = Decide();
        Assert.False(first.Install);
        Assert.Equal((until, until, computer.Now), (first.RunAgainAt, first.State.NotBefore, first.State.FirstShown));

        // Intune tries again in between.
        computer.Now = computer.Now.AddHours(2);
        var between = Decide(state: first.State);
        Assert.Equal((false, null, 1), (between.Install, between.RunAgainAt, computer.Asked.Count));

        // Another time on the same day is fine, a computer that was off until the next day has to go ahead.
        computer.Now = until;
        computer.Reply = new(Answer.Later, until.AddHours(1));
        var second = Decide(state: first.State);
        Assert.Equal((false, until.AddHours(1)), (second.Install, second.RunAgainAt));
        computer.Now = until.Date.AddDays(1);
        computer.Reply = new(Answer.Later, computer.Now.AddHours(1));
        Assert.True(Decide(state: second.State).Install);
        Assert.Equal([true, true, false], computer.Asked);
    }

    [Fact]
    public void After_the_first_day_it_cannot_be_held_up()
    {
        var state = new WarningState { ProductCode = "{A}", FirstShown = computer.Now.AddDays(-1) };
        computer.Reply = new(Answer.Later, computer.Now.AddHours(1));
        var strict = Settings with { WhenTimeIsUp = Fallback.Stop, WhenLocked = Fallback.Stop };
        Assert.True(Decide(strict, state).Install);
        Assert.Equal([false], computer.Asked);
        computer.Locked = true;
        Assert.True(Decide(strict, state).Install);
        // A new version starts again.
        computer.Locked = false;
        Assert.False(Decide(strict, state, "{B}").Install);
        Assert.Equal([false, true], computer.Asked);
    }

    [Fact]
    public void A_time_beyond_the_limit_does_not_count()
    {
        computer.Reply = new(Answer.Later, computer.Now.Date.AddDays(1));
        Assert.True(Decide().Install);
        // One that has just passed does, a minute from now.
        computer.Reply = new(Answer.Later, computer.Now.AddMinutes(-1));
        Assert.Equal(computer.Now.AddMinutes(1), Decide().RunAgainAt);
        // Nor does any when it cannot be delayed at all.
        computer.Reply = new(Answer.Later, computer.Now.AddHours(1));
        Assert.True(Decide(Settings with { CanDelay = false }).Install);
    }

    [Fact]
    public void Older_projects_keep_what_they_say()
    {
        var old = ProjectSerializer.Deserialize("""{ "Warning": { "Enabled": true, "Message": "[b][ProductName][/b] *stops* your ***calls***. 2 * 3", "DelayDays": 0 } }""").Warning;
        Assert.Equal((false, "[b][ProductName][/b] [i]stops[/i] your [b][i]calls[/i][/b]. 2 * 3"), (old.CanDelay, old.Message));
        Assert.True(ProjectSerializer.DeserializeWarning("""{"Message":"a","DelayDays":3}""")!.CanDelay);
        // Stars mean nothing now.
        var project = new PackageProject { Warning = new() { Message = "**a**", CanDelay = false } };
        var json = ProjectSerializer.Serialize(project);
        Assert.DoesNotContain("DelayDays", json);
        Assert.Equal((false, "**a**"), (ProjectSerializer.Deserialize(json).Warning.CanDelay, ProjectSerializer.Deserialize(json).Warning.Message));
    }

    [Fact]
    public void A_call_holds_the_message_back_for_four_hours_at_most()
    {
        computer.Call = true;
        var first = Decide();
        Assert.Equal((false, computer.Now.AddMinutes(5), null), (first.Install, first.RunAgainAt, first.State.NotBefore));
        Assert.Empty(computer.Asked);
        computer.Now = computer.Now.AddHours(4);
        Assert.True(Decide(state: first.State).Install);
        Assert.Single(computer.Asked);
    }

    [Fact]
    public void Nobody_to_ask()
    {
        var stop = Settings with { WhenNobodyIsSignedIn = Fallback.Stop, WhenLocked = Fallback.Stop, DuringDeviceSetup = Fallback.Stop, WhenTimeIsUp = Fallback.Stop };
        computer.ActiveSession = null;
        Assert.Equal((true, false), (Decide().Install, Decide(stop).Install));
        (computer.ActiveSession, computer.Locked) = (1, true);
        Assert.Equal((true, false), (Decide().Install, Decide(stop).Install));
        (computer.Locked, computer.IsBeingSetUp) = (false, true);
        Assert.Equal((true, false), (Decide().Install, Decide(stop).Install));
        Assert.Empty(computer.Asked);
        (computer.IsBeingSetUp, computer.Reply) = (false, new(Answer.TimeIsUp));
        Assert.Equal((true, false), (Decide().Install, Decide(stop).Install));
        // A message that cannot be shown is no reason to stay behind.
        computer.Reply = new(Answer.Failed);
        Assert.True(Decide(stop).Install);
    }

    [Fact]
    public void Only_when_a_program_is_running()
    {
        computer.Running = false;
        Assert.True(Decide(Settings with { Programs = "teams.exe", OnlyWhenRunning = true }).Install);
        Assert.Empty(computer.Asked);
        Decide(Settings with { Programs = "teams.exe" });
        Decide(Settings with { OnlyWhenRunning = true });
        Assert.Equal(2, computer.Asked.Count);
        Assert.Equal(["teams", "OUTLOOK"], WarningSettings.Split("teams.exe; OUTLOOK ;Teams.EXE;"));
    }

    [Fact]
    public void The_command_line_is_found_again()
    {
        var data = string.Concat(new[] { "SERVER", "proxy \"one\"", "MODE", "standard", "TARGETDIR", "C:\\", "ACTION", "INSTALL", "UpgradeCode", "{U}", "FOUND", "1", "ProductName", "Contoso" }.Select(t => t + "\0"));
        var installation = Installation.Read(new MemoryStream(Encoding.Unicode.GetBytes(data)));
        Assert.Equal(("{U}", "Contoso"), (installation.Key, installation.ProductName));
        var line = installation.CommandLine(new Dictionary<string, string> { ["MODE"] = "standard", ["SERVER"] = "" }, new HashSet<string> { "FOUND", "TARGETDIR" });
        Assert.Equal("SERVER=\"proxy \"\"one\"\"\"", Installation.Argument("SERVER", Assert.Single(line).Value));
    }

    private static async Task<string> Build(Sample sample) =>
        (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msi") }, cancellationToken: TestContext.Current.CancellationToken)).Path;

    [Fact]
    public async Task The_warning_goes_into_the_MSI_and_comes_back()
    {
        using var sample = new Sample(true);
        var warning = sample.Project.Warning;
        (warning.Enabled, warning.Message, warning.Minutes, warning.Programs, warning.WhenLocked) = (true, "[b][ProductName][/b] \"now\"\nor later?", 20, "teams.exe", Core.Models.WarningFallback.Stop);
        warning.LogoPath = sample.Write("logo.png", "a picture");
        var path = await Build(sample);
        Assert.InRange(new FileInfo(path).Length, 5_000_000, Sample.IsWine ? 40_000_000 : 20_000_000);

        using var document = MsiDocument.Open(path);
        var read = document.Model.Warning;
        Assert.Equal((true, warning.Message, 20, "teams.exe", Core.Models.WarningFallback.Stop, true, ""), (read.Enabled, read.Message, read.Minutes, read.Programs, read.WhenLocked, read.LogoInPackage, read.LogoPath));
        Assert.DoesNotContain(document.Model.CustomActions, a => a.Name.StartsWith("OpenPackager"));
        Assert.DoesNotContain(document.Model.Properties, a => a.Name.StartsWith("OpenPackager"));
        var order = document.Database.ReadTable("InstallExecuteSequence").OrderBy(r => r.Int("Sequence")).Select(r => r.Text("Action")).ToList();
        Assert.Equal(order.IndexOf("LaunchConditions") + 1, order.IndexOf("OpenPackagerWarning"));

        // The popup reads the same names, or a setting would silently do nothing.
        var stored = document.Database.ReadTable("Property").Single(r => r.Text("Property") == "OpenPackagerWarning").Text("Value");
        var popup = JsonSerializer.Deserialize(stored, OpenPackager.Popup.Json.Default.WarningSettings)!;
        Assert.Equal((warning.Message, 20, true, Fallback.Stop, true), (popup.Message, popup.Minutes, popup.CanDelay, popup.WhenLocked, popup.WaitForCalls));
        using var json = JsonDocument.Parse(stored);
        Assert.Equal(typeof(WarningSettings).GetProperties().Select(p => p.Name).Where(n => n is not (nameof(WarningSettings.ProgramNames) or nameof(WarningSettings.AlsoCloses) or "EqualityContract")).Order(), json.RootElement.EnumerateObject().Select(p => p.Name).Order());

        var project = document.ConvertToProject(Path.Combine(sample.Folder, "imported"), TestContext.Current.CancellationToken);
        Assert.Equal("a picture", File.ReadAllText(Path.Combine(sample.Folder, "imported", project.Warning.LogoPath)));
        Assert.True(project.Warning is { Enabled: true, LogoInPackage: false });
    }

    [Fact]
    public async Task An_existing_MSI_gets_a_warning_and_loses_it_again()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        int Rows(string file, string table) { using var db = MsiDatabase.Open(file, MsiOpenMode.ReadOnly); return db.ReadTable(table).Count(r => r.Text(table == "Binary" ? "Name" : "Action").StartsWith("OpenPackagerWarning")); }
        var with = Path.Combine(sample.Folder, "with.msi");
        using (var document = MsiDocument.Open(path)) { document.Model.Warning.Enabled = true; document.Save(with, null, TestContext.Current.CancellationToken); }
        Assert.Equal((2, 1, 1), (Rows(with, "Binary"), Rows(with, "CustomAction"), Rows(with, "InstallExecuteSequence")));
        var without = Path.Combine(sample.Folder, "without.msi");
        using (var document = MsiDocument.Open(with)) { document.Model.Warning.Enabled = false; document.Save(without, null, TestContext.Current.CancellationToken); }
        Assert.Equal((0, 0, 0), (Rows(without, "Binary"), Rows(without, "CustomAction"), Rows(without, "InstallExecuteSequence")));
    }

    [Fact]
    public async Task The_administrator_decides_the_look()
    {
        using var sample = new Sample();
        var (folder, shared) = (CompanySettings.Folder, CompanySettings.SharedPath);
        (CompanySettings.Folder, CompanySettings.SharedPath) = (Path.Combine(sample.Folder, "me"), Path.Combine(sample.Folder, "app", "company.json"));
        try
        {
            new CompanySettings { Accent = "#007A5A" }.WithLogo(sample.Write("company.PNG", "company picture")).Save(CompanySettings.SharedPath);
            sample.Project.Warning = new() { Enabled = true, Accent = "wrong", LogoPath = "gone.png" };
            Assert.DoesNotContain(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Section == "warning");
            using (var document = MsiDocument.Open(await Build(sample)))
            {
                Assert.Equal(("#007A5A", true), (document.Model.Warning.Accent, document.Model.Warning.LogoInPackage));
                var logo = Path.Combine(sample.Folder, "out.png");
                document.Database.ExtractStream("SELECT `Data` FROM `Binary` WHERE `Name` = ?", logo, "OpenPackagerWarningLogo");
                Assert.Equal("company picture", File.ReadAllText(logo));
            }
            Assert.Equal(("wrong", "gone.png"), (sample.Project.Warning.Accent, sample.Project.Warning.LogoPath));

            // Only what the file has is fixed.
            File.WriteAllText(CompanySettings.SharedPath, """{ "accent": "#112233", "Logo": null }""");
            Assert.True(CompanySettings.Shared is { HasAccent: true, HasLogo: false });
            // A damaged file must not quietly give everyone their own way.
            foreach (var damaged in (string[])["{", """{ "Accent": "greenish" }""", """{ "Logo": "AAAA", "LogoType": "..\\x.exe" }"""])
            {
                File.WriteAllText(CompanySettings.SharedPath, damaged);
                Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d is { Section: "warning", Severity: Severity.Error } && d.Message.Contains("company.json"));
            }
        }
        finally { (CompanySettings.Folder, CompanySettings.SharedPath) = (folder, shared); }
    }

    [Fact]
    public void Mistakes_are_found()
    {
        using var sample = new Sample();
        sample.Project.Warning = new() { Enabled = true, Message = " ", Minutes = 90, Accent = "red-ish", Programs = @"C:\teams.exe" };
        var fields = ProjectValidator.Validate(sample.Project, sample.Paths).Where(d => d.Section == "warning" && d.Severity == Severity.Error).Select(d => d.Field);
        Assert.Equal(["Colour", "Minutes to answer", "Programs", "Text"], fields.Order(StringComparer.Ordinal));
    }
}
