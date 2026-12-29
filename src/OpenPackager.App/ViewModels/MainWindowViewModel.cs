using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.App.ViewModels.Pages;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public MainWindowViewModel(IShell shell, AppSettings settings)
    {
        Shell = shell;
        Settings = settings;
        Home = new HomeViewModel(this);
        Current = Home;
    }

    public IShell Shell { get; }
    public AppSettings Settings { get; }
    public HomeViewModel Home { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Workspace), nameof(HasWorkspace), nameof(CanGoHome), nameof(WindowTitle))]
    public partial ObservableObject Current { get; set; }
    public WorkspaceViewModel? Workspace => Current as WorkspaceViewModel ?? (Current as ToolHost)?.Behind as WorkspaceViewModel;
    /// <summary>Whether the editor is on screen. With a tool in front of it, it is open but hidden.</summary>
    public bool HasWorkspace => Current is WorkspaceViewModel;
    public bool CanGoHome => Current != Home;
    public T ShowTool<T>(T tool) where T : ToolViewModel
    {
        if (Current is ToolHost open) { open.Tool.Closed(); Current = open.Behind; }
        Current = new ToolHost(this, tool, Current);
        return tool;
    }
    public void CloseTool() { if (Current is ToolHost open) { open.Tool.Closed(); Current = open.Behind; } }
    /// <summary>Opens the log viewer, with a file when one is given.</summary>
    public async Task ShowLogAsync(string? path = null)
    {
        var tool = ShowTool(new LogViewModel(this));
        if (path is not null) await tool.LoadAsync(path); else await tool.OpenCommand.ExecuteAsync(null);
    }
    [RelayCommand] private Task ReadLog() => ShowLogAsync();
    [RelayCommand] private void Company() => ShowTool(new CompanyViewModel(this));
    [RelayCommand] private void Guide() => ShowTool(new GuideViewModel(this));

    /// <summary>A package that is still installed in a virtual machine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMachineTest))]
    public partial OpenMachineTest? MachineTest { get; set; }
    public bool HasMachineTest => MachineTest is not null;

    /// <summary>The tour, while it runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTour))]
    public partial TourViewModel? Tour { get; set; }
    public bool HasTour => Tour is not null;
    [RelayCommand]
    private void StartTour()
    {
        Home.HideTourOffer();
        try { TourViewModel.CopyPractice(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Shell.Notify($"The practice program could not be prepared. {ex.Message}"); return; }
        CloseTool();
        Home.IsCreating = false;
        Tour = new(this);
    }

    [RelayCommand] private void Assistant() => ShowTool(new AssistantViewModel(this));
    [RelayCommand] private void Capture() => ShowTool(new CaptureViewModel(this));
    [RelayCommand] private void Compare() => ShowTool(new CompareViewModel(this));
    [RelayCommand] private void Review() => ShowTool(new ReviewViewModel(this));
    [RelayCommand] private void Record() => ShowTool(new RecordViewModel(this));

    public string WindowTitle => Workspace is { } w ? $"{w.DisplayTitle} - OpenPackager" : "OpenPackager";

    /// <summary>What the window is busy with, or nothing.</summary>
    [ObservableProperty] public partial string Busy { get; set; } = "";

    /// <summary>Shows a package that may be large, and says so meanwhile.</summary>
    public Task ShowAsync(PackageDocument document) => BusyCard.RunAsync(t => Busy = t, "Preparing the pages", () => Show(document));

    public void Show(PackageDocument document)
    {
        CloseTool();
        var workspace = new WorkspaceViewModel(document, Shell) { ShowsGuide = Settings.ShowGuide };
        workspace.Assistant = new(workspace, new(Settings, Shell));
        workspace.CompanyRequested += () => ShowTool(new CompanyViewModel(this));
        workspace.GuideRequested += topic => ShowTool(new GuideViewModel(this) { Topic = topic });
        workspace.TestRequested += async (package, transform) => await SandboxViewModel.RunAsync(this, package, transform);
        workspace.CompareRequested += () => ShowTool(new CompareViewModel(this) { After = document.FilePath ?? "" });
        workspace.ReviewRequested += () => ShowTool(new ReviewViewModel(this) { OldMsi = ((MsiDocument)document).BasePath, Transform = document.FilePath ?? "" });
        workspace.Saved += path => { Settings.AddRecent(path); Home.Refresh(); OnPropertyChanged(nameof(WindowTitle)); };
        workspace.OpenRequested += async path => await OpenAsync(path);
        workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceViewModel.DisplayTitle)) OnPropertyChanged(nameof(WindowTitle));
            else if (e.PropertyName == nameof(WorkspaceViewModel.ShowsGuide)) { Settings.ShowGuide = workspace.ShowsGuide; Settings.Save(); }
        };
        Workspace?.Page<TablesPage>()?.Close();
        Workspace?.Dispose();
        Current = workspace;
    }

    /// <summary>Reopens work that was not saved when the program last ended.</summary>
    public async Task RestoreAsync(RecoveredWork work)
    {
        PackageDocument? document = null;
        if (!await Shell.RunAsync($"Restoring {work.Name}", (_, _) => Task.Run(() => document = Recovery.Restore(work)))) return;
        await ShowAsync(document!);
        Workspace!.AdoptRecovered(work.State);
        // The new session has its own copy before the old one goes away.
        await Workspace.RecoveryWritten;
        Recovery.Delete(work.Folder);
        Home.Refresh();
        Shell.Notify("Your unsaved work is back. Save it to keep it.");
    }

    /// <summary>Offers to save. Returns false when the user wants to stay.</summary>
    public async Task<bool> CanLeaveAsync()
    {
        if (Workspace is not { IsDirty: true } workspace) return true;
        return await Shell.AskAsync($"Save changes to {workspace.DisplayName}?", "Your changes are lost if you do not save them.", "Save", "Don't save", "Cancel") switch { 0 => await workspace.SaveCoreAsync(false), 1 => true, _ => false };
    }

    [RelayCommand]
    private async Task GoHome()
    {
        if (!await CanLeaveAsync()) return;
        CloseTool();
        Workspace?.Page<TablesPage>()?.Close();
        Workspace?.Dispose();
        Home.Refresh();
        Current = Home;
    }

    [RelayCommand]
    private async Task Open()
    {
        if ((await Shell.PickFilesAsync("Open", false, new FileKind("Projects and packages", "*.opkg", "*.msi", "*.msix", "*.appx", "*.mst"), FileKind.Project, FileKind.Msi, FileKind.Msix)).FirstOrDefault() is { } path) await OpenAsync(path);
    }

    public async Task OpenAsync(string path)
    {
        if (!File.Exists(path))
        {
            if (await Shell.AskAsync("File not found", path, "Remove from recent files", "Cancel") == 0) { Settings.Recent.RemoveAll(r => r.Path == path); Settings.Save(); Home.Refresh(); }
            return;
        }
        if (!await CanLeaveAsync()) return;
        string? baseMsi = null;
        var kind = Path.GetExtension(path).ToLowerInvariant();
        if (kind == ".mst" && (baseMsi = (await Shell.PickFilesAsync($"Choose the MSI that {Path.GetFileName(path)} belongs to", false, FileKind.Msi)).FirstOrDefault()) is null) return;
        PackageDocument? document = null;
        if (!await Shell.RunAsync($"Opening {Path.GetFileName(path)}", (progress, _) => Task.Run(() => document = kind == ".mst" ? MsiDocument.OpenTransform(baseMsi!, path, progress: progress) : PackageFile.Open(path, progress)))) return;
        Settings.AddRecent(path);
        Home.Refresh();
        await ShowAsync(document!);
        if (document is MsixDocument { RegistryProblem: { } problem }) await Shell.AskAsync("The registry could not be read", problem, "OK");
    }

    /// <summary>Opens a transform when it is known which package it belongs to.</summary>
    public async Task OpenTransformAsync(string package, string transform)
    {
        if (!await CanLeaveAsync()) return;
        MsiDocument? document = null;
        if (!await Shell.RunAsync($"Opening {Path.GetFileName(transform)}", (progress, _) => Task.Run(() => document = MsiDocument.OpenTransform(package, transform, progress: progress)))) return;
        Settings.AddRecent(transform);
        Home.Refresh();
        await ShowAsync(document!);
    }

    [RelayCommand]
    private async Task Import()
    {
        if ((await Shell.PickFilesAsync("Choose the MSI to import", false, FileKind.Msi)).FirstOrDefault() is not { } path || !await CanLeaveAsync()) return;
        if (await MsiImport.RunAsync(Shell, p => MsiDocument.Open(path, p), true) is { } project) await OpenAsync(project);
    }

    [RelayCommand]
    private async Task NewTransform()
    {
        if ((await Shell.PickFilesAsync("Choose the MSI to customize", false, FileKind.Msi)).FirstOrDefault() is not { } path || !await CanLeaveAsync()) return;
        MsiDocument? document = null;
        if (await Shell.RunAsync($"Opening {Path.GetFileName(path)}", (progress, _) => Task.Run(() => document = MsiDocument.OpenTransform(path, progress: progress)))) Show(document!);
    }
}

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly MainWindowViewModel main;

    public HomeViewModel(MainWindowViewModel main)
    {
        this.main = main;
        Manufacturer = main.Settings.Manufacturer;
        Updates = new(main.Shell, main.Settings);
        Refresh();
    }

    public MainWindowViewModel Main => main;
    public UpdateViewModel Updates { get; }
    [ObservableProperty] public partial IReadOnlyList<RecentFile> Recent { get; set; } = [];
    public void Refresh() => (Recent, Recovered) = ([.. main.Settings.Recent], Recovery.Find());

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecovered))]
    public partial IReadOnlyList<RecoveredWork> Recovered { get; set; } = [];
    public bool HasRecovered => Recovered.Count > 0;
    [RelayCommand] private Task Restore(RecoveredWork work) => main.RestoreAsync(work);
    [RelayCommand]
    private async Task Discard(RecoveredWork work)
    {
        if (await main.Shell.AskAsync($"Discard the unsaved work on {work.Name}?", "This cannot be undone.", "Discard", "Cancel") != 0) return;
        Recovery.Delete(work.Folder);
        Refresh();
    }

    /// <summary>The start page offers the tour until it has been taken or turned down.</summary>
    public bool OffersTour => !main.Settings.TourOffered;
    [RelayCommand]
    public void HideTourOffer()
    {
        main.Settings.TourOffered = true;
        main.Settings.Save();
        OnPropertyChanged(nameof(OffersTour));
    }

    [ObservableProperty] public partial bool IsCreating { get; set; }
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Manufacturer { get; set; }
    [ObservableProperty] public partial string Version { get; set; } = "1.0.0";
    [ObservableProperty] public partial string Folder { get; set; } = "";
    [ObservableProperty] public partial IReadOnlyList<string> Programs { get; set; } = [];
    [ObservableProperty] public partial string? Program { get; set; }
    [ObservableProperty] public partial PackageFormats Formats { get; set; } = PackageFormats.Both;
    public PackageFormats[] FormatChoices { get; } = [PackageFormats.Both, PackageFormats.Msi, PackageFormats.Msix];
    public bool HasPrograms => Programs.Count > 0;

    partial void OnFolderChanged(string value) => FindPrograms(value);
    private void FindPrograms(string value)
    {
        try { Programs = Directory.Exists(value) ? [.. ProjectResolver.EnumerateFiles(new() { Include = IsDriver ? "**/*.inf" : "**/*.exe" }, value).OrderBy(p => p.Count(c => c == '/')).Take(200)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Programs = []; }
        // Helper programs are rarely the one people start.
        Program = Programs.FirstOrDefault(p => !Path.GetFileName(p).Contains("unins", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(p).Contains("createdump", StringComparison.OrdinalIgnoreCase)) ?? Programs.FirstOrDefault();
        OnPropertyChanged(nameof(HasPrograms));
        if (Program is null) return;
        if (IsDriver) { if (Name.Length == 0) Name = Path.GetFileNameWithoutExtension(Program); return; }
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(value, Program));
        if (Name.Length == 0) Name = string.IsNullOrWhiteSpace(info.ProductName) ? Path.GetFileNameWithoutExtension(Program) : info.ProductName.Trim();
        if (Manufacturer.Length == 0 && !string.IsNullOrWhiteSpace(info.CompanyName)) Manufacturer = info.CompanyName.Trim();
        if (info is { FileMajorPart: > 0 or 0 } && (info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) is not (0, 0, 0) and var (a, b, c) && a < 256 && b < 256) Version = $"{a}.{b}.{c}";
    }

    [RelayCommand]
    private void StartNew()
    {
        (IsCreating, Name, Version, Folder) = (true, "", "1.0.0", "");
        Templates = ProjectTemplates.GetAll();
        Template = Templates[0];
    }

    [ObservableProperty] public partial IReadOnlyList<ProjectTemplate> Templates { get; set; } = ProjectTemplates.BuiltIn;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderLabel), nameof(FolderHint), nameof(ProgramLabel), nameof(ProgramHint))]
    public partial ProjectTemplate Template { get; set; } = ProjectTemplates.BuiltIn[0];
    private bool IsDriver => Template?.IsDriver == true;
    public string FolderLabel => IsDriver ? "Driver folder" : "Program folder";
    public string FolderHint => IsDriver ? "Choose the folder with the driver's .inf file. Everything in it is packaged with the driver." : "Optional. Choose the folder your program runs from, such as a publish folder. Its details are filled in and new files are picked up at every build.";
    public string ProgramLabel => IsDriver ? "Driver" : "Main program";
    public string ProgramHint => Template?.Id switch { ProjectTemplates.Desktop => "Gets a Start menu entry.", ProjectTemplates.Service => "Runs as the service.", ProjectTemplates.Tool => "Its folder is added to the Path.", ProjectTemplates.Driver => "An MSI installs it. Windows wants drivers to be signed.", _ => "Takes the place of the template's program." };
    partial void OnTemplateChanged(ProjectTemplate oldValue, ProjectTemplate newValue)
    {
        // A list that gets new items clears its selection for a moment.
        if (newValue is null) return;
        if (newValue.IsDriver) Formats = PackageFormats.Msi;
        else if (oldValue?.IsDriver == true) Formats = PackageFormats.Both;
        if (newValue.IsDriver != oldValue?.IsDriver) FindPrograms(Folder);
    }

    [RelayCommand]
    private async Task DeleteTemplate()
    {
        if (Template?.Path is not { } path || await main.Shell.AskAsync($"Delete the template {Template.Name}?", "Projects made from it stay as they are.", "Delete", "Cancel") != 0) return;
        File.Delete(path);
        Templates = ProjectTemplates.GetAll();
        Template = Templates[0];
    }

    [RelayCommand] private void CancelNew() => IsCreating = false;
    [RelayCommand] private async Task ChooseFolder() { if (await main.Shell.PickFolderAsync("Folder with your program") is { } folder) Folder = folder; }
    [RelayCommand] private Task OpenRecent(RecentFile file) => main.OpenAsync(file.Path);

    private bool CanCreate() => Name.Trim().Length > 0;
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private void Create()
    {
        var maker = Manufacturer.Trim().Length > 0 ? Manufacturer.Trim() : "My Company";
        main.Settings.Manufacturer = Manufacturer.Trim();
        main.Settings.Save();
        PackageProject project;
        try { project = ProjectTemplates.Create(Template ?? ProjectTemplates.BuiltIn[0], new(Name.Trim(), maker, Version.Trim(), Formats) { Folder = Directory.Exists(Folder) ? Folder : "", MainFile = Directory.Exists(Folder) ? Program : null }); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { main.Shell.Notify($"The template could not be read. {ex.Message}"); return; }
        IsCreating = false;
        main.Show(new ProjectDocument(project));
        main.Workspace!.Filter = project.Formats;
        main.Workspace.MarkDirty();
    }
}
