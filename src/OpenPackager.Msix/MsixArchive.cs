using System.Globalization;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenPackager.Core.Services;

namespace OpenPackager.Msix;

/// <summary>A file to place in an MSIX. PackagePath uses backslashes and is relative to the package root.</summary>
public sealed record MsixPayload(string PackagePath, string SourcePath);

/// <summary>
/// Reads and writes the MSIX container: a ZIP whose files are compressed in independent 64 KB blocks, with a block map
/// that holds the SHA-256 hash of every block so Windows can verify and update packages block by block.
/// </summary>
public static class MsixArchive
{
    private const int BlockSize = 65536;
    public const string ManifestName = "AppxManifest.xml", BlockMapName = "AppxBlockMap.xml", ContentTypesName = "[Content_Types].xml", SignatureName = "AppxSignature.p7x";
    private static readonly XNamespace BlockMapNs = "http://schemas.microsoft.com/appx/2010/blockmap";
    private static readonly XNamespace ContentNs = "http://schemas.openxmlformats.org/package/2006/content-types";

    /// <summary>Files the container generates itself, which must never be carried over from another package.</summary>
    public static bool IsGenerated(string packagePath) => packagePath.Replace('/', '\\') is BlockMapName or ContentTypesName or SignatureName or @"AppxMetadata\CodeIntegrity.cat";

