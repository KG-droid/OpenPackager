using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using OpenPackager.Core.Services;

namespace OpenPackager.Assistant;

/// <summary>A language model in the memory of this computer. It has no access to the network or to files.</summary>
public sealed class LocalModel : ITextModel, IDisposable
{
    private static readonly Lock Gate = new();
    private static bool configured;
    private readonly LLamaWeights weights;
    private readonly ModelParams settings;
    private readonly string prefix;

    private LocalModel(LLamaWeights weights, ModelParams settings, string prefix) => (this.weights, this.settings, this.prefix) = (weights, settings, prefix);

    /// <param name="path">A model file in GGUF format.</param>
    public static async Task<LocalModel> LoadAsync(string path, string prefix = "", IProgress<BuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await ModelStore.DownloadRuntimeAsync(progress, cancellationToken);
        UseRuntime();
        var settings = new ModelParams(path) { ContextSize = 8192, GpuLayerCount = 0, Threads = Math.Max(1, Environment.ProcessorCount / 2) };
        progress?.Report(new("Loading the model"));
        try { return new(await LLamaWeights.LoadFromFileAsync(settings, cancellationToken, new Progress<float>(p => progress?.Report(new("Loading the model", p)))), settings, prefix); }
        catch (Exception ex) when (ex is LLama.Exceptions.RuntimeError or TypeInitializationException or DllNotFoundException) { throw new BuildException($"The model could not be loaded. {ex.Message}"); }
    }

    private static void UseRuntime()
    {
        lock (Gate)
        {
            if (configured) return;
            var kind = !X86Base.IsSupported ? "" : Avx512F.IsSupported ? "avx512" : Avx2.IsSupported ? "avx2" : Avx.IsSupported ? "avx" : "noavx";
            var folder = Path.Combine(ModelStore.RuntimeFolder, kind);
            NativeLibraryConfig.All.WithLibrary(Path.Combine(folder, "llama.dll"), Path.Combine(folder, "mtmd.dll")).WithLogCallback((_, _) => { });
            configured = true;
        }
    }

    public async IAsyncEnumerable<string> WriteAsync(string system, string user, string grammar, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var template = new LLamaTemplate(weights) { AddAssistant = true };
        template.Add("system", system);
        template.Add("user", user);
        var prompt = System.Text.Encoding.UTF8.GetString(template.Apply()) + prefix;
        using var sampling = new DefaultSamplingPipeline { Temperature = 0.1f, Grammar = new Grammar(grammar, "root"), Seed = 1 };
        var executor = new StatelessExecutor(weights, settings);
        await foreach (var part in executor.InferAsync(prompt, new InferenceParams { MaxTokens = 1500, SamplingPipeline = sampling }, cancellationToken)) yield return part;
    }

    public void Dispose() => weights.Dispose();
}
