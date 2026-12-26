using System.Runtime.Versioning;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi.Interop;

namespace OpenPackager.Msi.Building;

/// <summary>The parts of the user warning that are the same in every package: the popup, and the library that starts it.</summary>
[SupportedOSPlatform("windows")]
internal static class WarningFiles
{
    public const string Name = "OpenPackagerWarning", Files = Name + "Files", Logo = Name + "Logo", Icon = Name + "Icon";

    private static readonly Lazy<string> Folder = new(() =>
    {
        var folder = Directory.CreateTempSubdirectory("opkg-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(folder, true); } catch (IOException) { } };
        return folder;
    });

    private static readonly Lazy<string> library = new(() =>
    {
        var path = Path.Combine(Folder.Value, "Warning.dll");
        using var source = typeof(WarningFiles).Assembly.GetManifestResourceStream("Warning.dll")!;
        using var target = File.Create(path);
        source.CopyTo(target);
        return path;
    });

    private static readonly Lazy<string> cabinet = new(() =>
    {
        var popup = Path.Combine(AppContext.BaseDirectory, "Popup");
        if (!File.Exists(Path.Combine(popup, "OpenPackager.Popup.exe"))) throw new BuildException($"The popup for the user warning is missing. It belongs in {popup}.");
        var path = Path.Combine(Folder.Value, "popup.cab");
        Cabinet.Create(path, [.. Directory.EnumerateFiles(popup).Order().Select(f => new Cabinet.Entry(f, Path.GetFileName(f)))], Cabinet.CompressLzx);
        return path;
    });

    public static string Library => library.Value;
    public static string PopupCabinet => cabinet.Value;
}
