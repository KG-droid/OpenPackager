using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace OpenPackager.Popup;

/// <summary>The computer as SYSTEM sees it. Everything that people see or answer happens in a process that runs as them, in their session.</summary>
public sealed unsafe partial class Computer(string folder, Question question, Action<WarningState> remember) : IComputer
{
    /// <summary>Exit codes of the process that shows the message.</summary>
    public const int Continue = 10, Later = 11, TimeIsUp = 12, InCall = 13;
    public const string TimeFormat = "yyyy-MM-ddTHH:mm";

    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(45);

    public DateTime Now => DateTime.Now;
    public void Log(string text) => Console.Out.WriteLine(text);
    public bool IsBeingSetUp => OOBEComplete(out var complete) && !complete;

    public int? ActiveSession
    {
        get
        {
            // The one at the computer itself comes before remote ones.
            var console = (int)WTSGetActiveConsoleSessionId();
            if (!WTSEnumerateSessions(0, 0, 1, out var list, out var count)) return null;
            try
            {
                var sessions = new ReadOnlySpan<SessionInfo>((void*)list, count).ToArray();
                return sessions.Where(s => s.State == 0 && UserName(s.Id).Length > 0).OrderBy(s => s.Id == console ? 0 : 1).Select(s => (int?)s.Id).FirstOrDefault();
            }
            finally { WTSFreeMemory(list); }
        }
    }

    private static string UserName(int session)
    {
        const int userName = 5;
        if (!WTSQuerySessionInformation(0, session, userName, out var data, out _)) return "";
        try { return Marshal.PtrToStringUni(data) ?? ""; }
        finally { WTSFreeMemory(data); }
    }

    public bool IsLocked(int session)
    {
        const int sessionInfoEx = 25;
        if (!WTSQuerySessionInformation(0, session, sessionInfoEx, out var data, out var size)) return false;
        // Level, padding, session, state, flags. 0 is locked, 1 is not, and -1 is not known.
        try { return size >= 20 && Marshal.ReadInt32(data) == 1 && Marshal.ReadInt32(data, 16) == 0; }
        finally { WTSFreeMemory(data); }
    }

    /// <summary>Sound devices can only be asked from within the session.</summary>
    public bool IsInCall(int session)
    {
        try
        {
            var (code, output) = RunInSession(session, "--call", ShortWait);
            Log($"Microphone: {output.Trim()}");
            return code == InCall;
        }
        catch (Win32Exception e) { Log($"The microphone could not be checked: {e.Message}"); return false; }
    }

    public bool AnyRunning(IReadOnlyList<string> programs) => Processes(programs).Count > 0;

