using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.Tests;

public class ComTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string Library(bool is32Bit = false) => Path.Combine(Windows, is32Bit ? "SysWOW64" : "System32", "scrrun.dll");

    private static async Task<string> Build(Sample sample, string name = "out.msi") =>
        (await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, name) }, cancellationToken: Token)).Path;

    private static FileItem Add(Sample sample, string path, string name = "scrrun.dll")
    {
        var copy = Path.Combine(sample.Folder, name);
        File.Copy(path, copy, true);
        var file = new FileItem { Id = Path.GetFileNameWithoutExtension(name), SourcePath = copy, DirectoryId = PackageProject.InstallDirId, Name = name };
        sample.Project.Files.Add(file);
        return file;
    }

    [Fact]
    public void What_a_library_registers_is_read_without_registering_it()
    {
        using var sample = new Sample();
        var file = Add(sample, Library());
        using var before = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\{0D43FE01-F093-11CF-8940-00A0C9054228}\InprocServer32");
        var known = before?.GetValue(null);
        var content = ComReader.Read(file.SourcePath, PackageArchitecture.X64);
        Assert.Contains("Scripting.FileSystemObject", content.Classes);
        Assert.Contains(content.Values, v => v.Root == RegistryRoot.ClassesRoot && v.Key.EndsWith("InprocServer32") && v.Value.Equals(file.SourcePath, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(known, before?.GetValue(null));
        // Other tests may be reading a library at the same moment.
        Assert.True(SpinWait.SpinUntil(() => { using var left = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\OpenPackager\Com"); return left is null || left.SubKeyCount == 0; }, 20000));
        // The answer is remembered, because every build asks again.
        Assert.Same(content, ComReader.Read(file.SourcePath, PackageArchitecture.X64));
    }

    [Theory]
    [InlineData(false, InstallScope.PerMachine, 2, @"Software\Classes\CLSID\{0D43FE01-F093-11CF-8940-00A0C9054228}\InprocServer32")]
    [InlineData(true, InstallScope.PerMachine, 2, @"Software\Classes\WOW6432Node\CLSID\{0D43FE01-F093-11CF-8940-00A0C9054228}\InprocServer32")]
    [InlineData(false, InstallScope.PerUser, 1, @"Software\Classes\CLSID\{0D43FE01-F093-11CF-8940-00A0C9054228}\InprocServer32")]
    public async Task The_package_registers_a_library(bool is32Bit, InstallScope scope, int root, string key)
    {
        using var sample = new Sample();
        sample.Project.Msi.Scope = scope;
        var file = Add(sample, Library(is32Bit));
        sample.Project.ComLibraries.Add(new() { Id = "com1", FileId = file.Id });
        using var document = MsiDocument.Open(await Build(sample));
        var row = document.Database.ReadTable("Registry").Single(r => r.Text("Key").Equals(key, StringComparison.OrdinalIgnoreCase) && r["Name"] is null);
        Assert.Equal(("[#scrrun]", root), (row.Text("Value"), row.Int("Root")));
        Assert.Equal(document.Database.ReadTable("File").Single(r => r.Text("File") == file.Id).Text("Component_"), row.Text("Component_"));
        // Nothing may still name this computer's folders, and names are shared between 32-bit and 64-bit programs.
        Assert.DoesNotContain(document.Database.ReadTable("Registry"), r => r.Text("Value").Contains(sample.Folder, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(document.Database.ReadTable("Registry"), r => r.Text("Key").Equals(@"Software\Classes\Scripting.FileSystemObject\CLSID", StringComparison.OrdinalIgnoreCase) && r.Text("Value") == "[\\{]0D43FE01-F093-11CF-8940-00A0C9054228[\\}]");
        Assert.DoesNotContain(document.Database.ReadTable("SelfReg"), _ => true);
    }

    [Fact]
    public async Task A_library_can_register_itself()
    {
        using var sample = new Sample();
        var file = Add(sample, Library());
        sample.Project.ComLibraries.Add(new() { Id = "com1", FileId = file.Id, Method = ComRegistration.SelfRegister });
        using var document = MsiDocument.Open(await Build(sample));
        Assert.Equal(file.Id, document.Database.ReadTable("SelfReg").Single().Text("File_"));
        var item = Assert.Single(document.Model.ComLibraries);
        Assert.Equal((file.Id, ComRegistration.SelfRegister, true), (item.FileId, item.Method, item.IsImported));
        // Taking it off the list takes it out of the package, and nothing else.
        document.Model.ComLibraries.Clear();
        var second = Path.Combine(sample.Folder, "second.msi");
        document.Save(second);
        using var again = MsiDocument.Open(second);
        Assert.Empty(again.Database.ReadTable("SelfReg"));
        Assert.Equal(document.Database.ReadTable("File").Count(), again.Database.ReadTable("File").Count());
    }

    [Fact]
    public void Files_that_cannot_be_registered_are_reported()
    {
        using var sample = new Sample();
        var good = Add(sample, Library());
        var text = new FileItem { Id = "text", SourcePath = Path.Combine(sample.Folder, "text.dll"), DirectoryId = PackageProject.InstallDirId, Name = "text.dll" };
        File.WriteAllText(text.SourcePath, "no library");
        sample.Project.Files.Add(text);
        var modern = Add(sample, typeof(MsiBuilder).Assembly.Location, "modern.dll");
        foreach (var id in new[] { good.Id, text.Id, modern.Id, "gone" }) sample.Project.ComLibraries.Add(new() { Id = "com_" + id, FileId = id });
        string[] Problems() => [.. ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi).Where(d => d is { Section: "com", Severity: Severity.Error }).Select(d => d.ItemId!)];
        Assert.Equal(["com_text", "com_modern", "com_gone"], Problems());
        sample.Project.Product.Architecture = PackageArchitecture.X86;
        Assert.Contains("com_scrrun", Problems());
    }

    [Fact]
    public async Task Comments_and_restarts_survive_a_round_trip()
    {
        using var sample = new Sample();
        (sample.Project.Product.Description, sample.Project.Product.Comments, sample.Project.Msi.Restart) = ("A tool", "", RestartBehavior.Never);
        string Property(MsiDocument d, string name) => d.Database.ReadTable("Property").FirstOrDefault(r => r.Text("Property") == name)?.Text("Value") ?? "";
        using (var first = MsiDocument.Open(await Build(sample))) Assert.Equal(("A tool", "ReallySuppress"), (Property(first, "ARPCOMMENTS"), Property(first, "REBOOT")));
        (sample.Project.Product.Comments, sample.Project.Msi.Restart) = ("Packaged by IT", RestartBehavior.Always);
        using var document = MsiDocument.Open(await Build(sample, "b.msi"));
        Assert.Equal(("Packaged by IT", "Force"), (Property(document, "ARPCOMMENTS"), Property(document, "REBOOT")));
        Assert.Equal(("Packaged by IT", "", RestartBehavior.Always), (document.Model.Product.Comments, document.Model.Product.Description, document.Model.Msi.Restart));
        Assert.DoesNotContain(document.Model.Properties, p => p.Name == "REBOOT");
        document.Model.Msi.Restart = RestartBehavior.Default;
        document.Model.Product.Comments = "";
        var saved = Path.Combine(sample.Folder, "c.msi");
        document.Save(saved);
        using var again = MsiDocument.Open(saved);
        Assert.Equal(("", ""), (Property(again, "ARPCOMMENTS"), Property(again, "REBOOT")));
    }
}
