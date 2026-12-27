using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.Tests;

/// <summary>Fonts, browser extensions, and what stays closed during the installation.</summary>
public class ExtrasTests
{
    private const string UBlock = "ddkjiahejlhfcafbddmgiahcphecmpfh";
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static async Task<string> Build(Sample sample, string name = "out.msi") =>
        (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token)).Path;

    private static List<string> Order(MsiDocument document) => [.. document.Database.ReadTable("InstallExecuteSequence").OrderBy(r => r.Int("Sequence")).Select(r => r.Text("Action"))];

    /// <summary>Only what is needed to find its name.</summary>
    private static string WriteFont(Sample sample, string file, string name, string kind = "\0\u0001\0\0")
    {
        var text = Encoding.BigEndianUnicode.GetBytes(name);
        var data = new byte[12 + 16 + 6 + 12 + text.Length];
        void Word(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);
        Encoding.Latin1.GetBytes(kind, data.AsSpan());
        Word(4, 1);
        "name"u8.CopyTo(data.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), 28);
        foreach (var (at, value) in new[] { (30, 1), (32, 18), (34, 3), (36, 1), (38, 0x409), (40, 4), (42, text.Length), (44, 0) }) Word(at, value);
        text.CopyTo(data, 46);
        var path = Path.Combine(sample.Folder, file);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string WriteExtension(Sample sample, string id, string manifest, string? messages = null, int version = 3)
    {
        static byte[] Field(int number, byte[] value)
        {
            var bytes = new List<byte>();
            foreach (var n in new[] { number << 3 | 2, value.Length }) { var rest = (uint)n; while (rest > 127) { bytes.Add((byte)(rest & 127 | 128)); rest >>= 7; } bytes.Add((byte)rest); }
            return [.. bytes, .. value];
        }
        var key = id.Chunk(2).Select(c => (byte)((c[0] - 'a') << 4 | c[1] - 'a')).ToArray();
        var header = (byte[])[.. Field(2, Field(1, new byte[300])), .. Field(10000, Field(1, key))];
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
        {
            Add("manifest.json", manifest);
            if (messages is not null) Add("_locales/en/messages.json", messages);
            void Add(string name, string text) { using var writer = new StreamWriter(archive.CreateEntry(name).Open()); writer.Write(text); }
        }
        var path = Path.Combine(sample.Folder, "extension.crx");
        File.WriteAllBytes(path, [.. "Cr24"u8, .. BitConverter.GetBytes(version), .. BitConverter.GetBytes(header.Length), .. header, .. zip.ToArray()]);
        return path;
    }

    // ---- Fonts -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Fonts_are_registered()
    {
        using var sample = new Sample();
        var folder = sample.Project.GetOrAddDirectory("FontsFolder").Id;
        foreach (var (file, name, kind) in new[] { ("a.ttf", "Contoso Sans", "\0\u0001\0\0"), ("b.otf", "Contoso Serif", "OTTO") })
            sample.Project.Files.Add(new() { Id = file, Name = file, DirectoryId = folder, SourcePath = WriteFont(sample, file, name, kind) });
        // Somewhere else, it is a file like any other.
        sample.Project.Files.Add(new() { Id = "own.ttf", Name = "own.ttf", DirectoryId = "INSTALLDIR", SourcePath = Path.Combine(sample.Folder, "a.ttf") });
        using var document = MsiDocument.Open(await Build(sample));
        Assert.Equal([("a.ttf", null), ("b.otf", "Contoso Serif (OpenType)")], document.Database.ReadTable("Font").Select(r => (r.Text("File_"), r.TextOrNull("FontTitle"))).Order());
        var order = Order(document);
        Assert.True(order.IndexOf("InstallFiles") < order.IndexOf("RegisterFonts") && order.IndexOf("UnregisterFonts") < order.IndexOf("RemoveFiles") && order.Contains("UnregisterFonts"));

        document.Model.Files.Remove(document.Model.Files.Single(f => f.Name == "a.ttf"));
        document.Save(Path.Combine(sample.Folder, "less.msi"), CabCompression.MsZip, cancellationToken: Token);
        using var less = MsiDocument.Open(Path.Combine(sample.Folder, "less.msi"));
        Assert.Equal(["b.otf"], less.Database.ReadTable("Font").Select(r => r.Text("File_")));
        var notes = new List<string>();
        Assert.Equal(["b.otf"], Fonts.Of(less.ConvertToProject(Path.Combine(sample.Folder, "imported"), Token, notes)).Select(f => f.Name));
        Assert.DoesNotContain(notes, n => n.Contains("Font", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task An_msix_shares_its_fonts()
    {
        using var sample = new Sample();
        sample.Project.Files.Add(new() { Id = "a", Name = "a.ttf", DirectoryId = sample.Project.GetOrAddDirectory("FontsFolder").Id, SourcePath = WriteFont(sample, "a.ttf", "Contoso Sans") });
        var path = (await new MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "out.msix") }, cancellationToken: Token)).Path;
        using (var document = MsixDocument.Open(path))
        {
            Assert.Contains(@"<uap4:Font File=""VFS\Fonts\a.ttf""", document.GetManifestText());
            var font = Assert.Single(Fonts.Of(document.Model));
            document.Model.Files.Remove(font);
            document.Save(path, cancellationToken: Token);
        }
        using (var document = MsixDocument.Open(path)) Assert.DoesNotContain("sharedFonts", document.GetManifestText());
    }

    [Fact]
    public void Files_that_are_not_fonts_are_found()
    {
        using var sample = new Sample();
        sample.Project.Files.Add(new() { Id = "a", Name = "a.ttf", DirectoryId = sample.Project.GetOrAddDirectory("FontsFolder").Id, SourcePath = sample.Write("a.ttf", "not a font at all, but long enough") });
        Assert.Contains(ProjectValidator.Validate(sample.Project, sample.Paths), d => d is { Severity: Severity.Error, Section: "fonts", ItemId: "a" });
    }

    // ---- Browser extensions ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("https://chromewebstore.google.com/detail/ublock-origin-lite/" + UBlock, "Ublock origin lite", ExtensionSource.ChromeWebStore)]
    [InlineData("chromewebstore.google.com/detail/" + UBlock + "?hl=en", "", ExtensionSource.ChromeWebStore)]
    [InlineData("https://microsoftedge.microsoft.com/addons/detail/a-b/" + UBlock + "#x", "A b", ExtensionSource.EdgeAddons)]
    public void Store_addresses_are_understood(string address, string name, ExtensionSource source) => Assert.Equal((UBlock, name, source), BrowserExtensions.ParseAddress(address));

    [Theory]
    [InlineData("https://example.com/detail/x/" + UBlock)]
    [InlineData(UBlock)]
    [InlineData("https://chromewebstore.google.com/detail/x/short")]
    public void Other_addresses_are_not(string address) => Assert.Null(BrowserExtensions.ParseAddress(address));

    [Fact]
    public void Extension_files_say_what_they_are()
    {
        using var sample = new Sample();
        Assert.Equal(new(UBlock, "Contoso Helper", "1.2.3"), BrowserExtensions.Read(WriteExtension(sample, UBlock, """{ "name": "__MSG_appName__", "version": "1.2.3", "default_locale": "en" }""", """{ "appname": { "message": "Contoso Helper" } }""")));
        Assert.Throws<BuildException>(() => BrowserExtensions.Read(WriteExtension(sample, UBlock, "{}")));
        Assert.Throws<BuildException>(() => BrowserExtensions.Read(WriteExtension(sample, UBlock, """{ "name": "x", "version": "1" }""", version: 2)));
        Assert.Throws<BuildException>(() => BrowserExtensions.Read(sample.Write("bad.crx", "Cr24 but nothing that makes sense")));
        Assert.Throws<BuildException>(() => BrowserExtensions.Read(sample.Write("empty.crx", "")));
    }

    [Fact]
    public async Task Extensions_become_policies()
    {
        using var sample = new Sample();
        sample.Project.BrowserExtensions.Add(new() { Id = "e1", Name = "uBlock", ExtensionId = UBlock });
        sample.Project.BrowserExtensions.Add(new() { Id = "e2", Source = ExtensionSource.File, SourcePath = WriteExtension(sample, new string('a', 31) + "p", """{ "name": "x", "version": "4.5" }"""), InChrome = false });
        using var document = MsiDocument.Open(await Build(sample));
        var values = document.Database.ReadTable("Registry").Where(r => r.Text("Name") == UBlock).ToList();
        Assert.Equal([BrowserExtensions.ChromePolicy, BrowserExtensions.EdgePolicy], values.Select(r => r.Text("Key")).Order());
        // Windows Installer takes brackets for properties, and this is how it leaves them alone.
        var json = values[0].Text("Value").Replace("[\\{]", "{").Replace("[\\}]", "}");
        Assert.Equal("force_installed", JsonDocument.Parse(json).RootElement.GetProperty("installation_mode").GetString());
        Assert.Contains(document.Model.Files, f => f.Name == "extension.crx");
        Assert.Contains(document.Database.ReadTable("CustomAction"), a => a.Text("Target").Contains("version=~4.5~"));
        Assert.Contains(RelatedContent.Find(document.Database, document.Model), r => r is { Section: "extensions", Table: "Registry" });
        Assert.Contains(RelatedContent.Find(document.Database, document.Model), r => r is { Section: "extensions", ActionId: not null });
    }

    [Fact]
    public void Extension_mistakes_are_found()
    {
        using var sample = new Sample();
        var list = sample.Project.BrowserExtensions;
        list.Add(new() { Id = "none", ExtensionId = "x" });
        list.Add(new() { Id = "store", ExtensionId = UBlock, Source = ExtensionSource.EdgeAddons });
        list.Add(new() { Id = "nowhere", ExtensionId = new string('b', 32), InChrome = false, InEdge = false });
        list.Add(new() { Id = "gone", Source = ExtensionSource.File, SourcePath = "gone.crx" });
        var errors = ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi).Where(d => d is { Severity: Severity.Error, Section: "extensions" }).Select(d => d.ItemId).Distinct();
        Assert.Equal(["none", "store", "nowhere", "gone"], errors);
    }

    // ---- Closing programs ---------------------------------------------------------------------------------------------------

    private static void Close(Sample sample)
    {
        sample.Project.Closing.Add(new() { Id = "a", Name = "winword" });
        sample.Project.Closing.Add(new() { Id = "b", Name = "excel.exe", KeepClosed = false, WhenUninstalling = false });
        sample.Project.Closing.Add(new() { Id = "c", Kind = ClosingKind.Service, Name = "Spooler" });
    }

    [Fact]
    public async Task Programs_are_closed_before_the_old_version_goes_and_opened_last()
    {
        using var sample = new Sample(true);
        Close(sample);
        sample.Project.CustomActions.Add(new() { Id = "x", Name = "Mine", Kind = CustomActionKind.RunCommand, Target = "cmd /c rem", Anchor = "InstallFinalize", Position = ActionPosition.Before });
        sample.Project.CustomActions.Add(new() { Id = "y", Name = "Early", Kind = CustomActionKind.RunCommand, Target = "cmd /c rem", Anchor = "InstallInitialize" });
        var path = await Build(sample);
        using var document = MsiDocument.Open(path);
        var order = Order(document);
        var start = order.IndexOf("InstallInitialize");
        Assert.Equal(["OpenPackagerClosing_undo", "OpenPackagerClosing_close", "OpenPackagerClosing_closeRemove", "InstallExecute", "RemoveExistingProducts"], order[(start + 1)..(start + 6)]);
        Assert.True(order.IndexOf("Early") > start + 5);
        Assert.Equal(["Mine", "OpenPackagerClosing_open", "InstallFinalize"], order[(order.IndexOf("InstallFinalize") - 2)..(order.IndexOf("InstallFinalize") + 1)]);
        string Target(string name) => document.Database.ReadTable("CustomAction").Single(a => a.Text("Action") == name).Text("Target");
        Assert.Equal("close \"[ProductName]\" \"+winword.exe|-excel.exe\" \"+Spooler\"", Target("OpenPackagerClosing_close"));
        Assert.Equal("close \"[ProductName]\" \"+winword.exe\" \"+Spooler\"", Target("OpenPackagerClosing_closeRemove"));

        // Opening the package again gives the list back, and changing it changes only that.
        Assert.Equal(["winword", "excel.exe", "Spooler"], document.Model.Closing.Select(c => c.Name));
        Assert.DoesNotContain(document.Model.CustomActions, a => a.Name.StartsWith("OpenPackagerClosing"));
        document.Model.Closing.RemoveAt(0);
        var changed = Path.Combine(sample.Folder, "changed.msi");
        document.Save(changed, CabCompression.MsZip, cancellationToken: Token);
        using (var again = MsiDocument.Open(changed))
        {
            Assert.Equal(["excel.exe", "Spooler"], again.Model.Closing.Select(c => c.Name));
            Assert.Equal(order, Order(again));
            again.Model.Closing.Clear();
            again.Save(Path.Combine(sample.Folder, "none.msi"), CabCompression.MsZip, cancellationToken: Token);
        }
        using var none = MsiDocument.Open(Path.Combine(sample.Folder, "none.msi"));
        Assert.DoesNotContain(none.Database.ReadTable("CustomAction"), a => a.Text("Action").StartsWith("OpenPackagerClosing"));
        Assert.DoesNotContain(none.Database.ReadTable("Binary"), a => a.Text("Name").StartsWith("OpenPackagerClosing"));
    }

    [Fact]
    public async Task Closing_can_be_added_to_an_opened_msi()
    {
        using var sample = new Sample(true);
        using var document = MsiDocument.Open(await Build(sample));
        document.Model.Closing.Add(new() { Id = "a", Name = "winword.exe" });
        var path = Path.Combine(sample.Folder, "with.msi");
        document.Save(path, CabCompression.MsZip, cancellationToken: Token);
        using var with = MsiDocument.Open(path);
        Assert.Equal("winword.exe", Assert.Single(with.Model.Closing).Name);
        var order = Order(with);
        Assert.True(order.IndexOf("OpenPackagerClosing_close") < order.IndexOf("InstallExecute") && order.IndexOf("InstallExecute") < order.IndexOf("RemoveExistingProducts"));
    }

    [Fact]
    public async Task The_warning_knows_which_programs_are_closed()
    {
        using var sample = new Sample();
        Close(sample);
        sample.Project.Warning = new() { Enabled = true, Programs = "teams.exe", OnlyWhenRunning = true };
        using var document = MsiDocument.Open(await Build(sample));
        var stored = document.Database.ReadTable("Property").Single(r => r.Text("Property") == "OpenPackagerWarning").Text("Value");
        Assert.Equal(["teams", "winword", "excel"], JsonSerializer.Deserialize(stored, OpenPackager.Popup.Json.Default.WarningSettings)!.ProgramNames);
        Assert.Equal("teams.exe", document.Model.Warning.Programs);
    }

    [Fact]
    public void Programs_that_windows_needs_stay_open()
    {
        using var sample = new Sample();
        foreach (var (id, kind, name) in new[] { ("explorer", ClosingKind.Program, "Explorer.exe"), ("msi", ClosingKind.Service, "msiserver"), ("empty", ClosingKind.Program, " "), ("path", ClosingKind.Program, @"C:\a.exe"), ("one", ClosingKind.Program, "a"), ("two", ClosingKind.Program, "A.EXE") })
            sample.Project.Closing.Add(new() { Id = id, Kind = kind, Name = name });
        var found = ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi).Where(d => d.Section == "closing").ToList();
        Assert.Equal(["explorer", "msi", "empty", "path", "two"], found.Where(d => d.Severity == Severity.Error).Select(d => d.ItemId));
        Assert.Contains(found, d => d.Severity == Severity.Warning && d.Message.Contains("not told"));

        // The program that does it has lists of its own.
        var source = File.ReadAllText(Path.Combine(FindRepository(), "src/OpenPackager.Msi/Native/Closing.c"));
        foreach (var list in new[] { ("NeverPrograms[]", ClosingKind.Program), ("NeverServices[]", ClosingKind.Service) })
        {
            var text = source[source.IndexOf(list.Item1, StringComparison.Ordinal)..];
            foreach (System.Text.RegularExpressions.Match name in System.Text.RegularExpressions.Regex.Matches(text[..text.IndexOf(';')], "L\"([^\"]+)\"")) Assert.True(ClosingLimits.IsNeeded(new() { Kind = list.Item2, Name = name.Groups[1].Value }), name.Value);
        }
    }

    private static string FindRepository()
    {
        for (var at = AppContext.BaseDirectory; at is not null; at = Path.GetDirectoryName(at)) if (File.Exists(Path.Combine(at, "OpenPackager.slnx"))) return at;
        Assert.Skip("The source code is not here.");
        return "";
    }
}
