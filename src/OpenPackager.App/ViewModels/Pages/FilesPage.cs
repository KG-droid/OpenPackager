using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;
using OpenPackager.Msi;
using OpenPackager.Msix;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class FolderNode(DirectoryItem item, string name) : ObservableObject
{
    public DirectoryItem Item { get; } = item;
    public string Id => Item.Id;
    [ObservableProperty] public partial string Name { get; set; } = name;
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;
    [ObservableProperty] public partial int FileCount { get; set; }
    public bool IsInstallFolder => Id == PackageProject.InstallDirId;
    public bool IsWellKnown => WellKnownFolders.Find(Id) is not null;
    public ObservableCollection<FolderNode> Children { get; } = [];
}

/// <summary>A line in the file list: a single file, or one found in a linked folder.</summary>
public sealed record FileRow(FileItem? Item, string Name, long Size, string Version, string Source, FolderSource? Link)
{
    public bool IsLinked => Link is not null;
}

public sealed partial class FilesPage : PageViewModel
{
    public FilesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        BuildTree();
        SelectedFolder = Find(Roots, PackageProject.InstallDirId) ?? Roots.FirstOrDefault();
    }

    public override string Key => "files";
    public override string Title => "Files";
    public override string Description => "What to install and where. Drop files and folders from Explorer onto the list.";
    public override string Icon => "Files";
    public override string Group => "Contents";
    public override int Count => Workspace.FileChoices.Count;
    public bool CanLink => Workspace.IsProject;
    public bool IsPackage => !Workspace.IsProject;

    public ObservableCollection<FolderNode> Roots { get; } = [];
    [ObservableProperty] public partial FolderNode? SelectedFolder { get; set; }
    [ObservableProperty] public partial IReadOnlyList<FileRow> Rows { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<FolderSource> Links { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedFile), nameof(HasSelection))]
    public partial FileRow? SelectedRow { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial FolderSource? SelectedLink { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    public FileItem? SelectedFile => SelectedRow?.Item;
    /// <summary>Files on disk bring their own version.</summary>
    public bool ShowVersion => Workspace.ShowMsi && SelectedFile is { SourcePath.Length: 0, AlwaysOverwrite: false };

    public IReadOnlyList<Choice> ReplacementChoices => SelectedFile is { IsImported: true } ? replacements[..2] : replacements;
    private static readonly Choice[] replacements = [new("", "Do as the rest of the package"), new("always", "Always replace it"), new("never", "Never replace it")];
    public string ReplacementHint => Replacement == "never" ? "Also choose Keep when uninstalling, or an upgrade removes the old file first." : "";
    /// <summary>For the selected file, or for everything in the selected folder link.</summary>
    public string Replacement
    {
        get => (SelectedLink?.AlwaysOverwrite ?? SelectedFile?.AlwaysOverwrite) == true ? "always" : (SelectedLink?.NeverOverwrite ?? SelectedFile?.NeverOverwrite) == true ? "never" : "";
        set
        {
            if (value == Replacement) return;
            if (SelectedLink is { } link) (link.AlwaysOverwrite, link.NeverOverwrite) = (value == "always", value == "never");
            else if (SelectedFile is { } file)
            {
                // The package stores this in place of the version, so the real one is gone.
                if (value.Length == 0 && file is { IsImported: true, SourcePath.Length: 0, Version: "65535.65535.65535.65535" }) Shell.Notify("The package no longer has this file's real version. Replace the file with your own copy first.");
                else (file.AlwaysOverwrite, file.NeverOverwrite) = (value == "always", value == "never");
            }
            NotifyReplacement();
        }
    }
    private void NotifyReplacement() { foreach (var name in (string[])[nameof(ReplacementChoices), nameof(Replacement), nameof(ReplacementHint), nameof(ShowVersion)]) OnPropertyChanged(name); }
    partial void OnSelectedLinkChanged(FolderSource? value) => NotifyReplacement();

    public bool HasSelection => SelectedFile is not null || SelectedLink is not null;
    public bool IsEmpty => Rows.Count == 0 && Links.Count == 0;
    public string FolderPath => SearchText.Length > 0 ? "Search results" : SelectedFolder is null ? "" : Model.GetDisplayPath(SelectedFolder.Id);
    /// <summary>Rows selected in the grid; the view keeps this up to date.</summary>
    public IReadOnlyList<FileRow> Selection { get; set; } = [];

    partial void OnSelectedFolderChanged(FolderNode? value) { if (value is not null) { SearchText = ""; SelectedLink = null; } RefreshRows(); NotifyFolder(); }
    partial void OnSearchTextChanged(string value) => RefreshRows();
    partial void OnSelectedRowChanged(FileRow? value) { if (value is not null) SelectedLink = value.Link; NotifyReplacement(); }

    private void NotifyFolder() { RenameFolderCommand.NotifyCanExecuteChanged(); RemoveFolderCommand.NotifyCanExecuteChanged(); FolderPermissionsCommand.NotifyCanExecuteChanged(); }

    public override void Activated() { BuildTree(); RefreshRows(); }
    public override void ProjectChanged() { base.ProjectChanged(); if (!IsCurrent) return; BuildTree(); RefreshRows(); }
    public override void Reveal(string itemId)
    {
        if (Model.Files.FirstOrDefault(f => f.Id == itemId) is { } file) { SelectedFolder = Find(Roots, file.DirectoryId); SelectedRow = Rows.FirstOrDefault(r => r.Item == file); }
        else if (Model.FolderSources.FirstOrDefault(f => f.Id == itemId) is { } link) { SelectedFolder = Find(Roots, link.DirectoryId); SelectedLink = link; }
        else SelectedFolder = Find(Roots, itemId) ?? SelectedFolder;
    }

    // ---- Tree --------------------------------------------------------------------------------------------------------------

    /// <summary>Updates the tree in place so expansion and selection survive.</summary>
    private void BuildTree()
    {
        var ids = Model.Directories.Select(d => d.Id).ToHashSet();
        var children = Model.Directories.Where(d => d.Id != DirectoryExtensions.Root).ToLookup(d => d.ParentId is { } p && p != DirectoryExtensions.Root && p != d.Id && ids.Contains(p) ? p : "");
        var counts = Model.Files.CountBy(f => f.DirectoryId).ToDictionary();
        var seen = new HashSet<string>();
        Merge(Roots, "");
        void Merge(ObservableCollection<FolderNode> nodes, string parent)
        {
            var wanted = children[parent].Where(d => seen.Add(d.Id)).OrderBy(d => WellKnownFolders.Find(d.Id) is null).ThenBy(d => d.Label(), StringComparer.CurrentCultureIgnoreCase).ToList();
            for (var i = nodes.Count - 1; i >= 0; i--) if (!wanted.Contains(nodes[i].Item)) nodes.RemoveAt(i);
            for (var i = 0; i < wanted.Count; i++)
            {
                var node = nodes.FirstOrDefault(n => n.Item == wanted[i]);
                if (node is null) nodes.Insert(i, node = new(wanted[i], wanted[i].Label()));
                else if (nodes.IndexOf(node) != i) nodes.Move(nodes.IndexOf(node), i);
                node.Name = node.Item.Label();
                node.FileCount = counts.GetValueOrDefault(node.Id);
                Merge(node.Children, node.Id);
            }
        }
    }

    public static FolderNode? Find(IEnumerable<FolderNode> nodes, string id)
    {
        foreach (var node in nodes) if (node.Id == id) return node; else if (Find(node.Children, id) is { } found) { node.IsExpanded = true; return found; }
        return null;
    }

    private void RefreshRows()
    {
        var selected = SelectedRow;
        var result = new List<FileRow>();
        var search = SearchText.Trim();
        foreach (var f in Model.Files.Where(f => search.Length > 0 ? f.Name.Contains(search, StringComparison.OrdinalIgnoreCase) : f.DirectoryId == SelectedFolder?.Id))
        {
            var info = f.SourcePath.Length > 0 ? new FileInfo(Workspace.Paths.Resolve(f.SourcePath)) : null;
            result.Add(new(f, f.Name, info is { Exists: true } ? info.Length : f.Size, f.Version ?? "", f.SourcePath.Length == 0 ? "In the package" : info is { Exists: true } ? f.SourcePath : "Missing: " + f.SourcePath, null));
        }
        foreach (var link in Model.FolderSources.Where(l => search.Length > 0 || l.DirectoryId == SelectedFolder?.Id))
        {
            var folder = Workspace.Paths.Resolve(link.SourceFolder);
            foreach (var path in ProjectResolver.EnumerateFiles(link, folder).Where(p => search.Length == 0 || p.Contains(search, StringComparison.OrdinalIgnoreCase)).Take(5000))
                result.Add(new(null, path.Replace('/', '\\'), new FileInfo(Path.Combine(folder, path)).Length, "", link.SourceFolder, link));
        }
        Rows = [.. result.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
        Links = search.Length > 0 ? [] : [.. Model.FolderSources.Where(l => l.DirectoryId == SelectedFolder?.Id)];
        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => r.Item == selected.Item && r.Name == selected.Name && r.Link == selected.Link);
        if (SelectedLink is not null && !Model.FolderSources.Contains(SelectedLink)) SelectedLink = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(FolderPath));
    }

    private void Refresh() { BuildTree(); RefreshRows(); }

    /// <summary>Opens the permissions of the selected file, or of the folder when no file is selected.</summary>
    [RelayCommand] private void FilePermissions() { if (SelectedFile is { } file) EditPermissions(PermissionTarget.File, file.Id); }
    [RelayCommand(CanExecute = nameof(CanSecureFolder))] private void FolderPermissions() => EditPermissions(PermissionTarget.Folder, SelectedFolder!.Id);
    private bool CanSecureFolder() => SelectedFolder is { IsWellKnown: false };
    private void EditPermissions(PermissionTarget target, string id) { Workspace.NavigateTo("permissions"); Workspace.Page<PermissionsPage>()!.EditFor(target, id); }

    // ---- Adding --------------------------------------------------------------------------------------------------------------

    private string TargetFolder => SelectedFolder?.Id ?? Model.GetOrAddDirectory(PackageProject.InstallDirId).Id;

    [RelayCommand]
    private async Task AddFiles() => AddPaths(await Shell.PickFilesAsync("Add files", true, FileKind.Any));

    /// <summary>Adds a folder that is read again at every build, so new files are picked up automatically.</summary>
    [RelayCommand]
    private async Task LinkFolder()
    {
        if (await Shell.PickFolderAsync("Choose a folder to keep in sync") is { } folder) Link(folder);
    }

    private void Link(string folder)
    {
        var link = new FolderSource { Id = Names.UniqueId(Path.GetFileName(folder.TrimEnd('\\', '/')) + "_files", Model.FolderSources.Select(f => f.Id)), SourceFolder = Workspace.Relative(folder), DirectoryId = TargetFolder };
        Model.FolderSources.Add(link);
        Refresh();
        SelectedLink = link;
    }

    [RelayCommand]
    private async Task CopyFolder()
    {
        if (await Shell.PickFolderAsync("Choose a folder to add") is { } folder) AddPaths([folder]);
    }

    /// <summary>Handles files and folders dropped from Explorer.</summary>
    public async Task DropAsync(IReadOnlyList<string> paths)
    {
        var folders = paths.Where(Directory.Exists).ToList();
        if (CanLink && folders.Count > 0)
        {
            var answer = await Shell.AskAsync(folders.Count == 1 ? $"Add {Path.GetFileName(folders[0])}" : $"Add {folders.Count} folders",
                "Keep in sync puts the folder's contents here and collects new files at every build. Add once lists the files as they are now.", "Keep in sync", "Add once", "Cancel");
            if (answer is 2 or -1) return;
            if (answer == 0) { foreach (var folder in folders) Link(folder); paths = [.. paths.Except(folders)]; }
        }
        AddPaths(paths);
    }

    public void AddPaths(IReadOnlyList<string> paths)
    {
        var target = TargetFolder;
        var ids = Model.Files.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        FileItem? last = null;
        foreach (var path in paths) if (Directory.Exists(path)) AddTree(path, Model.GetOrAddChild(target, Path.GetFileName(path.TrimEnd('\\', '/'))).Id); else if (File.Exists(path)) Add(path, target);
        Refresh();
        if (last is not null && paths.Count == 1) SelectedRow = Rows.FirstOrDefault(r => r.Item == last);

        void AddTree(string folder, string directory)
        {
            foreach (var file in Directory.EnumerateFiles(folder)) Add(file, directory);
            foreach (var child in Directory.EnumerateDirectories(folder)) AddTree(child, Model.GetOrAddChild(directory, Path.GetFileName(child)).Id);
        }
        void Add(string path, string directory)
        {
            var name = Path.GetFileName(path);
            if (Model.Files.FirstOrDefault(f => f.DirectoryId == directory && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } existing) { last = existing; Replace(existing, path); return; }
            var id = Names.UniqueId(name, ids);
            ids.Add(id);
            Model.Files.Add(last = new() { Id = id, Name = name, DirectoryId = directory, SourcePath = Workspace.Relative(path), Size = new FileInfo(path).Length });
        }
    }

    private void Replace(FileItem file, string path) => (file.SourcePath, file.Size, file.Version) = (Workspace.Relative(path), new FileInfo(path).Length, null);

    // ---- Editing -------------------------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task ReplaceFile()
    {
        if (SelectedFile is not { } file || (await Shell.PickFilesAsync($"Replace {file.Name}", false, FileKind.Any)).FirstOrDefault() is not { } path) return;
        Replace(file, path);
        RefreshRows();
    }

    [RelayCommand]
    private void RemoveFiles()
    {
        var files = Selection.Select(r => r.Item).OfType<FileItem>().ToList();
        if (files.Count == 0) { if (SelectedLink is not null) RemoveLink(SelectedLink); return; }
        foreach (var file in files) Model.Files.Remove(file);
        SelectedRow = null;
        Refresh();
    }

    [RelayCommand] private void EditLink(FolderSource link) { SelectedRow = null; SelectedLink = link; }
    [RelayCommand] private void RemoveLink(FolderSource link) { Model.FolderSources.Remove(link); SelectedRow = null; SelectedLink = null; Refresh(); }
    [RelayCommand] private async Task ChangeLinkFolder() { if (SelectedLink is { } link && await Shell.PickFolderAsync("Choose a folder to keep in sync") is { } folder) { link.SourceFolder = Workspace.Relative(folder); RefreshRows(); } }

    [RelayCommand]
    private async Task NewFolder()
    {
        if (await Shell.PromptAsync("New folder", $"Name of the folder inside {Model.GetDisplayPath(TargetFolder)}", "", "Create") is not { Length: > 0 } name) return;
        var id = TargetFolder;
        foreach (var part in name.Split('\\', '/').Where(p => p.Trim().Length > 0)) id = Model.GetOrAddChild(id, Names.FileSystemSafe(part.Trim())).Id;
        BuildTree();
        SelectedFolder = Find(Roots, id);
    }

    private bool CanRename() => SelectedFolder is { IsWellKnown: false };
    [RelayCommand(CanExecute = nameof(CanRename))]
    private async Task RenameFolder()
    {
        if (SelectedFolder is not { } node || await Shell.PromptAsync("Rename folder", "New name", node.Item.Name, "Rename") is not { Length: > 0 } name) return;
        node.Item.Name = Names.FileSystemSafe(name);
        Refresh();
    }

    private bool CanRemoveFolder() => SelectedFolder is { IsInstallFolder: false };
    [RelayCommand(CanExecute = nameof(CanRemoveFolder))]
    private async Task RemoveFolder()
    {
        if (SelectedFolder is not { } node) return;
        var all = new HashSet<string>();
        Collect(node);
        if (all.Contains(PackageProject.InstallDirId)) { Shell.Notify("The install folder is inside this folder, so it cannot be removed."); return; }
        var files = Model.Files.Where(f => all.Contains(f.DirectoryId)).ToList();
        if (Model.Shortcuts.Any(s => all.Contains(s.DirectoryId))) { Shell.Notify("A shortcut is placed in this folder. Move or remove the shortcut first."); return; }
        if (files.Count > 0 && await Shell.AskAsync($"Remove {node.Name}?", $"{files.Count} file{(files.Count == 1 ? " is" : "s are")} removed from the package with it. Files on disk are not touched.", "Remove", "Cancel") != 0) return;
        foreach (var file in files) Model.Files.Remove(file);
        foreach (var link in Model.FolderSources.Where(f => all.Contains(f.DirectoryId)).ToList()) Model.FolderSources.Remove(link);
        foreach (var directory in Model.Directories.Where(d => all.Contains(d.Id)).ToList()) Model.Directories.Remove(directory);
        BuildTree();
        SelectedFolder = Find(Roots, PackageProject.InstallDirId) ?? Roots.FirstOrDefault();
        void Collect(FolderNode n) { all.Add(n.Id); foreach (var c in n.Children) Collect(c); }
    }

    public IReadOnlyList<WellKnownFolder> Locations => WellKnownFolders.All;
    [RelayCommand]
    private void AddLocation(WellKnownFolder folder)
    {
        var item = Model.GetOrAddDirectory(folder.Id);
        BuildTree();
        SelectedFolder = Find(Roots, item.Id);
    }

    [RelayCommand]
    private async Task ExtractSelected()
    {
        var files = Selection.Select(r => r.Item).OfType<FileItem>().ToList();
        if (files.Count == 0) return;
        if (await Shell.PickFolderAsync("Extract to") is { } folder && await ExtractAsync(files, folder, false)) Shell.OpenInExplorer(folder);
    }

    /// <summary>Copies packaged files to a folder, keeping the folder structure when asked.</summary>
    public Task<bool> ExtractAsync(IReadOnlyCollection<FileItem> files, string folder, bool keepFolders)
    {
        var targets = files.ToDictionary(f => f.Id, f => keepFolders
            ? Path.Combine([folder, .. Model.GetDirectoryChain(f.DirectoryId).Where(d => d.Id != DirectoryExtensions.Root && !(Workspace.Document is MsixDocument && d.Id == PackageProject.InstallDirId)).Select(d => Names.FileSystemSafe(d.Label())), Names.FileSystemSafe(f.Name)])
            : Path.Combine(folder, Names.FileSystemSafe(f.Name)));
        return Shell.RunAsync("Extracting files", (_, cancel) => Task.Run(() =>
        {
            if (Workspace.Document is MsiDocument msi) msi.ExtractFiles(f => targets.GetValueOrDefault(f.Id), cancel);
            else if (Workspace.Document is MsixDocument msix) msix.ExtractFiles(f => targets.GetValueOrDefault(f.Id));
        }, cancel));
    }
}
