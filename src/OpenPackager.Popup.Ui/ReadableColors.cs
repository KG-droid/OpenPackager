using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>The message follows the light or dark theme of whoever sees it, so a colour for text has to be readable on both. Black, white and pastels are not.</summary>
public static class ReadableColors
{
    private const double Contrast = 3, Margin = 0.005;
    // The backgrounds of the card are #161616 and white.
    private static readonly double Darkest = Contrast * (Luminance(Color.FromRgb(0x16, 0x16, 0x16)) + 0.05) - 0.05, Lightest = 1.05 / Contrast - 0.05;

    /// <summary>Whether a button or a shape in this colour stands out on a light and on a dark message. That takes less contrast than text.</summary>
    public static bool StandsOut(Color color) => Luminance(color) is var l && l + 0.05 >= 2 * (Darkest + 0.05) / Contrast && 1.05 / (l + 0.05) >= 2;

    /// <summary>Whether text in this colour can be read on a light and on a dark message.</summary>
    public static bool IsReadable(Color color) => Luminance(color) is var l && l >= Darkest && l <= Lightest;

    /// <summary>One of all the readable colours.</summary>
    /// <param name="hue">0 to 360.</param>
    /// <param name="strength">0 for grey to 1 for vivid.</param>
    /// <param name="level">0 for the darkest that can be read to 1 for the lightest.</param>
    public static Color At(double hue, double strength, double level)
    {
        var color = new HsvColor(1, hue % 360, Math.Clamp(strength, 0, 1), 1).ToRgb();
        var wanted = Darkest + Margin + (Lightest - Darkest - 2 * Margin) * Math.Clamp(level, 0, 1);
        return Luminance(color) > wanted ? Blend(color, Colors.Black, l => l <= wanted) : Blend(color, Colors.White, l => l >= wanted);
    }

    /// <summary>About where <see cref="At"/> has this colour.</summary>
    public static (double Hue, double Strength, double Level) Find(Color color)
    {
        var hsv = color.ToHsv();
        return (hsv.H, hsv.S, Math.Clamp((Luminance(color) - Darkest - Margin) / (Lightest - Darkest - 2 * Margin), 0, 1));
    }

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
