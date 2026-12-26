using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core.Models;

namespace OpenPackager.App.Views.Pages;

/// <summary>Moves the details of a row below the list when the window is too narrow for both beside the tree.</summary>
internal static class NarrowLayout
{
    public static void Adapt(Grid grid, Border details)
    {
        var width = grid.ColumnDefinitions[0].Width;
        grid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 860;
            grid.ColumnDefinitions[0].Width = narrow ? new(220) : width;
            Grid.SetColumn(details, narrow ? 2 : 3);
            Grid.SetRow(details, narrow ? 1 : 0);
            Grid.SetRowSpan(details, narrow ? 1 : 2);
            details.Margin = narrow ? new(0, 12, 0, 0) : new(12, 0, 0, 0);
            details.Width = narrow ? double.NaN : 320;
            details.MaxHeight = narrow ? e.NewSize.Height * 0.45 : double.PositiveInfinity;
        };
    }
}

public partial class FilesView : UserControl
{
    public FilesView()
    {
        InitializeComponent();
        NarrowLayout.Adapt(Layout, Details);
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
        Bold.Click += (_, _) => Mark("**");
        Italic.Click += (_, _) => Mark("*");
        MessageBox.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.B or Key.I)) return;
            Mark(e.Key == Key.B ? "**" : "*");
            e.Handled = true;
        };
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

    /// <summary>Puts the marks around the selected text, or takes them away again.</summary>
    private void Mark(string mark)
    {
        var text = MessageBox.Text ?? "";
        var (start, end) = (Math.Min(MessageBox.SelectionStart, MessageBox.SelectionEnd), Math.Max(MessageBox.SelectionStart, MessageBox.SelectionEnd));
        // Marks around spaces are hard to see and to get right.
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        int Stars(int at, int step) { var n = 0; while (at >= 0 && at < text.Length && text[at] == '*') { n++; at += step; } return n; }
        var marked = end > start && Math.Min(Stars(start - 1, -1), Stars(end, 1)) is var stars && (mark.Length == 2 ? stars >= 2 : stars is 1 or 3);
        var by = marked ? -mark.Length : mark.Length;
        MessageBox.Text = marked ? text[..(start + by)] + text[start..end] + text[(end - by)..] : text[..start] + mark + text[start..end] + mark + text[end..];
        MessageBox.Focus();
        (MessageBox.SelectionStart, MessageBox.SelectionEnd) = (start + by, end + by);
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
