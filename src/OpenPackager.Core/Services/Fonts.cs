using System.Buffers.Binary;
using System.Text;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Finds the fonts in a package, and the names Windows knows them by.</summary>
public static class Fonts
{
    public const string Folder = "FontsFolder";
    private static readonly string[] Extensions = [".ttf", ".otf", ".ttc", ".otc", ".fon"];

    public static bool IsFont(string name) => Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>Fonts belong in Windows' own folder for them. Anywhere else they are ordinary files that a program loads by itself.</summary>
    public static IEnumerable<FileItem> Of(PackageProject project) => project.Files.Where(f => IsShared(project, f));
    // An opened MSIX has the folder by its name in the package.
    public static bool IsShared(PackageProject project, FileItem file) => IsFont(file.Name) && (file.DirectoryId == Folder || project.GetMsixPath(file.DirectoryId) == @"VFS\Fonts");

    /// <summary>The name for the registry, or null when Windows Installer reads it from the file by itself.</summary>
    public static string? TitleFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".fon" => $"{Path.GetFileNameWithoutExtension(path)} (All res)",
        // Windows Installer only reads the files that have always been called TrueType.
        ".otf" or ".otc" when ReadNames(path) is { Count: > 0 } names => $"{string.Join(" & ", names)} (OpenType)",
        ".ttf" or ".ttc" => null,
        _ => throw new BuildException($"'{Path.GetFileName(path)}' has no name that Windows could show.")
    };

    /// <summary>The full names in a font file. A collection has several. Empty when the file is not a font.</summary>
    public static IReadOnlyList<string> ReadNames(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var start = Read(file, 0, 12);
            if (!Tag(start, 0, "ttcf")) return ReadName(file, 0) is { } name ? [name] : [];
            var count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(start.AsSpan(8)), 256);
            var offsets = Read(file, 12, count * 4);
            return [.. Enumerable.Range(0, count).Select(i => ReadName(file, BinaryPrimitives.ReadUInt32BigEndian(offsets.AsSpan(i * 4)))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? ReadName(FileStream file, long font)
    {
        const int fullName = 4, windows = 3, unicode = 0, mac = 1, english = 0x409;
        var tables = Read(file, font, 12);
        int count = Word(tables, 4);
        var directory = Read(file, font + 12, count * 16);
        for (var i = 0; i < count; i++)
        {
            if (!Tag(directory, i * 16, "name")) continue;
            long at = BinaryPrimitives.ReadUInt32BigEndian(directory.AsSpan(i * 16 + 8));
            var head = Read(file, at, 6);
            var records = Read(file, at + 6, Word(head, 2) * 12);
            string? other = null;
            for (var r = 0; r + 12 <= records.Length; r += 12)
            {
                if (Word(records, r + 6) != fullName) continue;
                int platform = Word(records, r), language = Word(records, r + 4);
                var text = Read(file, at + Word(head, 4) + Word(records, r + 10), Word(records, r + 8));
                var name = platform is windows or unicode ? Encoding.BigEndianUnicode.GetString(text) : platform == mac ? Encoding.Latin1.GetString(text) : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (platform == windows && language == english) return name;
                other ??= name;
            }
            return other;
        }
        return null;
    }

    private static byte[] Read(FileStream file, long at, int count)
    {
        var data = new byte[count];
        file.Position = at;
        file.ReadExactly(data);
        return data;
    }

    private static int Word(byte[] data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    private static bool Tag(byte[] data, int at, string tag) => Encoding.ASCII.GetString(data, at, 4) == tag;
}
