using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Assistant;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>Chooses, loads and runs the language model for whoever talks to the user.</summary>
public sealed partial class ModelRunner : ObservableObject
{
    private readonly AppSettings settings;
    private readonly IShell shell;
    private readonly bool isGiven;
    private ITextModel? model;

    /// <param name="model">Tests bring their own.</param>
    public ModelRunner(AppSettings settings, IShell shell, ITextModel? model = null)
    {
        (this.settings, this.shell, this.model, isGiven) = (settings, shell, model, model is not null);
        OwnModel = "";
        TakeLastChoice();
    }

    private bool remembers;

    /// <summary>Goes to the model that was chosen last, also when that was in another place in the app.</summary>
    public void TakeLastChoice()
    {
        if (model is not null && !isGiven) return;
        remembers = false;
        OwnModel = settings.AssistantModel;
        Choice = Models.FirstOrDefault(m => m.Id == settings.AssistantChoice) ?? Models.FirstOrDefault(ModelStore.Has) ?? Models.FirstOrDefault(m => m.MemoryGigabytes <= ModelStore.Memory) ?? Models.LastOrDefault();
        // The first version only kept the user's own model. When its file is gone, one of the known ones is suggested.
        UseOwnModel = settings.AssistantChoice is "" or AppSettings.OwnAssistantModel && File.Exists(OwnModel);
        remembers = !isGiven;
        // The only model on this computer needs no question either.
        ShowsModels = !UseOwnModel && !(Choice is { } known && ModelStore.Has(known) && (known.Id == settings.AssistantChoice || Models.Count(ModelStore.Has) == 1));
    }

    /// <summary>Whether the user still has to choose. Afterwards only the name of the model is shown.</summary>
    [ObservableProperty] public partial bool ShowsModels { get; set; }
    public string ModelName => UseOwnModel ? Path.GetFileNameWithoutExtension(OwnModel) : Choice?.Name ?? "";

    /// <summary>Lets the user choose again. The model that is loaded makes room for that.</summary>
    [RelayCommand]
    private async Task ChangeModel()
    {
        if (IsThinking) return;
        if (!isGiven)
        {
            stopPreparing.Cancel();
            await preparing;
            if (closed) return;
            Release();
            (stopPreparing, preparing) = (new(), Task.CompletedTask);
        }
        ShowsModels = true;
    }

    partial void OnChoiceChanged(LanguageModel? value) => Remember();
    partial void OnUseOwnModelChanged(bool value) => Remember();
    partial void OnOwnModelChanged(string value) => Remember();
    private void Remember()
    {
        // A list that goes away takes its selection with it. That is not a choice.
        if (!remembers || !UseOwnModel && Choice is null) return;
        var choice = UseOwnModel ? AppSettings.OwnAssistantModel : Choice!.Id;
        if ((settings.AssistantChoice, settings.AssistantModel) == (choice, OwnModel)) return;
        (settings.AssistantChoice, settings.AssistantModel) = (choice, OwnModel);
        settings.Save();
    }

