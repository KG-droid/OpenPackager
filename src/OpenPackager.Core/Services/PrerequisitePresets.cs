using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>Runtimes that programs often need, with Microsoft's own download addresses.</summary>
public static class PrerequisitePresets
{
    private const string Microsoft = "Microsoft Corporation";

    public static IReadOnlyList<PrerequisiteItem> For(PackageArchitecture architecture)
    {
        var cpu = architecture.ToString().ToLowerInvariant();
        // Setup is a 32-bit program, for which %ProgramFiles% is the 32-bit folder.
        var programs = architecture == PackageArchitecture.X86 ? "%ProgramFiles%" : "%ProgramW6432%";
        var list = new List<PrerequisiteItem>();
        foreach (var (version, name) in new[] { ("11.0", ".NET 11"), ("10.0", ".NET 10"), ("8.0", ".NET 8") })
        {
            list.Add(DotNet(version, $"{name} Desktop Runtime", "Microsoft.WindowsDesktop.App", "windowsdesktop-runtime"));
            list.Add(DotNet(version, $"{name} Runtime", "Microsoft.NETCore.App", "dotnet-runtime"));
            list.Add(DotNet(version, $"ASP.NET Core {version[..^2]} Runtime", "Microsoft.AspNetCore.App", "aspnetcore-runtime"));
        }
        list = [.. list.OrderBy(p => p.Name.Contains("Desktop") ? 0 : p.Name.StartsWith('.') ? 1 : 2)];
        list.Add(new()
        {
            Id = "VCRuntime", Name = $"Visual C++ Redistributable ({cpu})", Check = PrerequisiteCheck.Registry, Location = $@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\{(architecture == PackageArchitecture.Arm64 ? "ARM64" : cpu)}", ValueName = "Version", MinVersion = "14.40",
            Url = $"https://aka.ms/vs/17/release/vc_redist.{cpu}.exe", Signer = Microsoft
        });
        list.Add(new()
        {
            Id = "NetFramework48", Name = ".NET Framework 4.8", Check = PrerequisiteCheck.Registry, Location = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", ValueName = "Release", MinVersion = "528040",
            Url = "https://go.microsoft.com/fwlink/?linkid=2088631", Signer = Microsoft, Arguments = "/q /norestart"
        });
        list.Add(new()
        {
            Id = "WebView2", Name = "WebView2 Runtime", Check = PrerequisiteCheck.Registry, Location = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", ValueName = "pv", MinVersion = "1",
            Url = "https://go.microsoft.com/fwlink/p/?LinkId=2124703", Signer = Microsoft, Arguments = "/silent /install"
        });
        return list;

        PrerequisiteItem DotNet(string version, string name, string framework, string file) => new()
        {
            Id = $"{framework.Split('.')[1]}{version[..^2]}", Name = $"{name} ({cpu})", Check = PrerequisiteCheck.VersionFolder, Location = $@"{programs}\dotnet\shared\{framework}", MinVersion = version,
            Url = $"https://aka.ms/dotnet/{version}/{file}-win-{cpu}.exe", Signer = Microsoft
        };
    }

    /// <summary>Downloads a file to read its hash and, when its signature is there, who signed it.</summary>
    public static async Task<(string Hash, string? Signer)> InspectAsync(string url, IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != "https") throw new BuildException("Enter an address that starts with https:// first.");
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".exe");
        try
        {
            using var client = new HttpClient();
            try
            {
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();
                var (total, done) = (response.Content.Headers.ContentLength, 0L);
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var target = File.Create(path);
                var buffer = new byte[1 << 17];
                for (int read; (read = await source.ReadAsync(buffer, cancellationToken)) > 0;)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    done += read;
                    if (total is > 0) progress?.Report(new($"{done >> 20} of {total >> 20} MB", (double)done / total.Value));
                }
            }
            catch (HttpRequestException ex) { throw new BuildException($"The file could not be downloaded. {ex.Message}"); }
            string? signer = null;
            try
            {
#pragma warning disable SYSLIB0057 // The replacement does not read the signer of a signed file.
                using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
                signer = certificate.GetNameInfo(X509NameType.SimpleName, false);
            }
            catch (CryptographicException) { } // Not signed.
            await using var file = File.OpenRead(path);
            return (Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)), signer);
        }
        finally { File.Delete(path); }
    }
}
