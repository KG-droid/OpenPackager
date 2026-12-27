using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

/// <summary>Advanced Installer's launcher keeps its settings in the registry of the package, and scripts in config.json.</summary>
public class LauncherStubTests
{
    private const string Key = @"Software\Caphyon\Advanced Installer\";

    private static PackageProject Project(params (string Key, string Name, string Value)[] values)
    {
        var project = new PackageProject();
        project.Applications.Add(new() { Id = "App" });
        project.Applications.Add(new() { Id = "Other" });
        foreach (var (key, name, value) in values) project.Registry.Add(new() { Id = key + name, Root = RegistryRoot.LocalMachine, Key = key, Name = name, Value = value });
        return project;
    }

    private static string[] Read(PackageProject project, string stub = @"AI_STUBS\AiStubX64.exe", string? config = null) =>
        [.. LauncherStub.Read(project, "App", stub, config, p => p.StartsWith(@"VFS\ProgramFilesX64")).Select(s => $"{s.Label}: {s.Value}")];

    [Theory]
    [InlineData(@"AI_STUBS\AiStub.exe", true)]
    [InlineData(@"AI_STUBS/AiStubX86Elevated.exe", true)]
    [InlineData(@"AiStub.exe", false)]
    [InlineData(@"AI_STUBS\Notes.exe", false)]
    public void Knows_the_launcher(string path, bool stub) => Assert.Equal(stub, LauncherStub.IsStub(path));

