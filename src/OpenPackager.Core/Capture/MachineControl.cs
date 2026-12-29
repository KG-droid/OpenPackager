using System.Diagnostics;
using System.Runtime.Versioning;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Capture;

/// <summary>Which Hyper-V machine to use, and how.</summary>
/// <param name="Checkpoint">The clean state to go back to, before and after. Empty to use the machine as it is now.</param>
/// <param name="SignInMyself">The user signs in at the machine's screen, because the account has no password. Otherwise Windows asks for one.</param>
/// <param name="TurnOff">Stops the machine afterwards, also when it was running before.</param>
public sealed record MachineUse(string Name, string Checkpoint = "", bool SignInMyself = false, bool TurnOff = false);

/// <summary>What to do when the machine did not accept the password.</summary>
public enum MachineAnswer { TryAgain, SignInMyself, Cancel }

/// <summary>Talks to the script that controls a virtual machine.</summary>
[SupportedOSPlatform("windows")]
public sealed class MachineControl(string folder, string name, Process process)
{
    private string Job => Path.Combine(folder, "Job");
    public bool HasEnded => process.HasExited;

    /// <summary>Passes on a question of the script, once.</summary>
    public static async Task<int> AnswerAsync(string job, CaptureState state, int answered, Func<string, Task<MachineAnswer>>? ask)
    {
        if (state.Question.Length == 0 || state.Asked == answered) return answered;
        if (ask is null) throw new BuildException(state.Question);
        var answer = await ask(state.Question);
        if (answer == MachineAnswer.Cancel) throw new OperationCanceledException();
        var path = Path.Combine(job, "answer");
        File.WriteAllText(path + ".tmp", answer == MachineAnswer.SignInMyself ? "myself" : "again");
        File.Move(path + ".tmp", path, true);
        return state.Asked;
    }

    /// <summary>Ends the work and waits until the machine is ready again. Returns how it was left, to tell the user.</summary>
    public async Task<string> EndAsync(bool keep, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Job);
        File.WriteAllText(Path.Combine(Job, keep ? "keep" : CaptureGuest.StopFile), "");
        await process.WaitForExitAsync(cancellationToken);
        return Describe(folder, name, keep);
    }

    /// <summary>How the machine was left, from what the script wrote down.</summary>
    public static string Describe(string folder, string name, bool keep)
    {
        string Read(string file) => File.Exists(Path.Combine(folder, file)) ? File.ReadAllText(Path.Combine(folder, file)).Trim() : "";
        var isRunning = Read("machine-state.txt") == "Running";
        if (Read("restore-error.txt") is { Length: > 0 } error) throw new BuildException($"{name} could not be put back{(isRunning ? ", and it is still running" : "")}. {error}");
        return keep ? isRunning ? $"{name} keeps running with the program in it." : $"The program stays in {name}."
            : isRunning ? $"{name} is back to how it was. It is running, as it was before." : $"{name} is back to how it was, and it is not running.";
    }
}
