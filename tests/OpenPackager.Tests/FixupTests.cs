using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

public class FixupTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static Sample NewSample()
    {
        var sample = new Sample();
        var app = sample.Project.Applications[0];
        (app.RunAtLogon, app.ExecutionAlias) = (true, "notes.exe");
        // The program is in a folder below, as after an import from an MSI.
        var folder = sample.Project.GetOrAddDirectory("INSTALLDIR\\VFS\\ProgramFilesX64\\Contoso").Id;
        sample.Project.Files.First(f => f.Id == "NotesExe").DirectoryId = folder;
        sample.Write("bin/helper.dll", "library");
        sample.Project.Files.Add(new() { Id = "Dll", SourcePath = "bin/helper.dll", DirectoryId = sample.Project.GetOrAddDirectory("INSTALLDIR\\lib").Id, Name = "Helper.dll" });
        return sample;
    }

    private static async Task<string> Build(Sample sample, string name = "out.msix") =>
        (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token)).Path;

    private static JsonObject Config(string package, string folder)
    {
        var target = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        MsixArchive.Extract(package, target);
        return JsonNode.Parse(File.ReadAllText(Path.Combine(target, "config.json")))!.AsObject();
    }

    private static AppFixup[] Everything =>
    [
        new() { Id = "f1", Kind = FixupKind.SaveFiles, Files = "*.log; settings.ini", ExceptFiles = "keep.log" },
        new() { Id = "f2", Kind = FixupKind.SaveFiles, Folder = "docs", Files = "*" },
        new() { Id = "f3", Kind = FixupKind.StartFolder, Folder = "docs", Arguments = "/quiet" },
        new() { Id = "f4", Kind = FixupKind.Libraries },
        new() { Id = "f5", Kind = FixupKind.Registry, Key = @"Software\Contoso (2)" },
        new() { Id = "f6", Kind = FixupKind.Registry, Root = RegistryRoot.LocalMachine, Key = @"Software\Contoso", RegistryFix = RegistryFix.Hide },
        new() { Id = "f7", Kind = FixupKind.Registry, Key = "Contoso", RegistryFix = RegistryFix.IgnoreDelete },
        new() { Id = "f8", Kind = FixupKind.Variable, Name = "CONTOSO_HOME", Value = @"C:\Contoso" }
    ];

    [Fact]
    public async Task The_launcher_starts_the_program_with_its_fixups()
    {
        using var sample = NewSample();
        foreach (var fixup in Everything) sample.Project.Fixups.Add(fixup);
        var path = await Build(sample);
        var config = Config(path, sample.Folder);
        var app = config["applications"]![0]!;
        Assert.Equal(("App", @"VFS\ProgramFilesX64\Contoso\Notes.exe", "docs", "/quiet"), ((string)app["id"]!, (string)app["executable"]!, (string)app["workingDirectory"]!, (string)app["arguments"]!));

        // The launcher itself is left alone, the program and everything that it starts are not.
        var processes = config["processes"]!.AsArray().ToDictionary(p => (string)p!["executable"]!, p => p!["fixups"]?.AsArray());
        JsonArray? For(string name) => processes.First(p => Regex.IsMatch(name, $"^(?:{p.Key})$", RegexOptions.ECMAScript)).Value;
        Assert.Null(For("PsfLauncher64"));
        Assert.Equal(4, For("Notes")!.Count);
        Assert.Equal(4, For("Updater")!.Count);
        var paths = For("Notes")!.First(f => (string)f!["dll"]! == "FileRedirectionFixup.dll")!["config"]!["redirectedPaths"]!["packageRelative"]!.AsArray();
        Assert.Equal([(@"VFS\ProgramFilesX64\Contoso", true), (@"VFS\ProgramFilesX64\Contoso", false), ("docs", false)], paths.Select(p => ((string)p!["base"]!, (bool?)p["isExclusion"] == true)));
        var log = (string)paths[1]!["patterns"]![0]!;
        Assert.Matches($"^(?:{log})$", "Today.LOG");
        Assert.Matches($"^(?:{log})$", @"sub\today.log");
        Assert.DoesNotMatch($"^(?:{log})$", "todaylog");

        using var document = MsixDocument.Open(path);
        var text = document.GetManifestText();
        Assert.Equal(3, Regex.Count(text, "Executable=\"PsfLauncher64.exe\"")); // The Start menu, sign-in and the command name.
        Assert.DoesNotContain("Notes.exe\"", text);
        Assert.All((string[])["PsfLauncher64.exe", "PsfRuntime64.dll", "PsfRuntime32.dll", "PsfRunDll32.exe", "FileRedirectionFixup64.dll", "EnvVarFixup32.dll"], n => Assert.Contains(document.Model.Files, f => f.Name == n));
        Assert.DoesNotContain(document.Model.Files, f => f.Name.StartsWith("PsfLauncher32", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_opened_package_shows_its_fixups_and_can_change_them()
    {
        using var sample = NewSample();
        foreach (var fixup in Everything) sample.Project.Fixups.Add(fixup);
        var path = await Build(sample);
        static string Facts(AppFixup f) => $"{f.Kind}|{f.ApplicationId}|{f.Folder}|{f.Files}|{f.ExceptFiles}|{f.Arguments}|{f.Root}|{f.Key}|{f.RegistryFix}|{f.Name}|{f.Value}".ToUpperInvariant();
        using (var document = MsixDocument.Open(path))
        {
            Assert.Null(document.SupportProblem);
            Assert.Equal(Everything.Select(Facts).Order(), document.Model.Fixups.Select(Facts).Order());
            Assert.Equal("Notes.exe", document.Model.Files.First(f => f.Id == document.Model.Applications[0].FileId).Name);

            // Text of the manifest can be applied without losing them.
            document.SetManifestText(document.GetManifestText().Replace("DisplayName=\"Contoso Notes\"", "DisplayName=\"Renamed\""));
            Assert.Equal(8, document.Model.Fixups.Count);
            Assert.Contains("Executable=\"PsfLauncher64.exe\"", document.GetManifestText());

            // What is not touched stays as it was, byte for byte.
            var before = Config(path, sample.Folder).ToJsonString();
            document.Save(path);
            Assert.Equal(before, Config(path, sample.Folder).ToJsonString());

            document.Model.Fixups.First(f => f.Kind == FixupKind.Variable).Value = @"D:\Elsewhere";
            document.Save(path);
            Assert.Contains("Elsewhere", Config(path, sample.Folder).ToJsonString());
            Assert.Single(document.Model.Files, f => f.Name == "config.json");
        }
        using (var document = MsixDocument.Open(path))
        {
            // Without fixups the program starts on its own again, and nothing of them is left.
            document.Model.Fixups.Clear();
            document.Save(path);
            Assert.Contains(@"Executable=""VFS\ProgramFilesX64\Contoso\Notes.exe""", document.GetManifestText());
            Assert.DoesNotContain(document.Model.Files, f => PackageSupport.IsSupportFile(f.Name));

            // And they can be added to a package that has none.
            document.Model.Fixups.Add(new() { Id = "new", Kind = FixupKind.Libraries });
            document.Save(path);
            Assert.Contains("Helper.dll", Config(path, sample.Folder).ToJsonString());
        }
    }

    [Fact]
    public async Task Each_application_gets_its_own()
    {
        using var sample = NewSample();
        sample.Write("bin/Other.exe", "another program");
        sample.Project.Files.Add(new() { Id = "Other", SourcePath = "bin/Other.exe", DirectoryId = "INSTALLDIR", Name = "Other.exe" });
        sample.Project.Applications.Add(new() { Id = "Second", DisplayName = "Other", FileId = "Other" });
        sample.Project.Fixups.Add(new() { Id = "f1", Kind = FixupKind.Variable, ApplicationId = "App", Name = "A", Value = "1" });
        var path = await Build(sample);
        using (var document = MsixDocument.Open(path))
        {
            Assert.Equal("App", Assert.Single(document.Model.Fixups).ApplicationId);
            Assert.Contains("Executable=\"Other.exe\"", document.GetManifestText());
        }
        sample.Project.Fixups.Add(new() { Id = "f2", Kind = FixupKind.Variable, Name = "B", Value = "2" });
        path = await Build(sample);
        using (var document = MsixDocument.Open(path)) Assert.Equal(["App:A", ":B"], document.Model.Fixups.Select(f => $"{f.ApplicationId}:{f.Name}"));
        Assert.Equal(2, Config(path, sample.Folder)["applications"]!.AsArray().Count);
    }

    [Fact]
    public async Task Fixups_that_are_not_known_stay_as_they_are()
    {
        using var sample = NewSample();
        sample.Project.Fixups.Add(new() { Id = "f1", Kind = FixupKind.Libraries });
        var path = await Build(sample);
        var folder = Path.Combine(sample.Folder, "content");
        var files = MsixArchive.Extract(path, folder);
        var config = Path.Combine(folder, "config.json");
        File.WriteAllText(config, File.ReadAllText(config).Replace("\"workingDirectory\"", "\"startScript\": { \"scriptPath\": \"first.ps1\" }, \"workingDirectory\""));
        MsixArchive.Write(path, files, System.Xml.Linq.XDocument.Load(Path.Combine(folder, "AppxManifest.xml")));
        using var document = MsixDocument.Open(path);
        Assert.Contains("startScript", document.SupportProblem);
        Assert.Empty(document.Model.Fixups);
        document.Model.Product.Version = "7.0.0.0";
        document.Save(path);
        Assert.Contains("Executable=\"PsfLauncher64.exe\"", document.GetManifestText());
        Assert.Contains("first.ps1", Config(path, sample.Folder).ToJsonString());
    }

    [Theory]
    [InlineData(".*\\.log", "*.log")]
    [InlineData("^.*\\.[Ll][Oo][Gg]$", "*.log")]
    [InlineData("logs\\\\.*", "logs\\*")]
    [InlineData("a?b", null)]
    [InlineData("(a|b)", null)]
    [InlineData("[0-9]+", null)]
    public void Expressions_become_names(string pattern, string? name) => Assert.Equal(name, PackageSupport.NameOf(pattern), true);

    [Fact]
    public void Problems_and_suggestions()
    {
        using var sample = NewSample();
        sample.Project.Environment.Add(new() { Id = "e", Name = "CONTOSO", Value = "x" });
        sample.Write("bin/s.ini", "[a]");
        sample.Project.Files.Add(new() { Id = "Ini", SourcePath = "bin/s.ini", DirectoryId = sample.Project.Files.First(f => f.Id == "NotesExe").DirectoryId, Name = "settings.ini" });
        var (_, files) = MsixBuilder.Preview(sample.Project, sample.Paths);
        var found = PackageSupport.Suggest(sample.Project, sample.Project.Applications[0], files);
        Assert.Equal([FixupKind.SaveFiles, FixupKind.Libraries, FixupKind.Variable], found.Select(f => f.Kind));
        Assert.Equal("*.ini; *.log", found[0].Files);
        foreach (var fixup in found) sample.Project.Fixups.Add(fixup);
        Assert.Empty(PackageSupport.Suggest(sample.Project, sample.Project.Applications[0], files));

        sample.Project.Fixups.Add(new() { Id = "r", Kind = FixupKind.Registry });
        sample.Project.Fixups.Add(new() { Id = "g", Kind = FixupKind.Libraries, ApplicationId = "Gone" });
        sample.Write("bin/config.json", "{}");
        sample.Project.Files.Add(new() { Id = "C", SourcePath = "bin/config.json", DirectoryId = "INSTALLDIR", Name = "config.json" });
        var problems = ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msix).Where(d => d.Severity == Severity.Error).ToList();
        Assert.Equal(["fixups", "fixups", "files"], problems.Select(p => p.Section));
    }
}
