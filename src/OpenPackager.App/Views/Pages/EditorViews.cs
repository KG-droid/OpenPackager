using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core.Models;

namespace OpenPackager.App.Views.Pages;

/// <summary>Moves the details of a row below the list when the window is too narrow for both beside the tree.</summary>
internal static class NarrowLayout
{
    /// <summary>Moves the details below the content when there is no room beside it, and keeps the pane as wide as the user made it.</summary>
    public static void Adapt(Grid grid, Border details)
    {
        PaneWidth.Remember(grid);
        grid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 860;
            Grid.SetColumn(details, narrow ? 2 : 3);
            Grid.SetRow(details, narrow ? 1 : 0);
            Grid.SetRowSpan(details, narrow ? 1 : 2);
            details.Margin = narrow ? new(0, 12, 0, 0) : new(12, 0, 0, 0);
            details.Width = narrow ? double.NaN : 320;
            details.MaxHeight = narrow ? e.NewSize.Height * 0.45 : double.PositiveInfinity;
        };
    }
}

/// <summary>The pane on the left of a page can be dragged wider. It stays that way, also the next time the app starts.</summary>
internal static class PaneWidth
{
    private const double Narrowest = 170;

    public static void Remember(Grid grid)
    {
        var column = grid.ColumnDefinitions[0];
        var usual = column.Width.Value;
        var splitter = grid.Children.OfType<GridSplitter>().First();
        column.MinWidth = Narrowest;
        string Key() => grid.FindAncestorOfType<UserControl>()!.GetType().Name;
        AppSettings? Settings() => (TopLevel.GetTopLevel(grid)?.DataContext as MainWindowViewModel)?.Settings;
        void Fit()
        {
            // The content keeps at least half of the page.
            column.MaxWidth = Math.Max(Narrowest, grid.Bounds.Width / 2);
            var own = Settings()?.PaneWidths.GetValueOrDefault(Key()) ?? 0;
            column.Width = new(Math.Clamp(own > 0 ? own : grid.Bounds.Width < 860 ? Math.Min(usual, 220) : usual, Narrowest, column.MaxWidth));
        }
        grid.SizeChanged += (_, _) => Fit();
        void Keep(double width)
        {
            if (Settings() is not { } settings) return;
            if (width > 0) settings.PaneWidths[Key()] = Math.Round(width); else settings.PaneWidths.Remove(Key());
            settings.Save();
        }
        splitter.DragCompleted += (_, _) => Keep(column.ActualWidth);
        splitter.KeyUp += (_, e) => { if (e.Key is Avalonia.Input.Key.Left or Avalonia.Input.Key.Right) Keep(column.ActualWidth); };
        splitter.DoubleTapped += (_, _) => { Keep(0); Fit(); };
    }
}

public partial class FilesView : UserControl
{
    public FilesView()
    {
        InitializeComponent();
        NarrowLayout.Adapt(Layout, Details);
        RowMenu.Attach(Folders, new RowAction("New folder", "Icon.FolderAdd", () => (DataContext as FilesPage)?.NewFolderCommand), new RowAction("Rename", "Icon.Edit", () => (DataContext as FilesPage)?.RenameFolderCommand),
            new RowAction("Permissions", "Icon.Permissions", () => (DataContext as FilesPage)?.FolderPermissionsCommand, Shown: () => (DataContext as FilesPage)?.Workspace.ShowMsi == true), new RowAction("Remove", "Icon.Delete", () => (DataContext as FilesPage)?.RemoveFolderCommand));
        RowMenu.Attach(Grid, new RowAction("Extract", "Icon.Open", () => (DataContext as FilesPage)?.ExtractSelectedCommand, Shown: () => (DataContext as FilesPage)?.IsPackage == true), new RowAction("Remove", "Icon.Delete", () => (DataContext as FilesPage)?.RemoveFilesCommand, RowMenu.Delete));
        Grid.SelectionChanged += (_, _) => { if (DataContext is FilesPage page) page.Selection = [.. Grid.SelectedItems.OfType<FileRow>()]; };
        Grid.KeyDown += (_, e) => { if (e.Key == Key.Delete && DataContext is FilesPage page) { page.RemoveFilesCommand.Execute(null); e.Handled = true; } };
        DragDrop.SetAllowDrop(DropArea, true);
        DropArea.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; });
        DropArea.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths is { Count: > 0 } && DataContext is FilesPage page) await page.DropAsync(paths);
        });
    }
}

