using System.Diagnostics;
using OpenPackager.Core;
using OpenPackager.Core.Capture;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

public class LinkTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample) =>
        (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msi") }, cancellationToken: Token)).Path;

    private static LinkItem Add(Sample sample, string id, LinkKind kind, string directory, string name, string target)
    {
        var link = new LinkItem { Id = id, Kind = kind, DirectoryId = sample.Project.GetOrAddDirectory(directory).Id, Name = name, Target = target };
        sample.Project.Links.Add(link);
        return link;
    }

    [Fact]
    public async Task Links_go_into_a_package_and_come_back()
    {
        using var sample = new Sample();
        Add(sample, "inner", LinkKind.FileLink, @"INSTALLDIR\Data", "current.xml", @"..\settings.xml").KeepExisting = true;
        Add(sample, "outer", LinkKind.Junction, "INSTALLDIR", "Data", @"[CommonAppDataFolder]Contoso\Data");
        Add(sample, "share", LinkKind.FolderLink, @"WindowsVolume\Contoso", "Share", @"\\server\share").RemoveOnUninstall = false;
        Assert.DoesNotContain(ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi), d => d is { Section: "links", Severity: Severity.Error });

        var path = await Build(sample);
        var second = Path.Combine(sample.Folder, "second.msi");
        using (var document = MsiDocument.Open(path))
        {
            var rows = document.Database.ReadTable("OpenPackagerLink").OrderBy(r => r.Int("Sequence")).ToList();
            // What is near the top of the drive comes first.
            Assert.Equal("inner", rows[^1].Text("Link"));
            Assert.Equal([0x10, 0x51, 0x22], new[] { "outer", "share", "inner" }.Select(id => rows.Single(r => r.Text("Link") == id).Int("Attributes")));
            var order = document.Database.ReadTable("InstallExecuteSequence").OrderBy(r => r.Int("Sequence")).Select(r => r.Text("Action")).ToList();
            int[] places = [.. new[] { "InstallInitialize", "RemoveFiles", "OpenPackagerLinksRemove", "RemoveFolders", "CreateFolders", "OpenPackagerLinksCreate", "InstallFiles" }.Select(a => order.IndexOf(a))];
            Assert.Equal(places.Order(), places);
            Assert.DoesNotContain(-1, places);

            var model = document.Model;
            Assert.DoesNotContain(model.CustomActions, a => a.Name.StartsWith("OpenPackager"));
            Assert.Equal((LinkKind.FolderLink, @"\\server\share", false, true), (model.Links.Single(l => l.Id == "share").Kind, model.Links.Single(l => l.Id == "share").Target, model.Links.Single(l => l.Id == "share").RemoveOnUninstall, model.Links.Single(l => l.Id == "share").CreateTarget));
            Assert.True(model.Links.Single(l => l.Id == "inner").KeepExisting);
            model.Links.Remove(model.Links.Single(l => l.Id == "share"));
            model.Links.Single(l => l.Id == "outer").Target = @"D:\Data";
            document.Save(second);
        }
        using (var document = MsiDocument.Open(second))
        {
            Assert.Equal(["inner", "outer"], document.Model.Links.Select(l => l.Id).Order());
            Assert.Equal(@"D:\Data", document.Model.Links.Single(l => l.Id == "outer").Target);
            document.Model.Links.Clear();
            document.Save(Path.Combine(sample.Folder, "none.msi"));
        }
        using var none = MsiDocument.Open(Path.Combine(sample.Folder, "none.msi"));
        Assert.Empty(none.Database.ReadTable("OpenPackagerLink"));
        Assert.DoesNotContain(none.Database.ReadTable("CustomAction"), r => r.Text("Action").StartsWith("OpenPackagerLinks"));
        Assert.DoesNotContain(none.Database.ReadTable("Component"), r => r.Text("Component").StartsWith("c_link_"));
    }

    [Theory]
    [InlineData(LinkKind.Junction, "Data", @"D:\Data", null)]
    [InlineData(LinkKind.Junction, "Data", "[INSTALLDIR]Data2", null)]
    [InlineData(LinkKind.FolderLink, "Data", @"..\Data", null)]
    [InlineData(LinkKind.Junction, "Data", "", "Leads to")]
    [InlineData(LinkKind.Junction, "Data", @"\\server\share", "Leads to")]
    [InlineData(LinkKind.Junction, "Data", @"..\Data", "Leads to")]
    [InlineData(LinkKind.Junction, "Data", "[INSTALLDIR]Data", "Leads to")]
    [InlineData(LinkKind.FolderLink, "Data", @"[INSTALLDIR]data\Inside", "Leads to")]
    [InlineData(LinkKind.Junction, "", @"D:\Data", "Name")]
    [InlineData(LinkKind.Junction, @"a\b", @"D:\Data", "Name")]
    public void Links_that_cannot_work_are_reported(LinkKind kind, string name, string target, string? field)
    {
        using var sample = new Sample();
        Add(sample, "one", kind, "INSTALLDIR", name, target);
        var problem = ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi).FirstOrDefault(d => d is { Section: "links", Severity: Severity.Error });
        Assert.Equal(field, problem?.Field);
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msix), d => d.Section == "links" && d.Message.Contains("left out"));
    }

    [Fact]
    public void A_capture_finds_new_links()
    {
        using var sample = new Sample();
        var home = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(sample.Folder), "Links")).FullName;
        var scope = new CaptureScope([home], [], [], []);
        Directory.CreateDirectory(Path.Combine(home, "real"));
        File.WriteAllText(Path.Combine(home, "real", "a.txt"), "text");
        var before = ComputerSnapshot.Take(scope, cancellationToken: Token);
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{home}\\joined\" \"{home}\\real\"") { UseShellExecute = false, CreateNoWindow = true })!) process.WaitForExit();
        Assert.SkipUnless(Directory.Exists(Path.Combine(home, "joined")) && new DirectoryInfo(Path.Combine(home, "joined")).LinkTarget is not null, "Junctions cannot be made here.");
        var file = Path.Combine(sample.Folder, "after.bin");
        ComputerSnapshot.Take(scope, cancellationToken: Token).Save(file);
        var changes = CapturedChanges.Find(before, ComputerSnapshot.Load(file));
        // The files behind it are there only once.
        Assert.DoesNotContain(changes.Groups, g => g.Kind == CapturedKind.Files);
        var project = CaptureProject.Create(changes, Path.Combine(sample.Folder, "project"), []);
        var link = Assert.Single(project.Links);
        Assert.Equal((LinkKind.Junction, "joined"), (link.Kind, link.Name));
        Assert.EndsWith(@"Links\real", link.Target);
    }
}
