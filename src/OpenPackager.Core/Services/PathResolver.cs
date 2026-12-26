using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Resolves relative paths and ${Variable} references in a project.</summary>
public sealed partial class PathResolver(string baseFolder, IReadOnlyDictionary<string, string>? variables = null)
{
    [GeneratedRegex(@"\$\{([A-Za-z0-9_.]+)\}")] private static partial Regex Variable();

    public string BaseFolder { get; } = baseFolder;

    public string Expand(string text, PackageProject? project = null) => Variable().Replace(text, m =>
    {
        var name = m.Groups[1].Value;
        if (variables?.TryGetValue(name, out var value) == true) return value;
        return name switch
        {
            "Name" when project is not null => project.Product.Name,
            "Version" when project is not null => project.Product.Version,
            "Architecture" when project is not null => project.Product.Architecture.ToString().ToLowerInvariant(),
            _ => Environment.GetEnvironmentVariable(name) ?? m.Value
        };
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
