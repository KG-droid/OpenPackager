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
    private AssistantSession? session;

    /// <param name="model">Tests bring their own.</param>
    public AssistantViewModel(MainWindowViewModel main, ITextModel? model = null) : base(main)
    {
        Runner = new(main.Settings, main.Shell, model);
        Runner.PropertyChanged += (_, e) =>
        {
            StartCommand.NotifyCanExecuteChanged();
            if (e.PropertyName != nameof(ModelRunner.IsThinking)) return;
            foreach (var command in (IRelayCommand[])[SendCommand, CreateProjectCommand, UndoCommand, RestartCommand]) command.NotifyCanExecuteChanged();
        };
    }

    public override string Title => "Packaging assistant";
    public override string GuideKey => "assistant";
    public override string Description => "Say what your program needs, and get a project to check. It runs on this computer. Your files and words stay here.";

    public ModelRunner Runner { get; init; }
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(StartCommand))] public partial string Folder { get; set; } = "";

    [ObservableProperty][NotifyPropertyChangedFor(nameof(IsStarting))] public partial bool IsTalking { get; set; }
    public bool IsStarting => !IsTalking;
    public ObservableCollection<ChatMessage> Messages { get; } = [];
    [ObservableProperty] public partial IReadOnlyList<PlanLine> Plan { get; set; } = [];
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(SendCommand))] public partial string Input { get; set; } = "";

    [RelayCommand] private async Task ChooseFolder() { if (await Shell.PickFolderAsync("Choose the folder with the program's files") is { } path) Folder = path; }

    private bool CanStart => Folder.Length > 0 && Runner.CanLoad;
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        FolderFacts? facts = null;
        if (!await Runner.LoadAsync(async (progress, cancel) =>
        {
            if (!Directory.Exists(Folder)) throw new BuildException("This folder does not exist.");
            progress.Report(new("Reading the files"));
            facts = await Task.Run(() => FolderFacts.Read(Folder), cancel);
            if (facts.Files.Count == 0) throw new BuildException("This folder is empty.");
        })) return;
        session = new(Runner.Model, facts!);
        Messages.Clear();
        Messages.Add(new(session.Begin(), false));
        IsTalking = true;
        Runner.Prepare(session.PrepareAsync);
        ShowPlan();
    }

    private void ShowPlan()
    {
        Plan = [.. session!.Plan.Describe().Select(l => new PlanLine(l.What, l.Value))];
        CreateProjectCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
    }

    private bool CanSend => !Runner.IsThinking && Input.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task Send()
    {
        var text = Input.Trim();
        Input = "";
        Messages.Add(new(text, true));
        var (answer, problem) = await Runner.RunAsync(stop => session!.SayAsync(text, null, stop));
        Messages.Add(new(answer ?? problem, false));
        if (!Runner.IsClosed) ShowPlan();
    }

    private bool CanUndo => !Runner.IsThinking && session?.CanUndo == true;
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        session!.Undo();
        Messages.Add(new("I took back the last change.", false));
        ShowPlan();
    }

    private bool IsIdle => !Runner.IsThinking;
    [RelayCommand(CanExecute = nameof(IsIdle))] private void Restart() { session = null; IsTalking = false; }

    private bool CanCreate => !Runner.IsThinking && session?.IsReady == true;
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateProject()
    {
        if (await Shell.PickSaveAsync("Save the project", session!.Plan.Name + ProjectSerializer.Extension, FileKind.Project) is not { } path) return;
        var project = session.Plan.ToProject(session.Facts);
        ProjectPaths.Map(project, p => PathResolver.Relativize(Path.GetDirectoryName(path), p));
        ProjectSerializer.Save(project, path);
        await Main.OpenAsync(path);
    }

    public override void Closed() => Runner.Close();
}
