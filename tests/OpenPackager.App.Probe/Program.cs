using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.App.Views;

[assembly: SupportedOSPlatform("windows")]

namespace OpenPackager.App.Probe;

/// <summary>Makes the real app fail in every way a page can, and checks that it stays open. "hopeless", "start" and "thread" are the cases where it has to close.</summary>
internal static partial class Program
{
    private static int failures;
    private static readonly string Folder = Directory.CreateTempSubdirectory("opprobe-").FullName;
    private static string Log => File.Exists(Errors.LogPath) ? File.ReadAllText(Errors.LogPath) : "";

    [STAThread]
    private static int Main(string[] args)
    {
        AppSettings.FilePath = Path.Combine(Folder, "settings.json");
        new AppSettings { CheckForUpdates = false, TourOffered = true }.Save();
        var mode = args.FirstOrDefault() ?? "survive";
        if (mode != "survive") Task.Run(() => PressOk(mode));
        var code = Errors.Run(() =>
        {
            if (mode == "start") throw new InvalidOperationException("probe start");
            var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
            if (Environment.GetEnvironmentVariable("OPENPACKAGER_SOFTWARE_RENDERING") == "1") builder = builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] });
            return builder.AfterSetup(_ => Dispatcher.UIThread.Post(() => Begin(mode), DispatcherPriority.Background)).StartWithClassicDesktopLifetime([]);
        });
        if (mode == "survive") { Check("closes normally", code == 0); if (failures > 0) Console.WriteLine(Log); Directory.Delete(Folder, true); }
        else { Check($"{mode}: closes with an error code", code == 1); Check($"{mode}: is in the log", Log.Contains("OpenPackager had to close") && Log.Contains("probe " + mode)); }
        Console.WriteLine(failures == 0 ? "Everything worked." : $"{failures} check(s) failed.");
        return failures;
    }

    private static void Check(string what, bool ok) { Console.WriteLine($"  {(ok ? "ok   " : "FAIL ")} {what}"); if (!ok) failures++; }

    private static async void Begin(string mode)
    {
        if (Application.Current!.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        var window = (MainWindow)desktop.MainWindow!;
        await Task.Delay(1500);
        if (mode == "hopeless") { Again(); return; static void Again() => Dispatcher.UIThread.Post(() => { Again(); throw new InvalidOperationException("probe hopeless"); }, DispatcherPriority.Background); }
        if (mode == "thread") { new Thread(() => throw new InvalidOperationException("probe thread")).Start(); return; }

        var handle = window.TryGetPlatformHandle()!.Handle;
        var box = new TextBox();
        box.TextChanged += (_, _) => { if (box.Text is "x") throw new InvalidOperationException("probe typing"); };
        var bad = new Failing { Width = 20, Height = 20 };
        var panel = new StackPanel { Width = 300, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Margin = new(100), Spacing = 8, Children = { box, bad } };
        var root = (Panel)window.Content!;
        // Behind the overlay that shows the message.
        root.Children.Insert(1, panel);
        async Task Fails(string name, Func<Task> act)
        {
            await act();
            for (var i = 0; i < 40 && !(window.Shell.Current is { Title: "Something went wrong" } && Log.Contains("probe " + name)); i++) await Task.Delay(100);
            var said = window.Shell.Current is { } dialog ? $"{dialog.Title}: {dialog.Text.Split('\n')[0]}" : "nothing";
            Check($"{name}: says so and stays open (visible {window.IsVisible}, says '{said}', in the log {Log.Contains("probe " + name)})", window.IsVisible && said == "Something went wrong: probe " + name && Log.Contains("probe " + name));
            var card = window.FindControl<Border>("Overlay")!;
            for (var i = 0; i < 20 && card.Bounds.Width == 0; i++) await Task.Delay(100);
            Check($"{name}: the message can be seen", card.IsEffectivelyVisible && card.Bounds.Width > 0);
            window.Shell.Current?.Dismiss();
            await Task.Delay(150);
            Check($"{name}: the message goes away", !window.Shell.HasDialog);
            // Staying open is worth nothing when the window no longer draws or its timers stand still.
            var (timers, frames) = (false, false);
            DispatcherTimer.RunOnce(() => timers = true, TimeSpan.FromMilliseconds(10));
            window.RequestAnimationFrame(_ => frames = true);
            for (var i = 0; i < 30 && !(timers && frames); i++) await Task.Delay(100);
            var added = new Border { Width = 5, Height = 5 };
            panel.Children.Add(added);
            for (var i = 0; i < 20 && added.Bounds.Width == 0; i++) await Task.Delay(100);
            Check($"{name}: new things get a place", added.Bounds.Width > 0);
            panel.Children.Remove(added);
            Check($"{name}: timers {(timers ? "run" : "stand still")}, the window {(frames ? "draws" : "is frozen")}", timers && frames);
        }
        async Task Click(Control control)
        {
            for (var i = 0; i < 40 && control.Bounds.Width == 0; i++) await Task.Delay(100);
            await Task.Delay(100);
            var at = control.TranslatePoint(new(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value * window.RenderScaling;
            var place = ((int)at.Y << 16) | ((int)at.X & 0xFFFF);
            PostMessage(handle, 0x200, 0, place); PostMessage(handle, 0x201, 1, place); PostMessage(handle, 0x202, 0, place);
        }
        Button Add(string name, Action? click = null, System.Windows.Input.ICommand? command = null)
        {
            var button = new Button { Content = name, Command = command };
            if (click is not null) button.Click += (_, _) => click();
            panel.Children.Add(button);
            return button;
        }
        static Exception Error(string name) => new InvalidOperationException("probe " + name);

        await Fails("click", () => Click(Add("click", () => throw Error("click"))));
        await Fails("command", () => Click(Add("command", command: new RelayCommand(() => throw Error("command")))));
        await Fails("waiting", () => Click(Add("waiting", command: new AsyncRelayCommand(async () => { await Task.Delay(20); throw Error("waiting"); }))));
        await Fails("async handler", () => Click(Add("async", async () => { await Task.Yield(); throw Error("async handler"); })));
        await Fails("typing", async () => { box.Focus(); await Task.Delay(100); PostMessage(handle, 0x102, 'x', 1); });
        var keys = (EventHandler<KeyEventArgs>)((_, e) => { if (e.Key == Key.F9) throw Error("key"); });
        window.AddHandler(InputElement.KeyDownEvent, keys, RoutingStrategies.Tunnel);
        await Fails("key", () => { PostMessage(handle, 0x100, 0x78, 0x430001); return Task.CompletedTask; });
        await Fails("timer", () => { var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) }; timer.Tick += Errors.Tick(() => { timer.Stop(); throw Error("timer"); }); timer.Start(); return Task.CompletedTask; });
        await Fails("measuring", () => { bad.Fails = "measuring"; bad.InvalidateMeasure(); return Task.CompletedTask; });
        await Fails("drawing", () => { bad.Fails = "drawing"; bad.InvalidateVisual(); return Task.CompletedTask; });
        await Fails("resizing", () => { window.SizeChanged += Once; window.Width = window.ClientSize.Width - 20; return Task.CompletedTask; void Once(object? s, SizeChangedEventArgs e) { window.SizeChanged -= Once; throw Error("resizing"); } });
        await Fails("dropping", () => { window.AddHandler(DragDrop.DropEvent, (_, _) => throw Error("dropping")); return Drop(window, handle); });

        // The app has to work after all of this.
        var worked = false;
        await Click(Add("works", () => worked = true));
        for (var i = 0; i < 30 && !worked; i++) await Task.Delay(100);
        Check($"buttons still work ({panel.Children[^1].Bounds}, dialog {window.Shell.HasDialog}, over {window.InputHitTest(panel.Children[^1].TranslatePoint(new(5, 5), window)!.Value)})", worked);
        window.Close();
    }

    private static bool PutText(nint window, string text)
    {
        const uint movable = 2, unicodeText = 13;
        for (var i = 0; !OpenClipboard(window); i++) { if (i == 20) return false; Thread.Sleep(50); }
        try
        {
            EmptyClipboard();
            var memory = GlobalAlloc(movable, (nuint)(text.Length + 1) * 2);
            Marshal.Copy((text + '\0').ToCharArray(), 0, GlobalLock(memory), text.Length + 1);
            GlobalUnlock(memory);
            return SetClipboardData(unicodeText, memory) != 0;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>What Windows does when something is dropped on the window. The text on the clipboard stands in for what is dragged.</summary>
    private static Task Drop(MainWindow window, nint handle)
    {
        // Not through the app: Windows wraps an object of the same process, and Avalonia then takes the wrapper for its own object.
        // What is really dropped comes from another program.
        Check("dropping: the clipboard takes the text", PutText(handle, "dragged"));
        var target = GetProp(handle, "OleDropTargetInterface");
        Check("dropping: the window takes drops", target != 0 && OleGetClipboard(out var data) == 0 && DropOn(target, data));
        return Task.CompletedTask;
        static unsafe bool DropOn(nint target, nint data)
        {
            var methods = *(nint**)target;
            uint effect = 7;
            var entered = ((delegate* unmanaged[Stdcall]<nint, nint, uint, long, uint*, int>)methods[3])(target, data, 1, 0x0000012C0000012C, &effect);
            effect = 7;
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, long, uint*, int>)methods[6])(target, data, 0, 0x0000012C0000012C, &effect);
            Marshal.Release(data);
            return entered == 0;
        }
    }

    private static void PressOk(string mode)
    {
        for (var i = 0; i < 300; i++, Thread.Sleep(100))
            if (FindWindow(null, "OpenPackager has to close") is not 0 and var box)
            {
                Check($"{mode}: says that it has to close", true);
                // The process ends right after this one.
                if (mode == "thread") { Check("thread: is in the log", Log.Contains("probe thread")); Console.WriteLine(failures == 0 ? "Everything worked." : "Failed."); Console.Out.Flush(); Environment.Exit(failures); }
                Thread.Sleep(300);
                PostMessage(box, 0x10, 0, 0);
                return;
            }
        Check($"{mode}: says that it has to close", false);
        Environment.Exit(1);
    }

    private sealed class Failing : Control
    {
        public string Fails { get; set; } = "";
        private void Fail(string where) { if (Fails != where) return; Fails = ""; throw new InvalidOperationException("probe " + where); }
        protected override Size MeasureOverride(Size available) { Fail("measuring"); return base.MeasureOverride(available); }
        public override void Render(Avalonia.Media.DrawingContext context) { Fail("drawing"); base.Render(context); }
    }

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessage(nint window, uint message, nint w, nint l);
    [LibraryImport("user32.dll", EntryPoint = "GetPropW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetProp(nint window, string name);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint window);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EmptyClipboard();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32.dll")] private static partial nint SetClipboardData(uint format, nint memory);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint size);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GlobalUnlock(nint memory);
    [LibraryImport("ole32.dll")] private static partial int OleGetClipboard(out nint data);
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindow(string? type, string title);
}
