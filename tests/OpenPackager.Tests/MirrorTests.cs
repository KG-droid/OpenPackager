using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using Xunit;

namespace OpenPackager.Tests;

public sealed class MirrorTests
{
    [Fact]
    public async Task Mirrored_directory_brings_its_whole_structure()
    {
        using var sample = new Sample();
        foreach (var file in new[] { "app.exe", "de/texts/a.txt", "logs/skip.pdb" }) sample.Write("mirror/" + file, file);
        foreach (var folder in new[] { "empty/inner", "cache/old" }) Directory.CreateDirectory(Path.Combine(sample.Folder, "mirror", folder));
        var mirror = new FolderSource { Id = "m", SourceFolder = "mirror", DirectoryId = "INSTALLDIR", Exclude = "**/*.pdb;cache/**" };
        sample.Project.FolderSources.Add(mirror);
        Assert.Equal(["empty/inner"], ProjectResolver.EnumerateEmptyFolders(mirror, Path.Combine(sample.Folder, "mirror")));

        var project = ProjectResolver.Resolve(sample.Project, sample.Paths);
        var inner = Assert.Single(project.Directories, d => d.CreateIfEmpty);
        Assert.EndsWith(@"\empty\inner", project.GetDisplayPath(inner.Id));
        Assert.Contains(project.Files, f => f.Name == "a.txt" && project.GetDisplayPath(f.DirectoryId).EndsWith(@"\de\texts"));
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d.Message.Contains(@"empty folder, empty\inner") && d.Formats == PackageFormats.Msix);

        var result = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { Sign = false }, null, TestContext.Current.CancellationToken);
        using var database = MsiDatabase.Open(result.Path);
        Assert.Single(database.ReadTable("CreateFolder"));
        Assert.Empty(MsiChecker.Check(database));
    }

    [Fact]
    public void Changes_are_reported_until_they_are_accepted()
    {
        using var sample = new Sample();
        MirrorHistory.Folder = Path.Combine(sample.Folder, "history");
        var project = Path.Combine(sample.Folder, "test.opkg");
        foreach (var file in new[] { "app.exe", "sub/old.dll", "same.txt" }) sample.Write("mirror/" + file, file);
        var mirror = new FolderSource { Id = "m", SourceFolder = "mirror", DirectoryId = "INSTALLDIR" };
        sample.Project.FolderSources.Add(mirror);
        sample.Project.Shortcuts.Add(new() { Id = "s", Name = "Old", DirectoryId = "INSTALLDIR", TargetFileId = ProjectResolver.FolderFileId(mirror, "sub/old.dll") });
        IReadOnlyList<MirrorReport> Check(MirrorHistory history) => history.Check(sample.Project.FolderSources, sample.Paths);
        bool ShortcutIsBroken() => ProjectValidator.Validate(sample.Project, sample.Paths).Any(d => d.ItemId == "s" && d.Severity == Severity.Error);

        Assert.Empty(Check(MirrorHistory.Load(project))); // Seen for the first time.
        Assert.False(ShortcutIsBroken());
        sample.Write("mirror/app.exe", "a newer version");
        sample.Write("mirror/new/one.txt", "1");
        Directory.Delete(Path.Combine(sample.Folder, "mirror", "sub"), true);
        Directory.CreateDirectory(Path.Combine(sample.Folder, "mirror", "bare"));

        var history = MirrorHistory.Load(project);
        var report = Assert.Single(Check(history));
        Assert.Equal("mirror: 2 new, 1 changed, 1 removed since last time", report.Summary);
        Assert.Equal([@"new: bare\", @"new: new\one.txt", "changed: app.exe", @"removed: sub\old.dll"], report.Changes.Select(c => c.ToString()));
        Assert.True(ShortcutIsBroken());
        Assert.Single(Check(MirrorHistory.Load(project))); // Looking is not accepting.

        // What appears after the report is still reported afterwards.
        sample.Write("mirror/late.txt", "late");
        history.Accept([report]);
        Assert.Equal(["new: late.txt"], Check(MirrorHistory.Load(project)).Single().Changes.Select(c => c.ToString()));

        // Other patterns or a missing directory are not changes on the disk.
        mirror.Exclude = "**/*.txt";
        Assert.Empty(Check(MirrorHistory.Load(project)));
        Directory.Move(Path.Combine(sample.Folder, "mirror"), Path.Combine(sample.Folder, "away"));
        Assert.Empty(Check(MirrorHistory.Load(project)));
    }

    [Fact]
    public void Unreadable_history_starts_again()
    {
        using var sample = new Sample();
        MirrorHistory.Folder = Path.Combine(sample.Folder, "history");
        var project = Path.Combine(sample.Folder, "test.opkg");
        sample.Write("mirror/a.txt", "a");
        FolderSource[] mirrors = [new() { Id = "m", SourceFolder = "mirror", DirectoryId = "INSTALLDIR" }];
        MirrorHistory.Load(project).Check(mirrors, sample.Paths);
        var file = Assert.Single(Directory.GetFiles(MirrorHistory.Folder));
        File.WriteAllText(file, "{ not json");
        Assert.Empty(MirrorHistory.Load(project).Check(mirrors, sample.Paths));
        Assert.StartsWith("{\"m\"", File.ReadAllText(file));
    }
}
