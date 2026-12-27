using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace OpenPackager.Popup;

/// <summary>
/// Keeps what is needed to install later, and the scheduled task that does it. All of it is in a folder under the Windows folder, where only administrators can
/// change anything. When the message was first shown is in the registry of the computer, where people cannot change it either. The package and its command line are also hidden from others, because a property can be a password.
/// </summary>
public static class LaterInstallation
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string Root = Path.Combine(Windows, "OpenPackager");

    public static string FolderOf(string key) => Path.Combine(Root, Safe(key));
    /// <summary>Under HKEY_LOCAL_MACHINE.</summary>
    private const string StatesKey = @"SOFTWARE\OpenPackager\Delayed";
    private static string StateKey(string key) => StatesKey + "\\" + Safe(key);
    private static string TaskName(string product, string key) => $@"OpenPackager\{Safe(product)} {key}";
    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '{' or '}' ? c : '_')).Trim();

    public static WarningState? ReadState(string key)
    {
        try
        {
            using var state = Registry.LocalMachine.OpenSubKey(StateKey(key));
            if (state is null) return null;
            return new() { ProductCode = state.GetValue(nameof(WarningState.ProductCode)) as string ?? "", FirstShown = Time(nameof(WarningState.FirstShown)), NotBefore = Time(nameof(WarningState.NotBefore)), CallSince = Time(nameof(WarningState.CallSince)), IsOpen = state.GetValue(nameof(WarningState.IsOpen)) is 1 };
            DateTime? Time(string name) => DateTime.TryParseExact(state.GetValue(name) as string, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;
        }
        catch (Exception e) when (e is IOException or SecurityException or UnauthorizedAccessException) { return null; }
    }

    public static void WriteState(string key, WarningState state)
    {
        using var kept = Registry.LocalMachine.CreateSubKey(StateKey(key));
        kept.SetValue(nameof(state.ProductCode), state.ProductCode);
        Set(nameof(state.FirstShown), state.FirstShown);
        Set(nameof(state.NotBefore), state.NotBefore);
        Set(nameof(state.CallSince), state.CallSince);
        if (state.IsOpen) kept.SetValue(nameof(state.IsOpen), 1); else kept.DeleteValue(nameof(state.IsOpen), false);
        // The computer can be turned off while the message is open.
        kept.Flush();
        void Set(string name, DateTime? time) { if (time is { } t) kept.SetValue(name, t.ToString("s", CultureInfo.InvariantCulture)); else kept.DeleteValue(name, false); }
    }

    /// <summary>Copies the package, and has it installed at the given time.</summary>
    public static void Schedule(Installation installation, DateTime at, Action<string> log)
    {
        var folder = installation[Installation.ResumeProperty];
        // An installation that was delayed before still has everything.
        if (!File.Exists(ResumeFile(folder)))
        {
            RemoveOld(installation.Key);
            folder = Path.Combine(FolderOf(installation.Key), DateTime.Now.ToString("yyyyMMddHHmmss"));
            Keep(installation, folder, log);
        }
        CreateTask(installation, folder, at);
        log($"A scheduled task installs it on {at:g}.");
    }

    private static string ResumeFile(string folder) => Path.Combine(folder, "source", "resume.json");

    private static void Keep(Installation installation, string folder, Action<string> log)
    {
        var app = Directory.CreateDirectory(Path.Combine(folder, "app")).FullName;
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory).Where(f => Path.GetExtension(f) is ".exe" or ".dll")) File.Copy(file, Path.Combine(app, Path.GetFileName(file)));

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var who in (WellKnownSidType[])[WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid])
            security.AddAccessRule(new(new SecurityIdentifier(who, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var source = new DirectoryInfo(Path.Combine(folder, "source"));
        source.Create(security);

        var beside = Path.GetDirectoryName(installation.Package)!;
        Dictionary<string, string> properties;
        IReadOnlyList<string>? needed;
        using (var package = new PackageFile(installation.Package))
        {
            properties = installation.CommandLine(package.Properties, package.Computed);
            needed = package.FilesBeside();
        }
        foreach (var file in needed?.Select(n => Path.Combine(beside, n)).Append(installation.Package) ?? Directory.EnumerateFiles(beside, "*", SearchOption.AllDirectories)) Copy(file, Path.GetRelativePath(beside, file));

        // A transform is a file beside the package, a file elsewhere, or (with a colon) inside the package.
        List<string> transforms = [];
        foreach (var part in installation["TRANSFORMS"].TrimStart('@', '|').Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part[0] == ':') { transforms.Add(part); continue; }
            var name = Path.GetFileName(part);
            Copy(Path.Combine(beside, part), name);
            transforms.Add(Path.Combine(source.FullName, name));
        }
        if (properties.Count > 0) log("Kept from the command line: " + string.Join(", ", properties.Keys));
        var resumption = new Resumption { Package = Path.Combine(source.FullName, Path.GetFileName(installation.Package)), Transforms = string.Join(';', transforms), Properties = properties, ProductName = installation.ProductName, Key = installation.Key };
        File.WriteAllText(ResumeFile(folder), JsonSerializer.Serialize(resumption, Json.Default.Resumption));

        void Copy(string from, string relative)
        {
            var to = Path.Combine(source.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, true);
        }
    }

    /// <summary>Besides the chosen time, the task runs when someone signs in, in case the computer was turned off while the message was open. Before the time it does nothing.</summary>
    private static void CreateTask(Installation installation, string folder, DateTime at)
    {
        static string Text(string value) => SecurityElement.Escape(value)!;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>{Text($"Installs {installation.ProductName} {installation.ProductVersion}, which was delayed until {at:g}.")}</Description></RegistrationInfo>
              <Triggers><TimeTrigger><StartBoundary>{at:yyyy-MM-ddTHH:mm:ss}</StartBoundary><Enabled>true</Enabled></TimeTrigger><LogonTrigger><Enabled>true</Enabled><Delay>PT1M</Delay></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <ExecutionTimeLimit>PT12H</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>"{Text(Path.Combine(folder, "app", "OpenPackager.Popup.exe"))}"</Command><Arguments>--resume "{Text(folder)}"</Arguments></Exec></Actions>
            </Task>
            """;
        var file = Path.Combine(folder, "source", "task.xml");
        File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
        var (code, output) = Run("schtasks.exe", $"/Create /TN \"{TaskName(installation.ProductName, installation.Key)}\" /XML \"{file}\" /F");
        if (code != 0) throw new IOException($"The scheduled task could not be created: {output.Trim()}");
    }

    /// <summary>Runs from the scheduled task.</summary>
    public static int Resume(string folder)
    {
        var resumption = JsonSerializer.Deserialize(File.ReadAllText(ResumeFile(folder)), Json.Default.Resumption)!;
        // Started by hand before its time.
        var state = ReadState(resumption.Key);
        if (state?.NotBefore > DateTime.Now.AddSeconds(30)) return 0;
        // Left from a time when the computer was turned off.
        if (state is { IsOpen: true }) WriteState(resumption.Key, state with { IsOpen = false });
        var logs = Directory.CreateDirectory(Path.Combine(Windows, "Logs", "OpenPackager")).FullName;
        var arguments = $"/i \"{resumption.Package}\" /qn /norestart /l*v \"{Path.Combine(logs, Safe(resumption.ProductName) + ".log")}\" {Installation.Argument(Installation.ResumeProperty, folder)}"
            + string.Concat(resumption.Properties.Select(p => " " + Installation.Argument(p.Key, p.Value)))
            + (resumption.Transforms.Length > 0 ? " " + Installation.Argument("TRANSFORMS", resumption.Transforms) : "");
        int code;
        for (var attempt = 0; ; attempt++)
        {
            code = Run("msiexec.exe", arguments).Code;
            if (code != Decision.AnotherInstallation || attempt == 60) break;
            Thread.Sleep(TimeSpan.FromMinutes(1));
        }
        if (!Decision.AsksAgain(code, ReadState(resumption.Key))) Remove(resumption.Key, resumption.ProductName);
        return code;
    }

    /// <summary>Removes the task and everything that was kept.</summary>
    public static void Remove(string key, string product)
    {
        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(StateKey(key), false);
            // Only when nothing else is waiting.
            foreach (var parent in (string[])[StatesKey, @"SOFTWARE\OpenPackager"])
            {
                using (var left = Registry.LocalMachine.OpenSubKey(parent)) if (left is null || left.SubKeyCount + left.ValueCount > 0) break;
                Registry.LocalMachine.DeleteSubKey(parent, false);
            }
        }
        catch (Exception e) when (e is IOException or SecurityException or UnauthorizedAccessException or InvalidOperationException) { }
        if (!Directory.Exists(FolderOf(key))) return;
        Run("schtasks.exe", $"/Delete /TN \"{TaskName(product, key)}\" /F");
        RemoveOld(key);
    }

    private static void RemoveOld(string key)
    {
        var folder = FolderOf(key);
        if (!Directory.Exists(folder)) return;
        foreach (var old in Directory.GetDirectories(folder))
            try { Directory.Delete(old, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It has the program that is running this. A command that outlives us removes it.
                var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
                info.Arguments = $"/d /c for /l %n in (1,1,120) do @(rd /s /q \"{old}\" 2>nul & if not exist \"{old}\" (rd \"{folder}\" 2>nul & rd \"{Root}\" 2>nul & exit) & ping -n 2 127.0.0.1 >nul)";
                Process.Start(info)?.Dispose();
            }
        // The message was open there when the computer was turned off.
        foreach (var left in Directory.GetDirectories(Root, "run-*").Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddSeconds(-10)))
            // Windows does not delete a program that is running, so a message that is still open keeps its files.
            try { File.Delete(Path.Combine(left, "OpenPackager.Popup.exe")); Directory.Delete(left, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // Only when empty.
        foreach (var empty in (string[])[folder, Root])
            try { Directory.Delete(empty); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static (int Code, string Output) Run(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }
}
