using System.Runtime.CompilerServices;
using OpenPackager.Assistant;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using Xunit;

namespace OpenPackager.Tests;

public sealed class AssistantTests
{
    private sealed class StandIn(params string[] answers) : ITextModel
    {
        private int next;
        public List<string> Asked { get; } = [];
        public async IAsyncEnumerable<string> WriteAsync(string system, string user, string grammar, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Asked.Add(user);
            await Task.Yield();
            // It arrives in pieces.
            foreach (var part in answers[next++].Chunk(7)) yield return new(part);
        }
    }

    [Fact]
    public void Installed_models_are_found()
    {
        using var sample = new Sample();
        var (folder, installed, included) = (ModelStore.Folder, ModelStore.Installed, ModelStore.Included);
        try
        {
            ModelStore.Folder = Path.Combine(sample.Folder, "own"); ModelStore.Installed = Path.Combine(sample.Folder, "installed"); ModelStore.Included = sample.Folder;
            Directory.CreateDirectory(ModelStore.Folder);
            var model = new LanguageModel("m", "M", "", "https://example.com", 5, "ABCDEF0123456789", 1, "MIT");
            sample.Write("Runtime 1.1.2/noavx/llama.dll", "");
            Assert.False(ModelStore.Has(model));
            // All parts have to be there.
            var first = sample.Write("installed/m-abcdef01-00001-of-00002.gguf", "1");
            Assert.False(ModelStore.Has(model));
            var second = sample.Write("installed/m-abcdef01-00002-of-00002.gguf", "2");
            Assert.True(ModelStore.Has(model));
            Assert.Equal(Path.GetFullPath(first), ModelStore.PathOf(model), true);
            // A new version of the app with other contents does not take it.
            Assert.False(ModelStore.Has(model with { Sha256 = "0123456789ABCDEF" }));
            // Downloads of the first versions keep working.
            File.Delete(second);
            sample.Write("own/m.gguf", "12345");
            Assert.True(ModelStore.Has(model));
            Assert.Equal("m-abcdef01.gguf", Path.GetFileName(ModelStore.PathOf(model)));
        }
        finally { (ModelStore.Folder, ModelStore.Installed, ModelStore.Included) = (folder, installed, included); }
    }

    [Fact]
    public void Shortcuts_follow_the_product_name()
    {
        var plan = new AssistantPlan { Name = "Old", MainProgram = "a.exe", Shortcuts = [new("a.exe", "Old"), new("b.exe", "Tool")] };
        Assert.Equal(["New", "Tool", "New"], plan.With(new() { Name = "New", AddShortcuts = [new("a.exe", "Old", "desktop")] }).Shortcuts.Select(s => s.Name));
    }

