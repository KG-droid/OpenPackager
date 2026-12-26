using System.Diagnostics;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using Xunit;

namespace OpenPackager.Tests;

public sealed class SetupExeTests
{
    [Fact]
    public async Task Setup_program_carries_the_msi_and_its_version()
    {
        using var sample = new Sample();
        sample.Project.Msi.SetupExe = true;
        var result = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken);
        var exe = Assert.Single(result.AlsoCreated);
        Assert.Equal(Path.ChangeExtension(result.Path, ".exe"), exe);
        var (msi, setup) = (await File.ReadAllBytesAsync(result.Path, TestContext.Current.CancellationToken), await File.ReadAllBytesAsync(exe, TestContext.Current.CancellationToken));
        Assert.Equal(msi, setup[^msi.Length..]);
        var version = FileVersionInfo.GetVersionInfo(exe);
        Assert.Equal(("Contoso Notes", "Contoso Notes Setup", "Contoso Ltd", 1, 2, 3), (version.ProductName, version.FileDescription, version.CompanyName, version.FileMajorPart, version.FileMinorPart, version.FileBuildPart));
    }

    [Fact]
    public async Task Setup_program_stops_when_a_prerequisite_fails()
    {
        Assert.SkipUnless(Sample.IsWine, "Changes the computer; the install test covers this on Windows.");
        using var sample = new Sample();
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        File.Copy(cmd, Path.Combine(sample.Folder, "need.exe"));
        var marker = Path.Combine(sample.Folder, "ran.txt");
        sample.Project.Msi.Scope = InstallScope.PerUser;
        sample.Project.Prerequisites.Add(new() { Id = "have", Name = "Windows", Check = PrerequisiteCheck.File, Location = @"%SystemRoot%\System32\kernel32.dll", Source = PrerequisiteSource.Include, SourcePath = "need.exe", Arguments = "/c exit 9" });
        sample.Project.Prerequisites.Add(new() { Id = "need", Name = "Something", Check = PrerequisiteCheck.Registry, Location = @"SOFTWARE\Contoso\Missing", Source = PrerequisiteSource.Include, SourcePath = "need.exe", Arguments = $"/c echo ran> \"{marker}\" & exit 7" });
        var result = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken);
        var setup = result.AlsoCreated.Single();
        // The first one is there already, so only the second one runs, and its code is not a success.
        Assert.Equal(1603, await Run(setup, "/quiet"));
        Assert.True(File.Exists(marker));
        Assert.Empty(Directory.GetDirectories(Path.GetTempPath(), "opkg-????????????????"));
    }

    [Fact]
    public async Task Large_packages_get_cabinets_next_to_them()
    {
        using var sample = new Sample();
        sample.Project.Msi.SetupExe = true;
        var result = await new MsiBuilder { EmbedLimit = 10 }.BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(".cab files next to the MSI"));
        Assert.Equal([".exe", ".cab"], result.AlsoCreated.Select(Path.GetExtension));
        Assert.All(result.AlsoCreated, f => Assert.True(File.Exists(f)));
        // The setup program holds both.
        var cabinet = await File.ReadAllBytesAsync(result.AlsoCreated[1], TestContext.Current.CancellationToken);
        Assert.Equal(cabinet, (await File.ReadAllBytesAsync(result.AlsoCreated[0], TestContext.Current.CancellationToken))[^cabinet.Length..]);
        using var document = MsiDocument.Open(result.Path);
        Assert.False(document.Model.Msi.EmbedCabinets);
        var folder = Path.Combine(sample.Folder, "unpacked");
        Directory.CreateDirectory(folder);
        document.ExtractFiles(f => Path.Combine(folder, f.Id), TestContext.Current.CancellationToken);
        Assert.Contains(Directory.EnumerateFiles(folder), f => File.ReadAllText(f) == "Hello from the package");
    }

    [Fact]
    public async Task Extras_can_be_left_out()
    {
        Assert.SkipUnless(Sample.IsWine, "Changes the computer; the install test covers this on Windows.");
        using var sample = new Sample();
        var other = Directory.CreateDirectory(Path.Combine(sample.Folder, "other")).FullName;
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(other, "extra.exe"));
        var marker = Path.Combine(sample.Folder, "ran.txt");
        sample.Project.Msi.Scope = InstallScope.PerUser;
        sample.Project.Prerequisites.Add(new() { Id = "extra", Name = "Large thing", Location = @"SOFTWARE\Contoso\Missing", Source = PrerequisiteSource.Beside, SourcePath = "other/extra.exe", Arguments = $"/c echo ran> \"{marker}\" & exit 9", Optional = true });
        // Stops setup before it gets to the package.
        sample.Project.Prerequisites.Add(new() { Id = "stop", Name = "Stop", Location = @"SOFTWARE\Contoso\Missing", Source = PrerequisiteSource.Include, SourcePath = "other/extra.exe", Arguments = "/c exit 7" });
        var result = await new MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken);
        var (setup, extra) = (result.AlsoCreated[0], result.AlsoCreated[1]);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(setup)!, "extra.exe"), extra);
        Assert.Equal(1603, await Run(setup, "/quiet /extras=none"));
        Assert.False(File.Exists(marker));
        Assert.Equal(1603, await Run(setup, "/quiet"));
        Assert.True(File.Exists(marker));
        Assert.True(File.Exists(extra));
        // Only the expected file runs.
        File.Delete(marker);
        await File.AppendAllTextAsync(extra, "changed", TestContext.Current.CancellationToken);
        Assert.Equal(1603, await Run(setup, "/quiet"));
        Assert.False(File.Exists(marker));
    }

    private static async Task<int> Run(string path, string arguments)
    {
        using var process = Process.Start(path, arguments);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return process.ExitCode;
    }

    [Fact]
    public void Presets_are_complete()
    {
        foreach (var architecture in Enum.GetValues<PackageArchitecture>())
        {
            using var sample = new Sample();
            foreach (var preset in PrerequisitePresets.For(architecture)) sample.Project.Prerequisites.Add(preset);
            Assert.DoesNotContain(ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi), d => d.Severity == Severity.Error);
        }
    }

    [Fact]
    public void Downloads_must_be_safe()
    {
        using var sample = new Sample();
        sample.Project.Prerequisites.Add(new() { Id = "a", Name = "A", Location = "SOFTWARE\\A", Url = "http://example.com/a.exe", Signer = "A" });
        sample.Project.Prerequisites.Add(new() { Id = "b", Name = "B", Location = "SOFTWARE\\B", Url = "https://example.com/b.exe" });
        var problems = ProjectValidator.Validate(sample.Project, sample.Paths, PackageFormats.Msi).Where(d => d.Severity == Severity.Error).Select(d => d.ItemId);
        Assert.Equal(["a", "b"], problems);
    }
}
