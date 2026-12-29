using System.Diagnostics;
using System.Xml.Linq;
using OpenPackager.Core.Services;
using OpenPackager.Core.Testing;
using Xunit;

namespace OpenPackager.Tests;

public sealed class InstallLogTests
{
    private const string FailedAction = """
        === Verbose logging started: 26/12/2026  10:21:29  Build type: SHIP UNICODE 5.00.10011.00 ===
        MSI (s) (A4:B8) [10:21:29:100]: Note: 1: 2262 2: Error 3: -2147287038
        Property(S): ProductName = Contoso Notes
        Property(S): ProductVersion = 1.2.3
        Action start 10:21:30: INSTALL.
        Action start 10:21:30: CostInitialize.
        Action ended 10:21:30: CostInitialize. Return value 1.
        Action start 10:21:31: InstallFinalize.
        MSI (s) (A4:B8) [10:21:35:000]: Executing op: ActionStart(Name=WarmUp,,)
        CustomAction WarmUp returned actual error code 5 (note this may not be 100% accurate if translation happened inside sandbox)
        MSI (s) (A4:B8) [10:21:35:200]: Note: 1: 1722 2: WarmUp 3: C:\Program Files\Contoso\ 4: "C:\x.exe" /warmup
        MSI (s) (A4:B8) [10:21:35:200]: Product: Contoso Notes -- Error 1722. There is a problem with this Windows Installer package. A program run as part of the setup did not finish as expected. Action WarmUp, location: C:\Program Files\Contoso\, command: "C:\x.exe" /warmup

        Error 1722. There is a problem with this Windows Installer package. A program run as part of the setup did not finish as expected. Action WarmUp, location: C:\Program Files\Contoso\, command: "C:\x.exe" /warmup
        Action ended 10:21:35: InstallFinalize. Return value 3.
        MSI (s) (A4:B8) [10:21:36:000]: Note: 1: 1402 2: UNKNOWN\Installer 3: 2
        Action ended 10:21:36: INSTALL. Return value 3.
        MSI (s) (A4:B8) [10:21:36:100]: MainEngineThread is returning 1603
        """;

    [Fact]
    public void Finds_the_step_that_failed_and_explains_it()
    {
        var log = InstallLog.Parse(FailedAction);
        Assert.Equal((InstallOutcome.Failed, 1603, "InstallFinalize"), (log.Outcome, log.ExitCode, log.FailedStep?.Name));
        Assert.Equal("Contoso Notes 1.2.3 failed at step InstallFinalize.", log.Summary);
        Assert.Equal(["WarmUp", "1722"], log.Explanations.Select(e => e.Code));
        Assert.StartsWith("Error 1722.", log.Message);
        Assert.Contains("returned actual error code 5", log.Text.Split('\n')[log.KeyLine - 1]);
        Assert.Equal(TimeSpan.FromSeconds(4), log.FailedStep!.Duration);
        Assert.Equal(["INSTALL", "CostInitialize", "InstallFinalize"], log.Steps.Select(s => s.Name));
    }

    [Fact]
    public void Reads_logs_in_other_languages()
    {
        var log = InstallLog.Parse("""
            Aktion gestartet um 23:59:58: InstallFiles.
            MSI (s) (A4:B8) [23:59:59:000]: Note: 1: 1303 2: C:\Program Files\Contoso
            Aktion beendet um 00:00:03: InstallFiles. Rückgabewert 3.
            Aktion beendet um 00:00:03: INSTALL. Rückgabewert 3.
            """);
        Assert.Equal((InstallOutcome.Failed, "InstallFiles", "1303"), (log.Outcome, log.FailedStep?.Name, log.Explanations.Single().Code));
        Assert.Equal(TimeSpan.FromSeconds(5), log.FailedStep!.Duration);
    }

