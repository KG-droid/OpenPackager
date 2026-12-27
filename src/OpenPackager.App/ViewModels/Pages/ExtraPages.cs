using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class FontsPage : PageViewModel
{
    public FontsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Files, async () => (await Shell.PickFilesAsync("Choose fonts", true, FileKind.Font)).Select(Add).OfType<FileItem>().ToList(), f => f.Name)
        {
            Filter = f => Fonts.IsShared(Model, f),
            AddLabel = "Add fonts", EmptyTitle = "No fonts", EmptyText = "Add font files, and every program on the computer can use them."
        };
        Editor.Refresh();
        Editor.SelectionChanged += Describe;
    }

    public override string Key => "fonts";
    public override string Title => "Fonts";
    public override string Description => "Fonts for every program on the computer.";
    public override string Icon => "Fonts";
    public override string Group => "Contents";
    public override int Count => Fonts.Of(Model).Count();
    public ListEditor<FileItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() => Editor.Refresh();
    public override void ProjectChanged() { base.ProjectChanged(); Editor.Refresh(); Describe(); }

    /// <summary>A font is a file in Windows' own folder for them, so it is also on the Files page.</summary>
    private FileItem? Add(string path)
    {
        var name = Path.GetFileName(path);
        if (Fonts.Of(Model).FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known) { known.SourcePath = Workspace.Relative(path); return known; }
        if (!name.EndsWith(".fon", StringComparison.OrdinalIgnoreCase) && Fonts.ReadNames(path).Count == 0) { Shell.Notify($"{name} is not a font that Windows can use."); return null; }
        return new() { DirectoryId = Fonts.Of(Model).FirstOrDefault()?.DirectoryId ?? Model.GetOrAddDirectory(Fonts.Folder).Id, Name = name, SourcePath = Workspace.Relative(path) };
    }

    [ObservableProperty] public partial string Details { get; set; } = "";
    public bool CanReplace => Editor.Selected is { SourcePath.Length: > 0 };

    private void Describe()
    {
        OnPropertyChanged(nameof(CanReplace));
        if (Editor.Selected is not { } font) { Details = ""; return; }
        if (font.SourcePath.Length == 0) { Details = "This font is inside the package."; return; }
        var path = Workspace.Paths.Resolve(font.SourcePath);
        var names = File.Exists(path) ? Fonts.ReadNames(path) : [];
        Details = !File.Exists(path) ? "The file was not found." : names.Count > 0 ? $"Programs show it as {string.Join(", ", names)}." : "";
    }
}

