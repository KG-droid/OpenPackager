using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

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
        { AddLabel = "Add extension", EmptyTitle = "No browser extensions", EmptyText = "Paste the address of an extension's page in the Chrome Web Store or Edge Add-ons, and the browser installs it by itself." };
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
        foreach (var name in (string[])[nameof(IsFile), nameof(IsFromStore), nameof(CanUseChrome)]) OnPropertyChanged(name);
        Details = Editor.Selected is { Source: ExtensionSource.File } item && Read(item) is { } file ? $"{file.Name}\nVersion {file.Version}\n{file.Id}" : "";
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
