using System.Diagnostics;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

public class ManifestBuilderTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static Sample NewSample()
    {
        var sample = new Sample();
        sample.Write("bin/Library.dll", "not really a library");
        sample.Write("bin/bin/a.dll", "nor this");
        sample.Project.Files.Add(new() { Id = "Dll", SourcePath = "bin/Library.dll", DirectoryId = "INSTALLDIR", Name = "Library.dll" });
        sample.Project.Files.Add(new() { Id = "Sub", SourcePath = "bin/bin/a.dll", DirectoryId = sample.Project.GetOrAddDirectory("INSTALLDIR\\bin").Id, Name = "a.dll" });
        sample.Project.Applications[0].RunAtLogon = true;
        sample.Project.Protocols.Add(new() { Id = "p", Scheme = "contoso", FileId = "NotesExe" });
        return sample;
    }

    private static XElement The(XDocument manifest, string name) => manifest.Descendants().First(e => e.Name.LocalName == name);

    /// <summary>The first element that offers this, after adding what it takes to get there.</summary>
    private static XElement? ParentFor(XDocument manifest, string addition)
    {
        XElement? Offers() => manifest.Descendants().FirstOrDefault(e => ManifestSchema.AdditionsFor(e).Any(a => a.Id == addition));
        if (Offers() is { } parent) return parent;
        foreach (var way in ManifestSchema.Additions.Where(a => a.Xml.Length > 0 && a.Id != addition))
        {
            var target = manifest.Descendants().FirstOrDefault(e => ManifestSchema.AdditionsFor(e).Contains(way));
            if (target is null) continue;
            var child = ManifestSchema.Add(target, ManifestSchema.Make(way, target));
            if (Offers() is { } found) return found;
            var list = child.Parent!;
            child.Remove();
            if (list.Name.LocalName == "Extensions" && !list.HasElements) list.Remove();
        }
        return null;
    }

    public static TheoryData<string> Additions => [.. ManifestSchema.Additions.Where(a => a.Xml.Length > 0).Select(a => a.Id)];

    [Theory, MemberData(nameof(Additions))]
    public async Task Everything_that_can_be_added_is_kept_and_accepted(string id)
    {
        using var sample = NewSample();
        var (basis, files) = MsixBuilder.Preview(sample.Project, sample.Paths);
        var edited = new XDocument(basis);
        // Some are there from the start, and there can only be one.
        if (id is "Resources" or "DefaultTile") The(edited, id).Remove();
        if (id == "AnyFile")
        {
            var application = The(edited, "Application");
            ManifestSchema.Add(application, ManifestSchema.Make(ManifestSchema.Additions.Single(a => a.Id == "ShareTarget"), application));
            The(edited, "SupportsAnyFileType").Remove();
        }
        var parent = ParentFor(edited, id);
        Assert.NotNull(parent);
        var added = ManifestSchema.Add(parent, ManifestSchema.Make(ManifestSchema.Additions.Single(a => a.Id == id), parent));
        // The builder has words for all it adds.
        Assert.All(added.DescendantsAndSelf(), e => Assert.NotNull(ManifestSchema.Find(e)));

        sample.Project.Msix.ManifestEdits = ManifestEdits.Find(basis, edited);
        Assert.Equal(id != "Resources", sample.Project.Msix.ManifestEdits.Count > 0);
        var project = ProjectSerializer.Deserialize(ProjectSerializer.Serialize(sample.Project));
        var again = MsixBuilder.PreviewManifest(project, sample.Paths);
        Assert.Empty(ManifestEdits.Find(edited, again));
        // Every namespace is declared once, at the top, and Windows versions that do not know it may skip it.
        Assert.DoesNotContain(again.Root!.Descendants().Attributes(), a => a.IsNamespaceDeclaration);
        var ignorable = ((string)again.Root.Attribute("IgnorableNamespaces")!).Split(' ');
        Assert.All(again.Root.DescendantsAndSelf().Where(e => e.Name.Namespace != ManifestSchema.Foundation), e => Assert.Contains(again.Root.GetPrefixOfNamespace(e.Name.Namespace)!, ignorable));
        // Entries in the menu and notifications want a class that the example does not have yet.
        Assert.All(ManifestSchema.Check(again, files), p => Assert.Contains("COM server", p.Text));

        var output = (await new MsixBuilder().BuildAsync(project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msix") }, cancellationToken: Token)).Path;
        await AskWindows(output, sample.Folder);
    }

    /// <summary>MakeAppx reads the manifest as strictly as Windows does.</summary>
    private static async Task AskWindows(string package, string folder)
    {
        var kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        var tool = Directory.Exists(kits) ? Directory.EnumerateDirectories(kits, "10.*").OrderDescending().Select(d => Path.Combine(d, "x64", "makeappx.exe")).FirstOrDefault(File.Exists) : null;
        // Every computer of GitHub has it, and there it must not be left out by accident.
        Assert.True(tool is not null || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is null, "makeappx.exe is missing.");
        if (tool is null) return;
        var content = Path.Combine(folder, "content");
        await Run($"unpack /o /p \"{package}\" /d \"{content}\"");
        await Run($"pack /o /d \"{content}\" /p \"{Path.Combine(folder, "again.msix")}\"");

        async Task Run(string arguments)
        {
            using var process = Process.Start(new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
            var errors = process.StandardError.ReadToEndAsync(Token);
            var text = await process.StandardOutput.ReadToEndAsync(Token) + await errors;
            await process.WaitForExitAsync(Token);
            if (process.ExitCode != 0) Assert.Fail(string.Join(Environment.NewLine, text.ReplaceLineEndings().Split(Environment.NewLine).Where(l => l.Contains("rror"))));
        }
    }

    [Fact]
    public void Changes_stay_when_the_project_changes()
    {
        using var sample = NewSample();
        var (basis, _) = MsixBuilder.Preview(sample.Project, sample.Paths);
        var edited = new XDocument(basis);
        The(edited, "Application").SetAttributeValue(ManifestSchema.AttributeName("desktop4:SupportsMultipleInstances"), "true");
        The(edited, "StartupTask").SetAttributeValue("Enabled", "false");
        The(edited, "DefaultTile").Remove();
        sample.Project.Msix.ManifestEdits = ManifestEdits.Find(basis, edited);
        Assert.Equal([ManifestEditKind.Set, ManifestEditKind.Remove, ManifestEditKind.Set], sample.Project.Msix.ManifestEdits.Select(e => e.Kind));

        // Another program and version, and one more link before the changed task.
        (sample.Project.Product.Version, sample.Project.Applications[0].DisplayName) = ("2.0.0", "Renamed");
        sample.Project.Protocols.Add(new() { Id = "q", Scheme = "another", FileId = "NotesExe" });
        var manifest = MsixBuilder.PreviewManifest(sample.Project, sample.Paths);
        var text = manifest.ToString();
        Assert.Contains("desktop4:SupportsMultipleInstances=\"true\"", text);
        Assert.Contains("Version=\"2.0.0.0\"", text);
        Assert.Contains("\"another\"", text);
        Assert.Equal(("false", "Renamed"), ((string)The(manifest, "StartupTask").Attribute("Enabled")!, (string)The(manifest, "StartupTask").Attribute("DisplayName")!));
        Assert.DoesNotContain("DefaultTile", text);
    }

    [Fact]
    public async Task A_change_that_fits_nothing_any_more_is_reported()
    {
        using var sample = NewSample();
        sample.Project.Msix.ManifestEdits = [new(ManifestEditKind.Set, ["Applications", "Application[Gone]"], "Id", "x")];
        var result = await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msix") }, cancellationToken: Token);
        Assert.Contains(result.Diagnostics, d => d.Section == "manifest" && d.Message.Contains("Application[Gone]"));
    }

    [Fact]
    public async Task An_opened_package_keeps_changes_when_it_is_saved()
    {
        using var sample = NewSample();
        var path = (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msix") }, cancellationToken: Token)).Path;
        using var document = MsixDocument.Open(path);
        var (basis, edited) = (document.GetManifest(false), document.GetManifest(false));
        var application = The(edited, "Application");
        ManifestSchema.Add(application, ManifestSchema.Make(ManifestSchema.Additions.Single(a => a.Id == "WebLink"), application));
        document.Model.Msix.ManifestEdits = ManifestEdits.Find(basis, edited);
        document.Model.Product.Version = "3.0.0.0";
        Assert.Contains("www.contoso.com", document.GetManifestText());
        document.Save(path);
        Assert.Empty(document.Model.Msix.ManifestEdits);
        Assert.Contains("www.contoso.com", document.GetManifestText());
        Assert.Contains("Version=\"3.0.0.0\"", document.GetManifestText());
    }

    [Fact]
    public void Mistakes_are_found()
    {
        using var sample = NewSample();
        var (manifest, files) = MsixBuilder.Preview(sample.Project, sample.Paths);
        Assert.Empty(ManifestSchema.Check(manifest, files));
        var application = The(manifest, "Application");
        ManifestSchema.Add(application, ManifestEdits.Parse("""<com:Extension Category="windows.comServer"><com:ComServer><com:ExeServer Executable="Gone.exe"><com:Class Id="1234" /></com:ExeServer></com:ComServer></com:Extension>"""));
        The(manifest, "TargetDeviceFamily").SetAttributeValue("MinVersion", "10");
        Assert.Equal(["Windows version: '10' is not a version such as 1.0.0.0.", "Program with COM classes: 'Gone.exe' is not in the package.", "COM class: '1234' is not a class ID."], ManifestSchema.Check(manifest, files).Select(p => p.Text));
        Assert.Throws<BuildException>(() => ManifestEdits.Parse("<a><b></a>"));
        Assert.Throws<BuildException>(() => ManifestEdits.Parse("<a/><b/>"));
    }
}
