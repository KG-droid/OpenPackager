using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Capture;

public enum CaptureStep { Starting, Looking, Installing, Comparing, Review, Creating, Done, Failed }

/// <summary>What the capture in the sandbox or virtual machine is doing. It is passed on as a file.</summary>
public sealed record CaptureState(CaptureStep Step, string Message = "")
{
    /// <summary>How far this step is, from 0 to 1.</summary>
    public double? Fraction { get; init; }
    /// <summary>The setup's exit code, once it has ended.</summary>
    public int? SetupCode { get; init; }
    public string ProgramName { get; init; } = "";
    public IReadOnlyList<CapturedGroup> Groups { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    /// <summary>The name of the project file in the archive.</summary>
    public string Project { get; init; } = "";

    /// <summary>What stands in the way of getting into the virtual machine. Answered with a <see cref="MachineAnswer"/>.</summary>
    public string Question { get; init; } = "";
    /// <summary>Counts the questions, because the same one can come again.</summary>
    public int Asked { get; init; }

    internal static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    internal static void Write<T>(string path, T value)
    {
        // The name changes last, so nobody reads half a file.
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Options));
        for (var attempt = 0; ; attempt++)
            try { File.Move(path + ".tmp", path, true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 50) { Thread.Sleep(100); } // The other side is reading it.
    }

    internal static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

internal sealed record CaptureTask(string Setup, string Arguments);

/// <summary>The part of a capture that runs inside the sandbox or virtual machine. It and the computer outside talk through files in one folder.</summary>
[SupportedOSPlatform("windows")]
public static class CaptureGuest
{
    internal const string StateFile = "state.json", TaskFile = "task.json", ChoiceFile = "choice.json", FinishFile = "finish", StopFile = "stop", ArchiveFile = "project.zip";

    /// <param name="folder">The folder that both sides see.</param>
    /// <param name="scope">What to compare. Everything when it is null.</param>
    public static int Run(string folder, CaptureScope? scope = null, string? snapshotPath = null)
    {
        var statePath = Path.Combine(folder, StateFile);
        snapshotPath ??= ComputerSnapshot.DefaultPath;
        CaptureState state = CaptureState.Read<CaptureState>(statePath) ?? new(CaptureStep.Looking);
        void Report(CaptureState next) => CaptureState.Write(statePath, state = next);
        try
        {
            scope ??= CaptureScope.Default();
            scope = scope with { SkippedFolders = [.. scope.SkippedFolders, Path.GetFullPath(folder), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)] };
            var task = CaptureState.Read<CaptureTask>(Path.Combine(folder, TaskFile)) ?? throw new BuildException("The capture's instructions are missing.");

            // A setup may restart Windows. The capture then goes on where it was.
            ComputerSnapshot before;
            if (state.Step == CaptureStep.Installing && File.Exists(snapshotPath)) before = ComputerSnapshot.Load(snapshotPath);
            else
            {
                Report(new(CaptureStep.Looking, "Looking at the clean Windows"));
                before = ComputerSnapshot.Take(scope);
                before.Save(snapshotPath);
                Report(new(CaptureStep.Installing));
                if (task.Setup.Length > 0) Start(task);
            }

            if (!WaitFor(FinishFile)) return 1;
            Report(new(CaptureStep.Comparing, "Comparing"));
            var changes = CapturedChanges.Find(before, ComputerSnapshot.Take(scope, new Teller(p => Report(new(CaptureStep.Comparing, "Comparing") { Fraction = p.Fraction })), expected: before.FileCount));
            Report(new(CaptureStep.Review) { ProgramName = changes.Program is { } p ? $"{p.Name} {p.Version}".Trim() : "", Groups = changes.Groups, Notes = changes.Notes });

            if (!WaitFor(ChoiceFile)) return 1;
            var choice = CaptureState.Read<bool[]>(Path.Combine(folder, ChoiceFile)) ?? [];
            foreach (var (group, include) in changes.Groups.Zip(choice)) group.Include = include;
            Report(new(CaptureStep.Creating, "Creating the project"));
            var work = Directory.CreateTempSubdirectory("openpackager-").FullName;
            try
            {
                var notes = new List<string>();
                var project = CaptureProject.Save(changes, work, notes, new Teller(p => Report(new(CaptureStep.Creating, p.Message) { Fraction = p.Fraction * 0.6 })));
                File.Delete(Path.Combine(folder, ArchiveFile));
                Report(new(CaptureStep.Creating, "Handing over the files") { Fraction = 0.6 });
                ZipFile.CreateFromDirectory(work, Path.Combine(folder, ArchiveFile), CompressionLevel.Fastest, false);
                Report(new(CaptureStep.Done) { Project = Path.GetFileName(project), Notes = notes });
            }
            finally { Directory.Delete(work, true); File.Delete(snapshotPath); }
            return 0;
        }
        catch (Exception ex) { Report(new(CaptureStep.Failed, ex.Message)); return 1; }

        void Start(CaptureTask task)
        {
            var setup = Path.Combine(folder, "Setup", task.Setup);
            var process = Process.Start(new ProcessStartInfo(setup, task.Arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(setup) });
            if (process is null) return;
            process.EnableRaisingEvents = true;
            process.WaitForExitAsync().ContinueWith(_ => { if (state.Step == CaptureStep.Installing) Report(state with { SetupCode = process.ExitCode }); });
        }
        bool WaitFor(string file)
        {
            while (!File.Exists(Path.Combine(folder, file))) { if (File.Exists(Path.Combine(folder, StopFile))) return false; Thread.Sleep(300); }
            return true;
        }
    }

    /// <summary>Tells the other side now and then. Every message is a file, so not each step is worth one.</summary>
    private sealed class Teller(Action<BuildProgress> tell) : IProgress<BuildProgress>
    {
        private readonly Lock gate = new();
        private long told = -1000;
        public void Report(BuildProgress value)
        {
            lock (gate)
            {
                if (value.Fraction is null || Environment.TickCount64 - told < 300) return;
                tell(value);
                told = Environment.TickCount64;
            }
        }
    }
}
