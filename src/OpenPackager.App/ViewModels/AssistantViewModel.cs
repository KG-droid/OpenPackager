using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Assistant;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

public sealed record ChatMessage(string Text, bool IsOwn);
public sealed record PlanLine(string What, string Value) { public bool IsOpen => Value.Length == 0; }

/// <summary>Makes a project from what the user says about a folder.</summary>
public sealed partial class AssistantViewModel : ToolViewModel
{
    private ITextModel? model;
    private AssistantSession? session;
    private CancellationTokenSource? thinking;
    private readonly bool isGiven;

    /// <param name="model">Tests bring their own.</param>
    public AssistantViewModel(MainWindowViewModel main, ITextModel? model = null) : base(main)
    {
        (this.model, isGiven) = (model, model is not null);
        OwnModel = main.Settings.AssistantModel;
        Choice = Models.FirstOrDefault(m => ModelStore.Has(m)) ?? Models.FirstOrDefault(m => m.MemoryGigabytes <= ModelStore.Memory) ?? Models.LastOrDefault();
        UseOwnModel = OwnModel.Length > 0;
    }

    public override string Title => "Packaging assistant";
    public override string GuideKey => "assistant";
    public override string Description => "Say what your program needs, and get a project to check. It runs on this computer. Your files and words stay here.";

    public IReadOnlyList<LanguageModel> Models { get; init; } = LanguageModels.All;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(StartText), nameof(ModelHint))][NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial LanguageModel? Choice { get; set; }
    [ObservableProperty][NotifyPropertyChangedFor(nameof(StartText), nameof(ModelHint))][NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial bool UseOwnModel { get; set; }
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial string OwnModel { get; set; }
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial string Folder { get; set; } = "";

    private bool NeedsDownload => !isGiven && !UseOwnModel && Choice is { } m && !ModelStore.Has(m);
    public string StartText => NeedsDownload ? $"Download {Choice!.Size / 1e9:0.0} GB and start" : "Start";
    public string ModelHint => UseOwnModel || Choice is null ? "A model file in GGUF format."
        : $"{Choice.Description} License: {Choice.License}.{(ModelStore.Memory < Choice.MemoryGigabytes ? $" It needs {Choice.MemoryGigabytes} GB of memory, and this computer has {ModelStore.Memory:0}. It may be very slow." : "")}{(NeedsDownload ? " It is downloaded once, from Hugging Face." : "")}";

    [ObservableProperty][NotifyPropertyChangedFor(nameof(IsStarting))] public partial bool IsTalking { get; set; }
    public bool IsStarting => !IsTalking;
    public ObservableCollection<ChatMessage> Messages { get; } = [];
    [ObservableProperty] public partial IReadOnlyList<PlanLine> Plan { get; set; } = [];
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(SendCommand))] public partial string Input { get; set; } = "";
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(CreateProjectCommand), nameof(UndoCommand), nameof(RestartCommand))] public partial bool IsThinking { get; set; }

    [RelayCommand] private async Task ChooseFolder() { if (await Shell.PickFolderAsync("Choose the folder with the program's files") is { } path) Folder = path; }
    [RelayCommand] private async Task ChooseModel() { if ((await Shell.PickFilesAsync("Choose a model", false, new FileKind("Language model", "*.gguf"))).FirstOrDefault() is { } path) (OwnModel, UseOwnModel) = (path, true); }

    private bool CanStart => Folder.Length > 0 && (isGiven || (UseOwnModel ? OwnModel.Length > 0 : Choice is not null));
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        FolderFacts? facts = null;
        if (!await Shell.RunAsync("Starting the assistant", async (progress, cancel) =>
        {
            if (!Directory.Exists(Folder)) throw new BuildException("This folder does not exist.");
            progress.Report(new("Reading the files"));
            facts = await Task.Run(() => FolderFacts.Read(Folder), cancel);
            if (facts.Files.Count == 0) throw new BuildException("This folder is empty.");
            if (model is not null) return;
            if (!UseOwnModel) await ModelStore.DownloadAsync(Choice!, progress, cancel);
            model = await LocalModel.LoadAsync(UseOwnModel ? OwnModel : ModelStore.PathOf(Choice!), UseOwnModel ? "" : Choice!.Prefix, progress, cancel);
        })) { OnPropertyChanged(nameof(StartText)); return; }
        if (!isGiven) { Main.Settings.AssistantModel = UseOwnModel ? OwnModel : ""; Main.Settings.Save(); }
        session = new(model!, facts!);
        Messages.Clear();
        Messages.Add(new(session.Begin(), false));
        IsTalking = true;
        // The user reads and types for a while, and the model can use that time.
        preparing = Task.Run(async () => { try { await session.PrepareAsync(stopPreparing.Token); } catch (OperationCanceledException) { } });
        ShowPlan();
    }

    private void ShowPlan()
    {
        Plan = [.. session!.Plan.Describe().Select(l => new PlanLine(l.What, l.Value))];
        CreateProjectCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
    }

    private bool CanSend => !IsThinking && Input.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        var text = Input.Trim();
        Input = "";
        Messages.Add(new(text, true));
        IsThinking = true;
        using var stop = thinking = new();
        try { await preparing; Messages.Add(new(await Task.Run(() => session!.SayAsync(text, null, stop.Token)), false)); }
        catch (OperationCanceledException) { Messages.Add(new("Stopped. Nothing changed.", false)); }
        catch (Exception ex) when (ex is LLama.Exceptions.RuntimeError or InvalidOperationException) { Messages.Add(new($"The model stopped with an error. {ex.Message}", false)); }
        finally { thinking = null; IsThinking = false; if (closed) Release(); }
        if (!closed) ShowPlan();
    }

    [RelayCommand] private void Stop() => thinking?.Cancel();

    private bool CanUndo => !IsThinking && session?.CanUndo == true;
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        session!.Undo();
        Messages.Add(new("I took back the last change.", false));
        ShowPlan();
    }

    private bool IsIdle => !IsThinking;
    [RelayCommand(CanExecute = nameof(IsIdle))] private void Restart() { session = null; IsTalking = false; }

    private bool CanCreate => !IsThinking && session?.IsReady == true;
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateProject()
    {
        if (await Shell.PickSaveAsync("Save the project", session!.Plan.Name + ProjectSerializer.Extension, FileKind.Project) is not { } path) return;
        var project = session.Plan.ToProject(session.Facts);
        ProjectPaths.Map(project, p => PathResolver.Relativize(Path.GetDirectoryName(path), p));
        ProjectSerializer.Save(project, path);
        await Main.OpenAsync(path);
    }

    // The model takes gigabytes, so it must not stay in memory. While it writes it cannot be freed.
    private bool closed;
    private readonly CancellationTokenSource stopPreparing = new();
    private Task preparing = Task.CompletedTask;
    private void Release() { if (!isGiven) (model as IDisposable)?.Dispose(); model = null; }
    public override void Closed() { closed = true; stopPreparing.Cancel(); if (thinking is { } t) t.Cancel(); else preparing.ContinueWith(_ => Release(), TaskScheduler.Default); }
}