public sealed partial class BrowserExtensionsPage : PageViewModel
{
    public BrowserExtensionsPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.BrowserExtensions, () => new() { InChrome = true, InEdge = false }, e => $"{e.Name} {e.ExtensionId}")
        { AddLabel = "Add extension", EmptyTitle = "No browser extensions", EmptyText = "Find an extension in the Chrome Web Store or Edge Add-ons, copy the address of its page, and the browser installs it by itself." };
        Editor.SelectionChanged += Watch;
    }

    public override string Key => "extensions";
    public override string Title => "Browser extensions";
    public override string Description => "Extensions that Chrome and Edge install by themselves.";
    public override string Icon => "Extensions";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.BrowserExtensions.Count;
    public ListEditor<BrowserExtensionItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void ProjectChanged() { base.ProjectChanged(); Describe(); }

    // ---- Finding one in a store ----------------------------------------------------------------------------------------------

    /// <summary>What to look for in the store.</summary>
    [ObservableProperty] public partial string StoreWords { get; set; } = "";
    /// <summary>Set by the view, which knows the window.</summary>
    public Func<Task<string?>>? ReadClipboard { get; set; }
    private string? clipboardBefore;
    private bool isBrowsing;

    /// <summary>The stores only let people search them, not programs, so this opens the browser and waits for the address of an extension.</summary>
    [RelayCommand]
    private async Task Browse(ExtensionSource store)
    {
        clipboardBefore = ReadClipboard is null ? null : await ReadClipboard();
        isBrowsing = true;
        Shell.OpenWebPage(BrowserExtensions.SearchPage(store, StoreWords));
    }

    /// <summary>Called when people come back to the window. An address that they copied in the meantime becomes an extension.</summary>
    public async Task ReturnedAsync()
    {
        if (!isBrowsing || ReadClipboard is null || await ReadClipboard() is not { } text || text == clipboardBefore || BrowserExtensions.ParseAddress(text) is not { } found) return;
        isBrowsing = false;
        if (Model.BrowserExtensions.FirstOrDefault(e => e.ExtensionId == found.Id) is { } present) { Editor.SelectById(present.Id); return; }
        var isEdge = found.Source == ExtensionSource.EdgeAddons;
        var item = new BrowserExtensionItem { Id = "browserextension_" + Guid.NewGuid().ToString("N")[..8], Name = found.Name, ExtensionId = found.Id, Source = found.Source, InChrome = !isEdge, InEdge = isEdge };
        Model.BrowserExtensions.Add(item);
        Editor.SelectById(item.Id);
        Shell.Notify($"Added {(item.Name.Length > 0 ? item.Name : "the extension")} from the address that you copied.");
    }

    [RelayCommand] private void OpenStorePage() { if (Editor.Selected is { ExtensionId.Length: > 0 } item) Shell.OpenWebPage(BrowserExtensions.StorePage(item.Source, item.ExtensionId)); }
    public bool HasStorePage => IsFromStore && BrowserExtensions.IsId(Editor.Selected?.ExtensionId ?? "");

    private BrowserExtensionItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Describe();
    }

    private void OnItem(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not BrowserExtensionItem item) return;
        if (e.PropertyName == nameof(item.ExtensionId) && BrowserExtensions.ParseAddress(item.ExtensionId) is { } found)
        {
            item.Source = found.Source;
            // Each browser takes extensions from its own store everywhere.
            (item.InChrome, item.InEdge) = found.Source == ExtensionSource.EdgeAddons ? (false, true) : (true, item.InEdge);
            if (found.Name.Length > 0) item.Name = found.Name;
            item.ExtensionId = found.Id;
        }
        if (e.PropertyName == nameof(item.Source) && item.Source == ExtensionSource.EdgeAddons) (item.InChrome, item.InEdge) = (false, true);
        if (e.PropertyName == nameof(item.SourcePath) && Read(item) is { } file) (item.ExtensionId, item.Name) = (file.Id, file.Name.Length > 0 ? file.Name : item.Name);
        Describe();
    }

    private ExtensionFile? Read(BrowserExtensionItem item)
    {
        var path = Workspace.Paths.Resolve(item.SourcePath);
        try { return item.SourcePath.Length > 0 && File.Exists(path) ? BrowserExtensions.Read(path) : null; }
        // The problem list says what is wrong.
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException) { return null; }
    }

    public bool IsFile => Editor.Selected?.Source == ExtensionSource.File;
    public bool IsFromStore => !IsFile;
    public bool CanUseChrome => Editor.Selected?.Source != ExtensionSource.EdgeAddons;
    [ObservableProperty] public partial string Details { get; set; } = "";
    private void Describe()
    {
        foreach (var name in (string[])[nameof(IsFile), nameof(IsFromStore), nameof(CanUseChrome), nameof(HasStorePage)]) OnPropertyChanged(name);
        Details = Editor.Selected is { Source: ExtensionSource.File } item && Read(item) is { } file ? $"{file.Name}\nVersion {file.Version}\n{file.Id}" : "";
    }
}

