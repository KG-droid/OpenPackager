using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenPackager.Popup.Ui;

namespace OpenPackager.App.Controls;

/// <summary>Chooses a colour for the user warning. It only has the ones that stand out on both a light and a dark message.</summary>
public sealed class ReadableColorPicker : UserControl
{
    public static readonly StyledProperty<Color> ColorProperty = AvaloniaProperty.Register<ReadableColorPicker, Color>(nameof(Color), Colors.Black, defaultBindingMode: BindingMode.TwoWay);
    public Color Color { get => GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private readonly Border swatch = new() { Width = 22, Height = 16, CornerRadius = new(3) }, sample = new() { Height = 26, CornerRadius = new(6) };
    private readonly Slider strength = new() { Minimum = 0, Maximum = 1, Value = 1, SmallChange = 0.05, LargeChange = 0.2 };
    private readonly ReadableColorField field = new() { Name = "Field", Width = 280, Height = 130 };
    private bool updating;

    public ReadableColorPicker()
    {
        AutomationProperties.SetName(strength, "Strength of the colour");
        AutomationProperties.SetName(field, "Colour and brightness");
        var button = new DropDownButton { Content = swatch, Padding = new(8, 5), Flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 8, Width = 280,
                Children = { field, new DockPanel { Children = { new TextBlock { Text = "Grey", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) }, Right(new TextBlock { Text = "Vivid", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 0, 0) }), strength } }, sample,
                    new TextBlock { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap, Text = "Only colours that are easy to see on both a light and a dark message." } }
            }
        } };
        Content = button;
        field.Picked += Choose;
        strength.ValueChanged += (_, e) => { if (updating) return; field.Strength = e.NewValue; Choose(); };
        PropertyChanged += (_, e) => { if (e.Property == AutomationProperties.NameProperty) AutomationProperties.SetName(button, AutomationProperties.GetName(this)); };
        Show();
        static Control Right(Control control) { DockPanel.SetDock(control, Dock.Right); return control; }
    }

    private void Choose()
    {
        updating = true;
        SetCurrentValue(ColorProperty, ReadableColors.At(field.Hue, field.Strength, field.Level));
        updating = false;
        Show();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ColorProperty || updating) return;
        updating = true;
        (field.Hue, field.Strength, field.Level) = ReadableColors.Find(Color);
        // From black or grey, the first click should give a colour.
        if (field.Strength < 0.05) field.Strength = 1;
        strength.Value = field.Strength;
        updating = false;
        Show();
    }

    private void Show() => swatch.Background = sample.Background = new SolidColorBrush(Color);
}

/// <summary>All hues from left to right, from the lightest at the top to the darkest.</summary>
public sealed class ReadableColorField : Control
{
    private WriteableBitmap? picture;
    private double hue, level, amount = 1, drawn = -1;
    public double Hue { get => hue; set { hue = value; InvalidateVisual(); } }
    public double Level { get => level; set { level = value; InvalidateVisual(); } }
    public double Strength { get => amount; set { amount = value; InvalidateVisual(); } }
    public event Action? Picked;

    public ReadableColorField() => (Focusable, ClipToBounds, Cursor) = (true, true, new(StandardCursorType.Cross));

    public override void Render(DrawingContext context)
    {
        const int width = 140, height = 65;
        if (drawn != amount)
        {
            picture ??= new(new(width, height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            var pixels = new int[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var c = ReadableColors.At(360.0 * x / width, amount, 1 - y / (height - 1.0));
                    pixels[y * width + x] = 0xFF << 24 | c.R << 16 | c.G << 8 | c.B;
                }
            using (var buffer = picture.Lock())
                for (var y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * width, buffer.Address + y * buffer.RowBytes, width);
            drawn = amount;
        }
        context.DrawImage(picture!, new Rect(Bounds.Size));
        var at = new Point(hue / 360 * Bounds.Width, (1 - level) * Bounds.Height);
        context.DrawEllipse(null, new Pen(Brushes.Black, 4), at, 6, 6);
        context.DrawEllipse(null, new Pen(Brushes.White, 2), at, 6, 6);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); Focus(); e.Pointer.Capture(this); Pick(e.GetPosition(this)); e.Handled = true; }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (ReferenceEquals(e.Pointer.Captured, this) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Pick(e.GetPosition(this)); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); e.Pointer.Capture(null); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var (x, y) = e.Key switch { Key.Left => (-5, 0), Key.Right => (5, 0), Key.Up => (0, 0.05), Key.Down => (0, -0.05), _ => (0, 0.0) };
        if ((x, y) == (0, 0)) return;
        (Hue, Level) = (Math.Clamp(hue + x, 0, 359.9), Math.Clamp(level + y, 0, 1));
        Picked?.Invoke();
        e.Handled = true;
    }

    private void Pick(Point at)
    {
        (Hue, Level) = (Math.Clamp(at.X / Bounds.Width, 0, 0.9999) * 360, 1 - Math.Clamp(at.Y / Bounds.Height, 0, 1));
        Picked?.Invoke();
    }
}