    public IReadOnlyList<LanguageModel> Models { get; init; } = LanguageModels.All;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(StartText), nameof(Hint), nameof(CanLoad), nameof(ModelName))] public partial LanguageModel? Choice { get; set; }
    [ObservableProperty][NotifyPropertyChangedFor(nameof(StartText), nameof(Hint), nameof(CanLoad), nameof(ModelName))] public partial bool UseOwnModel { get; set; }
    [ObservableProperty][NotifyPropertyChangedFor(nameof(CanLoad), nameof(ModelName))] public partial string OwnModel { get; set; }

    private bool NeedsDownload => !isGiven && !UseOwnModel && Choice is { } m && !ModelStore.Has(m);
    public string StartText => NeedsDownload ? $"Download {Choice!.Size / 1e9:0.0} GB and start" : "Start";
    public string Hint => UseOwnModel || Choice is null ? "A model file in GGUF format."
        : $"{Choice.Description} License: {Choice.License}.{(ModelStore.Memory < Choice.MemoryGigabytes ? $" It needs {Choice.MemoryGigabytes} GB of memory, and this computer has {ModelStore.Memory:0}. It may be very slow." : "")}{(NeedsDownload ? " It is downloaded once, from Hugging Face." : "")}";
    public bool CanLoad => isGiven || (UseOwnModel ? OwnModel.Length > 0 : Choice is not null);

    [RelayCommand] private async Task ChooseModel() { if ((await shell.PickFilesAsync("Choose a model", false, new FileKind("Language model", "*.gguf"))).FirstOrDefault() is { } path) (OwnModel, UseOwnModel) = (path, true); }

    /// <summary>Loads the model, and downloads it before that when it is not there.</summary>
    /// <returns>Whether it is ready. The user has seen why not.</returns>
    public async Task<bool> LoadAsync(Func<IProgress<BuildProgress>, CancellationToken, Task>? before = null)
    {
        ITextModel? loaded = null;
        var ready = await shell.RunAsync("Starting the assistant", async (progress, cancel) =>
        {
            if (before is not null) await before(progress, cancel);
            if (model is not null) return;
            if (!UseOwnModel) await ModelStore.DownloadAsync(Choice!, progress, cancel);
            loaded = await LocalModel.LoadAsync(UseOwnModel ? OwnModel : ModelStore.PathOf(Choice!), UseOwnModel ? "" : Choice!.Prefix, progress, cancel);
        });
        model ??= loaded;
        // Starting with what was suggested is a choice too.
        if (ready) { Remember(); ShowsModels = false; }
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(Hint));
        if (closed) { Release(); return false; }
        return ready;
    }
    public ITextModel Model => model ?? throw new InvalidOperationException("The model is not loaded.");

    [ObservableProperty] public partial bool IsThinking { get; set; }
    private CancellationTokenSource? thinking;

    /// <summary>Lets the model read ahead. The user reads and types for a while, and the model can use that time.</summary>
    public void Prepare(Func<CancellationToken, Task> prepare) 
    {
        var (earlier, stop) = (preparing, stopPreparing.Token);
        preparing = Task.Run(async () => { await earlier; try { await prepare(stop); } catch (Exception ex) when (IsExpected(ex)) { } });
    }

    /// <summary>Lets the model work.</summary>
    /// <returns>Its answer, or what went wrong.</returns>
    public async Task<(T? Answer, string Problem)> RunAsync<T>(Func<CancellationToken, Task<T>> work) where T : class
    {
        IsThinking = true;
        using var stop = thinking = new();
        try { await preparing.WaitAsync(stop.Token); return (await Task.Run(() => work(stop.Token)), ""); }
        catch (OperationCanceledException) { return (null, "Stopped. Nothing changed."); }
        catch (Exception ex) when (IsExpected(ex)) { return (null, $"The model stopped with an error. {ex.Message}"); }
        finally { thinking = null; IsThinking = false; if (closed) ReleaseWhenReady(); }
    }
    private static bool IsExpected(Exception ex) => ex is OperationCanceledException or LLama.Exceptions.RuntimeError or InvalidOperationException;
    [RelayCommand] public void Stop() => thinking?.Cancel();

    // The model takes gigabytes, so it must not stay in memory. While it works it cannot be freed.
    private bool closed;
    private CancellationTokenSource stopPreparing = new();
    private Task preparing = Task.CompletedTask;
    public bool IsClosed => closed;
    private void Release() { if (!isGiven) (model as IDisposable)?.Dispose(); model = null; }
    private void ReleaseWhenReady() => preparing.ContinueWith(_ => Release(), TaskScheduler.Default);
    public void Close() { closed = true; stopPreparing.Cancel(); if (thinking is { } t) t.Cancel(); else ReleaseWhenReady(); }
}
