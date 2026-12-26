using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Distribution;

/// <summary>Writes the .appinstaller file that tells Windows where to look for new versions of an MSIX.</summary>
public static class AppInstallerFile
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/appx/appinstaller/2018";

    /// <summary>The name stays the same for every version, because installed apps keep looking at the same address.</summary>
    public static string GetFileName(PackageProject project) => project.Msix.IdentityName + ".appinstaller";

    public static XDocument Create(ReleasePackage package, DistributionSettings settings)
    {
        if (!package.IsMsix) throw new BuildException("Only MSIX packages update this way.");
        var place = settings.UpdateLocation.Trim();
        var share = place.StartsWith(@"\\", StringComparison.Ordinal);
        if (!share && !(Uri.TryCreate(place, UriKind.Absolute, out var url) && url.Scheme is "https" or "http" && url.Query.Length == 0)) throw new BuildException(@"Enter the web address or the share that the files will be in, such as https://example.com/app or \\server\apps.");
        string At(string file) => share ? place.TrimEnd('\\') + "\\" + file : place.TrimEnd('/') + "/" + Uri.EscapeDataString(file);
        var (msix, product) = (package.Model.Msix, package.Model.Product);
        var version = Services.Names.MsixVersion(product.Version);
        return new(new XDeclaration("1.0", "utf-8", null), new XElement(Ns + "AppInstaller", new XAttribute("Uri", At(GetFileName(package.Model))), new XAttribute("Version", version),
            new XElement(Ns + "MainPackage", new XAttribute("Name", msix.IdentityName), new XAttribute("Publisher", msix.Publisher), new XAttribute("Version", version),
                new XAttribute("ProcessorArchitecture", product.Architecture.ToString().ToLowerInvariant()), new XAttribute("Uri", At(package.FileName))),
            new XElement(Ns + "UpdateSettings",
                new XElement(Ns + "OnLaunch", new XAttribute("HoursBetweenUpdateChecks", Math.Clamp(settings.UpdateCheckHours, 0, 255)), new XAttribute("ShowPrompt", settings.UpdatePrompt || settings.UpdateRequired), new XAttribute("UpdateBlocksActivation", settings.UpdateRequired)),
                settings.UpdateInBackground ? new XElement(Ns + "AutomaticBackgroundTask") : null,
                settings.UpdateAllowsOlder ? new XElement(Ns + "ForceUpdateFromAnyVersion", true) : null)));
    }
}