    [Fact]
    public void Shows_what_it_starts()
    {
        var project = Project((Key + "App", "Path", @"[{AppVPackageRoot}]\Old.exe"), (Key + "App", "PathAI", @"[{ProgramFilesX64}]\Contoso\Notes.exe"), (Key + "App", "Args", "/quiet"),
            (Key + "App", "WorkingDirectory", @"[{AppVPackageRoot}]\"), (Key + "app", "WorkingDirectoryAI", @"[{AppVPackageRoot}]\"), (Key + @"App\Env", "HOME", "x"), (Key + "Other", "Path", "not mine"), (Key + "Common", "Flag", "1"), (@"Software\Contoso", "Path", "no"));
        Assert.Equal([@"Starts: VFS\ProgramFilesX64\Contoso\Notes.exe", "Arguments: /quiet", "Start folder: The package folder", "Rights: Starts the program as administrator", "Other settings: Path = [{AppVPackageRoot}]\\Old.exe\nEnv\\HOME = x\nCommon\\Flag = 1"], Read(project, @"AI_STUBS\AiStubElevated.exe"));
        Assert.Empty(Read(project, "Notes.exe"));
        Assert.Equal([@"Starts: [{Fonts}]\a.exe"], Read(Project((Key + "App", "Path", @"[{Fonts}]\a.exe"))));
    }

    /// <summary>The values and the config.json of a package that Advanced Installer 24.3 made.</summary>
    [Fact]
    public void Reads_what_a_current_version_writes()
    {
        const string package = Key + "Package_Test.App", app = Key + "App";
        var project = Project((package, "AppDataFolder", ""), (package, "APPDIR", ""), (package, "DisplayName", "TestApp"), (package, "PackageVersion", "1.0.0.0"), (package, "SHORTCUTDIR", @"ProgramMenuFolder\TestApp"), (package, "ShowNotification", "false"), (package, "UiLevel", "0"),
            (app, "Args", ""), (app, "Package", "Package_Test.App"), (app, "Path", @"[{AppVPackageRoot}]\Desk.exe"), (app, "PathAi", @"[{AppVPackageRoot}]\Desk.exe"), (app, "RunMode", "1"), (app, "WorkingDirectoryAi", ""), (app, "WorkingDirectorySys", ""), (app, "WorkingDirectoryUwp", ""));
        const string config = """{ "processes": [ { "executable": ".*", "fixups": [ { "dll": "FileRedirectionFixup", "config": { "redirectedPaths": { "packageRelative": [ { "base": "", "redirectTargetBase": "C:\\ProgramData\\TestApp", "patterns": [ "Example.log" ] } ] } } } ] } ] }""";
        Assert.Equal(["Starts: Desk.exe", @"Fixups: Saves Example.log in C:\ProgramData\TestApp", "Other settings: RunMode = 1\nSHORTCUTDIR = ProgramMenuFolder\\TestApp\nShowNotification = false\nUiLevel = 0"], Read(project, config: config));
    }

    [Fact]
    public void Shows_scripts_and_fixups()
    {
        const string config = """{ "applications": [ { "id": "App", "executable": "VFS/Notes.exe", "startScript": { "scriptPath": "first.ps1", "scriptArguments": "-A", "runOnce": true, "waitForScriptToFinish": "true" }, "endScript": { "scriptPath": "last.ps1" } }, { "id": "Other", "startScript": { "scriptPath": "no.ps1" } } ], "processes": [ { "executable": ".*", "fixups": [ { "dll": "FileRedirectionFixup64.dll" } ] } ] }""";
        Assert.Equal([@"Starts: VFS\Notes.exe", "Script before the program: first.ps1 -A, only the first time, and the program waits for it", "Script after the program: last.ps1", "Fixups: FileRedirectionFixup64.dll"], Read(Project(), config: config));
        Assert.Equal(["Scripts and fixups: The config.json of the package cannot be read"], Read(Project(), config: "{"));
        Assert.Empty(Read(Project(), config: """{ "applications": 5, "processes": [ 1 ] }"""));
    }

    [Fact]
    public async Task An_opened_package_shows_them()
    {
        using var sample = new Sample();
        Assert.SkipWhen(Sample.IsWine, "Wine does not implement private registry hives.");
        var project = sample.Project;
        project.Files.First(f => f.Id == "NotesExe").Name = "AiStubX64.exe";
        project.Files.First(f => f.Id == "NotesExe").DirectoryId = project.GetOrAddDirectory(@"INSTALLDIR\AI_STUBS").Id;
        var id = project.Applications[0].Id;
        project.Registry.Add(new() { Id = "stub", Root = RegistryRoot.LocalMachine, Key = Key + id, Name = "Args", Value = "/quiet" });
        var path = (await new MsixBuilder().BuildAsync(project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "stub.msix") }, cancellationToken: TestContext.Current.CancellationToken)).Path;
        using var document = MsixDocument.Open(path);
        var application = document.Model.Applications.First(a => a.Id == id);
        Assert.True(document.HasLauncher(application));
        Assert.Equal(["Arguments: /quiet"], document.GetLauncherSettings(application).Select(s => $"{s.Label}: {s.Value}"));
    }

    [Fact]
    public void A_real_package_keeps_everything_else_when_it_is_edited()
    {
        var path = Environment.GetEnvironmentVariable("OPENPACKAGER_SAMPLE_MSIX");
        Assert.SkipUnless(File.Exists(path), "Set OPENPACKAGER_SAMPLE_MSIX to a package.");
        using var sample = new Sample();
        var target = Path.Combine(sample.Folder, "edited.msix");
        using (var document = MsixDocument.Open(path!))
        {
            document.Model.Applications[0].Description = "Edited";
            document.Save(target, cancellationToken: TestContext.Current.CancellationToken);
        }
        Dictionary<string, string> Hashes(string package) => MsixArchive.Extract(package, Path.Combine(sample.Folder, Guid.NewGuid().ToString("N"))).ToDictionary(p => p.PackagePath, p => PackageComparer.HashFile(p.SourcePath));
        Assert.Equal(Hashes(path!).OrderBy(p => p.Key, StringComparer.Ordinal), Hashes(target).OrderBy(p => p.Key, StringComparer.Ordinal));
        if (Environment.GetEnvironmentVariable("TO") is { Length: > 0 } to) File.Copy(target, to, true);
    }
}
