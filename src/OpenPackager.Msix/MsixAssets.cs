using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;

namespace OpenPackager.Msix;

/// <summary>Creates the logo images every MSIX must contain.</summary>
[SupportedOSPlatform("windows")]
public static class MsixAssets
{
    private static readonly (string Path, int Size)[] Logos = [(ManifestEditor.Square150, 150), (ManifestEditor.Square44, 44), (ManifestEditor.Store, 50)];

    /// <summary>Scales one image to every required size, or draws a simple placeholder when no logo was chosen.</summary>
    public static List<MsixPayload> Create(string logoPath, string name, string folder)
    {
        using var source = logoPath.Length > 0 ? Load(logoPath) : Placeholder(name);
        var files = new List<MsixPayload>();
        foreach (var (path, size) in Logos)
        {
            var target = Path.Combine(folder, Path.GetFileName(path.Replace('\\', Path.DirectorySeparatorChar)));
            using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // The medium tile looks right with some space around the logo; small icons use the full area.
                var available = size == 150 ? 100f : size;
                var scale = available / Math.Max(source.Width, source.Height);
                var (w, h) = (source.Width * scale, source.Height * scale);
                g.DrawImage(source, (size - w) / 2, (size - h) / 2, w, h);
            }
            bitmap.Save(target, ImageFormat.Png);
            files.Add(new(path, target));
        }
        return files;
    }

    private static Bitmap Load(string path)
    {
        if (!path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) return new Bitmap(path);
        using var icon = new Icon(path, 256, 256);
        return icon.ToBitmap();
    }

    private static Bitmap Placeholder(string name)
    {
        var bitmap = new Bitmap(256, 256, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Color.FromArgb(0x25, 0x5F, 0xD9));
        using var outline = new GraphicsPath();
        foreach (var (x, y, angle) in new[] { (0, 0, 180), (155, 0, 270), (155, 155, 0), (0, 155, 90) }) outline.AddArc(x, y, 100, 100, angle, 90);
        outline.CloseFigure();
        g.FillPath(brush, outline);
        using var font = new Font("Segoe UI", 120, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(name.Length > 0 ? name[..1].ToUpperInvariant() : "A", font, Brushes.White, new RectangleF(0, 0, 256, 256), format);
        return bitmap;
    }
}
