using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Assistant;

namespace OpenPackager.App.ViewModels;

public enum ProposalState { None, Open, Applied, Declined, TakenBack }

/// <summary>Something said next to the pages. It can come with a change that waits for the user's yes.</summary>
public sealed partial class PackageMessage(string text, bool isOwn = false) : ObservableObject
{
    public string Text { get; } = text;
    public bool IsOwn { get; } = isOwn;
    public PackageEdit? Edit { get; init; }
    /// <summary>The page that shows more.</summary>
    public PageViewModel? Page { get; init; }
    /// <summary>The package right after the change.</summary>
    public string After { get; set; } = "";
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IsOpen), nameof(IsApplied), nameof(Outcome))] public partial ProposalState State { get; set; }
    public bool IsOpen => State == ProposalState.Open;
    public bool IsApplied => State == ProposalState.Applied;
    public string Outcome => State switch { ProposalState.Applied => "Done. Save to keep it.", ProposalState.Declined => "Not changed.", ProposalState.TakenBack => "Taken back.", _ => "" };
}

/// <summary>Answers questions about the open package, and changes it when the user agrees.</summary>
public sealed partial class PackageAssistantViewModel : ObservableObject
{
    private readonly WorkspaceViewModel workspace;
    private PackageAssistant? assistant;

    public PackageAssistantViewModel(WorkspaceViewModel workspace, ModelRunner runner)
    {
        (this.workspace, Runner) = (workspace, runner);
        runner.PropertyChanged += (_, _) =>
        {
            StartCommand.NotifyCanExecuteChanged(); SendCommand.NotifyCanExecuteChanged(); AskCommand.NotifyCanExecuteChanged();
            ApplyCommand.NotifyCanExecuteChanged(); TakeBackCommand.NotifyCanExecuteChanged(); ChangeModelCommand.NotifyCanExecuteChanged();
        };
    }

    public ModelRunner Runner { get; }
    public ObservableCollection<PackageMessage> Messages { get; } = [];
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IsStarting))] public partial bool IsTalking { get; set; }
    public bool IsStarting => !IsTalking;
    [ObservableProperty][NotifyCanExecuteChangedFor(nameof(SendCommand))] public partial string Input { get; set; } = "";
    /// <summary>Shows what can be asked, until the user has said something.</summary>
    [ObservableProperty] public partial bool ShowsExamples { get; set; } = true;
    public IReadOnlyList<string> Examples => workspace.Document.Kind == Core.DocumentKind.Msix
        ? ["What does this package install?", "Does it have a service?", "Which files are the largest?"]
        : ["What does this package install?", "How do I install it silently?", "Add a desktop shortcut", "Disable Uninstall in Installed apps"];

    /// <summary>Goes straight to the conversation when the model is known from before.</summary>
    public void Open()
    {
        if (IsTalking) return;
        Runner.TakeLastChoice();
        if (!Runner.ShowsModels && StartCommand.CanExecute(null)) StartCommand.Execute(null);
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChangeModel() { await Runner.ChangeModelCommand.ExecuteAsync(null); IsTalking = false; }

    private bool CanStart => Runner.CanLoad && !Runner.IsThinking;
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (!await Runner.LoadAsync()) return;
        assistant = new(Runner.Model);
        Prepare();
        IsTalking = true;
    }
    private void Prepare() { var facts = Facts(); Runner.Prepare(stop => assistant!.PrepareAsync(facts(), stop)); }

    /// <summary>Of a copy, because the user can go on editing while the model reads.</summary>
    private Func<PackageFacts> Facts()
    {
        workspace.Settle();
        var (project, kind, paths) = (Core.Services.ProjectSerializer.Clone(workspace.Model), workspace.Document.Kind, workspace.Paths);
        return () => new(project, kind, PackageFacts.ProgramsOf(project, paths));
    }

    private bool IsIdle => !Runner.IsThinking;
    private bool CanSend => IsIdle && Input.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanSend))] private Task Send() { var text = Input.Trim(); Input = ""; return Ask(text); }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task Ask(string text)
    {
        ShowsExamples = false;
        // A new wish takes the place of one that nobody agreed to.
        foreach (var open in Messages.Where(m => m.IsOpen)) open.State = ProposalState.Declined;
        Messages.Add(new(text, true));
        var facts = Facts();
        var (answer, problem) = await Runner.RunAsync(stop => assistant!.AskAsync(text, facts(), stop));
        if (Runner.IsClosed) return;
        Messages.Add(answer is null ? new(problem) : new(answer.Text) { Edit = answer.Edit, State = answer.Edit is null ? ProposalState.None : ProposalState.Open, Page = answer.Page.Length > 0 ? workspace.AllPages.FirstOrDefault(p => p.Key == answer.Page) : null });
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Apply(PackageMessage message)
    {
        // What the user typed before this is a step of its own.
        workspace.Settle();
        message.Edit!.Apply(workspace.Model);
        workspace.Settle();
        (message.After, message.State) = (workspace.State, ProposalState.Applied);
        Prepare();
    }

    [RelayCommand] private static void Decline(PackageMessage message) => message.State = ProposalState.Declined;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void TakeBack(PackageMessage message)
    {
        workspace.Settle();
        if (workspace.State != message.After) { workspace.Shell.Notify("There were other changes since then. Use Undo at the top to go back step by step."); return; }
        workspace.UndoCommand.Execute(null);
        message.State = ProposalState.TakenBack;
        Prepare();
    }

    // By its key, because undo makes new pages.
    [RelayCommand] private void Show(PackageMessage message) => workspace.NavigateTo(message.Page!.Key);
    [RelayCommand] private void Close() => workspace.ShowsAssistant = false;
}
