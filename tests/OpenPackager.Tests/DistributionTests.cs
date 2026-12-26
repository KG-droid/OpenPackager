using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using OpenPackager.Core.Distribution;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;
using Xunit;

namespace OpenPackager.Tests;

public sealed class DistributionTests
{
    [Fact]
    public async Task Intune_file_can_be_decrypted_with_its_own_key()
    {
        using var sample = new Sample();
        var msi = (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken)).Path;
        using var document = MsiDocument.Open(msi);
        var output = Path.Combine(sample.Folder, "a.intunewin");
        var made = IntunePackage.Create(new(msi, document), output, "MODE=x", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal($"msiexec /i \"{Path.GetFileName(msi)}\" /qn /norestart MODE=x", made.Install);
        Assert.Contains(document.Model.Msi.ProductCode, made.Detection);

        using var zip = ZipFile.OpenRead(output);
        XElement info;
        using (var stream = zip.GetEntry("IntuneWinPackage/Metadata/Detection.xml")!.Open()) info = XElement.Load(stream);
        byte[] Key(string name) => Convert.FromBase64String(info.Element("EncryptionInfo")!.Element(name)!.Value);
        var data = new MemoryStream();
        using (var stream = zip.GetEntry("IntuneWinPackage/Contents/" + info.Element("FileName")!.Value)!.Open()) stream.CopyTo(data);
        var bytes = data.ToArray();
        Assert.Equal(Key("Mac"), bytes[..32]);
        Assert.Equal(Key("Mac"), HMACSHA256.HashData(Key("MacKey"), bytes[32..]));
        Assert.Equal(Key("InitializationVector"), bytes[32..48]);
        using var aes = Aes.Create();
        aes.Key = Key("EncryptionKey");
        var plain = aes.DecryptCbc(bytes[48..], bytes[32..48]);
        Assert.Equal(Key("FileDigest"), SHA256.HashData(plain));
        Assert.Equal(plain.Length, (int)info.Element("UnencryptedContentSize")!);
        using var inner = new ZipArchive(new MemoryStream(plain));
        Assert.Equal(new FileInfo(msi).Length, Assert.Single(inner.Entries).Length);
        Assert.Equal(info.Element("SetupFile")!.Value, inner.Entries[0].Name);
        Assert.Equal(document.PackageCode, info.Element("MsiInfo")!.Element("MsiPackageCode")!.Value);
        Assert.StartsWith("{", document.PackageCode);
    }

    [Fact]
    public void Family_names_match_windows() =>
        Assert.Equal("Microsoft.WindowsTerminal_8wekyb3d8bbwe", ReleasePackage.GetFamilyName("Microsoft.WindowsTerminal", "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"));

    [Fact]
    public async Task Winget_manifest_describes_each_kind_of_package()
    {
        using var sample = new Sample();
        sample.Project.Msi.SetupExe = true;
        var built = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken);
        var msix = (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken)).Path;
        var settings = new Core.Models.DistributionSettings { DownloadUrl = "https://example.com/${Version}/${File}", License = "MIT: yes", ShortDescription = "Says \"hello\": 100 % # not a comment" };
        // Kept when a folder is given, so the manifests can be checked against Microsoft's schema.
        var root = Environment.GetEnvironmentVariable("OPENPACKAGER_TEST_WINGET") is { Length: > 0 } keep ? keep : Path.Combine(sample.Folder, "winget");
        foreach (var path in (string[])[built.Path, built.AlsoCreated[0], msix])
        {
            using Core.PackageDocument document = path == msix ? MsixDocument.Open(path) : MsiDocument.Open(built.Path);
            var folder = WingetManifest.Create(new(path, document), settings, Path.Combine(root, Path.GetExtension(path)[1..]));
            Assert.Equal(["Contoso.ContosoNotes.installer.yaml", "Contoso.ContosoNotes.locale.en-US.yaml", "Contoso.ContosoNotes.yaml"], Directory.GetFiles(folder).Select(Path.GetFileName).Order().Select(n => n!.Replace("ContosoLtd", "Contoso")));
            var text = File.ReadAllText(Directory.GetFiles(folder, "*.installer.yaml")[0]);
            Assert.Contains(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), text);
            Assert.Contains("/Contoso%20Notes-1.2.3-x64" + Path.GetExtension(path), text);
            Assert.Contains(path == msix ? "PackageFamilyName" : document.Model.Msi.ProductCode, text);
        }
        Assert.Throws<BuildException>(() => WingetManifest.Create(new(built.Path, new Core.ProjectDocument(sample.Project)), new(), root));
    }

    [Fact]
    public async Task Update_file_points_at_the_package()
    {
        using var sample = new Sample();
        var msix = (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken)).Path;
        using var document = MsixDocument.Open(msix);
        var settings = new Core.Models.DistributionSettings { UpdateLocation = "https://example.com/app/", UpdateCheckHours = 0, UpdateRequired = true };
        var root = AppInstallerFile.Create(new(msix, document), settings).Root!;
        var main = root.Elements().First();
        Assert.Equal("https://example.com/app/Contoso%20Notes-1.2.3-x64.msix", (string?)main.Attribute("Uri"));
        Assert.Equal(("1.2.3.0", "x64", document.Model.Msix.Publisher), ((string?)main.Attribute("Version"), (string?)main.Attribute("ProcessorArchitecture"), (string?)main.Attribute("Publisher")));
        Assert.Equal("true", (string?)root.Descendants().Single(e => e.Name.LocalName == "OnLaunch").Attribute("ShowPrompt"));
        settings.UpdateLocation = @"\\server\apps\";
        Assert.Equal(@"\\server\apps\Contoso Notes-1.2.3-x64.msix", (string?)AppInstallerFile.Create(new(msix, document), settings).Root!.Elements().First().Attribute("Uri"));
        settings.UpdateLocation = "somewhere";
        Assert.Throws<BuildException>(() => AppInstallerFile.Create(new(msix, document), settings));
    }
}
