using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core;

public enum DocumentKind { Project, Msi, Transform, Msix }

/// <summary>Something open for editing: a project, an existing package, or a transform on top of an MSI.</summary>
public abstract class PackageDocument : IDisposable
{
    public abstract DocumentKind Kind { get; }
    /// <summary>The editable content. Editors bind to this and the document works out what changed when saving.</summary>
    public PackageProject Model { get; set; } = new();
    /// <summary>Where the document was opened from or last saved, or null for a new one.</summary>
    public string? FilePath { get; protected set; }
    public abstract PackageFormats SupportedFormats { get; }
    public string BaseFolder => FilePath is null ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(FilePath))!;
    public abstract void Save(string path, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default);
    /// <summary>The MD5 hash of a file's contents, or null when it is not known without unpacking.</summary>
    public virtual string? GetContentHash(FileItem file) => null;
    /// <summary>Contents that the model does not cover.</summary>
    /// <summary>The code that is different for every MSI file, even for the same product.</summary>
    public virtual string PackageCode => "";
    public virtual IEnumerable<TableContent> GetOtherContent() => [];
    public virtual void Dispose() => GC.SuppressFinalize(this);
}

/// <summary>An .opkg project that builds MSI and MSIX packages.</summary>
public sealed class ProjectDocument : PackageDocument
{
    public ProjectDocument(PackageProject model, string? path = null) { Model = model; FilePath = path; }
    public static ProjectDocument Open(string path) => new(ProjectSerializer.Load(path), Path.GetFullPath(path));
    public override DocumentKind Kind => DocumentKind.Project;
    public override PackageFormats SupportedFormats => PackageFormats.Both;
    public override string? GetContentHash(FileItem file) => new PathResolver(BaseFolder).Resolve(file.SourcePath) is { Length: > 0 } path && File.Exists(path) ? PackageComparer.HashFile(path) : null;
    public override void Save(string path, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ProjectSerializer.Save(Model, path);
        FilePath = Path.GetFullPath(path);
    }
}
