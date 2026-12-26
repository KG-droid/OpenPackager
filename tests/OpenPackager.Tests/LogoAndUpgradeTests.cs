using System.Drawing;
using System.Drawing.Imaging;
using System.Xml.Linq;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;
using Xunit;

namespace OpenPackager.Tests;

public sealed class LogoAndUpgradeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Picture(Sample sample, string name, int width, int height, Color color)
    {
        var path = Path.Combine(sample.Folder, name);
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(color);
        bitmap.Save(path, ImageFormat.Png);
        return name;
    }

    private static Task<BuildResult> BuildMsi(Sample sample, string name = "out.msi") => new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token);

    [Fact]
    public void Icons_hold_every_size()
    {
        using var sample = new Sample();
        using var logo = LogoImages.Load(Path.Combine(sample.Folder, Picture(sample, "logo.png", 512, 256, Color.Red)));
        var path = Path.Combine(sample.Folder, "logo.ico");
        LogoImages.WriteIcon(logo, path);
        foreach (var size in LogoImages.IconSizes)
        {
            using var icon = size == 256 ? null : new Icon(path, size, size);
            using var bitmap = icon?.ToBitmap() ?? LogoImages.Load(path);
            Assert.Equal(size, bitmap.Width);
            // A wide logo keeps its shape: colour in the middle, transparent above.
            Assert.Equal(Color.Red.ToArgb(), bitmap.GetPixel(size / 2, size / 2).ToArgb());
            Assert.Equal(0, bitmap.GetPixel(size / 2, 0).A);
        }
    }

    [Fact]
    public async Task The_logo_becomes_the_msi_icon()
    {
        using var sample = new Sample();
        sample.Project.Msix.LogoPath = Picture(sample, "logo.png", 300, 300, Color.Green);
        var path = (await BuildMsi(sample)).Path;
        string Current(MsiDocument d) { using var icon = LogoImages.Load(d.ExtractIcon()!); return icon.GetPixel(icon.Width / 2, icon.Height / 2).Name; }
        using var document = MsiDocument.Open(path);
        Assert.Equal("ProductIcon.ico", document.Model.Properties.Single(p => p.Name == "ARPPRODUCTICON").Value);
        Assert.Equal(Color.Green.ToArgb().ToString("x"), Current(document));

        // A different picture for a finished MSI.
        document.Model.Product.IconPath = Path.Combine(sample.Folder, Picture(sample, "other.png", 64, 64, Color.Blue));
        document.Save(Path.Combine(sample.Folder, "edited.msi"), CabCompression.MsZip, cancellationToken: Token);
        Assert.Equal(Color.Blue.ToArgb().ToString("x"), Current(document));
    }

    [Fact]
    public async Task An_msix_gets_every_logo_size_and_own_images_win()
    {
        using var sample = new Sample();
        sample.Project.Msix.LogoPath = Picture(sample, "logo.png", 600, 600, Color.Red);
        sample.Project.LogoImages.Add(new() { Id = "own", Size = "Wide310x150Logo.scale-200", SourcePath = Picture(sample, "wide.png", 620, 300, Color.Blue) });
        var result = await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msix"), Sign = false }, cancellationToken: Token);
        using var document = MsixDocument.Open(result.Path);
        var logos = document.GetLogoFiles();
        Assert.Equal(LogoImages.Sizes.Sum(s => s.FileNames.Count()), logos.Count);
        foreach (var size in LogoImages.Sizes)
            foreach (var name in size.FileNames)
            {
                using var image = LogoImages.Load(document.ContentPath(logos.Single(l => l.File.Name == name).File)!);
                Assert.Equal((size.Width, size.Height), (image.Width, image.Height));
                Assert.Equal((size.Key == "Wide310x150Logo.scale-200" ? Color.Blue : Color.Red).ToArgb(), image.GetPixel(size.Width / 2, size.Height / 2).ToArgb());
                // Tiles have space around the logo.
                Assert.True((size.IsTile && size.Key != "Wide310x150Logo.scale-200") == (image.GetPixel(0, 0).A == 0), $"{size.Key}: {image.GetPixel(0, 0)} {image.GetPixel(1, 1)} {image.GetPixel(2, 2)}");
            }
        // Everything the manifest names exists, and the index is there whenever its tool is.
        var tile = XDocument.Parse(document.GetManifestText()).Descendants().Single(e => e.Name.LocalName == "DefaultTile");
        Assert.All(tile.Attributes(), a => Assert.Contains(document.Model.Files, f => a.Value.EndsWith("\\" + f.Name)));
        Assert.Equal(MsixAssets.CanIndex, document.Model.Files.Any(f => f.Name == MsixAssets.IndexName));
        Assert.Equal(MsixAssets.CanIndex, !result.Diagnostics.Any(d => d.Section == "logo"));
    }

    [Fact]
    public async Task Replacement_settings_survive_a_round_trip()
    {
        using var sample = new Sample();
        sample.Project.Msi.FileReplacement = FileReplacement.Always;
        sample.Project.Files[0].AlwaysOverwrite = true;
        var path = (await BuildMsi(sample)).Path;
        using (var database = MsiDatabase.Open(path))
        {
            Assert.Equal("amus", database.ReadTable("Property").Single(r => r.Text("Property") == "REINSTALLMODE").Text("Value"));
            Assert.DoesNotContain(database.ReadTable("MsiFileHash"), r => r.Text("File_") == "NotesExe");
            Assert.Contains(database.ReadTable("MsiFileHash"), r => r.Text("File_") == "Readme");
        }
        using var document = MsiDocument.Open(path);
        Assert.Equal(FileReplacement.Always, document.Model.Msi.FileReplacement);
        Assert.True(document.Model.Files.Single(f => f.Id == "NotesExe").AlwaysOverwrite);
        Assert.False(document.Model.Files.Single(f => f.Id == "Readme").AlwaysOverwrite);
        document.Model.Msi.FileReplacement = FileReplacement.Default;
        document.Save(path, CabCompression.MsZip, cancellationToken: Token);
        using var again = MsiDatabase.Open(path);
        Assert.DoesNotContain(again.ReadTable("Property"), r => r.Text("Property") == "REINSTALLMODE");
    }

    [Fact]
    public async Task A_build_warns_about_files_an_upgrade_would_not_replace()
    {
        using var sample = new Sample();
        var system = Path.Combine(Environment.SystemDirectory, "msi.dll");
        Assert.SkipUnless(System.Diagnostics.FileVersionInfo.GetVersionInfo(system).FileMajorPart > 0, "Needs a file with a version.");
        sample.Project.Files.Add(new() { Id = "Lib", Name = "lib.dll", DirectoryId = "INSTALLDIR", SourcePath = system });
        await BuildMsi(sample, "v1.msi");
        sample.Project.Msi.PreviousPackage = "v1.msi";
        Assert.DoesNotContain((await BuildMsi(sample)).Diagnostics, d => d.Section == "files");

        // The same version with other content: only a problem when the old product is not removed first.
        var changed = Path.Combine(sample.Folder, "changed.dll");
        var data = File.ReadAllBytes(system);
        data[^1] ^= 1;
        File.WriteAllBytes(changed, data);
        sample.Project.Files.Single(f => f.Id == "Lib").SourcePath = changed;
        Assert.DoesNotContain((await BuildMsi(sample)).Diagnostics, d => d.Section == "files");
        sample.Project.Msi.Upgrade = UpgradeBehavior.None;
        Assert.Contains((await BuildMsi(sample)).Diagnostics, d => d is { ItemId: "Lib" } && d.Message.Contains("still version"));
        sample.Project.Msi.Upgrade = UpgradeBehavior.MajorUpgrade;

        // A file that lost its version.
        sample.Project.Files.Single(f => f.Id == "Lib").SourcePath = sample.Write("plain.dll", "no version");
        Assert.Contains((await BuildMsi(sample)).Diagnostics, d => d is { ItemId: "Lib" } && d.Message.Contains("no version number"));
        sample.Project.Files.Single(f => f.Id == "Lib").AlwaysOverwrite = true;
        Assert.DoesNotContain((await BuildMsi(sample)).Diagnostics, d => d.Section == "files");
    }

    [Fact]
    public async Task Importing_keeps_the_icon_merges_duplicates_and_lists_what_is_left_out()
    {
        using var sample = new Sample(true);
        sample.Project.Product.IconPath = Picture(sample, "logo.png", 256, 256, Color.Red);
        sample.Project.Msi.Ui = InstallerUi.Wizard;
        var path = (await BuildMsi(sample)).Path;
        using (var database = MsiDatabase.Open(path, MsiOpenMode.Transact))
        {
            // The same file once more under another key, the way some tools write it, and a table of a tool's own.
            var row = database.ReadTable("File").Single(r => r.Text("File") == "NotesExe");
            var columns = MsiSchema.Tables["File"];
            database.Insert("File", columns, [[.. columns.Select(c => c.Name switch { "File" => "NotesExe2", "Version" => null, _ => row[c.Name] })]]);
            database.CreateTable("AI_Things", MsiSchema.Tables["Property"]);
            database.Insert("AI_Things", MsiSchema.Tables["Property"], [["a", "b"]]);
            database.Commit();
        }
        using var document = MsiDocument.Open(path);
        var folder = Path.Combine(sample.Folder, "imported");
        var notes = new List<string>();
        var project = document.ConvertToProject(folder, Token, notes);
        Assert.Single(project.Files, f => f.Name == "Notes.exe");
        Assert.True(File.Exists(Path.Combine(folder, project.Product.IconPath)));
        Assert.Contains(notes, n => n.Contains("2 times"));
        Assert.Contains(notes, n => n.Contains("AI_Things"));
        Assert.Contains(notes, n => n.Contains("setup windows"));
        Assert.DoesNotContain(ProjectValidator.Validate(project, new PathResolver(folder), PackageFormats.Msi), d => d.Severity == Severity.Error);
    }
}