    [Fact]
    public void Shows_the_packages_own_message_for_a_requirement()
    {
        var log = InstallLog.Parse("""
            Action start 9:01:02: LaunchConditions.
            MSI (s) (28:14) [09:01:02:311]: Product: Contoso Notes -- Contoso Notes needs a 64-bit version of Windows.

            Contoso Notes needs a 64-bit version of Windows.
            Action ended 9:01:02: LaunchConditions. Return value 3.
            """);
        Assert.Equal("Contoso Notes needs a 64-bit version of Windows.", log.Message);
        Assert.Equal("LaunchConditions", log.Explanations.Single().Code);
    }

    [Theory]
    [InlineData("MSI (c) (1:2) [1]: MainEngineThread is returning 0", InstallOutcome.Succeeded)]
    [InlineData("MSI (c) (1:2) [1]: MainEngineThread is returning 3010", InstallOutcome.Succeeded)]
    [InlineData("MSI (c) (1:2) [1]: MainEngineThread is returning 1602", InstallOutcome.Cancelled)]
    [InlineData("Just some text", InstallOutcome.Unknown)]
    [InlineData("", InstallOutcome.Unknown)]
    public void Reads_the_outcome(string text, InstallOutcome expected) => Assert.Equal(expected, InstallLog.Parse(text).Outcome);

    [Fact]
    public void Explains_msix_errors()
    {
        var log = InstallLog.Parse("Deployment failed with HRESULT: 0x800B0109, A certificate chain processed, but terminated in a root certificate which is not trusted.", unchecked((int)0x800B0109));
        Assert.Equal((InstallOutcome.Failed, "0x800B0109"), (log.Outcome, log.Explanations.Single().Code));
        Assert.Equal("0x80073CF3", InstallLog.Parse("", unchecked((int)0x80073CF3)).Explanations.Single().Code);
    }

    [Fact]
    public async Task Sandbox_gets_the_package_and_a_script()
    {
        using var sample = new Sample();
        var path = (await new Msi.MsiBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions { OutputPath = Path.Combine(sample.Folder, "it's a & test.msi") }, cancellationToken: TestContext.Current.CancellationToken)).Path;
        var folder = Path.Combine(sample.Folder, "sandbox & more");
        var test = SandboxTest.Prepare(path, new() { Network = false, Arguments = "MODE=\"a b\"" }, folder);
        var config = XDocument.Load(test.ConfigPath).Root!;
        Assert.Equal("Disable", config.Element("Networking")!.Value);
        Assert.Equal(["true", "false"], config.Descendants("ReadOnly").Select(e => e.Value));
        Assert.All(config.Descendants("HostFolder"), h => Assert.True(Directory.Exists(h.Value)));
        Assert.True(File.Exists(Path.Combine(folder, "Package", "it's a & test.msi")));
        Assert.Contains("'it''s a & test.msi'", File.ReadAllText(Path.Combine(folder, "Package", "Test.ps1")));
        Assert.Null(test.TryGetResult());
        File.WriteAllText(Path.Combine(folder, "Results", "result.json"), "{ \"ExitCode\": 1603 }");
        Assert.Equal(1603, test.TryGetResult()!.ExitCode);
        // The same files go to a virtual machine.
        MachineTest.WriteFiles(test, new("Windows \"11\"", "Clean", TurnOff: true), new(), false);
        var machine = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "machine.json"))).RootElement;
        Assert.Equal(("Test", "Windows \"11\"", "Clean", true, false), (machine.GetProperty("Kind").GetString(), machine.GetProperty("Name").GetString(), machine.GetProperty("Checkpoint").GetString(), machine.GetProperty("Quiet").GetBoolean(), machine.GetProperty("Window").GetBoolean()));
        Assert.Equal((false, true), (machine.GetProperty("SignInMyself").GetBoolean(), machine.GetProperty("TurnOff").GetBoolean()));
        Assert.Contains("Test-Package", File.ReadAllText(Path.Combine(folder, "HyperV.ps1")));
        // An unsigned MSIX could never install there.
        var msix = (await new Msix.MsixBuilder().BuildAsync(sample.Project, sample.Paths, new BuildOptions(), cancellationToken: TestContext.Current.CancellationToken)).Path;
        Assert.Contains("not signed", Assert.Throws<BuildException>(() => SandboxTest.Prepare(msix, new(), folder)).Message);
    }
}
