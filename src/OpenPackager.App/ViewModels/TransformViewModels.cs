using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.App.ViewModels;

/// <summary>A change of the transform, with the decision about it.</summary>
public sealed partial class ReviewRow(ReviewItem item, Action decided) : ObservableObject
{
    public ReviewItem Item => item;
    public string Title => item.Title;
    public string Reason => item.Reason;
    public ChangeKind Kind => item.Kind;
    public bool HasReason => Reason.Length > 0;
    public bool NeedsDecision => item.NeedsDecision;
    public bool CanChoose => item.CanKeep && item.Status != ReviewStatus.AlreadyThere;
    /// <summary>What it says when there is nothing to choose.</summary>
    public string Fixed => item.Status switch { ReviewStatus.AlreadyThere => "Already in the new version", ReviewStatus.Gone => "Left out", _ => "" };
    public bool IsOpen => NeedsDecision && item.Keep is null;
    public bool IsDecided => !IsOpen;

    public bool HasOld => item.Old is not null && item.Kind != ChangeKind.Added;
    public bool HasNew => item.New is not null && (item.NeedsDecision || item.New != item.Old);
    public string Old => item.Old ?? "";
    public string New => item.New ?? "";
    public string MineText => item.Kind == ChangeKind.Removed ? "Removed" : item.Mine ?? "";
    public bool HasMineText => !CanEditValue;
    public bool CanEditValue => item.CanEdit && item.Keep == true;
    public string Value
    {
        get => item.Edited ?? item.Mine ?? "";
        set { item.Edited = value == item.Mine ? null : value; OnPropertyChanged(); }
    }

    public string KeepText => (item.Status, item.Kind) switch { (ReviewStatus.Missing, _) => "Add it again", (_, ChangeKind.Removed) => "Remove it", (_, ChangeKind.Added) => "Use mine", _ => "Keep mine" };
    public string LeaveText => (item.Status, item.Kind) switch { (ReviewStatus.Missing, _) => "Leave it out", (_, ChangeKind.Removed) => "Leave it in", (ReviewStatus.Fits, ChangeKind.Added) => "Leave it out", _ => "Use the new one" };
    public IReadOnlyList<string> Choices => [KeepText, LeaveText];
    public string? Choice
    {
        get => item.Keep switch { true => KeepText, false => LeaveText, _ => null };
        set { if (value is null || value == Choice) return; Decide(value == KeepText); }
    }
    public void Decide(bool keep)
    {
        if (!CanChoose) return;
        item.Keep = keep;
        foreach (var name in new[] { nameof(Choice), nameof(IsOpen), nameof(IsDecided), nameof(CanEditValue), nameof(HasMineText), nameof(MineText) }) OnPropertyChanged(name);
        decided();
    }
}

/// <summary>A heading, a change or a piece of news in the list.</summary>
public sealed record ReviewLine(string? Heading, ReviewRow? Row, ReviewNews? News)
{
    public bool IsHeading => Heading is not null;
    public bool IsRow => Row is not null;
    public bool IsNews => News is not null;
}

/// <summary>Moves a transform to a new version of the MSI that it was made for.</summary>
public sealed partial class ReviewViewModel(MainWindowViewModel main) : ToolViewModel(main)
{
    private const string ToDecide = "To check", Everything = "All changes", NewThings = "New in this version";
    private TransformReview? review;
    private List<ReviewRow> rows = [];

    public override string Title => "Review a transform";
    public override string GuideKey => "review";
    public override string Description => "Take your transform to a new version of the MSI, and see what no longer fits.";
    public override void Closed() { review?.Dispose(); review = null; }

    [ObservableProperty] public partial string OldMsi { get; set; } = "";
    [ObservableProperty] public partial string Transform { get; set; } = "";
    [ObservableProperty] public partial string NewMsi { get; set; } = "";
    [ObservableProperty] public partial string Warning { get; set; } = "";
    public bool HasWarning => Warning.Length > 0;
    partial void OnWarningChanged(string value) => OnPropertyChanged(nameof(HasWarning));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsDone { get; set; }
    public bool IsWaiting => !IsDone;
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Views { get; set; } = [];
    [ObservableProperty] public partial string? View { get; set; }
    [ObservableProperty] public partial IReadOnlyList<ReviewLine> Lines { get; set; } = [];
    [ObservableProperty] public partial string EmptyText { get; set; } = "";
    public bool IsEmpty => IsDone && Lines.Count == 0;
    /// <summary>How many changes still need an answer.</summary>
    public int Open => rows.Count(r => r.IsOpen);
    public bool HasOpen => Open > 0;
    public bool HasDecisions => IsDone && rows.Any(r => r.NeedsDecision);
    public string OpenText => Open switch { 0 => "Everything is decided. Save the transform for the new version.", 1 => "1 change still needs a decision.", var n => $"{n} changes still need a decision." };