    private static readonly HashSet<string> AlreadyCompressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".zip", ".7z", ".rar", ".gz", ".cab", ".mp3", ".mp4", ".m4a", ".wmv", ".wma", ".webp", ".docx", ".xlsx", ".pptx", ".nupkg", ".msix", ".appx", ".woff2"
    };

    public static void Write(string path, IReadOnlyList<MsixPayload> files, XDocument manifest, IProgress<BuildProgress>? progress = null, CancellationToken cancellation = default)
    {
        var duplicate = files.GroupBy(f => f.PackagePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new BuildException($"'{duplicate.Key}' would be in the package twice.");
        using var output = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        var directory = new List<CentralEntry>();
        var blockMap = new XElement(BlockMapNs + "BlockMap", new XAttribute("HashMethod", "http://www.w3.org/2001/04/xmlenc#sha256"));

        var meter = new WorkProgress(WorkProgress.Part(progress, 0.02, 0.98), "Packing files", files.Sum(f => new FileInfo(f.SourcePath).Length));
        foreach (var file in files.OrderBy(f => f.PackagePath, StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            using var source = meter.OpenRead(file.SourcePath);
            Add(file.PackagePath, source, !AlreadyCompressed.Contains(Path.GetExtension(file.PackagePath)), true);
        }
        AddXml(ManifestName, manifest, true);
        AddXml(BlockMapName, new XDocument(new XDeclaration("1.0", "UTF-8", "no"), blockMap), false);
        AddXml(ContentTypesName, ContentTypes(files.Select(f => f.PackagePath).Order(StringComparer.OrdinalIgnoreCase)), false);
        WriteDirectory();

        void AddXml(string name, XDocument document, bool inBlockMap)
        {
            using var buffer = new MemoryStream();
            using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = inBlockMap })) document.Save(writer);
            buffer.Position = 0;
            Add(name, buffer, true, inBlockMap);
        }

        void Add(string packagePath, Stream source, bool compress, bool inBlockMap)
        {
            var name = Encoding.ASCII.GetBytes(packagePath == ContentTypesName ? packagePath : EncodePath(packagePath));
            var headerOffset = output.Position;
            var headerSize = 30 + name.Length;
            output.Seek(headerSize, SeekOrigin.Current);
            var element = new XElement(BlockMapNs + "File", new XAttribute("Name", packagePath.Replace('/', '\\')), new XAttribute("Size", source.Length), new XAttribute("LfhSize", headerSize));
            var crc = new Crc32();
            var buffer = new byte[BlockSize];
            compress &= source.Length > 0;
            int read;
            while ((read = source.ReadAtLeast(buffer, BlockSize, false)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var block = buffer.AsSpan(0, read);
                crc.Append(block);
                var blockElement = new XElement(BlockMapNs + "Block", new XAttribute("Hash", Convert.ToBase64String(SHA256.HashData(block))));
                if (compress)
                {
                    // A new compressor per block keeps blocks independent. Flushing (rather than closing) ends the block
                    // on a byte boundary without marking the stream as finished.
                    using var compressed = new MemoryStream();
                    using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, true))
                    {
                        deflate.Write(block);
                        deflate.Flush();
                        compressed.WriteTo(output);
                        blockElement.Add(new XAttribute("Size", compressed.Length));
                    }
                }
                else output.Write(block);
                element.Add(blockElement);
            }
            if (compress) output.Write([0x03, 0x00]); // An empty final block ends the whole deflate stream.
            if (inBlockMap) blockMap.Add(element);

            var end = output.Position;
            var entry = new CentralEntry(name, compress, crc.GetCurrentHashAsUInt32(), end - headerOffset - headerSize, source.Length, headerOffset);
            if (end > uint.MaxValue || source.Length > uint.MaxValue) throw new BuildException("The MSIX would be larger than 4 GB, which is not supported yet.");
            output.Position = headerOffset;
            using (var writer = new BinaryWriter(output, Encoding.ASCII, true)) { writer.Write(0x04034b50); entry.WriteCommon(writer); writer.Write((ushort)name.Length); writer.Write((ushort)0); writer.Write(name); }
            output.Position = end;
            directory.Add(entry);
        }

        void WriteDirectory()
        {
            var start = output.Position;
            using var writer = new BinaryWriter(output, Encoding.ASCII, true);
            foreach (var e in directory)
            {
                writer.Write(0x02014b50); writer.Write((ushort)45); e.WriteCommon(writer);
                writer.Write((ushort)e.Name.Length); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write(0u); writer.Write((uint)e.Offset); writer.Write(e.Name);
            }
            writer.Flush();
            var size = output.Position - start;
            if (directory.Count >= ushort.MaxValue) throw new BuildException("The MSIX has more than 65,534 files, which is not supported yet.");
            writer.Write(0x06054b50); writer.Write((ushort)0); writer.Write((ushort)0); writer.Write((ushort)directory.Count); writer.Write((ushort)directory.Count); writer.Write((uint)size); writer.Write((uint)start); writer.Write((ushort)0);
        }
    }

    private sealed record CentralEntry(byte[] Name, bool Compressed, uint Crc, long CompressedSize, long Size, long Offset)
    {
        public void WriteCommon(BinaryWriter writer)
        {
            writer.Write((ushort)20); writer.Write((ushort)0); writer.Write((ushort)(Compressed ? 8 : 0));
            writer.Write((ushort)0); writer.Write((ushort)0x21); // A fixed date (1 January 1980) keeps builds reproducible.
            writer.Write(Crc); writer.Write((uint)CompressedSize); writer.Write((uint)Size);
        }
    }

    private static XDocument ContentTypes(IEnumerable<string> paths)
    {
        var types = new XElement(ContentNs + "Types");
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var extension = Path.GetExtension(path.Replace('\\', '/')).TrimStart('.');
            if (extension.Length == 0) types.Add(new XElement(ContentNs + "Override", new XAttribute("PartName", "/" + EncodePath(path)), new XAttribute("ContentType", "application/octet-stream")));
            else if (extensions.Add(extension)) types.AddFirst(new XElement(ContentNs + "Default", new XAttribute("Extension", extension), new XAttribute("ContentType", ContentType(extension))));
        }
        types.Add(Override("/" + ManifestName, "application/vnd.ms-appx.manifest+xml"), Override("/" + BlockMapName, "application/vnd.ms-appx.blockmap+xml"));
        return new XDocument(types);
        static XElement Override(string part, string type) => new(ContentNs + "Override", new XAttribute("PartName", part), new XAttribute("ContentType", type));
    }

    private static string ContentType(string extension) => extension.ToLowerInvariant() switch
    {
        "exe" or "dll" => "application/x-msdownload", "png" => "image/png", "jpg" or "jpeg" => "image/jpeg", "gif" => "image/gif", "svg" => "image/svg+xml",
        "xml" => "text/xml", "txt" => "text/plain", "html" or "htm" => "text/html", "css" => "text/css", "js" => "application/x-javascript", "json" => "application/json",
        "zip" => "application/x-zip-compressed", "pdf" => "application/pdf", _ => "application/octet-stream"
    };

    /// <summary>ZIP entry names in an MSIX are percent-encoded URIs with forward slashes.</summary>
    public static string EncodePath(string packagePath)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(packagePath.Replace('\\', '/')))
            if (b < 128 && (char.IsAsciiLetterOrDigit((char)b) || "/-._~".Contains((char)b))) builder.Append((char)b);
            else builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    /// <summary>Extracts a package and returns its payload files, without the generated ones.</summary>
    public static List<MsixPayload> Extract(string packagePath, string folder, IProgress<BuildProgress>? progress = null)
    {
        using var zip = ZipFile.OpenRead(packagePath);
        if (zip.Entries.Any(e => e.FullName.Equals("AppxMetadata/AppxBundleManifest.xml", StringComparison.OrdinalIgnoreCase)))
            throw new BuildException("This is an app bundle, which holds several packages. Extract the MSIX you want from it with any ZIP tool and open that.");
        if (zip.GetEntry(ManifestName) is null) throw new BuildException("The file is not an MSIX: it has no AppxManifest.xml.");
        var meter = new WorkProgress(progress, "Reading the package", zip.Entries.Sum(e => e.Length));
        var files = new List<MsixPayload>();
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            var name = Uri.UnescapeDataString(entry.FullName).Replace('/', '\\');
            if (IsGenerated(name)) continue;
            var target = Path.GetFullPath(Path.Combine(folder, name.Replace('\\', Path.DirectorySeparatorChar)));
            // Never let a crafted package write outside the working folder.
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new BuildException($"The package contains an unsafe path: {name}");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Reading in pieces keeps a single large file from standing still.
            using (var from = entry.Open())
            using (var to = File.Create(target))
            {
                var buffer = new byte[1 << 17];
                for (int read; (read = from.Read(buffer)) > 0; meter.Add(read)) to.Write(buffer, 0, read);
            }
            File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
            if (name != ManifestName) files.Add(new(name, target));
        }
        return files;
    }
}
