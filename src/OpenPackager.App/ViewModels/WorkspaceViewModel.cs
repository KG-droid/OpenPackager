using System.Diagnostics;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Core.Signing;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels;

/// <summary>An open document: its pages, undo history, validation and saving.</summary>
public sealed partial class WorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherTimer settle;
    private ChangeTracker tracker = null!;
    private readonly Stack<string> undo = new(), redo = new();
    private string snapshot = "";
    /// <summary>The package as it was after the last step.</summary>
    public string State => snapshot;
    private int validation;

    public WorkspaceViewModel(PackageDocument document, IShell shell)
    {
        Document = document;
        Shell = shell;
        settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        settle.Tick += Errors.Tick(Settle);
        Filter = document.Kind switch { DocumentKind.Msi or DocumentKind.Transform => PackageFormats.Msi, DocumentKind.Msix => PackageFormats.Msix, _ => PackageFormats.Both };
        origin = Recovery.Describe(document);
        mirrorHistory = MirrorHistory.Load(IsProject ? document.FilePath : null);
        Attach("general");
        _ = CheckMirrorsAsync(true);
    }

    // ---- Mirrored directories --------------------------------------------------------------------------------------------------

    private readonly MirrorHistory mirrorHistory;
    private readonly SemaphoreSlim mirrorGate = new(1);
    /// <summary>What changed in mirrored directories since the user last saw it.</summary>
    [ObservableProperty] public partial IReadOnlyList<MirrorReport> MirrorChanges { get; set; } = [];

    /// <param name="tell">Whether to point the user to it.</param>
    public async Task CheckMirrorsAsync(bool tell = false)
    {
        if (!IsProject) return;
        // Copies, because the search runs next to the user's edits.
        var (paths, mirrors) = (Paths, Model.FolderSources.Select(ProjectSerializer.CloneItem).ToList());
        await mirrorGate.WaitAsync();
        try { MirrorChanges = await Task.Run(() => mirrorHistory.Check(mirrors, paths)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        finally { mirrorGate.Release(); }
        if (tell && MirrorChanges.Count > 0) Shell.Notify($"{string.Join(". ", MirrorChanges.Take(3).Select(r => r.Summary))}. The Files page has the list.");
    }

    [RelayCommand]
    public void AcceptMirrors()
    {
        mirrorHistory.Accept(MirrorChanges);
        MirrorChanges = [];
    }

    // ---- Automatic recovery copies --------------------------------------------------------------------------------------------

    private readonly RecoveryWriter recovery = new();
    private RecoveryState origin;
    private readonly List<DirectEdit> directEdits = [];
    private DateTime lastCopy;
    private TimeSpan betweenCopies = TimeSpan.FromSeconds(2);
    private bool warned;

    /// <summary>Remembers an edit made outside the model so it can be repeated after a crash.</summary>
    public void RecordDirectEdit(DirectEdit edit) => directEdits.Add(edit);

    /// <summary>Continues with the edits of a restored session, which are still unsaved.</summary>
    public void AdoptRecovered(RecoveryState state)
    {
        (origin, IsDirty) = (state, true);
        directEdits.AddRange(state.Edits);
        WriteRecoveryCopy();
    }

    /// <param name="model">The package as text, when it is at hand.</param>
    private void WriteRecoveryCopy(string? model = null)
    {
        if (!IsDirty) return;
        var clock = Stopwatch.StartNew();
        model ??= ProjectSerializer.Serialize(Model);
        lastCopy = DateTime.UtcNow;
        // A very large package is copied less often, so that typing stays smooth.
        betweenCopies = TimeSpan.FromSeconds(Math.Max(2, clock.Elapsed.TotalSeconds * 40));
        RecoveryWritten = recovery.Write(new()
        {
            Kind = origin.Kind, Name = DisplayName, FilePath = Document.FilePath, BasePath = origin.BasePath, BaseSize = origin.BaseSize, BaseModified = origin.BaseModified, InitialTransform = origin.InitialTransform,
            Edits = [.. directEdits], Model = model, SavedAt = DateTime.UtcNow
        }, error => Dispatcher.UIThread.Post(() => { if (!warned) Shell.Notify("The automatic recovery copy could not be written. " + error); warned = true; }));
    }
    public Task RecoveryWritten { get; private set; } = Task.CompletedTask;

    /// <summary>Closes without asking but keeps the unsaved work for the next launch.</summary>
    public void KeepForNextLaunch() { if (IsDirty) { WriteRecoveryCopy(); recovery.Keep(); } }

    public PackageDocument Document { get; }
    public IShell Shell { get; }
    public PackageProject Model => Document.Model;
    public PathResolver Paths => new(Document.BaseFolder);
    /// <summary>The property that is set when an older version is found.</summary>
    public string UpgradeProperty => Document is MsiDocument msi ? msi.UpgradeProperty : "OLDPRODUCTFOUND";
    public bool IsProject => Document.Kind == DocumentKind.Project;
    /// <summary>Projects can show either format; an opened package only has one.</summary>
    public bool CanFilter => IsProject;

    public string DisplayName => Document.FilePath is { } path ? Path.GetFileName(path) : Document.Kind == DocumentKind.Transform ? "New transform" : Model.Product.Name;
    /// <summary>The name with an asterisk while there are unsaved changes.</summary>
    public string DisplayTitle => IsDirty ? DisplayName + "*" : DisplayName;
    public string KindText => Document.Kind switch
    {
        DocumentKind.Project => "Project", DocumentKind.Msi => "Editing an MSI directly", DocumentKind.Msix => "Editing an MSIX directly",
        _ => $"Transform for {Path.GetFileName(((MsiDocument)Document).BasePath)}"
    };
    public string SaveLabel => Document.Kind switch { DocumentKind.Project => "Save", DocumentKind.Transform => "Save transform", _ => "Save package" };

    // ---- Pages ---------------------------------------------------------------------------------------------------------

    private List<PageViewModel> pages = [];
    [ObservableProperty] public partial IReadOnlyList<PageGroup> Groups { get; set; } = [];
    /// <summary>Whether the guide is open next to the page.</summary>
    [ObservableProperty] public partial bool ShowsGuide { get; set; }
    [RelayCommand] private void ToggleGuide() { ShowsGuide = !ShowsGuide; if (ShowsGuide) ShowsAssistant = false; }
    /// <summary>Whether the assistant is open next to the page. It shares the place with the guide.</summary>
    [ObservableProperty] public partial bool ShowsAssistant { get; set; }
    partial void OnShowsAssistantChanged(bool value) { if (value) Assistant?.Runner.TakeLastChoice(); }
    [RelayCommand] private void ToggleAssistant() { ShowsAssistant = !ShowsAssistant; if (ShowsAssistant) ShowsGuide = false; }
    [ObservableProperty] public partial PackageAssistantViewModel? Assistant { get; set; }
    public GuideTopic? GuideTopic => Guide.Find(CurrentPage?.Key);
    /// <summary>Asks for the whole guide, starting at a topic.</summary>
    public event Action? CompanyRequested;
    /// <summary>Asks the main window for the company's logo and colour.</summary>
    public void ShowCompany() => CompanyRequested?.Invoke();
    public event Action<GuideTopic>? GuideRequested;
    [RelayCommand] private void OpenGuide() => GuideRequested?.Invoke(GuideTopic ?? Guide.Topics[0]);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuideTopic))]
    public partial PageViewModel? CurrentPage { get; set; }
    [ObservableProperty] public partial PackageFormats Filter { get; set; }
    public PackageFormats[] FilterChoices { get; } = [PackageFormats.Both, PackageFormats.Msi, PackageFormats.Msix];
    public bool ShowMsi => Filter.HasFlag(PackageFormats.Msi);
    public bool ShowMsix => Filter.HasFlag(PackageFormats.Msix);

    partial void OnFilterChanged(PackageFormats value)
    {
        OnPropertyChanged(nameof(ShowMsi));
        OnPropertyChanged(nameof(ShowMsix));
        Page<FilesPage>()?.ShowPermissions();
        OnPropertyChanged(nameof(HasFeatures));
        ShowPages();
    }

    partial void OnCurrentPageChanged(PageViewModel? oldValue, PageViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsCurrent = false;
        if (newValue is null) return;
        newValue.IsCurrent = true;
        newValue.Activated();
    }

    [RelayCommand(AllowConcurrentExecutions = true)] private Task Navigate(PageViewModel page) => page == CurrentPage ? Task.CompletedTask : WhileBusy($"Opening {page.Title}", () => CurrentPage = page);

    /// <summary>What the page is busy with, or nothing.</summary>
    [ObservableProperty] public partial string Busy { get; set; } = "";

    /// <summary>In a small package everything is there at once.</summary>
    private bool IsLarge => Model.Files.Count + Model.Registry.Count > 2000;
    private Task WhileBusy(string text, Action work)
    {
        if (IsLarge) return BusyCard.RunAsync(t => Busy = t, text, work);
        work();
        return Task.CompletedTask;
    }

    /// <summary>What a page is called.</summary>
    public string TitleOf(string key) => pages.FirstOrDefault(p => p.Key == key)?.Title ?? key;

    public void NavigateTo(string key, string? itemId = null)
    {
        if (pages.FirstOrDefault(p => p.Key == key) is not { } page) return;
        if ((page.Formats & Filter) == 0) Filter = PackageFormats.Both;
        CurrentPage = page;
        if (itemId is not null) page.Reveal(itemId);
    }

    /// <summary>Contents of an opened MSI that belong to a page but that it cannot show.</summary>
    public IReadOnlyList<RelatedContent> Related => related ??= Document is MsiDocument msi ? RelatedContent.Find(msi.Database, Model) : [];
    private IReadOnlyList<RelatedContent>? related;

    [RelayCommand]
    private void OpenRelated(RelatedContent item)
    {
        if (item.Table is { } table) Page<TablesPage>()!.Show(table);
        NavigateTo(item.Table is null ? "actions" : "tables", item.ActionId);
    }

    public T? Page<T>() where T : PageViewModel => pages.OfType<T>().FirstOrDefault();
    public IReadOnlyList<PageViewModel> AllPages => pages;

    /// <summary>Builds pages for the current model. Also used after undo and reload, which replace the model.</summary>
    /// <param name="state">The model as text, when it is at hand.</param>
    private void Attach(string page, string? state = null)
    {
        tracker?.Dispose();
        tracker = new ChangeTracker(Model);
        tracker.Changed += OnModelChanged;
        snapshot = state ?? ProjectSerializer.Serialize(Model);
        RefreshChoices();
        var (files, registry) = (Page<FilesPage>(), Page<RegistryPage>());
        pages =
        [
            new GeneralPage(this), new LogoPage(this), new FeaturesPage(this), new FilesPage(this), new LinksPage(this), new FontsPage(this), new RegistryPage(this), new ShortcutsPage(this), new AssociationsPage(this),
            new ServicesPage(this), new EnvironmentPage(this), new TasksPage(this), new CertificatesPage(this), new DriversPage(this), new FirewallPage(this), new BrowserExtensionsPage(this), new ComLibrariesPage(this), new AccountsPage(this), new PermissionsPage(this),
            new RequirementsPage(this), new ClosingPage(this), new UserWarningPage(this), new PropertiesPage(this), new ActionsPage(this), .. IsProject ? [new PrerequisitesPage(this), new SetupUiPage(this), new LanguagesPage(this)] : Array.Empty<PageViewModel>(), new TablesPage(this), new ApplicationsPage(this), new FixupsPage(this), new CapabilitiesPage(this), new ManifestPage(this),
            new SigningPage(this), new BuildPage(this), new DistributePage(this)
        ];
        if (files is not null) Page<FilesPage>()!.OpenLike(files);
        if (registry is not null) Page<RegistryPage>()!.OpenLike(registry);
        ShowPages(page);
        Validate();
        foreach (var name in (string[])[nameof(Model), nameof(DisplayName), nameof(DisplayTitle), nameof(KindText)]) OnPropertyChanged(name);
    }

    private void ShowPages(string? key = null)
    {
        key ??= CurrentPage?.Key;
        var visible = pages.Where(p => (p.Formats & Filter) != 0).ToList();
        Groups = [.. visible.GroupBy(p => p.Group).Select(g => new PageGroup(g.Key, [.. g]))];
        CurrentPage = visible.FirstOrDefault(p => p.Key == key) ?? visible.FirstOrDefault();
    }

    // ---- Choices shared by several pages -----------------------------------------------------------------------------------

    [ObservableProperty] public partial IReadOnlyList<Choice> FileChoices { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Choice> ProgramChoices { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Choice> FolderChoices { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<Choice> FeatureChoices { get; set; } = [];

    /// <summary>With a single feature there is nothing to choose, so editors hide the feature box.</summary>
    public bool HasFeatures => ShowMsi && Model.Features.Count > 1;

    public void RefreshChoices()
    {
        var paths = new FolderPaths(Model);
        var shown = Model.Files.Select(f => f.DirectoryId).Distinct().ToDictionary(id => id, paths.Show);
        var files = Model.Files.Select(f => new Choice(f.Id, f.Name, shown[f.DirectoryId])).ToList();
        foreach (var source in Model.FolderSources)
            files.AddRange(ProjectResolver.EnumerateFiles(source, Paths.Resolve(source.SourceFolder)).Take(5000).Select(p => new Choice(ProjectResolver.FolderFileId(source, p), p.Replace('/', '\\'), Model.GetDisplayPath(source.DirectoryId))));
        var programs = files.Where(f => f.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        Update(files, FileChoices, v => FileChoices = v);
        Update(programs, ProgramChoices, v => ProgramChoices = v);
        Update([new Choice("", "None"), .. Model.Directories.Where(d => d.Id != DirectoryExtensions.Root).Select(d => new Choice(d.Id, paths.Show(d.Id))).OrderBy(d => d.Name)], FolderChoices, v => FolderChoices = v);
        Update([new Choice("", $"Default ({FeatureName(Model.Features.FirstOrDefault())})"), .. Model.Features.Select(f => new Choice(f.Id, FeatureName(f)))], FeatureChoices, v => FeatureChoices = v);
        OnPropertyChanged(nameof(HasFeatures));
        static string FeatureName(FeatureItem? f) => f is null ? "Main" : f.Title.Length > 0 ? f.Title : f.Id;
        static void Update(IReadOnlyList<Choice> value, IReadOnlyList<Choice> current, Action<IReadOnlyList<Choice>> set) { if (!value.SequenceEqual(current)) set(value); }
    }

    // ---- Changes, undo and validation ----------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    public partial bool IsDirty { get; set; }
    public ObservableCollection<Diagnostic> Problems { get; } = [];
    [ObservableProperty] public partial int ErrorCount { get; set; }
    [ObservableProperty] public partial int WarningCount { get; set; }
    public string StatusText => (ErrorCount, WarningCount) switch
    {
        (0, 0) => "No problems found", (0, var w) => $"{w} warning{(w == 1 ? "" : "s")}", (var e, 0) => $"{e} problem{(e == 1 ? "" : "s")} to fix",
        var (e, w) => $"{e} problem{(e == 1 ? "" : "s")} to fix, {w} warning{(w == 1 ? "" : "s")}"
    };
    public bool HasErrors => ErrorCount > 0;

    private void OnModelChanged()
    {
        IsDirty = true;
        settle.Stop();
        settle.Start();
        CurrentPage?.Touched();
        // The timer restarts with every key press, so long stretches of typing are copied along the way.
        if (DateTime.UtcNow - lastCopy > betweenCopies) WriteRecoveryCopy();
    }

    /// <summary>Marks the document as changed by something outside the model, such as a raw table edit.</summary>
    public void MarkDirty() { IsDirty = true; WriteRecoveryCopy(); }

    /// <summary>Runs once typing pauses: records an undo step and validates.</summary>
    public void Settle()
    {
        settle.Stop();
        var current = ProjectSerializer.Serialize(Model);
        if (current != snapshot)
        {
            undo.Push(snapshot);
            redo.Clear();
            snapshot = current;
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
        }
        WriteRecoveryCopy(snapshot);
        RefreshChoices();
        foreach (var page in pages) page.ProjectChanged();
        OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(DisplayTitle));
        Validate();
    }

    private bool CanUndo() => undo.Count > 0 || settle.IsEnabled;
    private bool CanRedo() => redo.Count > 0;
    [RelayCommand(CanExecute = nameof(CanUndo))] private Task Undo() => WhileBusy("Undoing", () => { if (settle.IsEnabled) Settle(); Restore(undo, redo); });
    [RelayCommand(CanExecute = nameof(CanRedo))] private Task Redo() => WhileBusy("Redoing", () => { if (settle.IsEnabled) Settle(); Restore(redo, undo); });

    private void Restore(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        to.Push(snapshot);
        var password = Model.Signing.PfxPassword;
        var state = from.Pop();
        Document.Model = ProjectSerializer.Deserialize(state);
        Model.Signing.PfxPassword = password;
        Attach(CurrentPage?.Key ?? "general", state);
        IsDirty = true;
        WriteRecoveryCopy(snapshot);
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Call after the document replaced its model, for example after saving a package.</summary>
    public void ModelReplaced(bool clearHistory = true)
    {
        settle.Stop();
        if (clearHistory) { undo.Clear(); redo.Clear(); UndoCommand.NotifyCanExecuteChanged(); RedoCommand.NotifyCanExecuteChanged(); }
        Attach(CurrentPage?.Key ?? "general");
    }

    private async void Validate()
    {
        // Work on a copy so typing is never blocked and the model is never read from two threads.
        var (run, paths, state, password, formats) = (++validation, Paths, snapshot, Model.Signing.PfxPassword, IsProject ? Model.Formats : Document.SupportedFormats);
        IReadOnlyList<Diagnostic> result;
        HashSet<string> imported = [];
        try
        {
            (result, imported) = await Task.Run(() =>
            {
                var copy = ProjectSerializer.Deserialize(state);
                copy.Signing.PfxPassword = password;
                return (ProjectValidator.Validate(copy, paths, formats), copy.AllCollections().SelectMany(c => c.Cast<PackageItem>()).DistinctBy(i => i.Id).Where(i => i.IsImported).Select(i => i.Id).ToHashSet());
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { result = [new(Severity.Error, ex.Message)]; }
        if (run != validation) return;
        if (!IsProject) result = [.. result.Where(d => !Imported(d))];
        Problems.Clear();
        foreach (var d in result.OrderByDescending(d => d.Severity)) Problems.Add(d);
        ErrorCount = result.Count(d => d.Severity == Severity.Error);
        WarningCount = result.Count(d => d.Severity == Severity.Warning);
        foreach (var page in pages) page.HasError = result.Any(d => d.Severity == Severity.Error && d.Section == page.Key);
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasErrors));

        // The package's own quirks were accepted by whoever made it; only point out what the user added.
        bool Imported(Diagnostic d) => d.ItemId is null ? d.Section is not ("signing" or "general") : imported.Contains(d.ItemId);
    }

    [RelayCommand] private Task ShowProblems() => WhileBusy("Opening Build", () => NavigateTo("build"));
    [RelayCommand] private void ShowBuild() => NavigateTo("build");
    /// <summary>Goes to the box that can fix the problem.</summary>
    [RelayCommand]
    public void OpenProblem(Diagnostic problem)
    {
        if (problem.Section.Length == 0) return;
        // The box may be among those that the filter hides.
        if (CanFilter && problem.Formats != PackageFormats.Both && !Filter.HasFlag(problem.Formats)) Filter = PackageFormats.Both;
        NavigateTo(problem.Section, problem.ItemId);
        if (problem.Field.Length > 0) FieldRequested?.Invoke(problem.Field);
    }
    /// <summary>Asks the view to put the cursor into the box with this label.</summary>
    public event Action<string>? FieldRequested;
    /// <summary>Puts the cursor into the box with this label.</summary>
    public void RequestField(string label) => FieldRequested?.Invoke(label);

    // ---- Saving --------------------------------------------------------------------------------------------------------------

    [RelayCommand] private Task<bool> Save() => SaveCoreAsync(false);
    [RelayCommand] private Task<bool> SaveAs() => SaveCoreAsync(true);
    [RelayCommand]
    private async Task SaveAsTemplate()
    {
        if (await Shell.PromptAsync("Save as template", "Name", Model.Product.Name, "Save") is not { } name || name.Trim().Length == 0) return;
        Settle();
        var path = Path.Combine(ProjectTemplates.Folder, Names.FileSystemSafe(name.Trim()) + ProjectSerializer.Extension);
        if (File.Exists(path) && await Shell.AskAsync($"Replace the template {name.Trim()}?", "There is one with this name already.", "Replace", "Cancel") != 0) return;
        ProjectTemplates.Save(Model, Document.BaseFolder, name.Trim());
        Shell.Notify("Saved. Choose it when you create a new project.");
    }

    public async Task<bool> SaveCoreAsync(bool chooseName)
    {
        if (settle.IsEnabled) Settle();
        var path = Document.FilePath;
        if (chooseName || path is null)
        {
            var kind = Document.Kind switch { DocumentKind.Project => FileKind.Project, DocumentKind.Msi => FileKind.Msi, DocumentKind.Msix => FileKind.Msix, _ => FileKind.Mst };
            path = await Shell.PickSaveAsync(SaveLabel, Names.FileSystemSafe(Path.GetFileNameWithoutExtension(path ?? Model.Product.Name)), kind);
            if (path is null) return false;
        }
        if (Document.Kind == DocumentKind.Project)
        {
            var from = Document.BaseFolder;
            if (Document.FilePath is null || !string.Equals(from, Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)) Rebase(from, Path.GetDirectoryName(path)!);
            try { Document.Save(path); mirrorHistory.MoveTo(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Shell.AskAsync("The project could not be saved", ex.Message, "OK"); return false; }
            if (settle.IsEnabled) Settle();
        }
        else
        {
            var signing = Model.Signing;
            if (signing.PfxPath.Length > 0) signing.PfxPath = Paths.Resolve(signing.PfxPath);
            if (!await Shell.RunAsync("Saving", (progress, cancel) => Task.Run(() => Document.Save(path, progress, cancel), cancel))) return false;
            var signed = false;
            if (Document.Kind != DocumentKind.Transform)
            {
                // The package says nothing about how to sign it, so the choice made here outlives the reload.
                (Model.Signing.Source, Model.Signing.PfxPath, Model.Signing.PfxPassword, Model.Signing.Thumbprint, Model.Signing.TimestampUrl) = (signing.Source, signing.PfxPath, signing.PfxPassword, signing.Thumbprint, signing.TimestampUrl);
                ModelReplaced();
                var (name, publisher) = (Model.Product.Name, Model.Msix.Publisher);
                signed = signing.Source != SigningSource.None && await Shell.RunAsync("Signing", (progress, cancel) => PackageSigner.SignAsync(path, signing, name, Paths, progress, cancel, publisher));
            }
            Shell.Notify($"Saved {(signed ? "and signed " : "")}{Path.GetFileName(path)}" + (Document.Kind == DocumentKind.Msix && !signed ? ". Sign it before installing." : ""));
        }
        IsDirty = false;
        recovery.Clear();
        // A saved package is reopened and becomes the new starting point. A transform still builds on the original MSI.
        if (Document.Kind != DocumentKind.Transform) { origin = Recovery.Describe(Document); directEdits.Clear(); }
        OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(KindText));
        Saved?.Invoke(path);
        return true;
    }
    public event Action<string>? Saved;
    /// <summary>Asks to test a package, with a transform when that is not empty.</summary>
    public event Action<string, string>? TestRequested;
    public void RequestTest(string package, string transform = "") => TestRequested?.Invoke(package, transform);
    public event Action? CompareRequested;
    public void RequestCompare() => CompareRequested?.Invoke();
    /// <summary>Asks to take the open transform to a new version of its package.</summary>
    public event Action? ReviewRequested;
    public void RequestReview() => ReviewRequested?.Invoke();
    /// <summary>Asks the main window to open another file.</summary>
    public event Action<string>? OpenRequested;
    public void RequestOpen(string path) => OpenRequested?.Invoke(path);

    /// <summary>Keeps relative source paths working when the project file moves to another folder.</summary>
    private void Rebase(string from, string to) => ProjectPaths.Map(Model, path => PathResolver.Relativize(to, Path.GetFullPath(Path.Combine(from, path))));

    /// <summary>Stores a chosen file as a path relative to the project when possible.</summary>
    public string Relative(string path) => PathResolver.Relativize(Document.FilePath is null ? null : Document.BaseFolder, path);

    public async Task<string?> PickFileAsync(string title, params FileKind[] kinds) => (await Shell.PickFilesAsync(title, false, kinds)).FirstOrDefault() is { } path ? Relative(path) : null;

    public void Dispose()
    {
        settle.Stop();
        Assistant?.Runner.Close();
        recovery.Dispose();
        tracker.Dispose();
        Document.Dispose();
    }
}
