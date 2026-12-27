using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;

namespace OpenPackager.App.Services;

/// <summary>
/// What happens to errors that nothing else expects. Errors that can be expected, such as a file in use, are caught where they happen.
/// </summary>
public static class Errors
{
    private const int LargestLog = 1_000_000, Repeats = 3;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, int> Seen = [];

    /// <summary>Stays on this computer. Nothing sends it anywhere.</summary>
    public static string LogPath => Path.Combine(Path.GetDirectoryName(AppSettings.FilePath)!, "errors.txt");

    public static string Describe(Exception error, string where) =>
        string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  OpenPackager {typeof(Errors).Assembly.GetName().Version?.ToString(3)}, {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}\r\n{where}\r\n{error}\r\n");

    /// <summary>Never fails, because it runs when something else already did.</summary>
    public static void Log(Exception error, string where)
    {
        try
        {
            lock (Gate)
            {
                // Something that fails with every frame would fill the disk.
                var same = where + error.GetType() + error.Message + error.StackTrace;
                var times = Seen[same] = Seen.GetValueOrDefault(same) + 1;
                if (times > Repeats) return;
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > LargestLog) File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.txt"), true);
                using var file = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                file.Write(Encoding.UTF8.GetBytes(Describe(error, where) + (times == Repeats ? "It keeps happening, so it is not written down again.\r\n" : "") + "\r\n"));
            }
        }
        catch (Exception) { }
    }

    /// <summary>Runs the whole program. An error that gets this far closes it, but not without a word.</summary>
    /// <param name="hasUser">False inside a sandbox or virtual machine, where nobody would see a message.</param>
    public static int Run(Func<int> program, bool hasUser = true)
    {
        // An error on a thread of its own always ends the process. There is only time to write it down and to say so.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception error) Close(error, hasUser); };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception, "In the background"); e.SetObserved(); };
        try { return program(); }
        catch (Exception error) { Close(error, hasUser); return 1; }
    }

    private static void Close(Exception error, bool hasUser)
    {
        Log(error, "OpenPackager had to close");
        if (!hasUser) return;
        // On a thread of its own: a message box runs the window's work while it waits, and the window is what failed.
        var box = new Thread(() => MessageBox(0, $"{error.GetBaseException().Message}\n\nIf you had unsaved work, the start page offers it the next time you open OpenPackager.\n\nThe details are in {LogPath}", "OpenPackager has to close", 0x10 | 0x10000));
        box.Start();
        box.Join();
    }

    /// <summary>What a timer does. Avalonia drops an error in a timer without telling anybody, and the timer then stands still.</summary>
    public static EventHandler Tick(Action work) => (_, _) =>
    {
        try { work(); }
        catch (Exception error) { Dispatcher.UIThread.Post(() => ExceptionDispatchInfo.Throw(error)); }
    };

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);
}

/// <summary>Keeps the window open after an error that nothing expected, and tells about it.</summary>
/// <param name="layout">Places everything in the window again. An error during that work otherwise stops it for good: Avalonia keeps waiting for the round that failed.</param>
public sealed class ErrorGuard(WindowShell shell, Func<bool> isOpen, Action layout)
{
    // A page that cannot be drawn fails with every frame. Then the window no longer works, and staying open helps nobody.
    private const int TooMany = 200;
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(10);
    private readonly Queue<DateTime> recent = new();
    private bool isShowing, isRepairing;

    public void Attach(Dispatcher dispatcher) => dispatcher.UnhandledException += (_, e) => e.Handled = Handle(e.Exception);

    /// <summary>Returns false when the program cannot go on.</summary>
    public bool Handle(Exception error)
    {
        // Before there is a window, nobody would see a message in it.
        if (!isOpen()) return false;
        var now = DateTime.UtcNow;
        recent.Enqueue(now);
        while (now - recent.Peek() > Within) recent.Dequeue();
        if (recent.Count >= TooMany) return false;
        Errors.Log(error, "OpenPackager stayed open");
        // Somebody pressed Cancel. That is no error.
        if (error is not OperationCanceledException && !isShowing) Show(error);
        if (!isRepairing) { isRepairing = true; Dispatcher.UIThread.Post(Repair, DispatcherPriority.Loaded); }
        return true;
    }

    private void Repair()
    {
        // What failed is skipped the next time, but there may be more than one.
        for (var i = 0; i < 5; i++)
            try { layout(); break; }
            catch (Exception another) { Errors.Log(another, "While putting the window right"); }
        isRepairing = false;
    }

    private async void Show(Exception error)
    {
        isShowing = true;
        try
        {
            var choice = await shell.AskAsync("Something went wrong", $"{error.GetBaseException().Message}\n\nOpenPackager is still open, and so is your work. What you just did may be incomplete, so check it before you save.\n\nThe details are in {Errors.LogPath}. They stay on this computer unless you send them to somebody.", "Close", "Copy details");
            if (choice == 1) await shell.CopyAsync(Errors.Describe(error, "OpenPackager stayed open"));
        }
        catch (Exception another) { Errors.Log(another, "While telling about an error"); }
        finally { isShowing = false; }
    }
}
