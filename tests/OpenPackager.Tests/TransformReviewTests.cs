using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

public class TransformReviewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, string name, string version, Action<PackageProject>? edit = null)
    {
        var p = sample.Project;
        p.Product.Version = version;
        edit?.Invoke(p);
        var path = Path.Combine(sample.Folder, name);
        await new MsiBuilder().BuildAsync(p, sample.Paths, new BuildOptions { OutputPath = path }, cancellationToken: Token);
        return path;
    }

    private static string Customize(Sample sample, string msi, Action<MsiDocument> edit)
    {
        var path = Path.Combine(sample.Folder, "customized", "customized.msi");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var document = MsiDocument.Open(msi);
        edit(document);
        document.Save(path, cancellationToken: Token);
        return path;
    }

    private static ReviewItem Find(TransformReview review, string title) => review.Items.FirstOrDefault(i => !i.IsDetail && i.Title.Contains(title, StringComparison.Ordinal)) ?? throw new Xunit.Sdk.XunitException($"'{title}' is not in:\n" + string.Join("\n", review.Items.Select(i => $"{i.Status} {i.Kind} {i.Section}: {i.Title}")));

    private static (ReviewResult Result, MsiDatabase Database) Save(Sample sample, TransformReview review)
    {
        var path = Path.Combine(sample.Folder, "result.msi");
        var result = review.SaveCustomized(path, sample.Folder);
        var database = MsiDatabase.Open(path);
        Assert.Empty(MsiChecker.Check(database).Select(p => p.Message));
        return (result, database);
    }

    [Fact]
    public async Task Changes_that_only_the_transform_made_are_taken_over()
    {
        using var sample = new Sample(true);
        var before = await Build(sample, "old.msi", "1.0.0");
        sample.Write("extra/settings.ini", "[ours]");
        var mine = Customize(sample, before, d =>
        {
            d.Model.Properties.Single(p => p.Name == "MODE").Value = "managed";
            d.Model.Properties.Add(new() { Id = "LICENSEKEY", Name = "LICENSEKEY", Value = "abc" });
            d.Model.Registry.Add(new() { Id = "ours", Key = "Software\\Contoso\\Notes", Name = "Managed", Type = RegistryValueType.DWord, Value = "1" });
            d.Model.Shortcuts.Clear();
            d.Model.Files.Add(new() { Id = "OurSettings", SourcePath = Path.Combine(sample.Folder, "extra/settings.ini"), DirectoryId = "INSTALLDIR", Name = "settings.ini" });
            d.Model.CustomActions.Add(new() { Id = "ours", Name = "OurAction", Target = "cmd.exe /c rem", Anchor = "InstallFiles" });
        });
        sample.Write("bin/new.dll", "new in this version");
        var after = await Build(sample, "new.msi", "2.0.0", p =>
        {
            p.Files.Add(new() { Id = "NewDll", SourcePath = "bin/new.dll", DirectoryId = "INSTALLDIR", Name = "new.dll" });
            p.Properties.Add(new() { Id = "CHANNEL", Name = "CHANNEL", Value = "stable" });
        });

        using var review = TransformReview.Compare(before, mine, after);
        Assert.Equal(("1.0.0", "2.0.0", false), (review.OldVersion, review.NewVersion, review.IsOtherProduct));
        Assert.Empty(review.Items.Where(i => i.NeedsDecision || i.Status == ReviewStatus.Gone).Select(i => $"{i.Status} {i.Section} {i.Title}: {i.Reason}"));
        Assert.Contains(review.News, n => n.Title == "CHANNEL");

        var (result, database) = Save(sample, review);
        using var _ = database;
        Assert.DoesNotContain(result.Notes, n => !n.Contains("inside the customized MSI"));
        var properties = database.ReadTable("Property").ToDictionary(r => r.Text("Property"), r => r.Text("Value"));
        Assert.Equal(("managed", "abc", "stable", "2.0.0"), (properties["MODE"], properties["LICENSEKEY"], properties["CHANNEL"], properties["ProductVersion"]));
        Assert.Contains(database.ReadTable("Registry"), r => r.Text("Name") == "Managed" && r.Text("Value") == "#1");
        Assert.DoesNotContain(database.ReadTable("Shortcut"), r => r.Text("Name").Contains("Contoso Notes"));
        // The added file comes after all of the new version's own.
        var files = database.ReadTable("File").ToDictionary(r => r.Text("File"), r => r.Int("Sequence"));
        Assert.Equal(files.Count, files.Values.Distinct().Count());
        Assert.Equal(files["OurSettings"], files.Values.Max());
        Assert.Equal(files["OurSettings"], database.ReadTable("Media").Max(r => r.Int("LastSequence")));
        var order = database.ReadTable("InstallExecuteSequence").ToDictionary(r => r.Text("Action"), r => r.Int("Sequence"));
        Assert.True(order["InstallFiles"] < order["OurAction"] && order["OurAction"] < order["CreateShortcuts"]);
    }

    [Fact]
    public async Task What_both_changed_is_for_somebody_to_decide()
    {
        using var sample = new Sample(true);
        var before = await Build(sample, "old.msi", "1.0.0");
        var mine = Customize(sample, before, d =>
        {
            d.Model.Properties.Single(p => p.Name == "MODE").Value = "managed";
            d.Model.Registry.Single(r => r.Name == "Hash").Value = "ours";
            d.Model.Registry.Single(r => r.Name == "Expand").Value = "%TEMP%\\ours";
            d.Model.Environment.Remove(d.Model.Environment.Single(e => e.Name == "CONTOSO_HOME"));
        });
        var after = await Build(sample, "new.msi", "2.0.0", p =>
        {
            p.Properties.Single(x => x.Name == "MODE").Value = "cloud";
            // The vendor's tool gives rows other names in every version.
            var hash = p.Registry.Single(r => r.Name == "Hash");
            p.Registry.Remove(hash);
            p.Registry.Add(new() { Id = "renamed", Key = hash.Key, Name = hash.Name, Value = "theirs" });
            p.Registry.Remove(p.Registry.Single(r => r.Name == "Expand"));
            p.Environment.Single(e => e.Name == "CONTOSO_HOME").Value = "[INSTALLDIR]home";
        });

        TransformReview Open() => TransformReview.Compare(before, mine, after);
        using (var review = Open())
        {
            var mode = Find(review, "MODE");
            Assert.Equal((ReviewStatus.Conflict, "standard", "managed", "cloud", true), (mode.Status, mode.Old, mode.Mine, mode.New, mode.CanEdit));
            Assert.Null(mode.Keep);
            var hash = Find(review, "Notes\\Hash");
            Assert.Equal((ReviewStatus.Conflict, "ours", "theirs"), (hash.Status, hash.Mine, hash.New));
            Assert.Equal(ReviewStatus.Missing, Find(review, "Notes\\Expand").Status);
            Assert.Equal((ReviewStatus.Conflict, ChangeKind.Removed), (Find(review, "CONTOSO_HOME").Status, Find(review, "CONTOSO_HOME").Kind));
            Assert.Contains("Decide first", Assert.Throws<BuildException>(() => review.SaveCustomized(Path.Combine(sample.Folder, "x.msi"), sample.Folder)).Message);

            foreach (var item in review.Items.Where(i => i.NeedsDecision)) item.Keep = true;
            mode.Edited = "both";
            var (_, database) = Save(sample, review);
            using var _ = database;
            Assert.Equal("both", database.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'MODE'"));
            var registry = database.ReadTable("Registry");
            Assert.Equal("ours", registry.Single(r => r.Text("Name") == "Hash").Text("Value"));
            Assert.Equal("#%%TEMP%\\ours", registry.Single(r => r.Text("Name") == "Expand").Text("Value"));
            Assert.DoesNotContain(database.ReadTable("Environment"), r => r.Text("Name").Contains("CONTOSO_HOME"));
        }
        using (var review = Open())
        {
            foreach (var item in review.Items.Where(i => i.NeedsDecision)) item.Keep = false;
            var (_, database) = Save(sample, review);
            using var _ = database;
            Assert.Equal("cloud", database.QueryString("SELECT `Value` FROM `Property` WHERE `Property` = 'MODE'"));
            Assert.Equal("theirs", database.ReadTable("Registry").Single(r => r.Text("Name") == "Hash").Text("Value"));
            Assert.DoesNotContain(database.ReadTable("Registry"), r => r.Text("Name") == "Expand");
            Assert.Contains(database.ReadTable("Environment"), r => r.Text("Name").Contains("CONTOSO_HOME"));
        }
    }

    [Fact]
    public async Task Additions_follow_files_that_got_other_names()
    {
        using var sample = new Sample();
        var before = await Build(sample, "old.msi", "1.0.0");
        var mine = Customize(sample, before, d =>
        {
            d.Model.Shortcuts.Add(new() { Id = "ours", Name = "Ours", DirectoryId = d.Model.GetOrAddDirectory("DesktopFolder").Id, TargetFileId = "NotesExe" });
            d.Model.FirewallRules.Add(new() { Id = "gone", Name = "Readme", FileId = "Readme" });
        });
        var after = await Build(sample, "new.msi", "2.0.0", p =>
        {
            p.Applications.Clear();
            var program = p.Files.Single(f => f.Id == "NotesExe");
            p.Files.Clear();
            p.Files.Add(new() { Id = "file17", SourcePath = program.SourcePath, DirectoryId = program.DirectoryId, Name = program.Name });
        });
        using var review = TransformReview.Compare(before, mine, after);
        Assert.Equal(ReviewStatus.Fits, Find(review, "Ours").Status);
        var gone = review.Items.Where(i => i.Status == ReviewStatus.Gone).ToList();
        Assert.Contains(gone, i => i.Reason.Contains("Readme"));
        Assert.All(gone, i => Assert.False(i.CanKeep));
        var (_, database) = Save(sample, review);
        using var _ = database;
        Assert.Contains("[#file17]", database.ReadTable("Shortcut").Single(r => r.Text("Name").Contains("Ours")).Text("Target"));
    }

    [Fact]
    public async Task A_replaced_file_is_one_change()
    {
        using var sample = new Sample();
        var before = await Build(sample, "old.msi", "1.0.0");
        var own = sample.Write("ours/Notes.exe", "our own build of the program");
        var mine = Customize(sample, before, d =>
        {
            var file = d.Model.Files.Single(f => f.Id == "NotesExe");
            file.SourcePath = own;
        });
        sample.Write("bin/Notes.exe", "the program of the second version");
        var after = await Build(sample, "new.msi", "2.0.0");
        using var review = TransformReview.Compare(before, mine, after);
        var item = Assert.Single(review.Items, i => i.Title.EndsWith("Notes.exe", StringComparison.Ordinal) && !i.IsDetail);
        Assert.Equal(ReviewStatus.Conflict, item.Status);
        item.Keep = true;
        var (_, database) = Save(sample, review);
        using var _ = database;
        var row = database.ReadTable("File").Single(r => r.Text("FileName").Contains("Notes.exe"));
        Assert.Equal((int)new FileInfo(own).Length, row.Int("FileSize"));
        Assert.Equal(database.ReadTable("Media").Max(r => r.Int("LastSequence")), row.Int("Sequence"));
    }

    [Fact]
    public async Task A_transform_is_made_again_for_the_new_version()
    {
        Assert.SkipWhen(Sample.IsWine, "Wine does not implement MsiDatabaseGenerateTransform.");
        using var sample = new Sample(true);
        var before = await Build(sample, "old.msi", "1.0.0");
        var own = sample.Write("extra/settings.ini", "[ours]");
        var mst = Path.Combine(sample.Folder, "custom.mst");
        using (var document = MsiDocument.OpenTransform(before))
        {
            document.Model.Properties.Single(p => p.Name == "MODE").Value = "managed";
            document.Model.Files.Add(new() { Id = "OurSettings", SourcePath = own, DirectoryId = "INSTALLDIR", Name = "settings.ini" });
            document.Save(mst, cancellationToken: Token);
        }
        var folder = Directory.CreateDirectory(Path.Combine(sample.Folder, "v2")).FullName;
        var after = await Build(sample, "v2/new.msi", "2.0.0", p => p.Properties.Single(x => x.Name == "MODE").Value = "cloud");
        var output = Path.Combine(folder, "custom.mst");
        using (var review = TransformReview.Open(before, mst, after))
        {
            Find(review, "MODE").Keep = true;
            var result = review.Save(output);
            Assert.True(File.Exists(Path.Combine(folder, Assert.Single(result.Cabinets))));
        }
        using var again = MsiDocument.OpenTransform(after, output);
        Assert.Equal("managed", again.Model.Properties.Single(p => p.Name == "MODE").Value);
        Assert.Equal("2.0.0", again.Model.Product.Version);
        var target = Path.Combine(sample.Folder, "extracted.ini");
        again.ExtractFiles(f => f.Id == "OurSettings" ? target : null, Token);
        Assert.Equal("[ours]", File.ReadAllText(target));
        Assert.Empty(MsiChecker.Check(again.Database).Select(p => p.Message));
    }

    /// <summary>Two versions of a real package, given as "old.msi|new.msi" in PAIR. Prints what a typical transform meets.</summary>
    [Fact]
    public void Real_versions_can_be_reviewed()
    {
        var pair = (Environment.GetEnvironmentVariable("PAIR") ?? "").Split('|');
        Assert.SkipWhen(pair.Length < 2, "Set PAIR to two versions of a package.");
        using var sample = new Sample();
        var own = sample.Write("extra/settings.ini", "[ours]");
        var mine = Customize(sample, pair[0], d =>
        {
            // Wine empties unrelated tables when rows are deleted one by one.
            if (!Sample.IsWine) d.Model.Shortcuts.Clear();
            if (d.Model.Registry.FirstOrDefault(r => r.Type == RegistryValueType.String) is { } value) value.Value += "ours";
            d.Model.Properties.Add(new() { Id = "LICENSEKEY", Name = "LICENSEKEY", Value = "abc" });
            d.Model.Registry.Add(new() { Id = "ours", Key = "Software\\Contoso", Name = "Managed", Value = "1" });
            d.Model.Files[0].SourcePath = own;
            d.Model.Files.Add(new() { Id = "OurSettings", SourcePath = own, DirectoryId = d.Model.Files[0].DirectoryId, Name = "settings.ini" });
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var review = TransformReview.Compare(pair[0], mine, pair[1]);
        var log = new List<string> { $"{review.OldVersion} -> {review.NewVersion} in {clock.ElapsedMilliseconds} ms" };
        log.AddRange(review.Items.Where(i => i.Status != ReviewStatus.AlreadyThere || !i.IsDetail).Select(i => $"{(i.IsDetail ? "  detail " : "")}{i.Status} {i.Kind} {i.Section}: {i.Title} | {i.Old} | {i.Mine} | {i.New} | {i.Reason}"));
        log.AddRange(review.News.Select(n => $"news {n.Section}: {n.Title} | {n.Detail}"));
        foreach (var item in review.Items.Where(i => i.NeedsDecision)) item.Keep = true;
        var path = Path.Combine(sample.Folder, "result.msi");
        log.AddRange(review.SaveCustomized(path, sample.Folder).Notes);
        using (var database = MsiDatabase.Open(path))
        using (var original = MsiDatabase.Open(pair[1]))
        {
            foreach (var t in original.GetTables()) if (original.ReadTable(t).Count is var x && database.ReadTable(t).Count is var y && x != y) log.Add($"rows {t}: {x} -> {y}");
            log.AddRange(MsiChecker.Check(database).Select(p => p.Message).Except(MsiChecker.Check(original).Select(p => p.Message)).Select(m => "PROBLEM " + m));
        }
        File.WriteAllLines(Environment.GetEnvironmentVariable("TO") ?? "review.txt", log);
        Assert.DoesNotContain(log, l => l.StartsWith("PROBLEM", StringComparison.Ordinal));
    }
}
