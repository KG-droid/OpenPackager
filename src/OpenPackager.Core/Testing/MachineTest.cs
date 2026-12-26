using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using OpenPackager.Core.Capture;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Testing;

/// <summary>Installs a package in a Hyper-V virtual machine. The program stays there to be tried out until <see cref="EndAsync"/>.</summary>
[SupportedOSPlatform("windows")]
public sealed class MachineTest
{
    private readonly SandboxTest files;
    private readonly Process process;

    public string PackageName => files.PackageName;
    public string MachineName { get; }
    /// <summary>The clean state the machine goes back to. Empty when it was used as it was.</summary>
    public string Checkpoint { get; }
    private string Job => Path.Combine(files.Folder, "Job");

    private MachineTest(SandboxTest files, string machine, string checkpoint, Process process) => (this.files, MachineName, Checkpoint, this.process) = (files, machine, checkpoint, process);

    /// <param name="files">The package and its script, from <see cref="SandboxTest.Prepare"/>.</param>
    /// <param name="checkpoint">The clean state to start from. Empty to use the machine as it is now.</param>
    /// <param name="options">The options that <paramref name="files"/> was prepared with.</param>
    /// <param name="window">Opens the machine's screen.</param>
    public static MachineTest Start(SandboxTest files, string machine, string checkpoint, SandboxOptions options, bool window)
    {
        var script = WriteFiles(files, machine, checkpoint, options, window);
        try { return new(files, machine, checkpoint, CaptureMachine.StartPowerShell(script, !Environment.IsPrivilegedProcess)); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new BuildException("Hyper-V needs administrator rights."); }
    }

    /// <summary>Writes what the machine is told to do, and returns the script that does it.</summary>
    public static string WriteFiles(SandboxTest files, string machine, string checkpoint, SandboxOptions options, bool window)
    {
        var job = Directory.CreateDirectory(Path.Combine(files.Folder, "Job")).FullName;
        CaptureState.Write(Path.Combine(job, CaptureGuest.StateFile), new CaptureState(CaptureStep.Starting));
        // Windows installs an MSIX for the user who is signed in, and shows windows only to that user.
        var desktop = options.ShowSetup || Path.GetExtension(files.PackageName).ToLowerInvariant() is ".msix" or ".appx";
        return CaptureMachine.WriteScript(files.Folder, new { Kind = "Test", Name = machine, Checkpoint = checkpoint, Quiet = !desktop, Window = window || desktop, App = Environment.ProcessId, Program = "powershell.exe", Arguments = SandboxTest.ScriptArguments });
    }

    /// <summary>Waits for the installation to finish.</summary>
    public async Task<SandboxResult> WaitAsync(IProgress<BuildProgress>? progress, CancellationToken cancellationToken)
    {
        var said = "";
        while (true)
        {
            // Looked at first, so the last state is not missed when the script ends right after it.
            var ended = process.HasExited;
            var state = CaptureState.Read<CaptureState>(Path.Combine(Job, CaptureGuest.StateFile));
            if (state?.Step == CaptureStep.Failed) throw new BuildException(state.Message);
            if (state?.Step == CaptureStep.Done && files.TryGetResult() is { } result) return result;
            if (ended) throw new BuildException("The test ended before the installation was finished.");
            if (state is { Message.Length: > 0 } && state.Message != said) progress?.Report(new(said = state.Message));
            await Task.Delay(400, cancellationToken);
        }
    }

    /// <summary>Ends the test and waits until the machine is ready again.</summary>
    /// <param name="keep">Leaves the program installed instead of going back to the clean state.</param>
    public async Task EndAsync(bool keep, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Job);
        File.WriteAllText(Path.Combine(Job, keep ? "keep" : CaptureGuest.StopFile), "");
        await process.WaitForExitAsync(cancellationToken);
        var error = Path.Combine(files.Folder, "restore-error.txt");
        if (File.Exists(error)) throw new BuildException($"{MachineName} could not be put back. {File.ReadAllText(error).Trim()}");
    }

    /// <summary>Ends the test without waiting. The machine is put back in the background.</summary>
    public void Stop() { Directory.CreateDirectory(Job); File.WriteAllText(Path.Combine(Job, CaptureGuest.StopFile), ""); }
}
