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
        var settings = new ModelParams(path) { ContextSize = 8192, GpuLayerCount = 0, Threads = Math.Max(1, Environment.ProcessorCount / 2), BatchThreads = Environment.ProcessorCount };
        progress?.Report(new("Loading the model"));
        LocalModel model;
        try { model = new(await LLamaWeights.LoadFromFileAsync(settings, cancellationToken, new Progress<float>(p => progress?.Report(new("Loading the model", p)))), settings, prefix); }
        catch (Exception ex) when (ex is LLama.Exceptions.RuntimeError or TypeInitializationException or DllNotFoundException) { throw new BuildException($"The model could not be loaded. {ex.Message}"); }
        // The library knows the usual ways to write a conversation, but not all of them.
        try { model.Text("a", "b"); return model; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { model.Dispose(); throw new BuildException("This model writes conversations in a way that is not supported yet. Choose another one."); }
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

    private LLamaContext? context;
    private LLamaContext.State? start;
    private LLamaToken[] startTokens = [];

    private LLamaToken[] Prompt(string system, string user) => context!.Tokenize(Text(system, user), true, true);
    private string Text(string system, string user)
    {
        var template = new LLamaTemplate(weights) { AddAssistant = true };
        template.Add("system", system);
        template.Add("user", user);
        return System.Text.Encoding.UTF8.GetString(template.Apply()) + prefix;
    }

    public async Task PrepareAsync(string system, CancellationToken cancellationToken)
    {
        await one.WaitAsync(cancellationToken);
        try
        {
            context ??= weights.CreateContext(settings);
            var (a, b) = (Prompt(system, "A"), Prompt(system, "\u00a7"));
            var same = a[..a.AsSpan().CommonPrefixLength(b)];
            if (start is not null && same.AsSpan().SequenceEqual(startTokens)) return;
            context.NativeHandle.MemoryClear();
            (startTokens, start) = ([], null);
            await ReadAsync(same, 0, false, cancellationToken);
            (startTokens, start) = (same, context.GetState());
        }
        finally { one.Release(); }
    }
    private readonly SemaphoreSlim one = new(1);

    public async IAsyncEnumerable<string> WriteAsync(string system, string user, string grammar, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await PrepareAsync(system, cancellationToken);
        var tokens = Prompt(system, user);
        if (tokens.Length > settings.ContextSize - MostTokens) throw new InvalidOperationException("There is too much text for the model.");
        // Two texts can share a token where they meet, so the kept part has to fit exactly.
        var kept = tokens.AsSpan().StartsWith(startTokens) ? startTokens.Length : 0;
        if (kept > 0) context!.LoadState(start!); else context!.NativeHandle.MemoryClear();
        await ReadAsync(tokens[kept..], kept, true, cancellationToken);

        using var sampling = new DefaultSamplingPipeline { Temperature = 0.1f, Grammar = new Grammar(grammar, "root"), Seed = 1 };
        var decoder = new StreamingTokenDecoder(context);
        for (var (position, last) = (tokens.Length, logits); position < tokens.Length + MostTokens; position++)
        {
            var token = await Task.Run(() => sampling.Sample(context.NativeHandle, last), cancellationToken);
            if (token.IsEndOfGeneration(weights.Vocab)) yield break;
            decoder.Add(token);
            if (decoder.Read() is { Length: > 0 } text) yield return text;
            await ReadAsync([token], position, true, cancellationToken);
            last = logits;
        }
    }

    private const int MostTokens = 1200;
    /// <summary>Where the last token of the last batch is.</summary>
    private int logits;
    private async Task ReadAsync(LLamaToken[] tokens, int position, bool write, CancellationToken cancellationToken)
    {
        var batch = new LLamaBatch();
        for (var i = 0; i < tokens.Length;)
        {
            batch.Clear();
            var end = Math.Min(tokens.Length, i + 256);
            for (; i < end; i++) logits = batch.Add(tokens[i], position + i, LLamaSeqId.Zero, write && i == tokens.Length - 1);
            if (await context!.DecodeAsync(batch, cancellationToken) is var result and not DecodeResult.Ok) throw new InvalidOperationException($"The model could not read the text ({result}).");
        }
    }

    public void Dispose() { start?.Dispose(); context?.Dispose(); weights.Dispose(); }
}
