using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using OpenPackager.Popup.Ui;

namespace OpenPackager.Popup;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => AppBuilder.Configure<PopupApp>().UseWin32().UseSkia()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] })
        .StartWithClassicDesktopLifetime(args);
}

internal sealed class PopupApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new WarningWindow(new() { ProductName = "Contoso Proxy", Version = "2.0", Message = "**Contoso** is about to be *updated*.", DaysLeft = 3 });
        base.OnFrameworkInitializationCompleted();
    }
}
