using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace OpenPackager.Popup.Ui;

/// <summary>Gives a logo that is hard to see on its background an outline around its shape. The rules are those of the popup of Suite Creator.</summary>
public static class LogoOutline
{
    private const double LowContrast = 2.5;
    private const int Thickness = 8, Largest = 96;

    /// <summary>The logo itself when it can be seen well enough.</summary>
    public static Bitmap? Apply(Bitmap? logo, Color background, Color outline)
    {
        if (logo is null || logo.PixelSize.Width < 1 || logo.PixelSize.Height < 1) return logo;
        try
        {
            var scale = Math.Min(1.0, (double)Largest / Math.Max(logo.PixelSize.Width, logo.PixelSize.Height));
            var size = new PixelSize(Math.Max(1, (int)Math.Round(logo.PixelSize.Width * scale)), Math.Max(1, (int)Math.Round(logo.PixelSize.Height * scale)));
            using var small = logo.CreateScaledBitmap(size, BitmapInterpolationMode.HighQuality);
            var pixels = Read(small);
            return Average(pixels) is { } color && Contrast(color, background) >= LowContrast ? logo : Draw(pixels, size, outline);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException) { return logo; }
    }

    private static double Contrast(Color a, Color b)
    {
        var (one, other) = (ReadableColors.Luminance(a) + 0.05, ReadableColors.Luminance(b) + 0.05);
        return Math.Max(one, other) / Math.Min(one, other);
    }

    /// <summary>Blue, green, red and alpha of every pixel, with the colors multiplied by alpha.</summary>
    private static unsafe byte[] Read(Bitmap picture)
    {
        var (size, row) = (picture.PixelSize, picture.PixelSize.Width * 4);
        var pixels = new byte[row * size.Height];
        if (picture.Format is not { BitsPerPixel: 32 }) throw new NotSupportedException();
        fixed (byte* p = pixels) picture.CopyPixels(new(size), (nint)p, pixels.Length, row);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (picture.Format == PixelFormat.Rgba8888) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            if (picture.AlphaFormat == AlphaFormat.Unpremul) for (var c = 0; c < 3; c++) pixels[i + c] = (byte)(pixels[i + c] * pixels[i + 3] / 255);
        }
        return pixels;
    }

    private static Color? Average(byte[] pixels)
    {
        long a = 0, r = 0, g = 0, b = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 32) continue;
            (b, g, r, a) = (b + pixels[i], g + pixels[i + 1], r + pixels[i + 2], a + pixels[i + 3]);
        }
        return a == 0 ? null : Color.FromRgb((byte)(r * 255 / a), (byte)(g * 255 / a), (byte)(b * 255 / a));
    }

    private static WriteableBitmap Draw(byte[] logo, PixelSize size, Color outline)
    {
        var (width, height) = (size.Width + 2 * Thickness, size.Height + 2 * Thickness);
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var ring = 0.0;
                if (!Solid(x - Thickness, y - Thickness))
                    for (var dy = -Thickness; dy <= Thickness; dy++)
                        for (var dx = -Thickness; dx <= Thickness; dx++)
                            if (Solid(x - Thickness + dx, y - Thickness + dy)) ring = Math.Max(ring, 1 - Math.Sqrt(dx * dx + dy * dy) / Thickness);
                var to = (y * width + x) * 4;
                (result[to], result[to + 1], result[to + 2], result[to + 3]) = ((byte)(outline.B * ring), (byte)(outline.G * ring), (byte)(outline.R * ring), (byte)(255 * ring));
                if (x < Thickness || y < Thickness || x >= width - Thickness || y >= height - Thickness) continue;
                var from = ((y - Thickness) * size.Width + x - Thickness) * 4;
                var rest = 255 - logo[from + 3];
                for (var i = 0; i < 4; i++) result[to + i] = (byte)Math.Min(255, logo[from + i] + result[to + i] * rest / 255);
            }
        var bitmap = new WriteableBitmap(new(width, height), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        for (var y = 0; y < height; y++) Marshal.Copy(result, y * width * 4, buffer.Address + y * buffer.RowBytes, width * 4);
        return bitmap;

        bool Solid(int x, int y) => x >= 0 && x < size.Width && y >= 0 && y < size.Height && logo[(y * size.Width + x) * 4 + 3] >= 64;
    }
}
