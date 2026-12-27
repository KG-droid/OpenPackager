using OpenPackager.Core;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.Services;

public static class PackageFile
{
    /// <summary>Opens a project or package by its extension.</summary>
    public static PackageDocument Open(string path, IProgress<BuildProgress>? progress = null) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".opkg" => ProjectDocument.Open(path), ".msi" => MsiDocument.Open(path, progress), ".msix" or ".appx" => MsixDocument.Open(path, progress),
        _ => throw new BuildException("OpenPackager opens .opkg, .msi, .mst, .msix and .appx files.")
    };
}
