using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Signing;

/// <summary>Signs packages with Microsoft's SignTool.</summary>
public static class PackageSigner
{
    public const string PasswordVariable = "OPENPACKAGER_PFX_PASSWORD";
    private const string ToolsPackage = "microsoft.windows.sdk.buildtools", ToolsVersion = "10.0.28000.3231";

    private static string ToolsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "tools", ToolsVersion);

    /// <summary>Looks for SignTool in the Windows SDK, the NuGet cache and OpenPackager's own tools folder.</summary>
    public static string? FindSignTool() => FindTool("signtool.exe");

    /// <summary>Finds one of the Windows SDK's command-line tools.</summary>
    public static string? FindTool(string name)
    {
        var architecture = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";
        var kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10", "bin");
        var nuget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages", ToolsPackage);
        return new[] { ToolsFolder, kits, nuget }.Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFiles(root, name, SearchOption.AllDirectories))
            .Where(p => Path.GetFileName(Path.GetDirectoryName(p)) == architecture)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    /// <summary>Downloads the signing tools from Microsoft's official NuGet package. They are free but subject to the Windows SDK licence.</summary>
    public static async Task<string> DownloadSignToolAsync(IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new("Downloading Microsoft's signing tools from nuget.org"));
        using var client = new HttpClient();
        var temp = Path.GetTempFileName();
        try
        {
            await using (var source = await client.GetStreamAsync($"https://api.nuget.org/v3-flatcontainer/{ToolsPackage}/{ToolsVersion}/{ToolsPackage}.{ToolsVersion}.nupkg", cancellationToken))
            await using (var target = File.Create(temp)) await source.CopyToAsync(target, cancellationToken);
            using var zip = ZipFile.OpenRead(temp);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("bin/") && e.Name.Length > 0 && (e.FullName.Contains("/x64/") || e.FullName.Contains("/arm64/"))))
            {
                var path = Path.GetFullPath(Path.Combine(ToolsFolder, entry.FullName));
                if (!path.StartsWith(Path.GetFullPath(ToolsFolder), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, true);
            }
        }
        finally { File.Delete(temp); }
        return FindSignTool() ?? throw new FileNotFoundException("The downloaded tools do not contain SignTool for this computer.");
    }

    public static async Task SignAsync(string packagePath, SigningSettings settings, string description, PathResolver paths, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (settings.Source == SigningSource.None) return;
        var tool = FindSignTool() ?? throw new BuildException("Signing needs Microsoft's SignTool, which was not found. Install it from the Signing page or run 'opkg tools install'.");
        progress?.Report(new("Signing the package"));
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in (string[])["sign", "/fd", "SHA256"]) start.ArgumentList.Add(argument);
        if (settings.Source == SigningSource.PfxFile)
        {
            start.ArgumentList.Add("/f"); start.ArgumentList.Add(paths.Resolve(settings.PfxPath));
            var password = settings.PfxPassword ?? Environment.GetEnvironmentVariable(PasswordVariable);
            if (!string.IsNullOrEmpty(password)) { start.ArgumentList.Add("/p"); start.ArgumentList.Add(password); }
        }
        else { start.ArgumentList.Add("/sha1"); start.ArgumentList.Add(settings.Thumbprint.Replace(" ", "")); }
        if (settings.TimestampUrl.Length > 0) foreach (var argument in (string[])["/tr", settings.TimestampUrl, "/td", "SHA256"]) start.ArgumentList.Add(argument);
        if (packagePath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) { start.ArgumentList.Add("/d"); start.ArgumentList.Add(description); }
        start.ArgumentList.Add(packagePath);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new BuildException($"Signing failed. {(await errors).Trim()} {(await output).Trim()}".Trim());
    }

    /// <summary>
    /// Creates a certificate for testing. Install the .cer file in the computer's Trusted People store before
    /// installing an MSIX signed with it.
    /// </summary>
    public static (string PfxPath, string CerPath) CreateTestCertificate(string subject, string password, string pfxPath, int years = 1)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest(new X500DistinguishedName(subject), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(years));
        File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pfx, password));
        var cer = Path.ChangeExtension(pfxPath, ".cer");
        File.WriteAllBytes(cer, certificate.Export(X509ContentType.Cert));
        return (pfxPath, cer);
    }

    /// <summary>Certificates in the user's personal store that can sign code.</summary>
    public static IReadOnlyList<(string Thumbprint, string Subject, DateTime Expires)> GetStoreCertificates()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        return [.. store.Certificates.Where(c => c.HasPrivateKey && c.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.3")))
            .Select(c => (c.Thumbprint, c.Subject, c.NotAfter))];
    }
}
