using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

/// <summary>Advanced Installer gives its application folder no place in the Directory table. A custom action sets it.</summary>
public class SetFolderTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, params (string Name, string Target, string Condition)[] actions)
    {
        var project = sample.Project;
        var install = project.Directories.Single(d => d.Id == PackageProject.InstallDirId);
        (install.Id, install.ParentId, install.Name) = ("APPDIR", DirectoryExtensions.Root, "APPDIR");
        foreach (var d in project.Directories.Where(d => d.ParentId == PackageProject.InstallDirId)) d.ParentId = "APPDIR";
        foreach (var f in project.Files.Where(f => f.DirectoryId == PackageProject.InstallDirId)) f.DirectoryId = "APPDIR";
        foreach (var (name, target, condition) in actions)
            project.CustomActions.Add(new() { Id = name, Name = name, Kind = CustomActionKind.SetProperty, Source = "APPDIR", Target = target, Condition = condition, Timing = CustomActionTiming.Immediate, Sequence = CustomActionSequence.Both, Position = ActionPosition.Before, Anchor = "CostFinalize" });
        project.Formats = PackageFormats.Msi;
        return (await new MsiBuilder().BuildAsync(project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "ai.msi"), Validate = false }, cancellationToken: Token)).Path;
    }

    [Fact]
    public async Task The_real_folder_is_shown_and_imported()
    {
        using var sample = new Sample();
        var path = await Build(sample, ("SET_APPDIR", @"[ProgramFiles64Folder][Manufacturer]\[ProductName]", "APPDIR=\"\""));
        using var document = MsiDocument.Open(path);
        var model = document.Model;
        Assert.Equal(@"Program Files\Contoso Ltd\Contoso Notes", model.GetDisplayPath("APPDIR"));

        // All at once gives the same as one by one, also when folders are inside each other.
        model.Directories.Add(new() { Id = "below", Name = "Below", ParentId = "APPDIR" });
        model.Directories.Add(new() { Id = "one", Name = "One", ParentId = "two" });
        model.Directories.Add(new() { Id = "two", Name = "Two", ParentId = "one" });
        model.Directories.Add(new() { Id = "in", Name = "In", ParentId = "one" });
        var paths = new FolderPaths(model);
        foreach (var id in model.Directories.Select(d => d.Id).Append("missing").Append("ProgramFilesFolder")) Assert.Equal(model.GetDisplayPath(id), paths.Show(id));
        foreach (var name in (string[])["below", "one", "two", "in"]) model.Directories.Remove(model.Directories.Single(d => d.Id == name));
        Assert.Equal(@"Program Files\Contoso Ltd\Contoso Notes\docs", model.GetDisplayPath(model.Files.Single(f => f.Name.StartsWith("readme")).DirectoryId));
        // The opened package keeps its own way.
        Assert.Equal("TARGETDIR", model.Directories.Single(d => d.Id == "APPDIR").ParentId);

        var notes = new List<string>();
        var project = document.ConvertToProject(Path.Combine(sample.Folder, "project"), Token, notes);
        Assert.Equal(["ProgramFiles64Folder", "Contoso Ltd", "Contoso Notes"], project.GetDirectoryChain(PackageProject.InstallDirId).Select(d => WellKnownFolders.Find(d.Id)?.Id ?? d.Name));
        Assert.DoesNotContain(project.CustomActions, a => a.Name == "SET_APPDIR");
        Assert.Equal(PackageProject.InstallDirId, project.Files.Single(f => f.Name == "Notes.exe").DirectoryId);
        Assert.Equal("", project.GetMsixPath(PackageProject.InstallDirId));
        Assert.True(File.Exists(Path.Combine(sample.Folder, "project", project.Files.Single(f => f.Name == "Notes.exe").SourcePath)));
    }

    /// <summary>InstallShield puts INSTALLDIR in the program's folder with the name ".", and WiX does so with ProgramFiles6432Folder.</summary>
    [Fact]
    public async Task Two_folders_for_one_place_become_one_in_a_project()
    {
        using var sample = new Sample();
        var project = sample.Project;
        var install = project.Directories.Single(d => d.Id == PackageProject.InstallDirId);
        project.Directories.Add(new() { Id = "PF6432", ParentId = "ProgramFiles64Folder", Name = "." });
        project.Directories.Add(new() { Id = "NOTES", ParentId = "PF6432", Name = "Contoso Notes" });
        (install.ParentId, install.Name) = ("NOTES", ".");
        project.Formats = PackageFormats.Msi;
        var path = (await new MsiBuilder().BuildAsync(project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "is.msi"), Validate = false }, cancellationToken: Token)).Path;
        using var document = MsiDocument.Open(path);
        Assert.Equal(@"Program Files\Contoso Notes", document.Model.GetDisplayPath(PackageProject.InstallDirId));
        var converted = document.ConvertToProject(Path.Combine(sample.Folder, "project"), Token);
        Assert.Equal(["ProgramFiles64Folder", PackageProject.InstallDirId], converted.GetDirectoryChain(PackageProject.InstallDirId).Select(d => d.Id));
        Assert.Equal("Contoso Notes", converted.Directories.Single(d => d.Id == PackageProject.InstallDirId).Name);
        Assert.DoesNotContain(converted.Directories, d => d.Id is "PF6432" or "NOTES");
        Assert.Equal(PackageProject.InstallDirId, converted.Files.Single(f => f.Name == "Notes.exe").DirectoryId);
    }

    [Theory]
    [InlineData("[SOMEWHERE]App", "")]
    [InlineData(@"[ProgramFiles64Folder][MISSING]\App", "")]
    [InlineData(@"[ProgramFiles64Folder]App", "VersionNT64 AND PERUSER = 1")]
    public async Task A_folder_that_depends_on_the_computer_is_not_guessed(string target, string condition)
    {
        using var sample = new Sample();
        using var document = MsiDocument.Open(await Build(sample, ("SET_APPDIR", target, condition)));
        Assert.Equal("APPDIR", document.Model.GetDisplayPath("APPDIR"));
    }

    [Fact]
    public async Task Real_packages_show_where_they_install()
    {
        var folder = Environment.GetEnvironmentVariable("OPENPACKAGER_SAMPLE_MSIS");
        Assert.SkipUnless(Directory.Exists(folder), "Set OPENPACKAGER_SAMPLE_MSIS to a folder with packages.");
        var lines = new List<string>();
        foreach (var path in Directory.EnumerateFiles(folder!, "*.msi", SearchOption.AllDirectories))
        {
            try
            {
                using var document = MsiDocument.Open(path);
                foreach (var d in document.Model.Directories) if (document.Model.FindSetPath(d) is { } set) lines.Add($"{Path.GetFileName(path)}|{d.Id}|{d.ParentId}|{set}");
                if (document.Model.Files.Count == 0 || document.Model.Directories.All(d => d.Id != "APPDIR")) continue;
                Assert.DoesNotContain("APPDIR", document.Model.GetDisplayPath("APPDIR"));
                // An edit leaves the folders of the package as they were.
                var before = document.Database.ReadTable("Directory").ToDictionary(r => r.Text("Directory"), r => r.Text("DefaultDir"));
                document.Model.Properties.Add(new() { Id = "OPTEST", Name = "OPTEST", Value = "1" });
                document.Synchronize();
                foreach (var r in document.Database.ReadTable("Directory")) if (before[r.Text("Directory")] != r.Text("DefaultDir")) lines.Add($"CHANGED {Path.GetFileName(path)}|{before[r.Text("Directory")]}|{r.Text("DefaultDir")}");
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { lines.Add($"{Path.GetFileName(path)}|{e.Message}"); }
        }
        if (Environment.GetEnvironmentVariable("TO") is { Length: > 0 } to) File.WriteAllLines(to, lines);
        await Task.CompletedTask;
    }
}
