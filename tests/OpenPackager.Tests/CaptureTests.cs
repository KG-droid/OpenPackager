using Microsoft.Win32;
using OpenPackager.Core.Capture;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using Xunit;

namespace OpenPackager.Tests;

public sealed class CaptureTests
{
    private sealed record Cleanup(string Folder) : IDisposable { public void Dispose() => Directory.Delete(Folder, true); }

    [Fact]
    public async Task Changes_become_a_project_that_builds()
    {
        using var sample = new Sample();
        // Stands in for Program Files, which needs administrator rights.
        var programs = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")).FullName;
        var home = Path.Combine(programs, "Capture Test " + Guid.NewGuid().ToString("N")[..6]);
        var id = Path.GetFileName(home);
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
        var scope = CaptureScope.Default() with { Folders = [programs], FlatFolders = [], Keys = [@"HKCU\Software"] };
        try
        {
            var before = ComputerSnapshot.Take(scope, cancellationToken: TestContext.Current.CancellationToken);
            Directory.CreateDirectory(Path.Combine(home, "data"));
            File.WriteAllText(Path.Combine(home, "app.exe"), "program");
            File.WriteAllText(Path.Combine(home, "data", "a[1].txt"), "text");
            File.WriteAllText(Path.Combine(home, "unins000.exe"), "uninstaller");
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\{id}"))
            {
                key.SetValue("Path", home + @"\data"); key.SetValue("Other", home + @"2\x"); key.SetValue("Number", unchecked((int)0xFFFFFFFE), RegistryValueKind.DWord); key.SetValue("Braces", "{a} [b]");
                key.SetValue("Expand", "%TEMP%", RegistryValueKind.ExpandString); key.SetValue("Many", new[] { "1", "2" }); key.CreateSubKey("Empty").Dispose();
            }
            using (var key = Registry.CurrentUser.CreateSubKey(uninstall + id)) { key.SetValue("DisplayName", "Capture Test 4.5"); key.SetValue("DisplayVersion", "4.5"); key.SetValue("Publisher", "Contoso"); key.SetValue("InstallLocation", home + "\\"); key.SetValue("UninstallString", $"\"{home}\\unins000.exe\""); }

            // The snapshot survives a restart of Windows.
            var file = Path.Combine(sample.Folder, "before.bin");
            before.Save(file);
            var changes = CapturedChanges.Find(ComputerSnapshot.Load(file), ComputerSnapshot.Take(scope, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("Capture Test 4.5", changes.Program?.Name);
            Assert.Contains(changes.Groups, g => g.Kind == CapturedKind.Files && g.Name == home && g.Items.Count == 2);

            foreach (var group in changes.Groups) group.Include = group.Name == home || group.Name.EndsWith(id);
            var notes = new List<string>();
            var path = CaptureProject.Save(changes, Path.Combine(sample.Folder, "project"), notes, cancellationToken: TestContext.Current.CancellationToken);
            var project = ProjectSerializer.Load(path);
            Assert.Equal(("Capture Test", "4.5.0", "Contoso", InstallScope.PerUser), (project.Product.Name, project.Product.Version, project.Product.Manufacturer, project.Msi.Scope));
            Assert.Equal(["a[1].txt", "app.exe"], project.Files.Select(f => f.Name).Order());
            Assert.Equal(Path.Combine("Local AppData", "Programs", id, "data"), project.GetDisplayPath(project.Files.Single(f => f.Name == "a[1].txt").DirectoryId));
            string Value(string name) => project.Registry.Single(r => r.Name == name).Value;
            Assert.Equal(("[INSTALLDIR]data", home + @"2\x", "4294967294", @"[\{]a[\}] [\[]b[\]]", "%TEMP%", "1\n2"), (Value("Path"), Value("Other"), Value("Number"), Value("Braces"), Value("Expand"), Value("Many")));
            Assert.Contains(project.Registry, r => r.Key.EndsWith("Empty") && r.KeyAction == "+");
            Assert.DoesNotContain(project.Registry, r => r.Key.Contains("Uninstall"));

            project.Formats = PackageFormats.Msi;
            Assert.True(File.Exists((await new MsiBuilder().BuildAsync(project, new PathResolver(Path.GetDirectoryName(path)!), new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken)).Path));
        }
        finally
        {
            if (Directory.Exists(home)) Directory.Delete(home, true);
            Registry.CurrentUser.DeleteSubKeyTree($@"Software\{id}", false);
            Registry.CurrentUser.DeleteSubKeyTree(uninstall + id, false);
        }
    }

    [Fact]
    public async Task A_machine_captures_through_a_shared_folder()
    {
        using var sample = new Sample();
        var cancel = TestContext.Current.CancellationToken;
        // The temporary folder can be a short name such as RUNNER~1, which no installer uses.
        var programs = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capture Test " + Guid.NewGuid().ToString("N")[..6])).FullName;
        using var cleanUp = new Cleanup(programs);
        var setup = Path.Combine(sample.Folder, "setup.cmd");
        File.WriteAllText(setup, "exit 0");
        var machine = CaptureMachine.Prepare(setup, "/quiet", false, "capture guest", Path.Combine(sample.Folder, "machine"));
        var job = Path.Combine(machine.Folder, "Job");
        Assert.True(File.Exists(Path.Combine(job, "Setup", "setup.cmd")));
        Assert.Contains(@"C:\OpenPackager\Job", File.ReadAllText(machine.WriteSandboxFile()));
        Assert.True(Directory.EnumerateFiles(Path.Combine(machine.Folder, "Program"), "dotnet.exe", SearchOption.AllDirectories).Any() || Directory.GetFiles(Path.Combine(machine.Folder, "Program")).Length > 0);

        // The guest runs here instead of in another Windows.
        var guest = Task.Run(() => CaptureGuest.Run(job, new CaptureScope([programs], [], [], []), Path.Combine(sample.Folder, "before.bin")), cancel);
        await machine.WaitAsync(s => s.Step == CaptureStep.Installing, null, cancel);
        Assert.Equal(0, (await machine.WaitAsync(s => s.SetupCode is not null, null, cancel)).SetupCode);
        foreach (var name in (string[])["Contoso", "Junk"]) { Directory.CreateDirectory(Path.Combine(programs, name)); File.WriteAllText(Path.Combine(programs, name, "app.exe"), name); }
        machine.Finish();
        var review = await machine.WaitAsync(s => s.Step == CaptureStep.Review, null, cancel);
        Assert.NotEmpty(review.Groups);
        machine.Choose(review.Groups);
        var target = Path.Combine(sample.Folder, "result");
        var project = ProjectSerializer.Load(machine.Extract(await machine.WaitAsync(s => s.Step == CaptureStep.Done, null, cancel), target));
        Assert.Equal(2, project.Files.Count);
        Assert.All(project.Files, f => Assert.True(File.Exists(Path.Combine(target, f.SourcePath))));
        Assert.Equal(0, await guest);

        Assert.Equal(["A", "B"], CaptureMachine.ParseList("""[{"Name":"B","State":"Off","Checkpoints":["Clean"]},{"Name":"A","State":"Running","Checkpoints":[]}]""").Select(v => v.Name));
    }

    [Fact]
    public void Noise_from_windows_is_left_out()
    {
        var scope = CaptureScope.Default();
        foreach (var key in (string[])[@"HKLM\SOFTWARE\Contoso\App", @"HKLM\SOFTWARE\Microsoft", @"HKLM\SOFTWARE\Microsoft\Windows", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Office\Word\Addins\X", @"HKLM\SOFTWARE\MicrosoftLike", @"HKLM\SOFTWARE\Classes\.abc", @"HKLM\SYSTEM\CurrentControlSet\Services\Contoso"])
            Assert.True(scope.IncludesKey(key), key);
        foreach (var key in (string[])[@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer", @"HKLM\SOFTWARE\Microsoft\Cryptography", @"HKCU\Software\Classes\Local Settings\X", @"HKLM\SOFTWARE\Classes\AppXabc", @"HKLM\SYSTEM\CurrentControlSet\Services\cbdhsvc_4f2a1", @"HKLM\SYSTEM\CurrentControlSet\Services\disk\Enum"])
            Assert.False(scope.IncludesKey(key), key);
    }
}