public partial class LogoView : UserControl
{
    public LogoView()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            e.Handled = true;
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path && DataContext is LogoPage page) await page.UseAsync(path);
        });
    }
}

public partial class RegistryView : UserControl
{
    public RegistryView()
    {
        InitializeComponent();
        NarrowLayout.Adapt(Layout, Details);
        RowMenu.Attach(Keys, new RowAction("New key", "Icon.FolderAdd", () => (DataContext as RegistryPage)?.NewKeyCommand), new RowAction("Rename", "Icon.Edit", () => (DataContext as RegistryPage)?.RenameKeyCommand), new RowAction("Remove", "Icon.Delete", () => (DataContext as RegistryPage)?.RemoveKeyCommand));
        RowMenu.Attach(Grid, new RowAction("Remove", "Icon.Delete", () => (DataContext as RegistryPage)?.RemoveValuesCommand, RowMenu.Delete));
        Grid.SelectionChanged += (_, _) => { if (DataContext is RegistryPage page) page.Selection = [.. Grid.SelectedItems.OfType<RegistryItem>()]; };
        Grid.KeyDown += (_, e) => { if (e.Key == Key.Delete && DataContext is RegistryPage page) { page.RemoveValuesCommand.Execute(null); e.Handled = true; } };
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p?.EndsWith(".reg", StringComparison.OrdinalIgnoreCase) == true) is not { } path || DataContext is not RegistryPage page) return;
            e.Handled = true;
            await page.ImportFileAsync(path);
        });
    }
}

public partial class PermissionsView : UserControl { public PermissionsView() => InitializeComponent(); }
public partial class PermissionEditorView : UserControl { public PermissionEditorView() => InitializeComponent(); }

public partial class SetupUiView : UserControl
{
    public SetupUiView()
    {
        InitializeComponent();
        Preview.PropertyChanged += (_, e) => { if (e.Property == DataContextProperty) ShowCaption(); };
        Preview.LayoutUpdated += (_, _) => ShowCaption();
        RowMenu.Attach(PageList, new RowAction("Move up", "Icon.Up", () => (DataContext as SetupUiPage)?.MovePageUpCommand, Shown: () => (DataContext as SetupUiPage)?.CanMove == true), new RowAction("Move down", "Icon.Down", () => (DataContext as SetupUiPage)?.MovePageDownCommand, Shown: () => (DataContext as SetupUiPage)?.CanMove == true),
            new RowAction("Remove", "Icon.Delete", () => (DataContext as SetupUiPage)?.RemovePageCommand, Shown: () => (DataContext as SetupUiPage)?.CanMove == true));
    }

    private void ShowCaption() { if (DataContext is SetupUiPage page && page.Expand(page.Caption) is var text && WindowCaption.Text != text) WindowCaption.Text = text; }
    private void OnAccent(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (DataContext is SetupUiPage page && sender is Control { DataContext: string color }) page.Design.AccentColor = color; }
}

public partial class TablesView : UserControl
{
    private TablesPage? page;

    public TablesView()
    {
        InitializeComponent();
        PaneWidth.Remember(Layout);
        RowMenu.Attach(Grid, new RowAction("Copy to a new row", "Icon.Copy", () => page?.CopyRowCommand), new RowAction("Remove", "Icon.Delete", () => page?.RemoveRowCommand, RowMenu.Delete));
        Grid.KeyDown += (_, e) => { if (e.Key == Key.Delete && page?.SelectedRow is not null) { page.RemoveRowCommand.Execute(null); e.Handled = true; } };
        Search.KeyDown += (_, e) => { if (e.Key == Key.Escape && page is { IsSearching: true }) { page.SearchText = ""; e.Handled = true; } };
        DetachedFromVisualTree += (_, _) => { if (page is not null) page.PropertyChanged -= OnPage; };
        AttachedToVisualTree += (_, _) => { if (page is not null) { page.PropertyChanged -= OnPage; page.PropertyChanged += OnPage; BuildColumns(); } };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (page is not null) page.PropertyChanged -= OnPage;
        page = DataContext as TablesPage;
        if (page is null) return;
        page.PropertyChanged += OnPage;
        BuildColumns();
    }

    private void OnPage(object? sender, System.ComponentModel.PropertyChangedEventArgs e) 
    {
        if (e.PropertyName == nameof(TablesPage.Columns)) BuildColumns();
        // A row chosen from the search results can be far down.
        else if (e.PropertyName == nameof(TablesPage.SelectedRow) && page?.SelectedRow is { } row) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (page?.SelectedRow == row) Grid.ScrollIntoView(row, null); }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>Every table has its own columns, so they are created when the table changes.</summary>
    private void BuildColumns()
    {
        Grid.Columns.Clear();
        foreach (var (i, column) in page!.Columns.Index())
            Grid.Columns.Add(new DataGridTextColumn { Header = column.IsKey ? column.Name + " *" : column.Name, Binding = new Binding($"Cells[{i}]"), Width = DataGridLength.Auto, MinWidth = 80, MaxWidth = 320 });
    }
}

