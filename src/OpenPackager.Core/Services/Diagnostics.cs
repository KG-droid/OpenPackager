using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

public enum Severity { Info, Warning, Error }

/// <summary>A message from validation or a build. Section is the page that can fix it, and Field the label of the box on it.</summary>
public sealed record Diagnostic(Severity Severity, string Message, string Section = "", string? ItemId = null, PackageFormats Formats = PackageFormats.Both, string Field = "")
{
    public override string ToString() => $"{Severity.ToString().ToLowerInvariant()}: {Message}";
}

public sealed record BuildProgress(string Message, double? Fraction = null, Severity Severity = Severity.Info);

public sealed class BuildException(string message, IReadOnlyList<Diagnostic>? diagnostics = null, Exception? inner = null) : Exception(message, inner)
{
    public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics ?? [];
}

public sealed record BuildResult(string Path, PackageFormats Format, TimeSpan Duration, IReadOnlyList<Diagnostic> Diagnostics)
{
    /// <summary>Files made along with the package, such as a setup .exe.</summary>
    public IReadOnlyList<string> AlsoCreated { get; init; } = [];
}

public sealed record BuildOptions
{
    public string? OutputPath { get; init; }
    /// <summary>Fail when validation reports errors. Turn off only to inspect a partial package.</summary>
    public bool Validate { get; init; } = true;
    public bool Sign { get; init; } = true;
}

public interface IPackageBuilder
{
    PackageFormats Format { get; }
    Task<BuildResult> BuildAsync(PackageProject project, PathResolver paths, BuildOptions options, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default);
}

public static class OutputPaths
{
    public static string For(PackageProject project, PathResolver paths, PackageFormats format)
    {
        var name = Names.FileSystemSafe(paths.Expand(project.Output.FileName, project));
        return Path.Combine(paths.Resolve(project.Output.Folder.Length == 0 ? "." : paths.Expand(project.Output.Folder, project, inPath: true)), name + (format == PackageFormats.Msi ? ".msi" : ".msix"));
    }
}
