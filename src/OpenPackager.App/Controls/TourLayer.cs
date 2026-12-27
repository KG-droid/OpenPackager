using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenPackager.App.ViewModels;

namespace OpenPackager.App.Controls;

/// <summary>
/// Dims the window except for the control the tour is about, and puts the explanation next to it.
/// That control stays usable, so people take the steps themselves.
/// </summary>
public sealed class TourLayer : Panel, ICustomHitTest
{
    /// <summary>Marks a control so that the tour can point to it.</summary>
    public static readonly AttachedProperty<string?> IdProperty = AvaloniaProperty.RegisterAttached<TourLayer, Control, string?>("Id");
    public static string? GetId(Control control) => control.GetValue(IdProperty);
    public static void SetId(Control control, string? value) => control.SetValue(IdProperty, value);

    private const double Gap = 14, TitleBar = 48;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Control? target;
    private TourViewModel? tour;
    private int step = -1;
    /// <summary>The part of the window that is not dimmed. Empty when the step is about no control in particular.</summary>
    public Rect Hole { get; private set; }

    private readonly Dim dim = new() { IsHitTestVisible = false };

    public TourLayer()
    {
        timer.Tick += Services.Errors.Tick(Follow);
        Children.Add(dim);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        (tour, target, step, Hole) = (DataContext as TourViewModel, null, -1, default);
        if (tour is null) { timer.Stop(); return; }
        timer.Start();
        Follow();
    }

    /// <summary>Lets the tour see what the user did, and finds the control again after the window changed.</summary>
    public void Follow()
    {
        tour?.Check();
        if (tour is null || TopLevel.GetTopLevel(this) is not { } window) return;
        if (step != tour.Number) (step, target) = (tour.Number, null);
        if (target is null || !target.IsEffectivelyVisible || !target.IsAttachedToVisualTree() || GetId(target) != tour.Target)
        {
            target = tour.Target.Length == 0 ? null : window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => GetId(c) == tour.Target && c.IsEffectivelyVisible);
        }
        // Once is not enough: the list may still be moving, or the user scrolls away.
        if (target is not null && IsScrolledAway(target)) target.BringIntoView(new Rect(target.Bounds.Size).Inflate(Room));
        var hole = target?.TranslatePoint(default, this) is { } corner ? new Rect(corner, target.Bounds.Size).Inflate(5).Intersect(new(Bounds.Size)) : default;
        if (hole == Hole) return;
        Hole = dim.Hole = hole;
        InvalidateArrange();
        dim.InvalidateVisual();
    }

    /// <summary>Space around the target, so that its frame is never cut off.</summary>
    private const double Room = 12;

    private static bool IsScrolledAway(Control control)
    {
        if (control.FindAncestorOfType<ScrollViewer>() is not { } scroll || control.TranslatePoint(default, scroll) is not { } corner) return false;
        // Something larger than the page can only be shown in part.
        return control.Bounds.Height + 2 * Room > scroll.Bounds.Height ? !new Rect(scroll.Bounds.Size).Contains(corner + new Point(control.Bounds.Width / 2, control.Bounds.Height / 2))
            : corner.Y < Room / 2 || corner.Y + control.Bounds.Height > scroll.Bounds.Height - Room / 2;
    }

    public bool HitTest(Point point) => point.Y > TitleBar && !Hole.Contains(point);

    protected override Size ArrangeOverride(Size size)
    {
        dim.Arrange(new(size));
        foreach (var child in Children.Where(c => c != dim)) child.Arrange(new(Place(child.DesiredSize, size), child.DesiredSize));
        return size;
    }

    /// <summary>Beside the control where there is room, otherwise in a corner of it.</summary>
    private Point Place(Size box, Size all)
    {
        if (Hole.Width == 0) return new((all.Width - box.Width) / 2, (all.Height - box.Height) / 2);
        var x = Math.Clamp(Hole.X, Gap, Math.Max(Gap, all.Width - box.Width - Gap));
        var y = Math.Clamp(Hole.Y, Gap, Math.Max(Gap, all.Height - box.Height - Gap));
        if (Hole.Right + Gap + box.Width + Gap <= all.Width) return new(Hole.Right + Gap, y);
        // Before the place below, because a list would open on top of the explanation there.
        if (Hole.Y > TitleBar && Hole.X - Gap - box.Width >= Gap) return new(Hole.X - Gap - box.Width, y);
        if (Hole.Bottom + Gap + box.Height + Gap <= all.Height) return new(x, Hole.Bottom + Gap);
        if (Hole.Y - Gap - box.Height >= Gap) return new(x, Hole.Y - Gap - box.Height);
        return new(Hole.Right - box.Width - 2 * Gap, Hole.Bottom - box.Height - 2 * Gap);
    }

    private sealed class Dim : Control
    {
        public Rect Hole { get; set; }

        public override void Render(DrawingContext context)
        {
            var all = new RectangleGeometry(new(Bounds.Size));
            var hole = new RectangleGeometry(Hole, 8, 8);
            context.DrawGeometry(new SolidColorBrush(Colors.Black, 0.45), null, Hole.Width > 0 ? new CombinedGeometry(GeometryCombineMode.Exclude, all, hole) : all);
            if (Hole.Width > 0 && this.TryFindResource("Op.Accent", ActualThemeVariant, out var accent)) context.DrawRectangle(null, new Pen(accent as IBrush, 2), Hole, 8, 8);
        }
    }
}