    private static List<Process> Processes(IReadOnlyList<string> programs) => [.. Process.GetProcesses().Where(p => programs.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))];

    public void Remember(WarningState state)
    {
        try { remember(state); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log($"The day could not be remembered: {e.Message}"); }
    }

    public Reply Ask(int session, int daysLeft)
    {
        var file = Path.Combine(folder, "question.json");
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(question with { DaysLeft = daysLeft }, Json.Default.Question));
            Log($"Showing the message to {UserName(session)} for {question.Settings.Minutes} minutes.");
            var (code, output) = RunInSession(session, $"--show \"{folder}\"", TimeSpan.FromMinutes(question.Settings.Minutes) + ShortWait);
            switch (code)
            {
                case Continue: return new(Answer.Continue);
                case TimeIsUp: return new(Answer.TimeIsUp);
                case Later when DateTime.TryParseExact(output.Trim(), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var until): return new(Answer.Later, until);
            }
            Log($"The message ended with exit code {code}. {output.Trim()}");
            if (ActiveSession != session) return new(Answer.SignedOut);
            // Without an exit code of its own, the program was ended from outside. That is not the same as agreeing.
            return new(code == Crashed ? Answer.Failed : Answer.TimeIsUp);
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Log($"The message could not be started: {e.Message}");
            return new(Answer.Failed);
        }
    }

    /// <summary>What the message ends with when something goes wrong.</summary>
    public const int Crashed = 20;

    /// <summary>Asks the programs to close, and ends the ones that are still there after half a minute.</summary>
    public void Close(IReadOnlyList<string> programs)
    {
        if (Processes(programs).Count == 0) return;
        Log("Closing " + string.Join(", ", Processes(programs).Select(p => p.ProcessName).Distinct()));
        if (ActiveSession is { } session)
            try { RunInSession(session, $"--close \"{string.Join(';', programs)}\"", ShortWait); }
            catch (Win32Exception e) { Log(e.Message); }
        foreach (var process in Processes(programs))
            try { process.Kill(); }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { Log($"{process.ProcessName} could not be closed: {e.Message}"); }
    }

    // ---- Starting a program as the person at the computer -------------------------------------------------------------

    private static (int Code, string Output) RunInSession(int session, string arguments, TimeSpan limit)
    {
        if (!WTSQueryUserToken(session, out var token)) throw new Win32Exception();
        using (token)
        {
            if (!CreateEnvironmentBlock(out var environment, token, false)) throw new Win32Exception();
            nint list = 0;
            try
            {
                var inherit = new SecurityAttributes { Size = sizeof(SecurityAttributes), Inherit = 1 };
                if (!CreatePipe(out var read, out var write, &inherit, 0)) throw new Win32Exception();
                using (read)
                {
                    ProcessInformation process;
                    using (write)
                    {
                        SetHandleInformation(read, 1, 0);
                        // Hands over the end of the pipe and nothing else that happens to be inheritable.
                        nint size = 0;
                        InitializeProcThreadAttributeList(0, 1, 0, ref size);
                        list = Marshal.AllocHGlobal(size);
                        var pipe = write.DangerousGetHandle();
                        const nint handleList = 0x20002;
                        if (!InitializeProcThreadAttributeList(list, 1, 0, ref size) || !UpdateProcThreadAttribute(list, 0, handleList, &pipe, sizeof(nint), 0, 0)) throw new Win32Exception();
                        fixed (char* desktop = @"winsta0\default")
                        fixed (char* command = $"\"{Environment.ProcessPath}\" {arguments}\0")
                        {
                            var startup = new StartupInfo { Size = sizeof(StartupInfo), Desktop = desktop, Flags = 0x100, Output = pipe, Error = pipe, Attributes = list };
                            const int noWindow = 0x08000000, unicodeEnvironment = 0x400, extended = 0x80000;
                            if (!CreateProcessAsUser(token, Environment.ProcessPath, command, 0, 0, true, noWindow | unicodeEnvironment | extended, environment, Environment.SystemDirectory, &startup, out process)) throw new Win32Exception();
                        }
                    }
                    CloseHandle(process.Thread);
                    using var handle = new SafeProcessHandle(process.Process, true);
                    // The answer is short, so it fits into the pipe. Reading it only afterwards means that the limit always holds.
                    if (WaitForSingleObject(process.Process, (uint)limit.TotalMilliseconds) != 0) { TerminateProcess(process.Process, TimeIsUp); WaitForSingleObject(process.Process, 5000); }
                    if (!GetExitCodeProcess(process.Process, out var code)) throw new Win32Exception();
                    using var reader = new StreamReader(new FileStream(read, FileAccess.Read, 1), System.Text.Encoding.UTF8);
                    var text = new char[2000];
                    return (code, new string(text, 0, reader.ReadBlock(text)));
                }
            }
            finally
            {
                if (list != 0) Marshal.FreeHGlobal(list);
                DestroyEnvironmentBlock(environment);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct SessionInfo { public int Id; public nint Station; public int State; }
    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes { public int Size; public nint Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInformation { public nint Process, Thread; public int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size; public nint Reserved; public char* Desktop; public nint Title; public int X, Y, Width, Height, Columns, Rows, Fill, Flags; public short Show, Reserved2; public nint Reserved3, Input, Output, Error, Attributes;
    }

    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OOBEComplete([MarshalAs(UnmanagedType.Bool)] out bool complete);
    [LibraryImport("kernel32.dll")] private static partial uint WTSGetActiveConsoleSessionId();
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSEnumerateSessions(nint server, int reserved, int version, out nint sessions, out int count);
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformation(nint server, int session, int kind, out nint data, out int size);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint memory);
    [LibraryImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQueryUserToken(int session, out SafeAccessTokenHandle token);
    [LibraryImport("userenv.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CreateEnvironmentBlock(out nint environment, SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);
    [LibraryImport("userenv.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyEnvironmentBlock(nint environment);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, SecurityAttributes* security, int size);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetHandleInformation(SafeFileHandle handle, int mask, int flags);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, void* value, nint size, nint previous, nint returned);
    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessAsUser(SafeAccessTokenHandle token, string? program, char* command, nint processSecurity, nint threadSecurity, [MarshalAs(UnmanagedType.Bool)] bool inherit, int flags, nint environment, string folder, StartupInfo* startup, out ProcessInformation process);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] private static partial uint WaitForSingleObject(nint handle, uint milliseconds);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateProcess(nint process, uint code);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(nint process, out int code);
}
