using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Controls;

/// <summary>Draws a wizard page the way Windows Installer lays it out. Clicking a question selects it.</summary>
public sealed class SetupPreview : Canvas
{
    private const double Unit = 1.5;
    private static readonly IBrush Face = Brush.Parse("#F0F0F0"), Ink = Brush.Parse("#1A1A1A"), Faint = Brush.Parse("#A0A0A0"), Edge = Brush.Parse("#8A8A8A"), ButtonFace = Brush.Parse("#FDFDFD");

    private SetupUiPage? page;
    private (string Path, DateTime Time, Bitmap? Image)[] images = [];

    public SetupPreview()
    {
        (Width, Height, ClipToBounds, Background) = (SetupLayout.Width * Unit, SetupLayout.Height * Unit, true, Face);
        DetachedFromVisualTree += (_, _) => { if (page is not null) page.PropertyChanged -= OnPage; };
        AttachedToVisualTree += (_, _) => { if (page is not null) { page.PropertyChanged -= OnPage; page.PropertyChanged += OnPage; Draw(); } };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (page is not null) page.PropertyChanged -= OnPage;
        page = DataContext as SetupUiPage;
        if (page is null) return;
        page.PropertyChanged += OnPage;
        Draw();
    }

    private void OnPage(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SetupUiPage.Screen) or nameof(SetupUiPage.SelectedQuestion)) Draw();
    }

    private void Draw()
    {
        Children.Clear();
        if (page?.Screen is not { } screen) return;
        var design = page.Design;
        var accent = new SolidColorBrush(page.Accent);
        var font = new FontFamily(design.FontName.Length > 0 ? design.FontName + ", Inter" : "Inter");
        foreach (var e in screen.Elements)
        {
            var question = e.ItemId is null ? null : page.Project.SetupQuestions.FirstOrDefault(q => q.Id == e.ItemId);
            TextBlock Label(string text, double size = 13, IBrush? brush = null) => new() { Text = page.Expand(text), FontFamily = font, FontSize = size, Foreground = brush ?? Ink, TextWrapping = TextWrapping.Wrap };
            Control Box(Control? child, IBrush? fill = null) => new Border { Background = fill ?? Brushes.White, BorderBrush = Edge, BorderThickness = new(1), Child = child, Padding = new(5, 0) };
            TextBlock Middle(string text) { var t = Label(text); (t.VerticalAlignment, t.TextWrapping, t.TextTrimming) = (VerticalAlignment.Center, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis); return t; }
            Control Tick(string text, bool on, bool round)
            {
                var mark = new Border { Width = 15, Height = 15, CornerRadius = new(round ? 8 : 2), BorderThickness = new(1), BorderBrush = on ? accent : Edge, Background = on ? accent : Brushes.White, VerticalAlignment = VerticalAlignment.Center };
                if (on) mark.Child = round ? new Border { Width = 5, Height = 5, CornerRadius = new(3), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    : new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M3,7 L6,10 L11,4"), Stroke = Brushes.White, StrokeThickness = 1.6 };
                return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { mark, Middle(text) } };
            }
            Control Picture(string path) => Load(path) is { } image ? new Image { Source = image, Stretch = Stretch.Fill } : new Border { Background = accent };
            var initial = question?.InitialValue ?? "";
            if (initial.Length == 0 && question is { Kind: not SetupQuestionKind.CheckBox }) initial = page.Project.Properties.FirstOrDefault(p => p.Name == question.Property)?.Value ?? "";
            Control control = e.Kind switch
            {
                SetupElementKind.Panel => new Border { Background = Brushes.White },
                SetupElementKind.Accent => new Border { Background = accent },
                SetupElementKind.SideImage => Picture(design.SideImagePath),
                SetupElementKind.Logo => Picture(design.LogoPath),
                SetupElementKind.Heading => Label(e.Text, 19),
                SetupElementKind.Line => new Border { Background = Brush.Parse("#D0D0D0") },
                SetupElementKind.Button => new Border { Background = ButtonFace, BorderBrush = e.IsDefault ? accent : Brush.Parse("#C4C4C4"), BorderThickness = new(1), CornerRadius = new(3), Child = new TextBlock { Text = e.Text, FontFamily = font, FontSize = 13, Foreground = e.IsEnabled ? Ink : Faint, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
                SetupElementKind.TextBox => Box(Middle(e.Property == PackageProject.InstallDirId ? page.FolderText : initial)),
                SetupElementKind.Password => Box(Middle(new string('●', initial.Length))),
                SetupElementKind.CheckBox => Tick(e.Text, question?.IsChecked ?? (page.IsFinish && design.RunByDefault), false),
                SetupElementKind.DropDown => Box(new DockPanel { Children = { Chevron(), Middle(question!.ParseChoices().FirstOrDefault(c => c.Value == initial).Text ?? "") } }),
                SetupElementKind.RadioButtons => Radios((e.Choices ?? question!.ParseChoices()).Select(c => Tick(c.Text, c.Value == (e.Choices is null ? initial : e.Initial), true))),
                SetupElementKind.License => Box(Label(LicenseText(), 12)),
                SetupElementKind.FeatureTree => Box(Tree(Label)),
                SetupElementKind.FeatureText => Label(e.Name == "Description" ? page.Project.Features.FirstOrDefault()?.Description ?? "" : "Needs 24 MB on your drive."),
                SetupElementKind.Progress => new Border { Background = Brush.Parse("#E2E2E2"), Child = new Border { Background = accent, Width = e.Width * Unit * 0.45, HorizontalAlignment = HorizontalAlignment.Left } },
                _ => Label(e.Text)
            };
            (control.Width, control.Height) = (e.Width * Unit, Math.Max(1, e.Height * Unit));
            SetLeft(control, e.X * Unit);
            SetTop(control, e.Y * Unit);
            Children.Add(control);
        }

        // Transparent areas on top catch the clicks, so any part of a question selects it.
        foreach (var group in screen.Elements.Where(e => e.ItemId is not null).GroupBy(e => e.ItemId))
        {
            var (top, bottom) = (group.Min(e => e.Y), group.Max(e => e.Y + e.Height));
            var selected = page.SelectedQuestion?.Id == group.Key;
            var area = new Border { Name = "Hit", Tag = group.Key, Background = Brushes.Transparent, CornerRadius = new(4), BorderThickness = new(1.5), BorderBrush = selected ? accent : Brushes.Transparent, Width = 342 * Unit, Height = (bottom - top + 6) * Unit, Cursor = new(StandardCursorType.Hand) };
            area.PointerEntered += (_, _) => { if (!selected) area.BorderBrush = Edge; };
            area.PointerExited += (_, _) => { if (!selected) area.BorderBrush = Brushes.Transparent; };
            area.PointerPressed += (_, _) => page.SelectedQuestion = page.Project.SetupQuestions.FirstOrDefault(q => q.Id == group.Key);
            SetLeft(area, 14 * Unit);
            SetTop(area, (top - 3) * Unit);
            Children.Add(area);
        }
    }

    private static Control Chevron()
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,0 L4,4 L8,0"), Stroke = Ink, StrokeThickness = 1.2, VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 3, 0) };
        DockPanel.SetDock(path, Dock.Right);
        return path;
    }

    private static Control Radios(IEnumerable<Control> items)
    {
        var panel = new StackPanel();
        foreach (var item in items) { item.Height = SetupLayout.RadioHeight * Unit; panel.Children.Add(item); }
        return panel;
    }

    private Control Tree(Func<string, double, IBrush?, TextBlock> label)
    {
        var panel = new StackPanel { Margin = new(2, 6) };
        void Add(string parent, int depth)
        {
            if (depth > 8) return;
            foreach (var f in page!.Project.Features.Where(f => (f.ParentId ?? "") == parent))
            {
                var box = new Border { Width = 15, Height = 15, BorderThickness = new(1), BorderBrush = Edge, Background = f.InstallByDefault || f.Required ? new SolidColorBrush(page.Accent) : Brushes.White, VerticalAlignment = VerticalAlignment.Center };
                panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new(depth * 18, 2, 0, 2), Children = { box, label(f.Title.Length > 0 ? f.Title : f.Id, 13, null) } });
                Add(f.Id, depth + 1);
            }
        }
        Add("", 0);
        return panel;
    }

    private string LicenseText()
    {
        if (page!.Resolve(page.Msi.LicensePath) is not { } path) return "Choose a licence file to show it here.";
        try
        {
            using var reader = new StreamReader(path);
            var buffer = new char[1500];
            var text = new string(buffer, 0, reader.ReadBlock(buffer));
            return text.StartsWith("{\\rtf", StringComparison.Ordinal) ? "The formatted licence text appears here." : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    /// <summary>Loads a picture once, and again when the file changes.</summary>
    private Bitmap? Load(string source)
    {
        if (page!.Resolve(source) is not { } path) return null;
        var time = File.GetLastWriteTimeUtc(path);
        if (images.FirstOrDefault(i => i.Path == path && i.Time == time) is { Path: not null } known) return known.Image;
        Bitmap? image = null;
        try { image = new Bitmap(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        images = [.. images.Where(i => i.Path != path).TakeLast(3), (path, time, image)];
        return image;
    }
}
