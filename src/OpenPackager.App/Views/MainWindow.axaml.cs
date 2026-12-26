using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels;

namespace OpenPackager.App.Views;

public partial class MainWindow : Window
{
    private bool closing;
    public WindowShell Shell { get; }

    public MainWindow()
    {
        InitializeComponent();
        if (Screens.Primary is { } screen) FitTo(new(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling));
        Shell = new WindowShell(this);
        Toast.DataContext = Overlay.DataContext = Shell;
        Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(WindowShell.Current)) return;
            if (Shell.Current is { HasInput: true }) Dispatcher.UIThread.Post(() => { Input.Focus(); Input.SelectAll(); }, DispatcherPriority.Loaded);
            else if (Shell.Current is not null) Dispatcher.UIThread.Post(() => Overlay.Focus(), DispatcherPriority.Loaded);
        };
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>Without this the title bar is out of reach on a small screen, because the window is centered.</summary>
    public void FitTo(Size area)
    {
        const double edge = 16;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, area.Width - edge), Math.Min(MinHeight, area.Height - edge));
        (Width, Height) = (Math.Min(Width, area.Width - edge), Math.Min(Height, area.Height - edge));
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (Shell.HasDialog)
        {
            if (e.Key == Key.Escape) { Shell.Current!.Dismiss(); e.Handled = true; }
            // Shortcuts must not reach the window behind a dialog.
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.S or Key.O || e.Key == Key.F5) e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && ViewModel?.Tour is { } tour) { tour.End(); e.Handled = true; return; }
        // Text boxes have their own undo.
        if (e.Source is TextBox or AvaloniaEdit.Editing.TextArea || e.KeyModifiers != KeyModifiers.Control || ViewModel?.Workspace is not { } workspace) return;
        var command = e.Key switch { Key.Z => workspace.UndoCommand, Key.Y => workspace.RedoCommand, _ => null };
        if (command?.CanExecute(null) != true) return;
        command.Execute(null);
        e.Handled = true;
    }

    /// <summary>Opens a package or project dropped anywhere that does not accept files itself.</summary>
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.Handled || e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is not { } path || ViewModel is null) return;
        if (Path.GetExtension(path).ToLowerInvariant() is ".opkg" or ".msi" or ".mst" or ".msix" or ".appx") await ViewModel.OpenAsync(path);
        else if (Path.GetExtension(path).ToLowerInvariant() is ".log" or ".txt") await ViewModel.ShowLogAsync(path);
    }

    private void ToggleTheme(object? sender, RoutedEventArgs e)
    {
        var theme = ActualThemeVariant == ThemeVariant.Dark ? "Light" : "Dark";
        App.ApplyTheme(theme);
        if (ViewModel is null) return;
        ViewModel.Settings.Theme = theme;
        ViewModel.Settings.Save();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (closing || ViewModel?.Workspace is not { } workspace) return;
        // Windows allows only a moment when it shuts down. Keep the work and offer it again at the next launch.
        if (workspace.IsDirty && e.CloseReason == WindowCloseReason.OSShutdown) workspace.KeepForNextLaunch();
        else if (workspace.IsDirty)
        {
            e.Cancel = true;
            if (Shell.HasDialog || !await ViewModel.CanLeaveAsync()) return;
            closing = true;
            Close();
        }
        workspace.Page<ViewModels.Pages.TablesPage>()?.Close();
        workspace.Dispose();
    }
}
