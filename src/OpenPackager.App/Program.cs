using Avalonia;

namespace OpenPackager.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // The Avalonia designer looks for this method.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        // For virtual machines and remote sessions whose graphics driver shows a blank window.
        return Environment.GetEnvironmentVariable("OPENPACKAGER_SOFTWARE_RENDERING") == "1"
            ? builder.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] }) : builder;
    }
}
