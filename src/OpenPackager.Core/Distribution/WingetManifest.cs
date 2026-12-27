using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Distribution;

/// <summary>Writes the three files that describe a package to winget.</summary>
public static partial class WingetManifest
{
    private const string SchemaVersion = "1.12.0";
    private static readonly JsonSerializerOptions Quoting = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <returns>The folder with the files.</returns>
    public static string Create(ReleasePackage package, DistributionSettings settings, string folder)
    {
        var product = package.Model.Product;
        var id = settings.WingetId.Trim() is { Length: > 0 } given ? given : ReleasePackage.SuggestIdentifier(package.Model);
        if (!Identifier().IsMatch(id)) throw new BuildException($"'{id}' is not an identifier for winget. It needs two to eight parts with dots between them, such as Contoso.Notes.");
        var url = package.Expand(settings.DownloadUrl.Trim());
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http")) throw new BuildException("Enter the web address where people download the package. winget needs one.");
        if (settings.License.Trim().Length < 3) throw new BuildException("Enter the license, such as MIT or Proprietary. winget needs one.");
        var description = new[] { settings.ShortDescription.Trim(), product.Description.Trim() }.FirstOrDefault(d => d.Length > 0) ?? throw new BuildException("Enter a short description. winget needs one.");
        if (description.Length is < 3 or > 256) throw new BuildException("The short description must have 3 to 256 characters.");

        string locale;
        try { locale = CultureInfo.GetCultureInfo(package.Model.Msix.Language).Name; } catch (CultureNotFoundException) { locale = ""; }
        if (locale.Length == 0) locale = "en-US";

        // One file for either choice is listed once for each, with what it has to be told.
        var both = !package.IsMsix && package.Model.Msi.Scope == InstallScope.Choice;
        var installer = Header("installer");
        Add(installer, 0, "InstallerType", package.IsMsix ? "msix" : package.IsMsi ? "msi" : "exe");
        if (!package.IsMsix)
        {
            if (!both) Add(installer, 0, "Scope", package.Model.Msi.Scope == InstallScope.PerUser ? "user" : "machine");
            Add(installer, 0, "UpgradeBehavior", "install");
        }
        if (package.IsSetup)
        {
            installer.Append("InstallerSwitches:\n");
            Add(installer, 1, "Silent", "/quiet /norestart");
            Add(installer, 1, "SilentWithProgress", "/passive /norestart");
            Add(installer, 1, "Log", "/log \"<LOGPATH>\"");
        }
        var hash = package.ComputeHash();
        installer.Append("Installers:\n");
        foreach (var scope in both ? new[] { "machine", "user" } : [""])
        {
            installer.Append("- ");
            installer.Append($"Architecture: {product.Architecture.ToString().ToLowerInvariant()}\n");
            Add(installer, 1, "InstallerUrl", address.AbsoluteUri);
            Add(installer, 1, "InstallerSha256", hash);
            if (scope.Length > 0)
            {
                Add(installer, 1, "Scope", scope);
                installer.Append("  InstallerSwitches:\n");
                Add(installer, 2, "Custom", scope == "user" ? "ALLUSERS=2 MSIINSTALLPERUSER=1" : "ALLUSERS=1");
            }
            if (package.IsMsix)
            {
                var msix = package.Model.Msix;
                if (SignatureHash(package.Path) is { } signature) Add(installer, 1, "SignatureSha256", signature);
                Add(installer, 1, "PackageFamilyName", ReleasePackage.GetFamilyName(msix.IdentityName, msix.Publisher));
                Add(installer, 1, "MinimumOSVersion", msix.MinVersion);
            }
            else
            {
                Add(installer, 1, "ProductCode", package.Model.Msi.ProductCode);
                installer.Append("  AppsAndFeaturesEntries:\n  - ");
                installer.Append($"DisplayName: {Quote(product.Name)}\n");
                Add(installer, 2, "Publisher", product.Manufacturer);
                Add(installer, 2, "DisplayVersion", product.Version);
                Add(installer, 2, "ProductCode", package.Model.Msi.ProductCode);
                Add(installer, 2, "UpgradeCode", package.Model.Msi.UpgradeCode);
            }
        }
        Footer(installer, "installer");

        var text = Header("defaultLocale");
        Add(text, 0, "PackageLocale", locale);
        Add(text, 0, "Publisher", product.Manufacturer);
        AddUrl("PublisherUrl", product.AboutUrl);
        AddUrl("PublisherSupportUrl", product.HelpUrl);
        Add(text, 0, "PackageName", product.Name);
        Add(text, 0, "License", settings.License.Trim());
        AddUrl("LicenseUrl", settings.LicenseUrl);
        Add(text, 0, "ShortDescription", description);
        Footer(text, "defaultLocale");

        var version = Header("version");
        Add(version, 0, "DefaultLocale", locale);
        Footer(version, "version");

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, id + ".yaml"), version.ToString());
        File.WriteAllText(Path.Combine(folder, id + ".installer.yaml"), installer.ToString());
        File.WriteAllText(Path.Combine(folder, $"{id}.locale.{locale}.yaml"), text.ToString());
        return folder;

        StringBuilder Header(string type)
        {
            var yaml = new StringBuilder($"# Created with OpenPackager\n# yaml-language-server: $schema=https://aka.ms/winget-manifest.{type}.{SchemaVersion}.schema.json\n\n");
            Add(yaml, 0, "PackageIdentifier", id);
            Add(yaml, 0, "PackageVersion", product.Version);
            return yaml;
        }
        void AddUrl(string name, string value) { if (Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Add(text, 0, name, u.AbsoluteUri); }
    }

    private static void Footer(StringBuilder yaml, string type) { Add(yaml, 0, "ManifestType", type); Add(yaml, 0, "ManifestVersion", SchemaVersion); }
    private static void Add(StringBuilder yaml, int indent, string name, string value) { if (value.Length > 0) yaml.Append(' ', indent * 2).Append(name).Append(": ").Append(Plain().IsMatch(value) ? value : Quote(value)).Append('\n'); }
    /// <summary>Text in JSON's quotation marks means the same in YAML.</summary>
    private static string Quote(string value) => JsonSerializer.Serialize(value, Quoting);

    private static string? SignatureHash(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var stream = zip.GetEntry("AppxSignature.p7x")?.Open();
        return stream is null ? null : Convert.ToHexString(SHA256.HashData(stream));
    }

    [GeneratedRegex("""^[^\.\s\\/:\*\?"<>\|\x01-\x1f]{1,32}(\.[^\.\s\\/:\*\?"<>\|\x01-\x1f]{1,32}){1,7}$""")] private static partial Regex Identifier();
    // Yes, No and the like would mean something else without quotation marks, and so would 1.0.
    [GeneratedRegex(@"^(?!(?:true|false|yes|no|on|off|null|y|n)$)[A-Za-z][A-Za-z0-9._+-]*$", RegexOptions.IgnoreCase)] private static partial Regex Plain();
}
