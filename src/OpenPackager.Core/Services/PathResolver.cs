using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Resolves relative paths and ${Variable} references in a project.</summary>
public sealed partial class PathResolver(string baseFolder, IReadOnlyDictionary<string, string>? variables = null)
{
    [GeneratedRegex(@"\$\{([A-Za-z0-9_.]+)\}")] private static partial Regex Variable();

    public string BaseFolder { get; } = baseFolder;

    /// <param name="inPath">Whether names become part of a path. A company such as "Contoso A/S" would otherwise make two folders.</param>
    public string Expand(string text, PackageProject? project = null, bool inPath = false) => Variable().Replace(text, m =>
    {
        var name = m.Groups[1].Value;
        if (variables?.TryGetValue(name, out var value) == true) return value;
        return name switch
        {
            "Name" when project is not null => Safe(project.Product.Name),
            "Manufacturer" when project is not null => Safe(project.Product.Manufacturer),
            "Version" when project is not null => project.Product.Version,
            "Architecture" when project is not null => project.Product.Architecture.ToString().ToLowerInvariant(),
            _ => Environment.GetEnvironmentVariable(name) ?? m.Value
        };
        string Safe(string value) => inPath ? Names.FileSystemSafe(value) : value;
    });

    public string Resolve(string path) => path.Length == 0 ? "" : Path.GetFullPath(Path.Combine(BaseFolder, Expand(path)));

    /// <summary>Shortens a path to be relative when it is inside the project folder.</summary>
    public static string Relativize(string? baseFolder, string path)
    {
        if (string.IsNullOrEmpty(baseFolder) || !Path.IsPathRooted(path)) return path;
        var relative = Path.GetRelativePath(baseFolder, path);
        return relative.StartsWith("..") || Path.IsPathRooted(relative) ? path : relative;
    }
}
