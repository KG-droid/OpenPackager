using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenPackager.Popup.Ui;

namespace OpenPackager.Popup;

/// <summary>Finds the name and icon of the programs that are running.</summary>
internal static unsafe partial class RunningPrograms
{
    public static IReadOnlyList<AffectedProgram> Find(IReadOnlyList<string> names) =>
        [.. Process.GetProcesses().Where(p => names.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase)).DistinctBy(p => p.ProcessName.ToLowerInvariant()).Select(Describe).DistinctBy(p => p.Name)];

    private static AffectedProgram Describe(Process process)
    {
        // The path of a program that runs as someone else cannot be read.
        try
        {
            if (process.MainModule?.FileName is { } path)
            {
                var name = FileVersionInfo.GetVersionInfo(path).FileDescription;
                return new(string.IsNullOrWhiteSpace(name) ? process.ProcessName : name, Icon(path));
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
        return new(process.ProcessName, null);
    }

    private static Bitmap? Icon(string path)
    {
        const int size = 32;
        if (PrivateExtractIcons(path, 0, size, size, out var icon, 0, 1, 0) is 0 or uint.MaxValue || icon == 0) return null;
        var screen = CreateCompatibleDC(0);
        // Negative height puts the first row at the top.
        var header = new BitmapHeader { Size = sizeof(BitmapHeader), Width = size, Height = -size, Planes = 1, Bits = 32 };
        var picture = CreateDIBSection(screen, &header, 0, out var pixels, 0, 0);
        try
        {
            if (picture == 0) return null;
            var before = SelectObject(screen, picture);
            const int normal = 3;
            DrawIconEx(screen, 0, 0, icon, size, size, 0, 0, normal);
            SelectObject(screen, before);
            var data = new Span<uint>((void*)pixels, size * size);
            // Old icons have no transparency of their own.
            var solid = true;
            foreach (var pixel in data) if (pixel >> 24 != 0) { solid = false; break; }
            return new(solid ? PixelFormats.Bgr32 : PixelFormat.Bgra8888, solid ? AlphaFormat.Opaque : AlphaFormat.Premul, pixels, new(size, size), new(96, 96), size * 4);
        }
        finally
        {
            DeleteObject(picture);
            DeleteDC(screen);
            DestroyIcon(icon);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
    [LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = StringMarshalling.Utf16)] private static partial uint PrivateExtractIcons(string file, int index, int width, int height, out nint icon, nint id, uint count, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateDIBSection(nint dc, BitmapHeader* header, uint usage, out nint bits, nint section, uint offset);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint thing);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint thing);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);
}