public sealed partial class LinksPage : PageViewModel
{
    public LinksPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Links, () => new() { DirectoryId = Model.Directories.Any(d => d.Id == PackageProject.InstallDirId) ? PackageProject.InstallDirId : Folders[0].Id }, l => $"{l.Name} {l.Target}")
        {
            AddLabel = "Add link", EmptyTitle = "No junctions or symlinks",
            EmptyText = "A junction is a folder that leads to another one. Use it when a program expects its data in one place and you want to keep it in another."
        };
        Editor.SelectionChanged += Watch;
    }

    public override string Key => "links";
    public override string Title => "Junctions and symlinks";
    public override string Description => "Folders and files that lead to another place. Windows makes no copy.";
    public override string Icon => "Links";
    public override string Group => "Contents";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Links.Count;
    public ListEditor<LinkItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() => Notify();
    public override void ProjectChanged() { base.ProjectChanged(); Notify(); }

    /// <summary>The package's own folders first, then the usual places for data.</summary>
    public IReadOnlyList<Choice> Folders
    {
        get
        {
            var own = Workspace.FolderChoices.Where(c => c.Id.Length > 0).ToList();
            string[] usual = ["CommonAppDataFolder", "ProgramFiles64Folder", "WindowsVolume"];
            return [.. own, .. usual.Where(id => own.All(c => c.Id != id)).Select(id => new Choice(id, WellKnownFolders.Find(id)!.DisplayName))];
        }
    }

    public string? FolderId
    {
        get => Editor.Selected?.DirectoryId;
        set
        {
            if (Editor.Selected is not { } item || string.IsNullOrEmpty(value) || value == item.DirectoryId) return;
            item.DirectoryId = WellKnownFolders.Find(value) is null ? value : Model.GetOrAddDirectory(value).Id;
            Notify();
        }
    }

    [RelayCommand]
    private async Task NewSubfolder()
    {
        if (Editor.Selected is not { } item) return;
        if (await Shell.PromptAsync("New folder", $"Folder inside {Model.GetDisplayPath(item.DirectoryId)}", Model.Product.Name, "Create") is not { Length: > 0 } name) return;
        item.DirectoryId = Model.GetOrAddChild(item.DirectoryId, Names.FileSystemSafe(name)).Id;
        Workspace.RefreshChoices();
        Notify();
    }

    private LinkItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Notify();
        void OnItem(object? sender, PropertyChangedEventArgs e) => Notify();
    }
    private void Notify() { foreach (var n in (string[])[nameof(Folders), nameof(FolderId), nameof(IsFolder), nameof(Summary), nameof(KindHint), nameof(TargetHint)]) OnPropertyChanged(n); }

    public bool IsFolder => Editor.Selected?.Kind != LinkKind.FileLink;
    public string KindHint => Editor.Selected?.Kind switch
    {
        LinkKind.FolderLink => "Can also lead to a network share. Some programs and older tools do not follow it, so take a junction when both would do.",
        LinkKind.FileLink => "One file that shows up in a second place.",
        _ => "Works with almost every program, for folders on the same computer."
    };
    public string TargetHint => Editor.Selected?.Kind switch
    {
        LinkKind.FolderLink => @"A folder such as D:\Data or \\server\share\Data. A path without a drive, such as ..\Data, starts at the folder that the link is in.",
        LinkKind.FileLink => @"A file such as [INSTALLDIR]settings.xml. A path without a drive starts at the folder that the link is in.",
        _ => @"A folder with its full path, such as D:\Data or [CommonAppDataFolder]Contoso."
    };
    /// <summary>What people get, in one sentence.</summary>
    public string Summary => Editor.Selected is { Name.Length: > 0, Target.Length: > 0 } link ? $"Whoever opens {Links.Place(Model, link)} is in {Links.Resolve(Model, link.Target)}.".Replace(" is in ", link.Kind == LinkKind.FileLink ? " gets " : " sees what is in ") : "";
}