    [Fact]
    public async Task Skipped_wishes_are_named()
    {
        using var sample = new Sample();
        var facts = FolderFacts.Read(Folder(sample));
        var model = new StandIn(
            """{"topic":"change","changes":{"name":"Desk","publisher":"Contoso","format":"both","addFileTypes":[{"extension":"dsk","program":"desk.exe"}],"done":true},"unclear":""}""",
            """{"topic":"change","changes":{"installFor":"me","done":true},"unclear":""}""",
            """{"topic":"change","changes":{"format":"msi","removeFileTypes":["dsk"],"done":true},"unclear":""}""");
        var session = new AssistantSession(model, facts);
        session.Begin();
        Assert.DoesNotContain("You also mentioned", await session.SayAsync("Desk by Contoso, both. desk.exe opens .dsk files and needs .NET", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("You also mentioned MSI and .abc and port 4100,", await session.SayAsync("Only an MSI, for me only, with .abc files on port 4100", cancellationToken: TestContext.Current.CancellationToken));
        Assert.DoesNotContain("You also mentioned", await session.SayAsync("An MSI, and it does not open .dsk files", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Shortcuts_only_go_when_the_user_speaks_of_them()
    {
        using var sample = new Sample();
        sample.Write("words/words.exe", "");
        const string Answer = """{"topic":"change","changes":{"name":"Words","removeShortcuts":[{"program":"words.exe","place":"startmenu"}],"done":true},"unclear":""}""";
        var session = new AssistantSession(new StandIn(Answer, Answer), FolderFacts.Read(Path.Combine(sample.Folder, "words")));
        session.Begin();
        await session.SayAsync("It is called Words. MSI only, please.", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Single(session.Plan.Shortcuts);
        await session.SayAsync("I do not need the Start menu entry.", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(session.Plan.Shortcuts);
    }

    [Fact]
    public async Task First_download_makes_its_folder()
    {
        using var sample = new Sample();
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var answer = Task.Run(async () =>
        {
            using var client = await server.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], TestContext.Current.CancellationToken);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello"u8.ToArray(), TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);
        var path = Path.Combine(sample.Folder, "not", "there", "file.bin");
        await ModelStore.FetchAsync($"http://127.0.0.1:{((System.Net.IPEndPoint)server.LocalEndpoint).Port}/", path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("hello"u8)), "File", null, TestContext.Current.CancellationToken);
        await answer;
        Assert.Equal("hello", File.ReadAllText(path));
    }

    private static string Folder(Sample sample)
    {
        var folder = Directory.CreateDirectory(Path.Combine(sample.Folder, "words")).FullName;
        foreach (var file in new[] { "desk.exe", "sync/worker.exe", "createdump.exe", "data.json" }) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!); File.WriteAllText(Path.Combine(folder, file), file); }
        File.WriteAllText(Path.Combine(folder, "sync", "worker.deps.json"), """{"libraries":{"Microsoft.Extensions.Hosting.WindowsServices/10.0.0":{}}}""");
        File.WriteAllText(Path.Combine(folder, "desk.runtimeconfig.json"), """{"runtimeOptions":{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.0"},{"name":"Microsoft.WindowsDesktop.App","version":"10.0.0"}]}}""");
        File.WriteAllText(Path.Combine(folder, "LICENSE.txt"), "Be nice.");
        return folder;
    }

    [Fact]
    public void Facts_come_from_the_files()
    {
        using var sample = new Sample();
        var facts = FolderFacts.Read(Folder(sample));
        Assert.Equal(["desk.exe", "sync/worker.exe"], facts.Programs.Select(p => p.Path));
        Assert.True(facts.Programs[1].LooksLikeService);
        Assert.Equal(["LICENSE.txt"], facts.Licenses);
        Assert.Equal(["WindowsDesktop10"], facts.Needs);
        var plan = AssistantPlan.From(facts);
        Assert.Equal(("desk.exe", "LICENSE.txt", true), (plan.MainProgram, plan.License, plan.Wizard));
        Assert.Equal(["WindowsDesktop10"], plan.Needs);
    }

    [Fact]
    public async Task Conversation_becomes_a_project()
    {
        using var sample = new Sample();
        var facts = FolderFacts.Read(Folder(sample));
        var model = new StandIn(
            // Names a program and a runtime that do not exist, and forgets the publisher later on.
            """{"topic":"change","changes":{"name":"Desk","publisher":"Contoso","version":"1.2","installFor":"everyone","mainProgram":"desk.exe","addShortcuts":[{"program":"desk.exe","name":"Desk","place":"desktop"},{"program":"other.exe","name":"X","place":"desktop"}],"addFileTypes":[{"extension":".DSK","program":"desk.exe"}],"addToPath":true,"wizard":true,"license":"LICENSE.txt","addNeeds":["WindowsDesktop10","Java"]},"unclear":""}""",
            """{"topic":"change","changes":{"publisher":"","format":"both","addServices":[{"program":"sync/worker.exe","name":"Desk Sync","start":"automatic"}],"addFileTypes":[{"extension":"dsk","program":"desk.exe"}],"addFirewall":[{"program":"sync/worker.exe","protocol":"tcp","ports":"8080"}],"addToPath":true,"wizard":true,"license":"LICENSE.txt","addNeeds":["WindowsDesktop10"]},"unclear":""}""",
            "not json",
            """{"topic":"other"}""");
        var session = new AssistantSession(model, facts);
        Assert.Contains("What is the program called?", session.Begin());
        Assert.False(session.IsReady);

        // The code asks about the service, whatever the model thinks.
        Assert.Contains("sync/worker.exe looks like a Windows service", await session.SayAsync("Desk 1.2 by Contoso, it opens .dsk files", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("What is the program called?", model.Asked[0]);
        Assert.Equal([("desk.exe", "startmenu"), ("desk.exe", "desktop")], session.Plan.Shortcuts.Select(s => (s.Program, s.Place)));
        Assert.Equal(["WindowsDesktop10"], session.Plan.Needs);
        Assert.Equal("dsk", session.Plan.FileTypes.Single().Extension);
        var answer = await session.SayAsync("yes, port 8080. both", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("Service: Desk Sync runs sync/worker.exe and starts with Windows", answer);
        Assert.DoesNotContain("I took", answer);
        Assert.DoesNotContain("You also mentioned", answer);
        Assert.Equal("Contoso", session.Plan.Publisher);
        var before = session.Plan;
        Assert.Contains("other words", await session.SayAsync("?", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, session.Plan);
        Assert.Equal(AssistantSession.OffTopic, await session.SayAsync("Write me a poem about the sea.", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(before, session.Plan);

        var project = session.Plan.ToProject(facts);
        Assert.Equal(PackageFormats.Both, project.Formats);
        Assert.Equal(ServiceStart.Automatic, project.Services.Single().Start);
        Assert.Equal("8080", project.FirewallRules.Single().Ports);
        Assert.Equal(".NET 10 Desktop Runtime (x64)", project.Prerequisites.Single().Name);
        Assert.DoesNotContain(ProjectValidator.Validate(project, new PathResolver(sample.Folder)), d => d.Severity == Severity.Error);
        // Every program it points at is in the package.
        var files = ProjectResolver.Resolve(project, new PathResolver(sample.Folder)).Files.Select(f => f.Id).ToHashSet();
        Assert.All(project.Shortcuts.Select(s => s.TargetFileId).Append(project.Services[0].FileId).Append(project.FirewallRules[0].FileId).Append(project.FileAssociations[0].FileId), id => Assert.Contains(id, files));

        session.Undo();
        Assert.Empty(session.Plan.Services);
    }

    [Fact]
    public void Grammar_names_only_real_files()
    {
        using var sample = new Sample();
        var folder = Folder(sample);
        File.WriteAllText(Path.Combine(folder, "it's [a] tool.exe"), "x");
        var grammar = AssistantPlan.Grammar(FolderFacts.Read(folder));
        Assert.Contains("""program ::= "\"desk.exe\"" | "\"it's [a] tool.exe\"" | "\"sync/worker.exe\"" """.Trim(), grammar);
        // Every rule that is used is there.
        var rules = grammar.Split('\n').Select(l => l.Split(" ::= ")).Where(l => l.Length == 2).ToDictionary(l => l[0].Trim(), l => l[1]);
        foreach (var body in rules.Values)
            foreach (System.Text.RegularExpressions.Match word in System.Text.RegularExpressions.Regex.Matches(System.Text.RegularExpressions.Regex.Replace(body, """("(\\.|[^"\\])*"|\[(\\.|[^\]\\])*\])""", " "), "[a-zA-Z]+"))
                Assert.Contains(word.Value, rules.Keys);
    }
}
