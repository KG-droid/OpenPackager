using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.Core.Distribution;

/// <summary>What to fill in for a Win32 app in Intune.</summary>
public sealed record IntuneInstructions(string Path, string Install, string Uninstall, string Detection, string Requirements)
{
    public string ToText() => $"""
        Upload {System.IO.Path.GetFileName(Path)} in the Intune admin center as a "Windows app (Win32)", then fill in:

        Install command
          {Install}

        Uninstall command
          {Uninstall}

        Requirements
          {Requirements}

        Detection rule
          {Detection}

        The standard return codes are right: 0 and 1707 success, 3010 soft reboot, 1641 hard reboot, 1618 retry.
        """;
}

/// <summary>
/// Writes .intunewin files, which Intune takes for Win32 apps: a zip with an encrypted zip and the key to it. The key is in there
/// because the format is no secret; Intune takes it out when the file is uploaded.
/// </summary>
public static class IntunePackage
{
    private const string Contents = "IntunePackage.intunewin";

    /// <param name="arguments">More to put on the install command, such as NAME=VALUE.</param>
    public static IntuneInstructions Create(ReleasePackage package, string output, string arguments = "", IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (package.IsMsix) throw new BuildException("Intune takes an MSIX as it is: add it as a line-of-business app.");
        var work = Directory.CreateTempSubdirectory("opkg-intune-").FullName;
        try
        {
            var (zip, encrypted) = (Path.Combine(work, "contents.zip"), Path.Combine(work, "encrypted"));
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                var parts = new List<string> { package.Path };
                // An MSI can keep its files in cabinets next to it.
                if (package is { IsMsi: true, Model.Msi.EmbedCabinets: false }) parts.AddRange(Directory.EnumerateFiles(Path.GetDirectoryName(package.Path)!, "*.cab"));
                var compressing = new WorkProgress(WorkProgress.Part(progress, 0, 0.6), "Compressing", parts.Sum(p => new FileInfo(p).Length));
                foreach (var part in parts) Store(archive, part, Path.GetFileName(part), compressing);
            }
            cancellationToken.ThrowIfCancellationRequested();

            // It is read twice: once for its hash and once to encrypt it. The result is then read for its own hash.
            var encrypting = new WorkProgress(WorkProgress.Part(progress, 0.6, 0.9), "Encrypting", 3 * new FileInfo(zip).Length);
            using var aes = Aes.Create();
            var macKey = RandomNumberGenerator.GetBytes(32);
            byte[] digest, mac;
            using (var source = encrypting.OpenRead(zip))
            {
                digest = SHA256.HashData(source);
                source.Position = 0;
                // The code that proves the rest is unchanged comes first, then the start value, then the data.
                using var target = File.Create(encrypted);
                target.Write(new byte[32]);
                target.Write(aes.IV);
                using var crypto = new CryptoStream(target, aes.CreateEncryptor(), CryptoStreamMode.Write);
                source.CopyTo(crypto);
            }
            using (var written = encrypting.OpenRead(encrypted))
            {
                written.Position = 32;
                mac = HMACSHA256.HashData(macKey, written);
            }
            using (var target = File.OpenWrite(encrypted)) target.Write(mac);
            cancellationToken.ThrowIfCancellationRequested();

            XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance", xsd = "http://www.w3.org/2001/XMLSchema";
            var info = new XElement("ApplicationInfo", new XAttribute(XNamespace.Xmlns + "xsd", xsd), new XAttribute(XNamespace.Xmlns + "xsi", xsi), new XAttribute("ToolVersion", "1.8.6.0"),
                new XElement("Name", package.FileName), new XElement("UnencryptedContentSize", new FileInfo(zip).Length), new XElement("FileName", Contents), new XElement("SetupFile", package.FileName),
                new XElement("EncryptionInfo",
                    new XElement("EncryptionKey", Convert.ToBase64String(aes.Key)), new XElement("MacKey", Convert.ToBase64String(macKey)), new XElement("InitializationVector", Convert.ToBase64String(aes.IV)), new XElement("Mac", Convert.ToBase64String(mac)),
                    new XElement("ProfileIdentifier", "ProfileVersion1"), new XElement("FileDigest", Convert.ToBase64String(digest)), new XElement("FileDigestAlgorithm", "SHA256")));
            if (package.IsMsi)
            {
                var (model, perUser) = (package.Model, package.Model.Msi.Scope == InstallScope.PerUser);
                info.Add(new XElement("MsiInfo",
                    new XElement("MsiProductCode", model.Msi.ProductCode), new XElement("MsiProductVersion", model.Product.Version), new XElement("MsiPackageCode", package.PackageCode), new XElement("MsiUpgradeCode", model.Msi.UpgradeCode),
                    new XElement("MsiExecutionContext", perUser ? "User" : "System"), new XElement("MsiRequiresLogon", false), new XElement("MsiRequiresReboot", false), new XElement("MsiIsMachineInstall", !perUser), new XElement("MsiIsUserInstall", perUser),
                    new XElement("MsiIncludesServices", model.Services.Count > 0), new XElement("MsiIncludesODBCDataSource", false), new XElement("MsiContainsSystemRegistryKeys", false), new XElement("MsiContainsSystemFolders", false), new XElement("MsiPublisher", model.Product.Manufacturer)));
            }
            var file = Path.Combine(work, "result");
            using (var archive = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                Store(archive, encrypted, "IntuneWinPackage/Contents/" + Contents, new WorkProgress(WorkProgress.Part(progress, 0.9, 1), "Writing the file", new FileInfo(encrypted).Length), CompressionLevel.NoCompression);
                using var stream = archive.CreateEntry("IntuneWinPackage/Metadata/Detection.xml").Open();
                using var writer = XmlWriter.Create(stream, new() { Encoding = new UTF8Encoding(false), Indent = true });
                info.Save(writer);
            }
            File.Move(file, output, true);
        }
        finally { Directory.Delete(work, true); }
        return Describe(package, output, arguments);

        void Store(ZipArchive archive, string path, string name, WorkProgress meter, CompressionLevel level = CompressionLevel.Optimal)
        {
            using var source = meter.OpenRead(path);
            using var target = archive.CreateEntry(name, level).Open();
            var buffer = new byte[1 << 17];
            for (int read; (read = source.Read(buffer)) > 0; target.Write(buffer, 0, read)) cancellationToken.ThrowIfCancellationRequested();
        }
    }

    public static IntuneInstructions Describe(ReleasePackage package, string output, string arguments = "")
    {
        var model = package.Model;
        var more = arguments.Trim() is { Length: > 0 } text ? " " + text : "";
        // Intune installs as the system, so it says that everyone is meant.
        if (model.Msi.Scope == InstallScope.Choice && !more.Contains("ALLUSERS=", StringComparison.OrdinalIgnoreCase) && !more.Contains("MSIINSTALLPERUSER=", StringComparison.OrdinalIgnoreCase)) more += " ALLUSERS=1";
        return new(output,
            package.IsMsi ? $"msiexec /i \"{package.FileName}\" /qn /norestart{more}" : $"\"{package.FileName}\" /quiet /norestart{more}",
            $"msiexec /x \"{model.Msi.ProductCode}\" /qn /norestart",
            $"MSI, product code {model.Msi.ProductCode}",
            (model.Product.Architecture switch { PackageArchitecture.X64 => "64-bit Windows", PackageArchitecture.Arm64 => "ARM64 Windows", _ => "32-bit and 64-bit Windows" })
                + (model.Msi.Scope == InstallScope.PerUser ? ", install behavior User" : ", install behavior System"));
    }
}
