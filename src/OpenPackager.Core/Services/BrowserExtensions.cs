using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenPackager.Core.Models;

namespace OpenPackager.Core.Services;

/// <summary>What a .crx file says about itself.</summary>
public sealed record ExtensionFile(string Id, string Name, string Version);

/// <summary>What Chrome and Edge know about extensions: their stores, their files and the policy that installs them.</summary>
public static partial class BrowserExtensions
{
    public const string ChromePolicy = @"SOFTWARE\Policies\Google\Chrome\ExtensionSettings", EdgePolicy = @"SOFTWARE\Policies\Microsoft\Edge\ExtensionSettings";

    [GeneratedRegex("^[a-p]{32}$")] private static partial Regex Id();
    [GeneratedRegex(@"^(?:https?://)?(?<host>chromewebstore\.google\.com|chrome\.google\.com|microsoftedge\.microsoft\.com)/(?:[^?#]*/)?(?<name>[^/?#]+)/(?<id>[a-p]{32})(?:[/?#].*)?$", RegexOptions.IgnoreCase)] private static partial Regex StoreAddress();

    public static bool IsId(string text) => Id().IsMatch(text);

    /// <summary>Reads the address of an extension's page in a store. Null when it is something else.</summary>
    public static (string Id, string Name, ExtensionSource Source)? ParseAddress(string address)
    {
        if (StoreAddress().Match(address.Trim()) is not { Success: true } match) return null;
        var name = Uri.UnescapeDataString(match.Groups["name"].Value);
        // Addresses without a name have the word detail there.
        name = name is "detail" ? "" : string.Join(' ', name.Split('-', StringSplitOptions.RemoveEmptyEntries).Select((w, i) => i == 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w));
        return (match.Groups["id"].Value, name, match.Groups["host"].Value.StartsWith("microsoft", StringComparison.OrdinalIgnoreCase) ? ExtensionSource.EdgeAddons : ExtensionSource.ChromeWebStore);
    }

    /// <summary>The page of a store that lists what matches some words, or everything it has. Neither store lets other programs search it.</summary>
    public static string SearchPage(ExtensionSource source, string words)
    {
        var text = Uri.EscapeDataString(words.Trim());
        return source == ExtensionSource.EdgeAddons ? "https://microsoftedge.microsoft.com/addons/" + (text.Length > 0 ? "search/" + text : "Microsoft-Edge-Extensions-Home")
            : "https://chromewebstore.google.com/" + (text.Length > 0 ? $"search/{text}?itemTypes=EXTENSION" : "category/extensions");
    }

    /// <summary>The page of one extension.</summary>
    public static string StorePage(ExtensionSource source, string id) => (source == ExtensionSource.EdgeAddons ? "https://microsoftedge.microsoft.com/addons/detail/" : "https://chromewebstore.google.com/detail/") + id;

    /// <summary>Where the browser looks for the extension and its updates.</summary>
    public static string StoreUpdates(ExtensionSource source) => source == ExtensionSource.EdgeAddons ? "https://edge.microsoft.com/extensionwebstorebase/v1/crx" : "https://clients2.google.com/service/update2/crx";

    /// <summary>The policy for one extension.</summary>
    public static string Policy(string updateAddress, bool canBeTurnedOff, string? fileVersion)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("installation_mode", canBeTurnedOff ? "normal_installed" : "force_installed");
            json.WriteString("update_url", updateAddress);
            if (fileVersion is not null)
            {
                // Otherwise the address of the store that may be in the extension itself is used for updates.
                json.WriteBoolean("override_update_url", true);
                json.WriteString("minimum_version_required", fileVersion);
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Reads a .crx file: "Cr24", version 3, the length of a protobuf header with the signatures, the header, and a zip archive.</summary>
    public static ExtensionFile Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var start = new byte[12];
            if (file.ReadAtLeast(start, 12, false) < 12 || !start.AsSpan(0, 4).SequenceEqual("Cr24"u8)) throw new InvalidDataException("It is not a .crx file.");
            var length = BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(8));
            if (BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(4)) != 3) throw new InvalidDataException("It is in an old format that browsers no longer take. Pack the extension again with a current version of Chrome or Edge.");
            if (length < 0 || length > file.Length - 12) throw new InvalidDataException("It is damaged.");
            var header = new byte[length];
            file.ReadExactly(header);
            // Field 10000 holds what is signed, and field 1 in that is the extension's id.
            const int signedData = 10000, id = 1;
            var bytes = Field(Field(header, signedData), id);
            if (bytes.Length != 16) throw new InvalidDataException("It does not say which extension it is.");
            var letters = string.Concat(bytes.ToArray().SelectMany(b => new[] { (char)('a' + (b >> 4)), (char)('a' + (b & 15)) }));

            using var archive = new ZipArchive(new MemoryStream(ReadRest(file)), ZipArchiveMode.Read);
            using var manifest = ReadJson(archive, "manifest.json") ?? throw new InvalidDataException("It has no manifest.json.");
            var version = Text(manifest.RootElement, "version") ?? throw new InvalidDataException("Its manifest.json has no version.");
            return new(letters, NameOf(archive, manifest.RootElement), version);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or EndOfStreamException) { throw new BuildException($"'{Path.GetFileName(path)}' cannot be used as a browser extension. {ex.Message}"); }
    }

    private static byte[] ReadRest(Stream stream)
    {
        using var rest = new MemoryStream();
        stream.CopyTo(rest);
        return rest.ToArray();
    }

    private static JsonDocument? ReadJson(ZipArchive archive, string path)
    {
        if (archive.GetEntry(path) is not { } entry) return null;
        using var stream = entry.Open();
        return JsonDocument.Parse(stream, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    }

    private static string? Text(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The name can be a reference to a text in the extension's own language.</summary>
    private static string NameOf(ZipArchive archive, JsonElement manifest)
    {
        var name = Text(manifest, "name") ?? "";
        if (!name.StartsWith("__MSG_", StringComparison.Ordinal) || !name.EndsWith("__", StringComparison.Ordinal) || name.Length < 9) return name;
        using var texts = Text(manifest, "default_locale") is { } language ? ReadJson(archive, $"_locales/{language}/messages.json") : null;
        if (texts is null || texts.RootElement.ValueKind != JsonValueKind.Object) return "";
        var key = name[6..^2];
        foreach (var text in texts.RootElement.EnumerateObject()) if (text.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return Text(text.Value, "message") ?? "";
        return "";
    }

    /// <summary>The first field with this number that holds bytes.</summary>
    private static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> message, int number)
    {
        while (message.Length > 0)
        {
            var tag = Number(ref message);
            switch (tag & 7)
            {
                case 0: Number(ref message); break;
                case 1: Skip(ref message, 8); break;
                case 5: Skip(ref message, 4); break;
                case 2:
                    var length = Number(ref message);
                    if (length > (ulong)message.Length) throw new InvalidDataException("It is damaged.");
                    if (tag >> 3 == (ulong)number) return message[..(int)length];
                    message = message[(int)length..];
                    break;
                default: throw new InvalidDataException("It is damaged.");
            }
        }
        return [];

        static void Skip(ref ReadOnlySpan<byte> from, int count) => from = from.Length >= count ? from[count..] : throw new InvalidDataException("It is damaged.");
        static ulong Number(ref ReadOnlySpan<byte> from)
        {
            ulong value = 0;
            for (var i = 0; i < from.Length && i < 10; i++)
            {
                value |= (ulong)(from[i] & 127) << 7 * i;
                if (from[i] < 128) { from = from[(i + 1)..]; return value; }
            }
            throw new InvalidDataException("It is damaged.");
        }
    }
}
