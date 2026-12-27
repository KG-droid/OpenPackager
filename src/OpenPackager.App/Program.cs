using Avalonia;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels;
using OpenPackager.Core.Capture;

namespace OpenPackager.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) =>
        // The app copies itself into the sandbox or virtual machine that a capture runs in.
        args is [CaptureViewModel.GuestArgument, var folder] ? Errors.Run(() => CaptureGuest.Run(folder), false) : Errors.Run(() => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args));

    // The Avalonia designer looks for this method.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // For virtual machines and remote sessions whose graphics driver shows a blank window.
        return Environment.GetEnvironmentVariable("OPENPACKAGER_SOFTWARE_RENDERING") == "1"
            ? builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] }) : builder;
    }
}
