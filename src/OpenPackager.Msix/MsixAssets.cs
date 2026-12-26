using System.Diagnostics;
using System.Drawing;
using System.Runtime.Versioning;
using System.Security;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;

namespace OpenPackager.Msix;

/// <summary>Creates the logo images of an MSIX, and the index Windows uses to find the right size.</summary>
[SupportedOSPlatform("windows")]
public static class MsixAssets
{
    public const string IndexName = "resources.pri";
    /// <summary>Without this tool Windows only sees the standard sizes.</summary>
    public static bool CanIndex => PackageSigner.FindTool("makepri.exe") is not null;

    /// <summary>Makes every size from the logo, except those the project has its own image for.</summary>
    /// <param name="project">A resolved project.</param>
    /// <param name="folder">An empty folder for the images.</param>
    public static List<MsixPayload> Create(PackageProject project, string folder, ICollection<Diagnostic>? diagnostics = null)
    {
        var assets = Directory.CreateDirectory(Path.Combine(folder, "Assets")).FullName;
        using var logo = LoadLogo(project);
        var files = new List<MsixPayload>();
        foreach (var size in LogoImages.Sizes)
        {
            var image = Render(project, size, logo);
            foreach (var name in size.FileNames)
            {
                var path = Path.Combine(assets, name);
                File.WriteAllBytes(path, image);
                files.Add(new("Assets\\" + name, path));
            }
        }
        if (PackageSigner.FindTool("makepri.exe") is { } tool) files.Add(new(IndexName, CreateIndex(tool, project, folder)));
        else diagnostics?.Add(new(Severity.Warning, "Windows will only use the standard logo sizes, which can look blurry. Install Microsoft's tools from the Signing page to include the others.", "logo", null, PackageFormats.Msix));
        return files;
    }

    /// <summary>The logo, the icon when there is no logo, or a placeholder.</summary>
    public static Bitmap LoadLogo(PackageProject project) =>
        project.Msix.LogoPath.Length > 0 ? LogoImages.Load(project.Msix.LogoPath) : project.Product.IconPath.Length > 0 ? LogoImages.Load(project.Product.IconPath) : LogoImages.Placeholder(project.Product.Name);

    /// <summary>One size as a PNG.</summary>
    public static byte[] Render(PackageProject project, LogoSize size, Bitmap logo)
    {
        if (project.LogoImages.FirstOrDefault(i => i.Size == size.Key && i.SourcePath.Length > 0) is not { } own) return LogoImages.Render(logo, size.Width, size.Height, size.IsTile ? project.Msix.LogoSpacing : 0);
        using var image = LogoImages.Load(own.SourcePath);
        return LogoImages.Render(image, size.Width, size.Height);
    }

    private static string CreateIndex(string tool, PackageProject project, string folder)
    {
        var (config, index) = (Path.Combine(folder, "index.xml"), Path.Combine(folder, IndexName));
        // These defaults decide which file wins when nothing on the computer matches exactly.
        var defaults = string.Concat(new (string, string)[] { ("Language", project.Msix.Language.Length > 0 ? project.Msix.Language : "en-US"), ("Contrast", "standard"), ("Scale", "200"), ("HomeRegion", "001"), ("TargetSize", "256"),
            ("LayoutDirection", "LTR"), ("DXFeatureLevel", "DX9"), ("Configuration", ""), ("AlternateForm", ""), ("Platform", "UAP") }
            .Select(q => $"<qualifier name=\"{q.Item1}\" value=\"{SecurityElement.Escape(q.Item2)}\" />"));
        var images = Directory.CreateDirectory(Path.Combine(folder, "indexed")).FullName;
        Directory.Move(Path.Combine(folder, "Assets"), Path.Combine(images, "Assets"));
        try
        {
            File.WriteAllText(config, $"""
                <?xml version="1.0" encoding="utf-8"?>
                <resources targetOsVersion="10.0.0" majorVersion="1"><index root="\" startIndexAt="\"><default>{defaults}</default><indexer-config type="folder" foldernameAsQualifier="true" filenameAsQualifier="true" qualifierDelimiter="." /></index></resources>
                """);
            var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in (string[])["new", "/pr", images, "/cf", config, "/of", index, "/in", project.Msix.IdentityName, "/o"]) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            process.WaitForExit();
            if (process.ExitCode != 0 || !File.Exists(index)) throw new BuildException($"The logo sizes could not be indexed. {errors.Result.Trim()} {output.Result.Trim()}".Trim());
            return index;
        }
        finally { Directory.Move(Path.Combine(images, "Assets"), Path.Combine(folder, "Assets")); }
    }
}
