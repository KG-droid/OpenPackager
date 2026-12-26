using System.Runtime.Versioning;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Msi.Building;

/// <summary>File details that Windows Installer stores, read with the installer's own functions.</summary>
[SupportedOSPlatform("windows")]
public sealed record FileFacts(long Size, string? Version, string? Language, int[]? Hash)
{
    // Hashing takes long for large files, and a build with several languages looks at each file once per language.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, long, DateTime), FileFacts> Known = new();

    public static FileFacts Read(string path)
    {
        var info = new FileInfo(path);
        return Known.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc), static k => Find(k.Item1, k.Item2));
    }

    private static unsafe FileFacts Find(string path, long size)
    {
        uint versionLength = 128, languageLength = 128;
        var version = stackalloc char[128];
        var language = stackalloc char[128];
        if (NativeMsi.GetFileVersion(path, version, ref versionLength, language, ref languageLength) == 0 && versionLength > 0)
            return new FileFacts(size, new string(version, 0, (int)versionLength), languageLength > 0 ? new string(language, 0, (int)languageLength) : null, null);
        var hash = new NativeMsi.FileHashInfo { Size = 20 };
        return NativeMsi.GetFileHash(path, 0, ref hash) == 0
            ? new FileFacts(size, null, null, [hash.Part1, hash.Part2, hash.Part3, hash.Part4])
            : new FileFacts(size, null, null, null);
    }
}

/// <summary>Creates the SHORT~1.TXT|long name.txt form used by MSI file and folder names.</summary>
public sealed class ShortNames
{
    private readonly HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);

    public string Format(string directory, string name, string extensionIfMissing = "")
    {
        var full = name + extensionIfMissing;
        if (name.Length == 0) return name;
        var stem = Path.GetFileNameWithoutExtension(full);
        var extension = Path.GetExtension(full).TrimStart('.');
        if (stem.Length is > 0 and <= 8 && extension.Length <= 3 && IsShort(stem) && IsShort(extension) && used.Add(directory + "|" + full)) return name;
        stem = Clean(stem) is { Length: > 0 } cleaned ? cleaned : "FILE";
        extension = Clean(extension);
        if (extension.Length > 3) extension = extension[..3];
        for (var i = 1; ; i++)
        {
            var suffix = "~" + i;
            var candidate = stem[..Math.Min(stem.Length, 8 - suffix.Length)] + suffix + (extension.Length > 0 ? "." + extension : "");
            if (used.Add(directory + "|" + candidate)) return $"{candidate}|{name}";
        }
    }

    private static bool IsShort(string s) => s.All(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-' or '~'));
    private static string Clean(string s) => new([.. s.ToUpperInvariant().Where(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-'))]);
}
