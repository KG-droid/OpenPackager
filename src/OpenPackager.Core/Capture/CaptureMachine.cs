using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using OpenPackager.Core.Services;
using OpenPackager.Core.Testing;

namespace OpenPackager.Core.Capture;

/// <summary>A virtual machine of Hyper-V on this computer.</summary>
public sealed record VirtualMachine(string Name, string State, IReadOnlyList<string> Checkpoints) { public override string ToString() => Name; }

/// <summary>Captures a setup in Windows Sandbox or in a Hyper-V virtual machine, so this computer stays as it is.</summary>
[SupportedOSPlatform("windows")]
public sealed class CaptureMachine
{
    private const string Inside = @"C:\OpenPackager";
    private readonly string command;
    private Func<bool> isAlive = () => true;
    private DateTime started;
    private MachineControl? control;
    private int answered;

    /// <summary>Asked when the virtual machine did not accept the password. Without it, the capture fails then.</summary>
    public Func<string, Task<MachineAnswer>>? AskToSignIn { get; set; }

    /// <summary>Holds what the other Windows gets to see.</summary>
    public string Folder { get; }
    private string Job => Path.Combine(Folder, "Job");
    private string ProgramFolder => Path.Combine(Folder, "Program");

    private CaptureMachine(string folder, string command) => (Folder, this.command) = (folder, command);

    /// <param name="setupPath">Empty when the user starts the installation in the machine.</param>
    /// <param name="wholeFolder">Whether the setup needs the files next to it.</param>
    /// <param name="guestArguments">Arguments that make this program call <see cref="CaptureGuest.Run"/>. The shared folder is added to them.</param>
    public static CaptureMachine Prepare(string setupPath, string arguments, bool wholeFolder, string guestArguments, string? folder = null)
    {
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Capture", Guid.NewGuid().ToString("N"));
        var (program, job) = (Directory.CreateDirectory(Path.Combine(folder, "Program")).FullName, Directory.CreateDirectory(Path.Combine(folder, "Job")).FullName);
        var start = CopyProgram(program);
        if (setupPath.Length > 0)
        {
            var target = Directory.CreateDirectory(Path.Combine(job, "Setup")).FullName;
            if (wholeFolder) CopyFolder(Path.GetDirectoryName(Path.GetFullPath(setupPath))!, target); else File.Copy(setupPath, Path.Combine(target, Path.GetFileName(setupPath)), true);
        }
        CaptureState.Write(Path.Combine(job, CaptureGuest.TaskFile), new CaptureTask(Path.GetFileName(setupPath), arguments));
        CaptureState.Write(Path.Combine(job, CaptureGuest.StateFile), new CaptureState(CaptureStep.Starting));
        return new(Path.GetFullPath(folder), $"{Inside}\\Program\\{start} {guestArguments} {Inside}\\Job");
    }

    /// <summary>Copies this program and the .NET it runs on, because a clean Windows has none. Returns how to start it.</summary>
    private static string CopyProgram(string target)
    {
        if (string.IsNullOrEmpty(typeof(object).Assembly.Location))
        {
            // Everything is in one file.
            var name = Path.GetFileName(Environment.ProcessPath!);
            File.Copy(Environment.ProcessPath!, Path.Combine(target, name), true);
            return name;
        }
        CopyFolder(AppContext.BaseDirectory, target);
        var runtime = new DirectoryInfo(Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory()));
        if (runtime.Parent?.Parent is not { Name: "shared", Parent: { } root }) return Path.GetFileName(Environment.ProcessPath!);
        var dotnet = Path.Combine(target, "dotnet");
        CopyFolder(runtime.FullName, Path.Combine(dotnet, "shared", runtime.Parent.Name, runtime.Name));
        CopyFolder(Path.Combine(root.FullName, "host", "fxr", runtime.Name), Path.Combine(dotnet, "host", "fxr", runtime.Name));
        File.Copy(Path.Combine(root.FullName, "dotnet.exe"), Path.Combine(dotnet, "dotnet.exe"), true);
        return $"dotnet\\dotnet.exe {Inside}\\Program\\{System.Reflection.Assembly.GetEntryAssembly()!.GetName().Name}.dll";
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    // ---- Windows Sandbox ----

