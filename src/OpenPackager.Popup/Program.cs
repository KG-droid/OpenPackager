using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using OpenPackager.Popup.Ui;

namespace OpenPackager.Popup;

/// <summary>
/// One program in two roles. As SYSTEM, started by the library in the MSI or by the scheduled task, it decides whether to install. As the person at the
/// computer it shows the message. The two only exchange an exit code and a time.
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The default would be the code page of a console that does not exist.
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
        try
        {
            return args switch
            {
                ["--decide", var folder] => Decide(folder),
                ["--resume", var folder] => LaterInstallation.Resume(folder),
                ["--show", var folder] => Show(folder),
                ["--call"] => CheckCall(),
                ["--close", var programs] => ClosePolitely(WarningSettings.Split(programs)),
                _ => Computer.Crashed
            };
        }
        catch (Exception e)
        {
            Console.Out.WriteLine(e);
            return Computer.Crashed;
        }
    }

    private static int Decide(string folder)
    {
        var installation = Installation.Read(Console.OpenStandardInput());
        var settings = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, "settings.json")), Json.Default.WarningSettings)!;
        var known = LaterInstallation.ReadState(installation.Key);
        if (known is not null) known = known with { IsOpen = false };
        var computer = new Computer(folder, new() { Settings = settings, ProductName = installation.ProductName, ProductVersion = installation.ProductVersion }, state => LaterInstallation.WriteState(installation.Key, state with { IsOpen = true }));
        var outcome = Decision.Make(settings, known, installation.ProductCode, computer);
        var resumed = installation[Installation.ResumeProperty].Length > 0;
        if (outcome.Install)
        {
            if (settings.ClosePrograms) computer.Close(settings.ProgramNames);
            // The task that started us still installs from what was kept, and cleans up itself.
            if (!resumed) LaterInstallation.Remove(installation.Key, installation.ProductName);
            else LaterInstallation.WriteState(installation.Key, outcome.State);
            return 0;
        }
        try
        {
            LaterInstallation.WriteState(installation.Key, outcome.State);
            if (outcome.RunAgainAt is { } at) LaterInstallation.Schedule(installation, at, computer.Log);
        }
        // Whoever started the installation will try again, and the time that was chosen holds for that too.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { computer.Log($"It could not be scheduled: {e.Message}"); }
        return Decision.Postponed;
    }

    private static int CheckCall()
    {
        var inUse = MicrophoneActivityDetector.IsMicrophoneInUse(out var details);
        Console.Out.WriteLine(details);
        return inUse ? Computer.InCall : 0;
    }

    private static int ClosePolitely(IReadOnlyList<string> programs)
    {
        var session = Process.GetCurrentProcess().SessionId;
        List<Process> open = [.. Process.GetProcesses().Where(p => p.SessionId == session && programs.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase))];
        foreach (var process in open) process.CloseMainWindow();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && open.Any(p => !p.HasExited)) Thread.Sleep(250);
        return 0;
    }

    private static int Show(string folder)
    {
        var question = JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, "question.json")), Json.Default.Question)!;
        WarningResult? result = null;
        AppBuilder.Configure(() => new PopupApp(() => Content(question, folder), r => result = r)).UseWin32().UseSkia().UseHarfBuzz()
            // Leaves out the libraries for the graphics card, which are large and can fail in remote sessions.
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] })
            .StartWithClassicDesktopLifetime([], ShutdownMode.OnMainWindowClose);
        if (result?.Until is { } until) Console.Out.WriteLine(until.ToString(Computer.TimeFormat, CultureInfo.InvariantCulture));
        return result?.Answer switch { WarningAnswer.Continue => Computer.Continue, WarningAnswer.Later => Computer.Later, _ => Computer.TimeIsUp };
    }

    private static WarningContent Content(Question question, string folder)
    {
        var settings = question.Settings;
        return new()
        {
            ProductName = question.ProductName, Version = question.ProductVersion, ProductIcon = Picture("Icon"), CompanyLogo = Picture("Logo"),
            Accent = settings.Accent, Action = settings.Action, Icon = settings.Icon, Minutes = settings.Minutes, DaysLeft = question.DaysLeft,
            ContinuesByItself = settings.WhenTimeIsUp == WarningFallback.Continue || (settings.CanDelay && question.DaysLeft == 0),
            Message = settings.Message,
            Programs = RunningPrograms.Find(settings.ProgramNames)
        };
        Bitmap? Picture(string name)
        {
            // A picture that cannot be read is no reason not to warn.
            try { return new(Path.Combine(folder, name)); }
            catch (Exception) { return null; }
        }
    }
}

internal sealed class PopupApp(Func<WarningContent> content, Action<WarningResult> finished) : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new WarningWindow(content());
            window.Finished += finished;
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