    partial void OnSearchChanged(string value) => Show();
    partial void OnViewChanged(string? value) => Show();
    partial void OnLinesChanged(IReadOnlyList<ReviewLine> value) => OnPropertyChanged(nameof(IsEmpty));

    [RelayCommand] private async Task ChooseOld() { if (await Pick("Choose the MSI that the transform was made for", FileKind.Msi) is { } path) { OldMsi = path; await ReviewAsync(); } }
    [RelayCommand] private async Task ChooseTransform() { if (await Pick("Choose the transform", FileKind.Mst) is { } path) { Transform = path; await ReviewAsync(); } }
    [RelayCommand] private async Task ChooseNew() { if (await Pick("Choose the new version of the MSI", FileKind.Msi) is { } path) { NewMsi = path; await ReviewAsync(); } }
    private async Task<string?> Pick(string title, FileKind kind) => (await Shell.PickFilesAsync(title, false, kind)).FirstOrDefault();

    public async Task ReviewAsync()
    {
        if (OldMsi.Length == 0 || Transform.Length == 0 || NewMsi.Length == 0) return;
        IsDone = false;
        Closed();
        var (before, transform, after) = (OldMsi, Transform, NewMsi);
        TransformReview? made = null;
        if (await Shell.RunAsync("Comparing", (progress, _) => Task.Run(() => made = TransformReview.Open(before, transform, after, progress)))) Show(made!);
    }

    /// <summary>Shows a review that has been made already.</summary>
    public void Show(TransformReview made)
    {
        review = made;
        rows = [.. made.Items.Where(i => !i.IsDetail).Select(i => new ReviewRow(i, Decided))];
        int Of(params ReviewStatus[] states) => rows.Count(r => states.Contains(r.Item.Status));
        var parts = new List<string> { Of(ReviewStatus.Fits, ReviewStatus.AlreadyThere) is var fit && fit == 1 ? "1 change fits" : $"{fit} changes fit" };
        if (Of(ReviewStatus.Conflict, ReviewStatus.Missing) is > 0 and var open) parts.Insert(0, open == 1 ? "1 needs a decision" : $"{open} need a decision");
        if (Of(ReviewStatus.Gone) is > 0 and var gone) parts.Add(gone == 1 ? "1 is left out" : $"{gone} are left out");
        Summary = $"Version {made.OldVersion} to {made.NewVersion}: {string.Join(", ", parts)}";
        Warning = made.IsOtherProduct ? "These look like two different products. Check that you chose the right files." : "";
        Views = made.News.Count > 0 ? [ToDecide, Everything, NewThings] : [ToDecide, Everything];
        IsDone = true;
        View = rows.Any(r => r.Item.Status is ReviewStatus.Conflict or ReviewStatus.Missing or ReviewStatus.Gone) ? ToDecide : Everything;
        Show();
        Decided();
    }

    private void Decided()
    {
        foreach (var name in new[] { nameof(Open), nameof(HasOpen), nameof(OpenText), nameof(HasDecisions) }) OnPropertyChanged(name);
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void Show()
    {
        if (review is null) return;
        bool Has(params string[] texts) => Search.Length == 0 || texts.Any(t => t.Contains(Search, StringComparison.OrdinalIgnoreCase));
        var lines = new List<ReviewLine>();
        if (View == NewThings)
            foreach (var section in review.News.Where(n => Has(n.Title, n.Detail)).GroupBy(n => n.Section)) { lines.Add(new($"{section.Key} ({section.Count()})", null, null)); lines.AddRange(section.Select(n => new ReviewLine(null, null, n))); }
        else
            foreach (var section in rows.Where(r => (View != ToDecide || r.NeedsDecision || r.Item.Status == ReviewStatus.Gone) && Has(r.Title, r.Old, r.New, r.Value)).GroupBy(r => r.Item.Section)) { lines.Add(new($"{section.Key} ({section.Count()})", null, null)); lines.AddRange(section.Select(r => new ReviewLine(null, r, null))); }
        EmptyText = Search.Length > 0 ? "Nothing matches the filter." : View == ToDecide ? "The new version did not touch anything that your transform changes." : "The transform changes nothing.";
        Lines = lines;
    }

    [RelayCommand] private void KeepAll() => DecideAll(true);
    [RelayCommand] private void UseNewForAll() => DecideAll(false);
    private void DecideAll(bool keep) { foreach (var row in rows.Where(r => r.IsOpen).ToList()) row.Decide(keep); }

    private bool CanSave => IsDone && !HasOpen;
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        var name = Path.GetFileNameWithoutExtension(Transform) + (string.Equals(Path.GetDirectoryName(Transform), Path.GetDirectoryName(NewMsi), StringComparison.OrdinalIgnoreCase) ? " " + review!.NewVersion : "");
        if (await Shell.PickSaveAsync("Save the transform for the new version", name, FileKind.Mst) is not { } path) return;
        ReviewResult? result = null;
        if (!await Shell.RunAsync("Saving", (progress, _) => Task.Run(() => result = review!.Save(path, progress)))) return;
        string[] texts = [ result!.Cabinets.Count > 0 ? $"The files that you added are in {string.Join(" and ", result.Cabinets)}. Keep that next to the MSI and the transform." : "", .. result.Notes];
        var text = string.Join("\n\n", texts.Where(t => t.Length > 0));
        if (await Shell.AskAsync($"{Path.GetFileName(path)} is ready", text.Length > 0 ? text : $"It belongs to {Path.GetFileName(NewMsi)}.", "Open it in the editor", "Close") == 0) await Main.OpenTransformAsync(NewMsi, path);
    }
}

