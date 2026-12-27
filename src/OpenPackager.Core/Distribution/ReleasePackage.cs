using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Distribution;

/// <summary>A finished package file together with what is inside it.</summary>
/// <param name="path">The .msi, .msix or setup .exe.</param>
/// <param name="document">The opened package. For a setup .exe, the MSI in it, which a build leaves next to it.</param>
public sealed partial class ReleasePackage(string path, PackageDocument document)
{
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    public string FileName => System.IO.Path.GetFileName(Path);
    public PackageProject Model => document.Model;
    public string PackageCode => document.PackageCode;
    public bool IsMsix => Kind is ".msix" or ".appx";
    public bool IsMsi => Kind == ".msi";
    public bool IsSetup => Kind == ".exe";
    private string Kind => System.IO.Path.GetExtension(Path).ToLowerInvariant();

    /// <summary>The file to open for the contents of a package.</summary>
    public static string ContentsOf(string path)
    {
        if (!System.IO.Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return path;
        var msi = System.IO.Path.ChangeExtension(path, ".msi");
        return File.Exists(msi) ? msi : throw new BuildException($"{System.IO.Path.GetFileName(msi)} must be next to the setup .exe. A build puts it there.");
    }

    public string ComputeHash()
    {
        using var stream = File.OpenRead(Path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>Fills in ${File}, ${Name}, ${Manufacturer}, ${Version} and ${Architecture}.</summary>
    public string Expand(string text) => new PathResolver(System.IO.Path.GetDirectoryName(Path)!).Expand(text.Replace("${File}", Uri.EscapeDataString(FileName)), Model);

    /// <summary>The name Windows gives an app: its identity name and a hash of its publisher.</summary>
    public static string GetFamilyName(string name, string publisher)
    {
        const string alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(publisher));
        // 64 bits and one zero make thirteen groups of five.
        var bits = string.Concat(hash.Take(8).Select(b => b.ToString("b8"))) + "0";
        return $"{name}_{string.Concat(Enumerable.Range(0, 13).Select(i => alphabet[Convert.ToInt32(bits.Substring(i * 5, 5), 2)]))}";
    }

    /// <summary>A winget identifier such as Contoso.Notes.</summary>
    public static string SuggestIdentifier(PackageProject project)
    {
        static string Clean(string text) => NotLetters().Replace(text, "") is { Length: > 0 } t ? t[..Math.Min(32, t.Length)] : "App";
        return $"{Clean(project.Product.Manufacturer)}.{Clean(project.Product.Name)}";
    }

    [GeneratedRegex(@"[^\p{L}\p{N}+-]")] private static partial Regex NotLetters();
}
