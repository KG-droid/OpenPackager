using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

/// <summary>A language model that can be downloaded.</summary>
/// <param name="MemoryGigabytes">How much memory the computer should have.</param>
/// <param name="Prefix">What the answer starts with, to keep a model from thinking aloud first.</param>
public sealed record LanguageModel(string Id, string Name, string Description, string Url, long Size, string Sha256, int MemoryGigabytes, string License, string Prefix = "");

/// <summary>Downloads the model and the library that runs it. Nothing else goes over the network.</summary>
public static class ModelStore
{
    // The version has to match the LLamaSharp package.
    private const string RuntimeVersion = "1.1.2", RuntimeSha256 = "DC8302493DE403E3D26DAD8F0F404160BCE679117D5FA9ADAC34231B037BE6FF";
    private const string RuntimeUrl = $"https://api.nuget.org/v3-flatcontainer/llamasharp.backend.cpu/{RuntimeVersion}/llamasharp.backend.cpu.{RuntimeVersion}.nupkg";

    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPackager", "Assistant");
    /// <summary>What came with the app: the library that runs a model.</summary>
    public static string Included { get; set; } = Path.Combine(AppContext.BaseDirectory, "Assistant");
    /// <summary>Where setup puts the model. It is a package of its own, so that updates of the app can leave it alone, and it does not know which folder the app is in.</summary>
    public static string Installed { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenPackager", "Assistant");
    private static string RuntimeName => "Runtime " + RuntimeVersion;
    private static bool HasIncludedRuntime => File.Exists(Path.Combine(Included, RuntimeName, "noavx", "llama.dll"));
    internal static string RuntimeFolder => Path.Combine(HasIncludedRuntime ? Included : Folder, RuntimeName);

    // The name says which contents it has, so a new version of the app never takes the model of an older one for its own.
    private static string NameOf(LanguageModel model) => $"{model.Id}-{model.Sha256[..8].ToLowerInvariant()}";
    public static string PathOf(LanguageModel model) => InstalledPath(model) ?? Path.Combine(Folder, NameOf(model) + ".gguf");
    public static bool Has(LanguageModel model) => HasModel(model) && HasRuntime;
    private static bool HasModel(LanguageModel model)
    {
        var path = PathOf(model);
        // The first versions of the app left the contents out of the name.
        if (!File.Exists(path) && new FileInfo(Path.Combine(Folder, model.Id + ".gguf")) is { Exists: true } old && old.Length == model.Size) old.MoveTo(path);
        return File.Exists(path);
    }

    /// <summary>The first part of an installed model. An MSI cannot hold files of 2 GB, so it comes in parts, and all of them have to be there.</summary>
    private static string? InstalledPath(LanguageModel model)
    {
        if (!Directory.Exists(Installed)) return null;
        var parts = Directory.GetFiles(Installed, NameOf(model) + "-*-of-*.gguf").Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return parts.Length > 0 && int.TryParse(Path.GetFileNameWithoutExtension(parts[0])[^5..], out var count) && count == parts.Length ? parts[0] : null;
    }
    internal static bool HasRuntime => HasIncludedRuntime || File.Exists(Path.Combine(RuntimeFolder, "done"));

    /// <summary>How much memory this computer has, in GB.</summary>
    public static double Memory => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0;

    public static async Task DownloadAsync(LanguageModel model, IProgress<BuildProgress>? progress, CancellationToken cancellationToken)
    {
        await DownloadRuntimeAsync(progress, cancellationToken);
        if (HasModel(model)) return;
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace;
        if (free < model.Size + (500L << 20)) throw new BuildException($"There is not enough space on the drive. The model needs {model.Size / 1e9:0.0} GB.");
        await FetchAsync(model.Url, PathOf(model), model.Sha256, model.Name, progress, cancellationToken);
        foreach (var old in Directory.GetFiles(Folder, model.Id + "-*.gguf").Where(f => !f.Equals(PathOf(model), StringComparison.OrdinalIgnoreCase))) File.Delete(old);
    }

    public static async Task DownloadRuntimeAsync(IProgress<BuildProgress>? progress, CancellationToken cancellationToken)
    {
        if (HasRuntime) return;
        var package = Path.Combine(Folder, "runtime.nupkg");
        await FetchAsync(RuntimeUrl, package, RuntimeSha256, "the program that runs the model", progress, cancellationToken);
        var prefix = $"LLamaSharpRuntimes/win-{(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64")}/native/";
        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(package);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) && e.Name.Length > 0))
            {
                var path = Path.GetFullPath(Path.Combine(RuntimeFolder, entry.FullName[prefix.Length..]));
                if (!path.StartsWith(Path.GetFullPath(RuntimeFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                entry.ExtractToFile(path, true);
            }
        }, cancellationToken);
        File.Delete(package);
        File.WriteAllText(Path.Combine(RuntimeFolder, "done"), "");
    }

    /// <summary>Downloads a file, goes on where an earlier try stopped, and only accepts exactly the expected contents.</summary>
    public static async Task FetchAsync(string url, string path, string sha256, string what, IProgress<BuildProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        try
        {
            await using (var target = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (target.Length > 0) request.Headers.Range = new RangeHeaderValue(target.Length, null);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable) // Otherwise all of it is there already.
                {
                    response.EnsureSuccessStatusCode();
                    if (response.StatusCode == HttpStatusCode.PartialContent) target.Position = target.Length; else target.SetLength(0);
                    var (total, done, next) = (target.Position + (response.Content.Headers.ContentLength ?? 0), target.Position, 0L);
                    await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
                    var buffer = new byte[1 << 18];
                    for (int read; (read = await source.ReadAsync(buffer, cancellationToken)) > 0;)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        if ((done += read) >= next && total > 0) { next = done + (4 << 20); progress?.Report(new($"Downloading {what}: {done / 1e6:N0} of {total / 1e6:N0} MB", (double)done / total)); }
                    }
                }
            }
            progress?.Report(new($"Checking {what}"));
            await using (var file = File.OpenRead(part))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                {
                    file.Close();
                    File.Delete(part);
                    throw new BuildException("The download is not the expected file, so it was deleted. Try again.");
                }
            File.Move(part, path, true);
        }
        catch (HttpRequestException ex) { throw new BuildException($"The download stopped. Try again to go on where it was. {ex.Message}"); }
        catch (IOException ex) when (ex is not FileNotFoundException) { throw new BuildException($"The download stopped. Try again to go on where it was. {ex.Message}"); }
    }

    public static void Delete(LanguageModel model) => File.Delete(PathOf(model));
}