/// <summary>A recorded choice that can be left out.</summary>
public sealed partial class RecordedRow(RecordedChange change) : ObservableObject
{
    public RecordedChange Change => change;
    [ObservableProperty] public partial bool IsIncluded { get; set; } = change.IsOwn && !change.IsSecret;
    public string Title => change.Label.Length > 0 ? change.Label : change.Name;
    public string Name => change.IsFeature ? "Feature" : change.Label.Length > 0 ? change.Name : "";
    public string Before => change.IsSecret && change.Before is { Length: > 0 } ? "••••••" : change.Before is { Length: > 0 } b ? b : "Nothing";
    public string After => change.IsSecret && change.After is { Length: > 0 } ? "••••••" : change.After is { Length: > 0 } a ? a : "Nothing";
    public string Note => change.IsSecret ? "A transform is not encrypted. Anyone who gets the file can read this." : !change.IsOwn ? "The setup worked this out by itself. It may only be right for this computer." : "";
    public bool HasNote => Note.Length > 0;
}

/// <summary>Makes a transform out of what somebody chooses in the windows of a setup.</summary>
public sealed partial class RecordViewModel(MainWindowViewModel main) : ToolViewModel(main)
{
    public override string Title => "Record a transform";
    public override string GuideKey => "record";
    public override string Description => "Go through the setup's own windows. What you choose becomes the default in a transform.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial string Package { get; set; } = "";
    /// <summary>A transform to build on, if any.</summary>
    [ObservableProperty] public partial string Transform { get; set; } = "";
    public bool HasTransform => Transform.Length > 0;
    partial void OnTransformChanged(string value) => OnPropertyChanged(nameof(HasTransform));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNothing), nameof(HasRows), nameof(StartText))]
    public partial bool IsDone { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNothing), nameof(HasRows))]
    public partial IReadOnlyList<RecordedRow> Rows { get; set; } = [];
    public bool HasRows => IsDone && Rows.Count > 0;
    public bool HasNothing => IsDone && Rows.Count == 0;
    public string StartText => IsDone ? "Record again" : "Show the windows";

    [RelayCommand]
    private async Task ChoosePackage()
    {
        if ((await Shell.PickFilesAsync("Choose the MSI", false, FileKind.Msi)).FirstOrDefault() is { } path) (Package, Transform, IsDone, Rows) = (path, "", false, []);
    }
    [RelayCommand] private async Task ChooseTransform() { if ((await Shell.PickFilesAsync("Choose the transform to build on", false, FileKind.Mst)).FirstOrDefault() is { } path) (Transform, IsDone, Rows) = (path, false, []); }
    [RelayCommand] private void ClearTransform() => (Transform, IsDone, Rows) = ("", false, []);

    private bool CanStart => Package.Length > 0;
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        var (package, transform) = (Package, Transform);
        Recording? recording = null;
        if (!await Shell.RunAsync("Recording", async (progress, cancel) =>
        {
            using var recorder = new TransformRecorder(package, transform.Length > 0 ? transform : null);
            recording = await recorder.RunAsync(progress, cancel);
        })) return;
        if (!recording!.Finished) { Shell.Notify("The setup was cancelled, so nothing was recorded."); return; }
        Show(recording);
    }

    public void Show(Recording recording) => (Rows, IsDone) = ([.. recording.Changes.Select(c => new RecordedRow(c))], true);

    [RelayCommand]
    private async Task Create()
    {
        var chosen = Rows.Where(r => r.IsIncluded).Select(r => r.Change).ToList();
        if (chosen.Count == 0) { Shell.Notify("Tick what should go into the transform."); return; }
        if (!await Main.CanLeaveAsync()) return;
        var (package, transform) = (Package, Transform);
        MsiDocument? document = null;
        if (!await Shell.RunAsync($"Opening {Path.GetFileName(package)}", (progress, _) => Task.Run(() => document = MsiDocument.OpenTransform(package, transform.Length > 0 ? transform : null, progress: progress)))) return;
        Main.Show(document!);
        TransformRecorder.Apply(Main.Workspace!.Model, chosen);
        Shell.Notify("Your choices are in the new transform. Check it, then save it.");
    }
}