public partial class UserWarningView : UserControl
{
    private UserWarningPage? page;
    private OpenPackager.Popup.Ui.WarningWindow? trying;

    public UserWarningView()
    {
        InitializeComponent();
        Card.Decided += until =>
        {
            page?.Answered(new(until is null ? OpenPackager.Popup.Ui.WarningAnswer.Continue : OpenPackager.Popup.Ui.WarningAnswer.Later, until));
            if (page is not null) Card.Warning = page.Content;
        };
        Try.Click += (_, _) => TryIt();
        DataContextChanged += (_, _) => Follow(DataContext as UserWarningPage);
        DetachedFromVisualTree += (_, _) => { trying?.Close(); Follow(null); };
        AttachedToVisualTree += (_, _) => { Follow(DataContext as UserWarningPage); if (page is not null) ShowTheme(true); };
        // Too narrow for both: the preview goes above the settings.
        Layout.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 940;
            Layout.ColumnDefinitions[1].Width = new(narrow ? 0 : 14);
            Layout.ColumnDefinitions[2].Width = new(narrow ? 0 : 474);
            Grid.SetColumn(PreviewBox, narrow ? 0 : 2);
            Grid.SetRowSpan(PreviewBox, narrow ? 1 : 2);
            Grid.SetRow(SettingsBox, narrow ? 1 : 0);
            Grid.SetRowSpan(SettingsBox, narrow ? 1 : 2);
            PreviewBox.Margin = new(0, 0, 0, narrow ? 14 : 0);
            PreviewBox.MaxHeight = narrow ? e.NewSize.Height * 0.55 : double.PositiveInfinity;
        };
    }

    private void Follow(UserWarningPage? next)
    {
        if (page is not null) page.PropertyChanged -= OnPage;
        page = next;
        if (page is null) return;
        page.PropertyChanged += OnPage;
        ShowTheme();
        Card.Warning = page.Content;
    }

    private void OnPage(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserWarningPage.Content)) Card.Warning = page!.Content;
        else if (e.PropertyName == nameof(UserWarningPage.OnDark)) ShowTheme();
    }

    private void ShowTheme(bool again = false)
    {
        var wanted = page!.OnDark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
        // The scope only looks its colours up when its theme changes while it is shown, and light is what it starts with.
        if (again) Scope.RequestedThemeVariant = page.OnDark ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        Scope.RequestedThemeVariant = wanted;
    }

    private void TryIt()
    {
        if (page is null) return;
        trying?.Close();
        trying = new(page.Content) { AllowClosing = true, RequestedThemeVariant = Scope.RequestedThemeVariant };
        trying.Finished += page.Answered;
        trying.Show();
    }

    private void OnAccent(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (page is not null && sender is Control { DataContext: string color }) page.Settings.Accent = color; }
}

public partial class StoreSearchView : UserControl
{
    public StoreSearchView()
    {
        InitializeComponent();
        Words.KeyDown += (_, e) => { if (e.Key == Key.Enter && DataContext is BrowserExtensionsPage page) { page.BrowseCommand.Execute(ExtensionSource.ChromeWebStore); e.Handled = true; } };
        if (Open.Flyout is Avalonia.Controls.Primitives.PopupFlyoutBase flyout) flyout.Opened += (_, _) => Words.Focus();
    }
}

public partial class BrowserExtensionsView : UserControl
{
    private Window? window;

    public BrowserExtensionsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            window = TopLevel.GetTopLevel(this) as Window;
            if (window is not null) window.Activated += OnActivated;
            if (DataContext is BrowserExtensionsPage page) page.ReadClipboard = ReadClipboardAsync;
        };
        DetachedFromVisualTree += (_, _) => { if (window is not null) window.Activated -= OnActivated; };
    }

    private async void OnActivated(object? sender, EventArgs e) => await (DataContext is BrowserExtensionsPage page ? page.ReturnedAsync() : Task.CompletedTask);

    private async Task<string?> ReadClipboardAsync()
    {
        // Another program can hold the clipboard for a moment.
        try { return window?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null; }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TimeoutException) { return null; }
    }
}
