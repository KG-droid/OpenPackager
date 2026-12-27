using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>The programs in a row with the middle one in front, and arrows when there are more. Works as the one in the popup of Suite Creator.</summary>
public sealed class ProgramCarousel : UserControl
{
    private readonly StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = RelativePoint.TopLeft };
    private readonly TranslateTransform shift = new();
    private readonly Border view;
    private readonly Button previous, next;
    private int selected;
    private double pressedAt;

    public ProgramCarousel()
    {
        (Height, Background) = (70, Brushes.Transparent);
        row.RenderTransform = shift;
        view = new() { ClipToBounds = true, Child = row, [Grid.ColumnProperty] = 1 };
        (previous, next) = (Arrow("Previous program", "M7,1 L2,8 L7,15", 0), Arrow("Next program", "M2,1 L7,8 L2,15", 2));
        previous.Click += (_, _) => Select(selected - 1);
        next.Click += (_, _) => Select(selected + 1);
        Content = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Children = { previous, view, next } };
        PointerWheelChanged += (_, e) => { Select(selected + (e.Delta.Y < 0 ? 1 : -1)); e.Handled = true; };
        view.PointerPressed += (_, e) => pressedAt = e.GetPosition(view).X;
        view.PointerReleased += (_, e) => { if (Math.Abs(e.GetPosition(view).X - pressedAt) is > 20) Select(selected + (e.GetPosition(view).X < pressedAt ? 1 : -1)); };
        view.SizeChanged += (_, _) => Center();
        row.SizeChanged += (_, _) => Center();
    }

    private static Button Arrow(string name, string shape, int column)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(shape), StrokeThickness = 3, Width = 9, Height = 16 };
        path[!Shape.StrokeProperty] = path.GetResourceObservable("CardArrow").ToBinding();
        return new() { Content = path, Background = Brushes.Transparent, Padding = new(8), Margin = column == 0 ? new(0, 0, 8, 0) : new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = column, [AutomationProperties.NameProperty] = name };
    }

    public void Show(IEnumerable<Control> programs)
    {
        row.Children.Clear();
        row.Children.AddRange(programs);
        shift.Transitions = null;
        Select(row.Children.Count / 2);
    }

    private void Select(int index)
    {
        if (row.Children.Count == 0) return;
        selected = Math.Clamp(index, 0, row.Children.Count - 1);
        for (var i = 0; i < row.Children.Count; i++)
        {
            var (scale, opacity) = Math.Abs(i - selected) switch { 0 => (1.0, 1.0), 1 => (0.75, 0.6), _ => (0.5, 0.35) };
            (row.Children[i].RenderTransformOrigin, row.Children[i].RenderTransform, row.Children[i].Opacity) = (RelativePoint.Center, new ScaleTransform(scale, scale), opacity);
        }
        // Hidden rather than gone, so that the row does not jump.
        (previous.Opacity, previous.IsEnabled) = selected > 0 ? (1, true) : (0, false);
        (next.Opacity, next.IsEnabled) = selected < row.Children.Count - 1 ? (1, true) : (0, false);
        Center();
    }

    private void Center()
    {
        if (row.Children.Count == 0 || view.Bounds.Width <= 0 || row.Children[selected].Bounds.Width <= 0) return;
        shift.X = view.Bounds.Width / 2 - row.Children[selected].Bounds.Center.X;
        // The first time it is in its place at once.
        shift.Transitions ??= [new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromSeconds(0.5), Easing = new CubicEaseOut() }];
    }
}
