using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Testing;

public sealed class SandboxOptions
{
    /// <summary>Shows the setup windows instead of installing silently. Only for an MSI.</summary>
    public bool ShowSetup { get; set; }
    public bool Network { get; set; } = true;
    /// <summary>Properties or switches to add to the msiexec command line.</summary>
    public string Arguments { get; set; } = "";
    public string TransformPath { get; set; } = "";
}

/// <summary>What the sandbox reported.</summary>
public sealed record SandboxResult(int ExitCode, string LogPath);

/// <summary>Installs a package in Windows Sandbox, a clean copy of Windows that is thrown away when its window closes.</summary>
[SupportedOSPlatform("windows")]
public sealed class SandboxTest
{
    private const string Inside = @"C:\OpenPackager";
    private static string Program => Path.Combine(Environment.SystemDirectory, "WindowsSandbox.exe");

    /// <summary>What starts the test in the other Windows, for powershell.exe.</summary>
    internal const string ScriptArguments = $@"-NoProfile -ExecutionPolicy Bypass -File {Inside}\Package\Test.ps1";

    /// <summary>Holds everything the sandbox gets to see.</summary>
    public string Folder { get; }
    public string PackageName { get; }
    public string ConfigPath => Path.Combine(Folder, "Test.wsb");
    private string Results => Path.Combine(Folder, "Results");

    private SandboxTest(string folder, string package) => (Folder, PackageName) = (folder, package);

    public static bool IsAvailable => File.Exists(Program);
    /// <summary>Windows runs one sandbox at a time.</summary>
    public static bool IsRunning => new[] { "WindowsSandboxClient", "WindowsSandboxRemoteSession", "WindowsSandboxServer" }.Any(n => Process.GetProcessesByName(n) is { Length: > 0 });

    /// <summary>Copies the package and the test script to a folder of their own.</summary>
    public static SandboxTest Prepare(string packagePath, SandboxOptions options, string? folder = null)
    {
        packagePath = Path.GetFullPath(packagePath);
        var kind = Path.GetExtension(packagePath).ToLowerInvariant();
        if (kind is not (".msi" or ".msix" or ".appx" or ".exe")) throw new BuildException("Only MSI, MSIX and setup .exe files can be tested.");
        folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Sandbox", Guid.NewGuid().ToString("N"));
        var test = new SandboxTest(Path.GetFullPath(folder), Path.GetFileName(packagePath));
        var package = Directory.CreateDirectory(Path.Combine(test.Folder, "Package")).FullName;
        Directory.CreateDirectory(test.Results);
        File.Copy(packagePath, Path.Combine(package, test.PackageName), true);
        // An MSI can keep its files in cabinets next to it.
        if (kind == ".msi") foreach (var cabinet in Directory.EnumerateFiles(Path.GetDirectoryName(packagePath)!, "*.cab")) File.Copy(cabinet, Path.Combine(package, Path.GetFileName(cabinet)), true);
        if (options.TransformPath.Length > 0) File.Copy(options.TransformPath, Path.Combine(package, "transform.mst"), true);
        var certificate = false;
        if (kind is ".msix" or ".appx")
        {
            using var signer = GetSigner(packagePath) ?? throw new BuildException("The MSIX is not signed, so Windows does not install it. Choose a certificate on the Signing page first. A test certificate is enough for a test.");
            File.WriteAllBytes(Path.Combine(package, "signer.cer"), signer.Export(X509ContentType.Cert));
            certificate = true;
        }
        File.WriteAllText(Path.Combine(test.Folder, "Test.ps1"), Script(test.PackageName, kind, options, certificate), new UTF8Encoding(true));
        new XElement("Configuration",
            new XElement("Networking", options.Network ? "Enable" : "Disable"),
            new XElement("MappedFolders",
                Map(package, Inside + @"\Package", true), Map(test.Results, Inside + @"\Results", false)),
            // The script is copied into the read-only folder, so nothing in the sandbox can change it.
            new XElement("LogonCommand", new XElement("Command", "powershell.exe " + ScriptArguments))).Save(test.ConfigPath);
        File.Move(Path.Combine(test.Folder, "Test.ps1"), Path.Combine(package, "Test.ps1"), true);
        return test;

        static XElement Map(string host, string inside, bool readOnly) => new("MappedFolder", new XElement("HostFolder", host), new XElement("SandboxFolder", inside), new XElement("ReadOnly", readOnly ? "true" : "false"));
    }

    public void Start()
    {
        if (!IsAvailable) throw new BuildException("Windows Sandbox is not turned on.");
        if (IsRunning) throw new BuildException("Windows Sandbox is already open. Close it first, because Windows runs one at a time.");
        Process.Start(new ProcessStartInfo(Program, $"\"{ConfigPath}\"") { UseShellExecute = true })?.Dispose();
    }

    /// <summary>Reads the result once the installation has finished, or returns null.</summary>
    public SandboxResult? TryGetResult()
    {
        var path = Path.Combine(Results, "result.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            return new(json.RootElement.GetProperty("ExitCode").GetInt32(), Path.Combine(Results, "install.log"));
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; } // Still being written.
    }

