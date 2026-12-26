using Avalonia;
using Avalonia.Controls;

namespace OpenPackager.App.Controls;

/// <summary>Puts cards side by side when there is room, each in the column that is shortest so far. In a narrow window they are below each other.</summary>
public sealed class CardPanel : Panel
{
    private const double Gap = 14, Narrowest = 480, Widest = 800;

    protected override Size MeasureOverride(Size available)
    {
        var (width, columns) = Columns(available.Width);
        foreach (var card in Children) card.Measure(new(width, double.PositiveInfinity));
        return new(double.IsInfinity(available.Width) ? columns * (width + Gap) - Gap : available.Width, Place(width, columns, null));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (width, columns) = Columns(size.Width);
        Place(width, columns, (card, place) => card.Arrange(place));
        return size;
    }

    private (double Width, int Columns) Columns(double available)
    {
        if (double.IsInfinity(available)) return (Widest, 1);
        var columns = Math.Clamp((int)((available + Gap) / (Narrowest + Gap)), 1, Math.Max(1, Children.Count(c => c.IsVisible)));
        return (Math.Min(Widest, (available + Gap) / columns - Gap), columns);
    }

    private double Place(double width, int columns, Action<Control, Rect>? arrange)
    {
        var ends = new double[columns];
        foreach (var card in Children.Where(c => c.IsVisible))
        {
            var column = Array.IndexOf(ends, ends.Min());
            arrange?.Invoke(card, new(column * (width + Gap), ends[column], width, card.DesiredSize.Height));
            ends[column] += card.DesiredSize.Height + Gap;
        }
        return Math.Max(0, ends.Max() - Gap);
    }
}