public sealed partial class ComLibrariesPage : PageViewModel
{
    public ComLibrariesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.ComLibraries, Create, c => NameOf(c.FileId))
        {
            AddLabel = "Add COM library", EmptyTitle = "No COM libraries",
            EmptyText = "Register DLLs, OCX controls and type libraries of this package, so that Office, scripts and other programs find them. You need no regsvr32."
        };
        Editor.SelectionChanged += Watch;
    }

    public override string Key => "com";
    public override string Title => "COM libraries";
    public override string Description => "Files that other programs find through the registry.";
    public override string Icon => "Com";
    public override string Group => "System";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.ComLibraries.Count;
    public ListEditor<ComLibraryItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() => Notify();
    public override void ProjectChanged() { base.ProjectChanged(); Notify(); }

    /// <summary>The files of the package that can be registered at all.</summary>
    public IReadOnlyList<Choice> Files => [.. Workspace.FileChoices.Where(f => ComLibraries.CanBe(f.Name)).OrderBy(f => f.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))];
    private string NameOf(string fileId) => Workspace.FileChoices.FirstOrDefault(f => f.Id == fileId)?.Name ?? "";

    /// <summary>The name for a row of the list: the file's id, and the files there are.</summary>
    public static FuncMultiValueConverter<object?, string> RowName { get; } = new(v => v.ToArray() is [string id, IReadOnlyList<Choice> files] && files.FirstOrDefault(f => f.Id == id) is { } file ? file.Name : "Choose a file");

    private ComLibraryItem? Create()
    {
        // Libraries come first. A program is only taken when somebody chooses it.
        var free = Files.Where(f => !f.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Model.ComLibraries.All(c => c.FileId != f.Id)).ToList();
        if (Files.Count == 0) { Shell.Notify("Add the library on the Files page first."); return null; }
        return new() { FileId = free.Count == 1 ? free[0].Id : "" };
    }

    private ComLibraryItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        // An opened package says in its tables what the library registers.
        Found = InTables ? Describe([.. watched!.Imported!.Rows.Where(r => r.Table == "Class").Select(r => $"{r["Description"] ?? r["ProgId_Default"]} {r["CLSID"]}".Trim())], null) : "";
        Notify();
        void OnItem(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is nameof(ComLibraryItem.FileId) or nameof(ComLibraryItem.Method)) { Found = ""; Notify(); } }
    }

    private void Notify() { foreach (var n in (string[])[nameof(Files), nameof(IsProgram), nameof(CanChoose), nameof(CanLook), nameof(MethodHint)]) OnPropertyChanged(n); }

    private string? SourceOf(string fileId)
    {
        if (Model.Files.FirstOrDefault(f => f.Id == fileId) is { } file) return file.SourcePath.Length > 0 ? Workspace.Paths.Resolve(file.SourcePath) : null;
        foreach (var source in Model.FolderSources)
        {
            var folder = Workspace.Paths.Resolve(source.SourceFolder);
            if (ProjectResolver.EnumerateFiles(source, folder).FirstOrDefault(r => ProjectResolver.FolderFileId(source, r) == fileId) is { } relative) return Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
        }
        return null;
    }

    public bool IsProgram => NameOf(Editor.Selected?.FileId ?? "").EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    public bool CanChoose => Editor.Selected is not null && !IsProgram;
    private bool InTables => Editor.Selected is { Imported: { } from } item && from.IsUnchanged(item);
    public bool CanLook => CanChoose && !InTables && Editor.Selected is { Method: ComRegistration.Package, FileId.Length: > 0 };
    public string MethodHint => InTables ? "The package has a list of everything that belongs to this file, and Windows Installer writes it to the registry." : IsProgram ? "Setup starts the program with /regserver, and with /unregserver before it is removed. Not every program knows these."
        : Editor.Selected?.Method == ComRegistration.SelfRegister ? "Setup runs the library's own code on every computer. A repair does not notice when something is missing, and setup fails when the code does."
        : "Every build loads the library here to see what it registers, without changing this computer, and puts that into the package. Only use libraries that you trust.";

    /// <summary>What the library registers, after somebody asked.</summary>
    [ObservableProperty] public partial string Found { get; set; } = "";

    [RelayCommand]
    private async Task Look()
    {
        if (Editor.Selected is not { } item) return;
        var (name, path, architecture) = (NameOf(item.FileId), SourceOf(item.FileId), Model.Product.Architecture);
        if (ComLibraries.FindProblem(item, name, path, architecture) is { } problem) { Found = problem; return; }
        ComContent? content = null;
        try { content = await Task.Run(() => ComReader.Read(path!, architecture)); }
        catch (Exception ex) when (ex is BuildException or IOException or UnauthorizedAccessException) { if (Editor.Selected == item) Found = ex.Message; return; }
        if (Editor.Selected != item) return;
        Found = Describe(content.Classes, content.Values.Count);
    }

    private static string Describe(IReadOnlyList<string> classes, int? count)
    {
        const int most = 12;
        return (classes.Count == 0 ? "No classes" : $"{classes.Count} {(classes.Count == 1 ? "class" : "classes")}") + (count is null ? "." : $", {count} registry {(count == 1 ? "entry" : "entries")} in all.")
            + string.Concat(classes.Take(most).Select(c => "\n" + c)) + (classes.Count > most ? $"\nand {classes.Count - most} more" : "");
    }
}

