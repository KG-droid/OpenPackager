using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

public class MsixTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, string name = "out.msix")
    {
        if (Sample.IsWine) sample.Project.Registry.Clear(); // Wine does not implement private registry hives.
        var result = await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token);
        // Lets CI and local runs hand packages to other tools for a second opinion.
        if (Environment.GetEnvironmentVariable("OPENPACKAGER_TEST_OUTPUT") is { Length: > 0 } keep) File.Copy(result.Path, Path.Combine(keep, $"{TestContext.Current.TestMethod?.MethodName}-{name}"), true);
        return result.Path;
    }

    [Fact]
    public async Task Block_map_matches_the_package_content()
    {
        using var sample = new Sample(true);
        sample.Write("data/big.txt", string.Concat(Enumerable.Range(0, 60000).Select(i => i + ",")));
        var path = await Build(sample);
        using var zip = ZipFile.OpenRead(path);
        XNamespace ns = "http://schemas.microsoft.com/appx/2010/blockmap";
        using var stream = zip.GetEntry("AppxBlockMap.xml")!.Open();
        var map = XDocument.Load(stream);
        foreach (var file in map.Root!.Elements(ns + "File"))
        {
            var entry = zip.GetEntry(MsixArchive.EncodePath((string)file.Attribute("Name")!))!;
            using var content = entry.Open();
            var buffer = new byte[65536];
            foreach (var block in file.Elements(ns + "Block"))
            {
                var read = content.ReadAtLeast(buffer, buffer.Length, false);
                Assert.Equal((string)block.Attribute("Hash")!, Convert.ToBase64String(SHA256.HashData(buffer.AsSpan(0, read))));
            }
            Assert.Equal(-1, content.ReadByte());
        }
        Assert.Equal(zip.Entries.Count - 2, map.Root.Elements().Count());
    }

    [Fact]
    public async Task Manifest_contains_the_projects_extensions()
    {
        using var sample = new Sample(true);
        sample.Project.Services[0].Dependencies = "Tcpip";
        sample.Project.Applications[0].RunAtLogon = true;
        using var document = MsixDocument.Open(await Build(sample));
        var text = document.GetManifestText();
        foreach (var expected in (string[])["Alias=\"notes.exe\"", ".cnote", "Name=\"contoso\"", "Name=\"ContosoNotes\"", "runFullTrust", "packagedServices", "internetClient", "StartupTask", "1.2.3.0"]) Assert.Contains(expected, text);
        Assert.Equal("Contoso Notes", document.Model.Applications.Single().DisplayName);
        Assert.Equal("Notes.exe", document.Model.Files.Single(f => f.Id == document.Model.Applications[0].FileId).Name);
        Assert.Equal("Tcpip", document.Model.Services.Single().Dependencies);
    }

    [Fact]
    public async Task Firewall_rules_can_be_added_and_removed()
    {
        using var sample = new Sample(true);
        sample.Project.FirewallRules.Add(new() { Id = "b", Name = "Blocked", FileId = "NotesExe", Action = FirewallAction.Block });
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msix), d => d.Section == "firewall" && d.Message.Contains("blocks connections"));
        var path = await Build(sample);
        using (var document = MsixDocument.Open(path))
        {
            // Two port ranges on two kinds of network.
            Assert.Equal(["8080", "8080", "9000-9010", "9000-9010"], document.Model.FirewallRules.Select(r => r.Ports).Order());
            Assert.All(document.Model.FirewallRules, r => Assert.True(!r.OnPublic && r.FileId.Length > 0));
            foreach (var rule in document.Model.FirewallRules.Where(r => r.Ports == "8080").ToList()) document.Model.FirewallRules.Remove(rule);
            document.Model.FirewallRules.Add(new() { Id = "new", Name = "x", FileId = document.Model.Applications[0].FileId, Protocol = FirewallProtocol.Udp, Direction = FirewallDirection.Outbound, OnPublic = true });
            document.Save(path, cancellationToken: Token);
        }
        using (var document = MsixDocument.Open(path))
        {
            Assert.Equal(3, document.Model.FirewallRules.Count);
            Assert.Single(document.Model.FirewallRules, r => r is { Protocol: FirewallProtocol.Udp, Direction: FirewallDirection.Outbound, OnPublic: true, Ports: "" });
            document.Model.FirewallRules.Clear();
            document.Save(path, cancellationToken: Token);
        }
        using (var document = MsixDocument.Open(path)) Assert.DoesNotContain("Extensions><desktop2", document.GetManifestText().Replace("\r", "").Replace("\n", "").Replace(" ", ""));
    }

    [Fact]
    public async Task Opening_and_saving_preserves_the_manifest_and_files()
    {
        using var sample = new Sample(true);
        var path = await Build(sample);
        var copy = Path.Combine(sample.Folder, "copy.msix");
        string before;
        using (var document = MsixDocument.Open(path)) { before = document.GetManifestText(); document.Save(copy, cancellationToken: Token); }
        using (var document = MsixDocument.Open(copy)) Assert.Equal(before, document.GetManifestText());
        using var a = ZipFile.OpenRead(path);
        using var b = ZipFile.OpenRead(copy);
        Assert.Equal(a.Entries.Select(e => (e.FullName, e.Length, e.Crc32)).Where(e => e.FullName is not "AppxBlockMap.xml").Order(), b.Entries.Select(e => (e.FullName, e.Length, e.Crc32)).Where(e => e.FullName is not "AppxBlockMap.xml").Order());
    }

    [Fact]
    public async Task Unknown_manifest_content_survives_editing()
    {
        using var sample = new Sample();
        var path = await Build(sample);
        using (var document = MsixDocument.Open(path))
        {
            document.SetManifestText(document.GetManifestText().Replace("</Applications>", "</Applications><Extensions><Extension Category=\"windows.custom\" /></Extensions>"));
            document.Model.Product.Version = "9.8.7.0";
            document.Model.Applications[0].ExecutionAlias = "";
            document.Model.Files.Add(new() { Id = "new", SourcePath = sample.Write("added file.txt", "added"), Name = "added file.txt", DirectoryId = "INSTALLDIR" });
            document.Model.Protocols.Add(new() { Id = "p", Scheme = "hello", FileId = document.Model.Applications[0].FileId });
            document.Save(path, cancellationToken: Token);
        }
        using (var document = MsixDocument.Open(path))
        {
            var text = document.GetManifestText();
            Assert.Contains("windows.custom", text);
            Assert.Contains("9.8.7.0", text);
            Assert.DoesNotContain("notes.exe", text);
            Assert.Contains("hello", text);
            Assert.Contains(document.Model.Files, f => f.Name == "added file.txt");
        }
    }

    [Fact]
    public async Task Registry_values_are_stored_in_hives()
    {
        Assert.SkipWhen(Sample.IsWine, "Wine does not implement private registry hives.");
        using var sample = new Sample(true);
        using var document = MsixDocument.Open(await Build(sample));
        Assert.Null(document.RegistryProblem);
        Assert.Equal("4294967295", document.Model.Registry.Single(r => r.Name == "Count").Value);
        Assert.Equal("one\ntwo\nthree", document.Model.Registry.Single(r => r.Name == "List").Value);
    }

    [Theory]
    [InlineData(@"a b\c+d[1].txt", "a%20b/c%2Bd%5B1%5D.txt")]
    [InlineData("é.txt", "%C3%A9.txt")]
    public void Names_are_percent_encoded(string path, string expected) => Assert.Equal(expected, MsixArchive.EncodePath(path));
}
