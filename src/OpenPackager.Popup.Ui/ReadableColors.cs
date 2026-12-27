using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>The message follows the light or dark theme of whoever sees it, so a colour for text has to be readable on both. Black, white and pastels are not.</summary>
public static class ReadableColors
{
    private const double Contrast = 3, Margin = 0.005;
    // The backgrounds of the card are #1C1D21 and white.
    private static readonly double Darkest = Contrast * (Luminance(Color.FromRgb(0x1C, 0x1D, 0x21)) + 0.05) - 0.05, Lightest = 1.05 / Contrast - 0.05;

    /// <summary>The colour itself when it can be read on both, and otherwise the nearest one that can.</summary>
    public static Color Clamp(Color color) => Luminance(color) switch
    {
        var l when l < Darkest => Blend(color, Colors.White, l => l >= Darkest + Margin),
        var l when l > Lightest => Blend(color, Colors.Black, l => l <= Lightest - Margin),
        _ => color
    };

    private static Color Blend(Color from, Color to, Func<double, bool> reached)
    {
        double low = 0, high = 1;
        for (var i = 0; i < 24; i++) { var middle = (low + high) / 2; if (reached(Luminance(Mix(middle)))) high = middle; else low = middle; }
        return Mix(high);
        Color Mix(double part) => Color.FromRgb(Between(from.R, to.R, part), Between(from.G, to.G, part), Between(from.B, to.B, part));
        static byte Between(byte a, byte b, double part) => (byte)Math.Round(a + (b - a) * part);
    }

    public static double Luminance(Color color)
    {
        static double Part(byte value) { var c = value / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
    }
}
