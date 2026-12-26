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

    public static async Task SignAsync(string packagePath, SigningSettings settings, string description, PathResolver paths, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default, string? publisher = null)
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
        else
        {
            var selfSigned = settings.Source == SigningSource.SelfSigned;
            string thumbprint;
            if (selfSigned)
            {
                // Windows wants the certificate to name exactly the publisher that the package names.
                using var certificate = GetSelfSigned(ReadPublisher(packagePath) ?? (string.IsNullOrEmpty(publisher) ? "CN=OpenPackager test" : publisher));
                thumbprint = certificate.Thumbprint;
                if (IsMsix(packagePath)) File.WriteAllBytes(Path.ChangeExtension(packagePath, ".cer"), certificate.Export(X509ContentType.Cert));
            }
            else thumbprint = settings.Thumbprint.Replace(" ", "");
            if (!selfSigned && IsInComputerStore(thumbprint)) start.ArgumentList.Add("/sm");
            start.ArgumentList.Add("/sha1"); start.ArgumentList.Add(thumbprint);
        }
        // Nobody else trusts a test certificate, so there is no point in having the time confirmed.
        if (settings.TimestampUrl.Length > 0 && settings.Source != SigningSource.SelfSigned) foreach (var argument in (string[])["/tr", settings.TimestampUrl, "/td", "SHA256"]) start.ArgumentList.Add(argument);
        if (Path.GetExtension(packagePath).ToLowerInvariant() is ".msi" or ".exe") { start.ArgumentList.Add("/d"); start.ArgumentList.Add(description); }
        start.ArgumentList.Add(packagePath);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new BuildException($"Signing failed. {(await errors).Trim()} {(await output).Trim()}".Trim());
    }

    private static bool IsMsix(string path) => Path.GetExtension(path).ToLowerInvariant() is ".msix" or ".appx";

    /// <summary>The publisher an MSIX names, or null for other packages.</summary>
    public static string? ReadPublisher(string packagePath)
    {
        if (!IsMsix(packagePath)) return null;
        using var zip = ZipFile.OpenRead(packagePath);
        using var manifest = (zip.GetEntry("AppxManifest.xml") ?? throw new BuildException("The package has no manifest.")).Open();
        return System.Xml.Linq.XDocument.Load(manifest).Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Publisher")?.Value;
    }

    private const string SelfSignedName = "OpenPackager test certificate";

    /// <summary>
    /// Gets the test certificate for a publisher, and makes one when there is none yet. It stays in the user's personal store,
    /// where its key cannot be exported, so there is no file or password to look after.
    /// </summary>
    public static X509Certificate2 GetSelfSigned(string publisher)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        if (FindSelfSigned(store, publisher) is { } existing) return existing;
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var created = CreateCertificate(publisher, 1);
        using var kept = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx, password), password, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
        if (OperatingSystem.IsWindows()) kept.FriendlyName = SelfSignedName;
        store.Add(kept);
        return FindSelfSigned(store, publisher) ?? throw new BuildException("Windows did not keep the test certificate.");
    }

    private static X509Certificate2? FindSelfSigned(X509Store store, string publisher)
    {
        var name = new X500DistinguishedName(publisher).RawData;
        return store.Certificates.Where(c => c.FriendlyName == SelfSignedName && c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(7) && c.SubjectName.RawData.AsSpan().SequenceEqual(name)).MaxBy(c => c.NotAfter);
    }

    /// <summary>Whether this computer installs an MSIX that the publisher's test certificate signed.</summary>
    public static bool IsSelfSignedTrusted(string publisher)
    {
        using var mine = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        mine.Open(OpenFlags.ReadOnly);
        if (FindSelfSigned(mine, publisher) is not { } certificate) return false;
        using var trusted = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
        trusted.Open(OpenFlags.ReadOnly);
        return trusted.Certificates.Any(c => c.Thumbprint == certificate.Thumbprint);
    }

    /// <summary>Makes this computer trust the publisher's test certificate, or stops it. Windows asks for administrator rights.</summary>
    public static async Task SetSelfSignedTrustAsync(string publisher, bool trust, CancellationToken cancellationToken = default)
    {
        using var certificate = GetSelfSigned(publisher);
        var folder = Directory.CreateTempSubdirectory("opkg-").FullName;
        try
        {
            var file = Path.Combine(folder, "test.cer");
            await File.WriteAllBytesAsync(file, certificate.Export(X509ContentType.Cert), cancellationToken);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "certutil.exe")) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in trust ? (string[])["-f", "-addstore", "TrustedPeople", file] : ["-delstore", "TrustedPeople", certificate.Thumbprint]) start.ArgumentList.Add(argument);
            Process? process;
            try { process = Process.Start(start); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new BuildException("Nothing was changed, because administrator rights were not given."); }
            using (process) { await process!.WaitForExitAsync(cancellationToken); if (process.ExitCode != 0) throw new BuildException($"Windows could not change the trusted certificates (error {process.ExitCode})."); }
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>
    /// Creates a certificate for testing. Install the .cer file in the computer's Trusted People store before
    /// installing an MSIX signed with it.
    /// </summary>
    public static (string PfxPath, string CerPath) CreateTestCertificate(string subject, string password, string pfxPath, int years = 1)
    {
        using var certificate = CreateCertificate(subject, years);
        File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pfx, password));
        var cer = Path.ChangeExtension(pfxPath, ".cer");
        File.WriteAllBytes(cer, certificate.Export(X509ContentType.Cert));
        return (pfxPath, cer);
    }

    private static X509Certificate2 CreateCertificate(string subject, int years)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest(new X500DistinguishedName(subject), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(years));
    }

    /// <summary>Certificates that can sign code, from the user's own store and the one all users share.</summary>
    public static IReadOnlyList<(string Thumbprint, string Subject, DateTime Expires, bool IsComputer)> GetStoreCertificates()
    {
        var found = new List<(string, string, DateTime, bool)>();
        foreach (var location in (StoreLocation[])[StoreLocation.CurrentUser, StoreLocation.LocalMachine])
        {
            using var store = new X509Store(StoreName.My, location);
            try { store.Open(OpenFlags.ReadOnly); } catch (CryptographicException) { continue; }
            foreach (var c in store.Certificates.Where(c => c.HasPrivateKey && c.FriendlyName != SelfSignedName && c.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e => e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.3"))))
                if (found.All(f => f.Item1 != c.Thumbprint)) found.Add((c.Thumbprint, c.Subject, c.NotAfter, location == StoreLocation.LocalMachine));
        }
        return found;
    }

    private static bool IsInComputerStore(string thumbprint) => GetStoreCertificates().Any(c => c.IsComputer && c.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase));
}