public sealed partial class ClosingPage : PageViewModel
{
    public ClosingPage(WorkspaceViewModel workspace) : base(workspace)
    {
        Editor = new(Model.Closing, () => new(), c => c.Name)
        {
            AddLabel = "Add program or service", EmptyTitle = "Nothing is closed",
            EmptyText = "An installation cannot replace files that are in use. List the programs and services that use them, and they are closed until it has finished."
        };
        Editor.SelectionChanged += Watch;
    }

    public override string Key => "closing";
    public override string Title => "Close while installing";
    public override string Description => "Programs and services that are out of the way until the installation has finished.";
    public override string Icon => "Closing";
    public override string Group => "Setup behavior";
    public override PackageFormats Formats => PackageFormats.Msi;
    public override int Count => Model.Closing.Count;
    public ListEditor<ClosingItem> Editor { get; }
    public override void Reveal(string itemId) => Editor.SelectById(itemId);
    public override void Activated() { suggestions.Clear(); Notify(); }
    public override void ProjectChanged() { base.ProjectChanged(); Notify(); }

    private ClosingItem? watched;
    private void Watch()
    {
        if (watched is not null) watched.PropertyChanged -= OnItem;
        watched = Editor.Selected;
        if (watched is not null) watched.PropertyChanged += OnItem;
        Notify();
        void OnItem(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(ClosingItem.Kind)) Notify(); }
    }
    private void Notify() { foreach (var n in (string[])[nameof(IsProgram), nameof(NameHint), nameof(KeepText), nameof(KeepHint), nameof(Suggestions), nameof(AsksFirst), nameof(AsksNobody)]) OnPropertyChanged(n); }

    public bool IsProgram => Editor.Selected?.Kind != ClosingKind.Service;
    public string NameHint => IsProgram ? "The file name, such as winword.exe. The list shows what is running on this computer." : "The short name of the service, not the one that Windows shows in its list.";
    public string KeepText => IsProgram ? "Keep it from being opened until the installation has finished" : "Disable it until the installation has finished";
    public string KeepHint => IsProgram ? "Whoever opens it sees a message, and it opens by itself afterwards." : "Afterwards it starts the way it did before, and runs again if it was running.";
    /// <summary>Whether people are told before their programs close.</summary>
    public bool AsksFirst => Model.Warning.Enabled && Model.Closing.Any(c => c.Kind == ClosingKind.Program);
    public bool AsksNobody => !Model.Warning.Enabled && Model.Closing.Any(c => c.Kind == ClosingKind.Program);
    [RelayCommand] private void OpenWarning() => Workspace.NavigateTo("warning");

    private readonly Dictionary<bool, IReadOnlyList<string>> suggestions = [];
    /// <summary>Programs in this package and ones that are open, or the services of this computer.</summary>
    public IReadOnlyList<string> Suggestions => suggestions.TryGetValue(IsProgram, out var known) ? known : suggestions[IsProgram] = IsProgram ? FindPrograms() : FindServices();

    private IReadOnlyList<string> FindPrograms()
    {
        var own = Workspace.ProgramChoices.Select(p => p.Name[(p.Name.LastIndexOf('\\') + 1)..]);
        var running = new List<string>();
        foreach (var process in Process.GetProcesses())
            using (process)
                // Those with a window are the ones people know.
                try { if (process.MainWindowHandle != 0) running.Add(process.ProcessName + ".exe"); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        return [.. own.Concat(running.Order(StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !ClosingLimits.IsNeeded(new() { Name = p }))];
    }

    private static IReadOnlyList<string> FindServices()
    {
        using var services = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        const int inPrograms = 0x30;
        return [.. (services?.GetSubKeyNames() ?? []).Where(IsService).Where(n => !ClosingLimits.IsNeeded(new() { Kind = ClosingKind.Service, Name = n }))];
        bool IsService(string name)
        {
            // Some can only be read by the system.
            try { using var key = services!.OpenSubKey(name); return key?.GetValue("Type") is int type && (type & inPrograms) != 0; }
            catch (System.Security.SecurityException) { return false; }
        }
    }
}