    public async Task<SandboxResult?> WaitAsync(CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        while (true)
        {
            if (TryGetResult() is { } result) return result;
            // Someone closed the sandbox before the installation finished.
            if (DateTime.UtcNow - started > TimeSpan.FromSeconds(45) && !IsRunning) return null;
            await Task.Delay(1000, cancellationToken);
        }
    }

    /// <summary>Deletes what earlier tests left behind.</summary>
    public static void CleanUp()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Sandbox");
        if (!Directory.Exists(root) || IsRunning) return;
        foreach (var old in Directory.GetDirectories(root).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)))
            try { Directory.Delete(old, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Turns the Windows feature on. Asks for administrator rights. Windows needs a restart afterwards.</summary>
    public static async Task EnableAsync(CancellationToken cancellationToken)
    {
        using var process = Process.Start(new ProcessStartInfo("dism.exe", "/online /enable-feature /featurename:Containers-DisposableClientVM /all /norestart") { UseShellExecute = true, Verb = "runas" })!;
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode is not (0 or 3010)) throw new BuildException("Windows could not turn on Windows Sandbox. It needs the Pro, Enterprise or Education edition of Windows, and virtualization has to be on in the computer's firmware.");
    }

    /// <summary>The certificate that signed an MSIX, or null when it is not signed.</summary>
    public static X509Certificate2? GetSigner(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.GetEntry("AppxSignature.p7x") is not { } entry || zip.GetEntry("AppxManifest.xml") is not { } manifest) return null;
        using var memory = new MemoryStream();
        using (var stream = entry.Open()) stream.CopyTo(memory);
        using var xml = manifest.Open();
        var publisher = XDocument.Load(xml).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Publisher")?.Value;
        // The file is a signature in PKCS #7 format behind four letters. It holds the signer's certificate and those above it.
        var certificates = new X509Certificate2Collection();
#pragma warning disable SYSLIB0057 // The replacement does not read this format.
        try { certificates.Import(memory.ToArray()[4..]); }
#pragma warning restore SYSLIB0057
        catch (CryptographicException) { return null; }
        return certificates.FirstOrDefault(c => publisher is not null && c.SubjectName.RawData.AsSpan().SequenceEqual(new X500DistinguishedName(publisher).RawData)) ?? certificates.FirstOrDefault(c => c.Issuer == c.Subject || !certificates.Any(o => o.Issuer == c.Subject));
    }

    private static string Script(string package, string kind, SandboxOptions options, bool certificate)
    {
        static string Quote(string text) => "'" + text.Replace("'", "''").Replace("\u2019", "\u2019\u2019") + "'";
        var transform = options.TransformPath.Length > 0 ? " TRANSFORMS=`\"$package\\transform.mst`\"" : "";
        var install = kind switch
        {
            ".msi" => $$"""
                $arguments = "/i `"$file`" /l*v `"$log`" {{(options.ShowSetup ? "" : "/qn ")}}/norestart{{transform}} " + {{Quote(options.Arguments)}}
                $code = (Start-Process msiexec.exe $arguments -Wait -PassThru).ExitCode
                """,
            ".exe" => $$"""
                $arguments = "/log `"$log`" {{(options.ShowSetup ? "" : "/quiet ")}}/norestart " + {{Quote(options.Arguments)}}
                $code = (Start-Process $file $arguments -Wait -PassThru).ExitCode
                """,
            _ => $$"""
                {{(certificate ? "Import-Certificate \"$package\\signer.cer\" -CertStoreLocation Cert:\\LocalMachine\\TrustedPeople | Out-Null" : "")}}
                try { Add-AppxPackage $file -ErrorAction Stop; 'The package was installed.' | Set-Content $log -Encoding UTF8 }
                catch {
                    $code = $_.Exception.HResult
                    if ("$_" -match '0x(8[0-9A-Fa-f]{7})') { $code = [Convert]::ToInt32($Matches[1], 16) }
                    "$_" | Set-Content $log -Encoding UTF8
                }
                """
        };
        var uninstall = kind switch
        {
            ".msi" => "msiexec.exe /x \"$file\" /l*v \"$results\\uninstall.log\" /qb /norestart",
            ".exe" => "\"$file\" /uninstall /log \"$results\\uninstall.log\"",
            _ => null
        };
        return $$"""
            # Written by OpenPackager. Installs the package and reports the result.
            param([string]$Root = '{{Inside}}')
            $package = "$Root\Package"; $results = "$Root\Results"
            $file = "$package\" + {{Quote(package)}}; $log = "$results\install.log"
            $code = 0
            {{install}}
            {{(uninstall is null ? "" : $"\"@echo off`r`n{uninstall.Replace("\"", "`\"")}\" | Set-Content \"$([Environment]::GetFolderPath('Desktop'))\\Uninstall.cmd\" -Encoding Default")}}
            # The name changes last, so nobody reads half a file.
            @{ ExitCode = $code } | ConvertTo-Json | Set-Content "$results\result.tmp"
            Move-Item "$results\result.tmp" "$results\result.json" -Force
            """;
    }
}
