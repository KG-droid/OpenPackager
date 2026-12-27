using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace OpenPackager.Core.Services;

/// <summary>One logo size of an MSIX. Windows picks the closest one for the screen it draws on.</summary>
/// <param name="Name">The logo the size belongs to, which is also the manifest's file name without extension.</param>
/// <param name="Qualifier">The part of the file name that tells Windows when to use it. Empty for the standard size.</param>
public sealed record LogoSize(string Name, string Qualifier, string Label, int Width, int Height, bool IsTile)
{
    public string Key => Qualifier.Length == 0 ? Name : Name + "." + Qualifier;

    /// <summary>The files in the package. Taskbar sizes exist three times: with a background plate, and without one for dark and light themes.</summary>
    public IEnumerable<string> FileNames => Qualifier.StartsWith("targetsize", StringComparison.Ordinal)
        ? [Key + ".png", Key + "_altform-unplated.png", Key + "_altform-lightunplated.png"] : [Key + ".png"];
}

/// <summary>Makes every logo and icon size from one picture.</summary>
[SupportedOSPlatform("windows")]
public static class LogoImages
{
    public static IReadOnlyList<LogoSize> Sizes { get; } =
    [
        .. Scales("Square44x44Logo", 44, 44, false, 100, 125, 150, 200, 400),
        .. ((int[])[16, 24, 32, 48, 256]).Select(s => new LogoSize("Square44x44Logo", $"targetsize-{s}", "Taskbar and lists", s, s, false)),
        .. Scales("Square71x71Logo", 71, 71, true, 100, 125, 150, 200, 400), .. Scales("Square150x150Logo", 150, 150, true, 100, 125, 150, 200, 400),
        .. Scales("Wide310x150Logo", 310, 150, true, 100, 125, 150, 200), .. Scales("Square310x310Logo", 310, 310, true, 100, 125, 150, 200), .. Scales("StoreLogo", 50, 50, false, 100, 125, 150, 200, 400)
    ];