    public void StartSandbox()
    {
        if (!SandboxTest.IsAvailable) throw new BuildException("Windows Sandbox is not turned on.");
        if (SandboxTest.IsRunning) throw new BuildException("Windows Sandbox is already open. Close it first, because Windows runs one at a time.");
        var path = WriteSandboxFile();
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsSandbox.exe"), $"\"{path}\"") { UseShellExecute = true })?.Dispose();
        started = DateTime.UtcNow;
        isAlive = () => DateTime.UtcNow - started < TimeSpan.FromSeconds(60) || SandboxTest.IsRunning;
    }

    public string WriteSandboxFile()
    {
        var path = Path.Combine(Folder, "Capture.wsb");
        new XElement("Configuration", new XElement("Networking", "Enable"),
            new XElement("MappedFolders", Map(ProgramFolder, Inside + @"\Program", true), Map(Job, Inside + @"\Job", false)),
            new XElement("LogonCommand", new XElement("Command", command))).Save(path);
        return path;
        static XElement Map(string host, string inside, bool readOnly) => new("MappedFolder", new XElement("HostFolder", host), new XElement("SandboxFolder", inside), new XElement("ReadOnly", readOnly ? "true" : "false"));
    }

    // ---- Hyper-V ----

    public static bool HasHyperV => File.Exists(Path.Combine(Environment.SystemDirectory, "vmms.exe"));

    /// <summary>The virtual machines on this computer. Windows shows them only to administrators and to members of the group Hyper-V Administrators.</summary>
    /// <param name="elevate">Asks for administrator rights.</param>
    /// <returns>Null when the user may not see them.</returns>
    public static async Task<IReadOnlyList<VirtualMachine>?> ListAsync(bool elevate, CancellationToken cancellationToken)
    {
        var folder = Directory.CreateTempSubdirectory("openpackager-").FullName;
        try
        {
            var list = Path.Combine(folder, "list.json");
            var script = Path.Combine(folder, "List.ps1");
            File.WriteAllText(script, """
                $ErrorActionPreference = 'Stop'
                $all = @(Get-VM | ForEach-Object { @{ Name = $_.Name; State = "$($_.State)"; Checkpoints = @(Get-VMSnapshot -VMName $_.Name | Sort-Object CreationTime -Descending | ForEach-Object Name) } })
                ConvertTo-Json $all -Depth 4 | Set-Content "$PSScriptRoot\list.json" -Encoding UTF8
                """, new UTF8Encoding(true));
            using var process = StartPowerShell(script, elevate);
            await process.WaitForExitAsync(cancellationToken);
            return File.Exists(list) ? ParseList(File.ReadAllText(list)) : null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; } // The user said no.
        finally { Directory.Delete(folder, true); }
    }
    public static IReadOnlyList<VirtualMachine> ParseList(string json) => [.. JsonSerializer.Deserialize<VirtualMachine[]>(json)!.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <param name="quiet">The setup needs nobody at the machine's screen.</param>
    public void StartHyperV(MachineUse use, bool quiet)
    {
        var script = WriteHyperVFiles(use, quiet);
        try
        {
            var process = StartPowerShell(script, !Environment.IsPrivilegedProcess);
            control = new(Folder, use.Name, process);
            isAlive = () => !control.HasEnded;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new BuildException("Hyper-V needs administrator rights."); }
    }

    internal string WriteHyperVFiles(MachineUse use, bool quiet)
    {
        var parts = command.Split(' ', 2);
        return WriteScript(Folder, new { Kind = "Capture", use.Name, use.Checkpoint, use.SignInMyself, use.TurnOff, Quiet = quiet, Window = !quiet, App = Environment.ProcessId, Program = parts[0], Arguments = parts[1] });
    }

    /// <summary>Writes the script that controls a virtual machine, and what it has to do.</summary>
    internal static string WriteScript(string folder, object settings)
    {
        CaptureState.Write(Path.Combine(folder, "machine.json"), settings);
        var script = Path.Combine(folder, "HyperV.ps1");
        using var source = new StreamReader(typeof(CaptureMachine).Assembly.GetManifestResourceStream("HyperV.ps1")!);
        File.WriteAllText(script, source.ReadToEnd(), new UTF8Encoding(true));
        return script;
    }

    internal static Process StartPowerShell(string script, bool elevate) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\"") { UseShellExecute = elevate, Verb = elevate ? "runas" : "", CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })!;

    // ---- The capture ----

    public CaptureState State => CaptureState.Read<CaptureState>(Path.Combine(Job, CaptureGuest.StateFile)) ?? new(CaptureStep.Starting);

    /// <summary>Waits until the machine has reached a step.</summary>
    public async Task<CaptureState> WaitAsync(Func<CaptureState, bool> until, IProgress<BuildProgress>? progress, CancellationToken cancellationToken)
    {
        CaptureState? told = null;
        while (true)
        {
            // Looked at first, so the last state is not missed when the machine closes right after it.
            var alive = isAlive();
            var state = State;
            if (state.Step == CaptureStep.Failed) throw new BuildException(state.Message);
            if (until(state)) return state;
            if (!alive) throw new BuildException("The machine was closed before the capture was finished.");
            answered = await MachineControl.AnswerAsync(Job, state, answered, AskToSignIn);
            if (state.Message.Length > 0 && state != told) progress?.Report(new((told = state).Message, state.Fraction));
            await Task.Delay(400, cancellationToken);
        }
    }

    /// <summary>Compares now, because the installation is finished.</summary>
    public void Finish() => File.WriteAllText(Path.Combine(Job, CaptureGuest.FinishFile), "");
    public void Choose(IReadOnlyList<CapturedGroup> groups) => CaptureState.Write(Path.Combine(Job, CaptureGuest.ChoiceFile), groups.Select(g => g.Include).ToArray());

    /// <summary>Unpacks the project once it is done, and returns the path of the project file.</summary>
    public string Extract(CaptureState done, string folder)
    {
        ZipFile.ExtractToDirectory(Path.Combine(Job, CaptureGuest.ArchiveFile), folder, true);
        return Path.Combine(folder, done.Project);
    }

    /// <summary>Ends the capture. A Hyper-V machine goes back to its checkpoint. The sandbox stays open until the user closes it.</summary>
    public void Stop() { if (Directory.Exists(Job)) File.WriteAllText(Path.Combine(Job, CaptureGuest.StopFile), ""); }

    /// <summary>Ends the capture and waits until a Hyper-V machine is ready again. Returns how it was left, to tell the user.</summary>
    public async Task<string> EndAsync(CancellationToken cancellationToken)
    {
        if (control is not null) return await control.EndAsync(false, cancellationToken);
        Stop();
        return SandboxTest.IsRunning ? "You can close Windows Sandbox now." : "";
    }

    /// <summary>Deletes what earlier captures left behind.</summary>
    public static void CleanUp()
    {
        var root = Path.GetDirectoryName(ComputerSnapshot.DefaultPath)!;
        if (!Directory.Exists(root)) return;
        foreach (var old in Directory.GetDirectories(root).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-2)))
            try { Directory.Delete(old, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
