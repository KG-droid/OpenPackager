namespace OpenPackager.Popup;

public enum Answer
{
    Continue, Later, TimeIsUp,
    /// <summary>The person signed out while the message was open.</summary>
    SignedOut,
    /// <summary>The message could not be shown.</summary>
    Failed
}

public sealed record Reply(Answer Answer, DateTime Until = default);

/// <summary>What is remembered between two attempts to install the same version.</summary>
public sealed record WarningState
{
    public string ProductCode { get; init; } = "";
    /// <summary>When the message was first shown. The days on which it can be delayed count from here.</summary>
    public DateTime? FirstShown { get; init; }
    public DateTime? NotBefore { get; init; }
    public DateTime? CallSince { get; init; }
    /// <summary>Set from showing the message until there is an answer. When it is still set after the installation has ended, both were stopped, for example by turning the computer off.</summary>
    public bool IsOpen { get; init; }
}

/// <summary>What the decision needs to know about the computer. The real one is <see cref="Computer"/>.</summary>
public interface IComputer
{
    DateTime Now { get; }
    bool IsBeingSetUp { get; }
    /// <summary>The session of the person at the computer, or null when nobody is signed in.</summary>
    int? ActiveSession { get; }
    bool IsLocked(int session);
    bool IsInCall(int session);
    bool AnyRunning(IReadOnlyList<string> programs);
    /// <param name="daysLeft">On how many days it can still be delayed, with today. None when it is 0.</param>
    Reply Ask(int session, int daysLeft);
    /// <summary>Keeps this even if the computer is turned off right after.</summary>
    void Remember(WarningState state);
    void Log(string text);
}

/// <summary>Whether the installation goes ahead, and otherwise when to try again by ourselves.</summary>
public sealed record Outcome(bool Install, WarningState State, DateTime? RunAgainAt = null);

public static class Decision
{
    /// <summary>What Windows Installer ends with.</summary>
    public const int Postponed = 1602, AnotherInstallation = 1618, NoRestart = 3010, Restarting = 1641;
    public static readonly TimeSpan CallCheck = TimeSpan.FromMinutes(5), LongestCall = TimeSpan.FromHours(4);

    public static Outcome Make(WarningSettings settings, WarningState? known, string productCode, IComputer computer)
    {
        // A new version is a new message.
        var state = known?.ProductCode == productCode ? known : new WarningState { ProductCode = productCode };
        var now = computer.Now;
        // Only a time today can be chosen. A later day means that the clock was set back, which must not hold it up.
        if (state.NotBefore > now && state.NotBefore.Value.Date == now.Date)
        {
            computer.Log($"The installation has been delayed until {state.NotBefore:g}.");
            return new(false, state);
        }
        state = state with { NotBefore = null };

        // It can wait until later on the same day, on a number of days in a row. After those, nothing holds it up any more.
        var days = Math.Max(1, settings.DaysToDelay);
        var daysLeft = !settings.CanDelay ? 0 : state.FirstShown is { } first ? Math.Clamp(days - (now.Date - first.Date).Days, 0, days) : days;
        var due = settings.CanDelay && daysLeft == 0;
        if (computer.IsBeingSetUp) return Fallback(settings.DuringDeviceSetup, "Windows is still being set up.");
        if (settings.OnlyWhenRunning && settings.ProgramNames.Count > 0 && !computer.AnyRunning(settings.ProgramNames))
        {
            computer.Log("None of the programs is running, so nobody has to be warned.");
            return new(true, state);
        }
        if (computer.ActiveSession is not { } session) return Fallback(settings.WhenNobodyIsSignedIn, "Nobody is signed in.");
        if (computer.IsLocked(session)) return Fallback(settings.WhenLocked, "The computer is locked.");
        if (settings.WaitForCalls && computer.IsInCall(session))
        {
            state = state with { CallSince = state.CallSince ?? now };
            if (now - state.CallSince < LongestCall)
            {
                computer.Log("The microphone is in use. The message waits until the call is over.");
                return new(false, state, now + CallCheck);
            }
            computer.Log("The microphone has been in use for a long time. The message is shown all the same.");
        }

        state = state with { FirstShown = state.FirstShown ?? now, CallSince = null };
        // First, or turning the computer off while the message is open would start the days again every time.
        computer.Remember(state);
        var asked = now.Date;
        var reply = computer.Ask(session, daysLeft);
        now = computer.Now;
        switch (reply.Answer)
        {
            case Answer.Continue:
                computer.Log("The person chose to continue.");
                return new(true, state);
            // The answer comes from a program that runs as the person, so it only counts within the limits.
            case Answer.Later when daysLeft > 0 && reply.Until.Date <= asked:
                var until = reply.Until > now ? reply.Until : now.AddMinutes(1);
                computer.Log($"The person delayed the installation until {until:g}.");
                return new(false, state with { NotBefore = until }, until);
            case Answer.SignedOut: return Fallback(settings.WhenNobodyIsSignedIn, "The person signed out.");
            case Answer.Failed:
                computer.Log("The message could not be shown. The installation goes ahead.");
                return new(true, state);
            default: return Fallback(settings.WhenTimeIsUp, "Nobody answered in time.");
        }

        Outcome Fallback(WarningFallback choice, string reason)
        {
            var install = choice == WarningFallback.Continue || due;
            computer.Log(reason + (install ? " The installation goes ahead." : " The installation stops here, to be tried again later."));
            return new(install, state);
        }
    }

    /// <summary>Whether what was kept is still needed after an attempt: when it was delayed again, never got its turn, or stopped halfway instead of ending by itself. An installation that has failed is over.</summary>
    public static bool AsksAgain(int code, WarningState? state)
    {
        if (state is null || code is 0 or NoRestart or Restarting) return false;
        // Windows Installer never ends with these by itself, only when something ends it.
        var wasEnded = code is < 0 or 1 or > ushort.MaxValue;
        return code is Postponed or AnotherInstallation || wasEnded || state.IsOpen;
    }
}
