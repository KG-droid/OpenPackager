using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenPackager.Core.Services;

/// <summary>A published version of OpenPackager.</summary>
/// <param name="Url">The page with the download and what is new.</param>
public sealed record AppRelease(Version Version, string Url);

/// <summary>Asks GitHub for the newest release. Nothing is sent apart from the request itself.</summary>
public static partial class UpdateCheck
{
    public const string Repository = "KG-droid/OpenPackager";
    private const string Address = $"https://api.github.com/repos/{Repository}/releases/latest", Pages = $"https://github.com/{Repository}/releases/";

    /// <summary>The version of this program.</summary>
    public static Version Current { get; } = Short(typeof(UpdateCheck).Assembly.GetName().Version!);

    /// <summary>The newest release that is neither a draft nor a preview, or null when there is none.</summary>
    /// <exception cref="HttpRequestException">GitHub cannot be reached or refuses to answer.</exception>
    public static async Task<AppRelease?> FindLatestAsync(HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(15) };
        // GitHub refuses requests that do not name a program.
        client.DefaultRequestHeaders.UserAgent.Add(new("OpenPackager", null));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        try
        {
            using var response = await client.GetAsync(Address, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return Read(json.RootElement.GetProperty("tag_name").GetString(), json.RootElement.GetProperty("html_url").GetString());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException("GitHub did not give a usable answer.", ex);
        }
    }

    /// <summary>Reads a tag such as v1.2 or 1.2.3. Anything else is not a version, and the page has to be one of our own.</summary>
    public static AppRelease? Read(string? tag, string? url) =>
        Tag().Match(tag ?? "") is { Success: true } match && Version.TryParse(match.Groups[1].Value, out var version) && url?.StartsWith(Pages, StringComparison.OrdinalIgnoreCase) == true ? new(Short(version), url) : null;

    private static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
    [GeneratedRegex(@"^v?(\d+\.\d+(\.\d+)?)$", RegexOptions.IgnoreCase)] private static partial Regex Tag();
}