    private static IEnumerable<LogoSize> Scales(string name, int width, int height, bool tile, params int[] scales) =>
        scales.Select(s => new LogoSize(name, s == 100 ? "" : $"scale-{s}", $"{s}%", Scale(width, s), Scale(height, s), tile));
    private static int Scale(int size, int percent) => (int)Math.Round(size * percent / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>Opens a picture, an icon, or the icon of a program.</summary>
    public static Bitmap Load(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".exe" or ".dll")
            {
                using var icon = Icon.ExtractIcon(path, 0, 256) ?? throw new BuildException($"'{Path.GetFileName(path)}' has no icon.");
                return icon.ToBitmap();
            }
            if (extension == ".ico")
            {
                return LoadIcon(File.ReadAllBytes(path));
            }
            // A copy, because the original keeps the file locked.
            using var file = new Bitmap(path);
            return new Bitmap(file);
        }
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or System.ComponentModel.Win32Exception)
        {
            throw new BuildException($"'{Path.GetFileName(path)}' is not a picture that can be read.");
        }
    }

    // The Icon class overlooks the 256 pixel image, whose size is stored as 0. So this picks the largest one itself.
    private static Bitmap LoadIcon(byte[] data)
    {
        if (data.Length < 22 || BitConverter.ToInt16(data, 2) != 1) throw new ArgumentException("Not an icon.");
        var best = Enumerable.Range(0, BitConverter.ToInt16(data, 4)).Select(i => 6 + 16 * i).Where(e => e + 16 <= data.Length).MaxBy(e => ((data[e] + 255) % 256 * 100) + BitConverter.ToInt16(data, e + 6));
        var (length, offset) = (BitConverter.ToInt32(data, best + 8), BitConverter.ToInt32(data, best + 12));
        if (offset < 0 || length < 8 || offset > data.Length - length) throw new ArgumentException("The icon is damaged.");
        var image = data.AsSpan(offset, length);
        if (image[0] == 0x89 && image[1] == 'P')
        {
            using var png = new Bitmap(new MemoryStream(image.ToArray()));
            return new Bitmap(png);
        }
        // An icon file with just this image.
        byte[] single = [0, 0, 1, 0, 1, 0, .. data.AsSpan(best, 12), 22, 0, 0, 0, .. image];
        using var icon = new Icon(new MemoryStream(single));
        return icon.ToBitmap();
    }

    /// <summary>A letter on a blue square, for packages without a logo.</summary>
    public static Bitmap Placeholder(string name)
    {
        var bitmap = new Bitmap(512, 512, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Color.FromArgb(0x25, 0x5F, 0xD9));
        using var outline = new GraphicsPath();
        foreach (var (x, y, angle) in new[] { (0, 0, 180), (310, 0, 270), (310, 310, 0), (0, 310, 90) }) outline.AddArc(x, y, 200, 200, angle, 90);
        outline.CloseFigure();
        g.FillPath(brush, outline);
        using var font = new Font("Segoe UI", 240, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(name.Length > 0 ? name[..1].ToUpperInvariant() : "A", font, Brushes.White, new RectangleF(0, 0, 512, 512), format);
        return bitmap;
    }

    /// <summary>Fits a picture into a size without distorting it and returns a PNG.</summary>
    /// <param name="spacing">Empty space on each side, as a percentage of the shorter side.</param>
    public static byte[] Render(Bitmap source, int width, int height, int spacing = 0)
    {
        using var bitmap = Fit(source, width, height, spacing);
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static Bitmap Fit(Bitmap source, int width, int height, int spacing)
    {
        // Halving repeatedly keeps fine detail that one large step would skip over.
        var current = source;
        while (current.Width >= width * 2 && current.Height >= height * 2)
        {
            var half = Draw(current, current.Width / 2, current.Height / 2, 0);
            if (current != source) current.Dispose();
            current = half;
        }
        var result = Draw(current, width, height, Math.Min(width, height) * Math.Clamp(spacing, 0, 40) / 100f);
        if (current != source) current.Dispose();
        return result;
    }

    private static Bitmap Draw(Bitmap source, int width, int height, float margin)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        var scale = Math.Min((width - 2 * margin) / source.Width, (height - 2 * margin) / source.Height);
        var (w, h) = (MathF.Round(source.Width * scale, 2), MathF.Round(source.Height * scale, 2));
        // Without this the edges blend with transparent pixels outside the picture.
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        PointF[] corners = [new((width - w) / 2, (height - h) / 2), new((width + w) / 2, (height - h) / 2), new((width - w) / 2, (height + h) / 2)];
        g.DrawImage(source, corners, new RectangleF(0, 0, source.Width, source.Height), GraphicsUnit.Pixel, attributes);
        return bitmap;
    }

    public static IReadOnlyList<int> IconSizes { get; } = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>Writes an icon with every size Windows uses.</summary>
    public static void WriteIcon(Bitmap source, string path)
    {
        var images = IconSizes.Select(size => size == 256 ? Render(source, size, size) : IconBitmap(source, size)).ToList();
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)images.Count);
        var offset = 6 + 16 * images.Count;
        foreach (var (size, data) in IconSizes.Zip(images))
        {
            writer.Write((byte)(size % 256)); writer.Write((byte)(size % 256)); writer.Write((short)0);
            writer.Write((short)1); writer.Write((short)32); writer.Write(data.Length); writer.Write(offset);
            offset += data.Length;
        }
        foreach (var data in images) writer.Write(data);
    }

    // The classic icon layout: a bitmap header with doubled height, pixels from the bottom up, then an empty transparency mask.
    private static byte[] IconBitmap(Bitmap source, int size)
    {
        using var bitmap = Fit(source, size, size, 0);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40); writer.Write(size); writer.Write(size * 2); writer.Write((short)1); writer.Write((short)32);
        writer.Write(0); writer.Write(size * size * 4); writer.Write(0L); writer.Write(0L);
        for (var y = size - 1; y >= 0; y--) for (var x = 0; x < size; x++) writer.Write(bitmap.GetPixel(x, y).ToArgb());
        writer.Write(new byte[(size + 31) / 32 * 4 * size]);
        return stream.ToArray();
    }

    /// <summary>A small PNG of any picture that can be a logo. The name says what the content is, so a different picture is seen as a change.</summary>
    public static string PreparePicture(string path, string folder)
    {
        var picture = Path.Combine(folder, $"picture_{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))[..16]}.png");
        if (File.Exists(picture)) return picture;
        using var source = Load(path);
        File.WriteAllBytes(picture, Render(source, 128, 128));
        return picture;
    }

    /// <summary>Gives an MSI an icon file: its own, one made from the picture chosen as icon, or one made from the logo.</summary>
    /// <param name="project">A resolved project. Its icon path is replaced when an icon had to be made.</param>
    public static void PrepareIcon(Models.PackageProject project, string folder)
    {
        var path = project.Product.IconPath.Length > 0 ? project.Product.IconPath : project.Msix.LogoPath;
        if (path.Length == 0 || !File.Exists(path)) return;
        if (Path.GetExtension(path).ToLowerInvariant() is ".ico" or ".exe") { project.Product.IconPath = path; return; }
        // The name says what the content is, so a different picture is seen as a change.
        var icon = Path.Combine(folder, $"icon_{Names.Hash(path + File.GetLastWriteTimeUtc(path).Ticks)}.ico");
        using var source = Load(path);
        WriteIcon(source, icon);
        project.Product.IconPath = icon;
    }
}
