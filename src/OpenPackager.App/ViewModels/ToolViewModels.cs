using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels;

/// <summary>Something the app does apart from editing a package. It takes the place of the editor until it is closed.</summary>
public abstract partial class ToolViewModel(MainWindowViewModel main) : ObservableObject
{
    public MainWindowViewModel Main { get; } = main;
    protected IShell Shell => Main.Shell;
    public abstract string Title { get; }
    public abstract string Description { get; }
    /// <summary>The topic of the guide that explains this.</summary>
    public virtual string GuideKey => "";
    /// <summary>Called when the tool goes away.</summary>
    public virtual void Closed() { }
    /// <summary>Asks before something is lost.</summary>
    public virtual Task<bool> CanCloseAsync() => Task.FromResult(true);
}

/// <summary>Shows a tool and remembers what was open before it.</summary>
public sealed partial class ToolHost(MainWindowViewModel main, ToolViewModel tool, ObservableObject behind) : ObservableObject
{
    public ToolViewModel Tool { get; } = tool;
    public ObservableObject Behind { get; } = behind;
    public string BackText => Behind is WorkspaceViewModel w ? $"Back to {w.DisplayName}" : "Back";
    public GuideTopic? GuideTopic => Guide.Find(Tool.GuideKey);
    public bool HasGuide => GuideTopic is not null;
    [RelayCommand] private async Task Back() { if (await Tool.CanCloseAsync()) main.CloseTool(); }
}

/// <summary>A heading or a change in the list of differences.</summary>
public sealed record CompareRow(string? Heading, PackageChange? Change)
{
    public bool IsHeading => Heading is not null;
    /// <summary>A setting's name says it all; other changes list what differs.</summary>
    public IReadOnlyList<ChangeDetail> Details => Change is null ? [] : [.. Change.Details.Take(12).Select(d => d.Name == Change.Name ? d with { Name = "" } : d)];
    public string? More => Change?.Details.Count > 12 ? $"and {Change.Details.Count - 12} more" : null;
}

/// <summary>Shows what changed between two versions of a package.</summary>
public sealed partial class CompareViewModel(MainWindowViewModel main) : ToolViewModel(main)
{
    private IReadOnlyList<PackageChange> changes = [];

    public override string Title => "Compare packages";
    public override string GuideKey => "compare";
    public override string Description => "See what changed between two versions of an MSI, an MSIX or a project.";

    [ObservableProperty] public partial string Before { get; set; } = "";
    [ObservableProperty] public partial string After { get; set; } = "";
    [ObservableProperty] public partial string Summary { get; set; } = "";
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<CompareRow> Rows { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    public partial bool IsDone { get; set; }
    public bool HasChanges => IsDone && changes.Count > 0;

    partial void OnSearchChanged(string value) => Show();

    [RelayCommand] private async Task ChooseBefore() { if (await Pick("Choose the older version") is { } path) { Before = path; await CompareAsync(); } }
    [RelayCommand] private async Task ChooseAfter() { if (await Pick("Choose the newer version") is { } path) { After = path; await CompareAsync(); } }
    [RelayCommand] private async Task Swap() { (Before, After) = (After, Before); await CompareAsync(); }
    private async Task<string?> Pick(string title) => (await Shell.PickFilesAsync(title, false, new FileKind("Packages and projects", "*.msi", "*.msix", "*.appx", "*.opkg"))).FirstOrDefault();

    public async Task CompareAsync()
    {
        if (Before.Length == 0 || After.Length == 0) return;
        IsDone = false;
        var (before, after) = (Before, After);
        if (!await Shell.RunAsync("Comparing", (progress, _) => Task.Run(() =>
        {
            progress.Report(new($"Reading {Path.GetFileName(before)}"));
            using var a = PackageFile.Open(before);
            progress.Report(new($"Reading {Path.GetFileName(after)}"));
            using var b = PackageFile.Open(after);
            changes = PackageComparer.Compare(a, b);
        }))) return;
        int Of(ChangeKind kind) => changes.Count(c => c.Kind == kind);
        Summary = changes.Count == 0 ? "No differences found." : $"{Of(ChangeKind.Added)} added, {Of(ChangeKind.Removed)} removed, {Of(ChangeKind.Changed)} changed";
        Show();
        IsDone = true;
    }

    private void Show()
    {
        var rows = new List<CompareRow>();
        foreach (var section in changes.Where(c => Search.Length == 0 || c.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) || c.Details.Any(d => (d.Before + "\n" + d.After).Contains(Search, StringComparison.OrdinalIgnoreCase))).GroupBy(c => c.SectionTitle))
        {
            rows.Add(new($"{section.Key} ({section.Count()})", null));
            rows.AddRange(section.Select(c => new CompareRow(null, c)));
        }
        Rows = rows;
    }

    [RelayCommand]
    private async Task SaveReport()
    {
        if (await Shell.PickSaveAsync("Save the list", "Changes", new("Text file", "*.txt")) is not { } path) return;
        try { await File.WriteAllTextAsync(path, PackageComparer.ToText(changes, Before, After)); Shell.Notify($"Saved {Path.GetFileName(path)}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Shell.AskAsync("The list could not be saved", ex.Message, "OK"); }
    }
}
