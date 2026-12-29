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

/// <param name="Mirror">The mirrored directory.</param>
/// <param name="Path">A folder in it, with forward slashes. Empty for the directory itself.</param>
public sealed record MirrorPlace(FolderSource Mirror, string Path);

/// <summary>A folder whose place comes from a custom action. The parts before the depth lead to where it is being looked at.</summary>
public sealed record SetPlace(DirectoryItem Item, string[] Parts, int Depth);

/// <summary>A folder in the tree: one of the project, one that only exists because a directory is mirrored, or both.</summary>
public sealed partial class FolderNode(string name) : ObservableObject, ITreeNode
{
    /// <summary>The folder in the project. Null when it only comes from a mirrored directory, or leads to a folder that a custom action puts there.</summary>
    public DirectoryItem? Item { get; set; }
    public IReadOnlyList<MirrorPlace> Mirrors { get; set; } = [];
    public string Id => Item?.Id ?? (Mirrors.Count > 0 ? $"{Mirrors[0].Mirror.Id}/{Mirrors[0].Path}" : "path:" + Place);
    /// <summary>All folders of the package that are this place. An opened package can have several for one.</summary>
    public IReadOnlyList<DirectoryItem> Same { get; set; } = [];
    public bool Holds(string id) => Id == id || Same.Any(d => d.Id == id);
    /// <summary>The path, such as ProgramFiles64Folder\Contoso, when the opened package has no folder of its own for it.</summary>
    public string? Place { get; set; }
    /// <summary>Whether a custom action of the opened package decides about its name.</summary>
    public bool IsSet { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = name;
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    [ObservableProperty] public partial int FileCount { get; set; }
    [ObservableProperty] public partial bool IsMirrored { get; set; }
    [ObservableProperty] public partial bool HasPermissions { get; set; }
    public bool IsInstallFolder => Item?.Id == PackageProject.InstallDirId;
    public bool IsWellKnown => WellKnownFolders.Find(Item?.Id ?? Place) is not null;
    /// <summary>Whether its name comes from the disk.</summary>
    public bool IsPartOfMirror => Mirrors.Any(m => m.Path.Length > 0);
    internal IReadOnlyList<SetPlace> Inside { get; set; } = [];
    public ObservableCollection<FolderNode> Children { get; } = [];
    IReadOnlyList<ITreeNode> ITreeNode.Below => Children;
}

/// <summary>A line in the file list: a single file, or one found in a mirrored directory.</summary>
public sealed record FileRow(FileItem? Item, string Name, long Size, string Version, string Source, FolderSource? Link, bool HasPermissions = false)
{
    public bool IsLinked => Link is not null;
}

public sealed partial class FilesPage : PageViewModel
{
    public FilesPage(WorkspaceViewModel workspace) : base(workspace)
    {
        BuildTree();
        foreach (var root in Roots) LongTree.OpenSingles(root);
        SelectedFolder = Usual();
    }

    /// <summary>What is open at first: the install folder, or else the first one with files.</summary>
    private FolderNode? Usual() => Find(Roots, PackageProject.InstallDirId) ?? (FirstWithFiles(Roots) is { } first ? Find(Roots, first.Id) : Roots.FirstOrDefault());

    /// <summary>Opens the same folders as on the page that this one replaces.</summary>
    public void OpenLike(FilesPage old)
    {
        var open = new HashSet<string>();
        Collect(old.Roots);
        Apply(Roots);
        void Collect(IEnumerable<FolderNode> nodes) { foreach (var node in nodes) { if (node.IsExpanded) open.Add(node.Id); Collect(node.Children); } }
        void Apply(IEnumerable<FolderNode> nodes) { foreach (var node in nodes) { node.IsExpanded = open.Contains(node.Id); Apply(node.Children); } }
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
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TreeSelection))] public partial FolderNode? SelectedFolder { get; set; }
    /// <summary>For the tree, which reports "nothing" whenever it is taken off the screen.</summary>
    public FolderNode? TreeSelection { get => SelectedFolder; set { if (value is not null) SelectedFolder = value; } }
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
    partial void OnSelectedLinkChanged(FolderSource? value) { NotifyReplacement(); ShowPermissions(); }

    public bool HasSelection => SelectedFile is not null || SelectedLink is not null || IsFolderShown;
    public bool IsEmpty => Rows.Count == 0 && Links.Count == 0;
    public string FolderPath => SearchText.Length > 0 ? "Search results" : SelectedFolder switch
    {
        null => "", { Item: { } item } => Model.GetDisplayPath(item.Id),
        { Mirrors: [var place, ..] } => $"{Model.GetDisplayPath(place.Mirror.DirectoryId)}\\{place.Path.Replace('/', '\\')}",
        { Place: { } path } => string.Join('\\', path.Split('\\').Select((p, i) => i == 0 ? WellKnownFolders.Find(p)?.DisplayName ?? p : p)), _ => ""
    };
    /// <summary>Rows selected in the grid; the view keeps this up to date.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ExtractLabel)), NotifyCanExecuteChangedFor(nameof(ExtractSelectedCommand))]
    public partial IReadOnlyList<FileRow> Selection { get; set; } = [];
    public string ExtractLabel => Selection.Count switch { 0 => "Extract selected", 1 => "Extract file", var n => $"Extract {n} files" };

    partial void OnSelectedFolderChanged(FolderNode? value) { folderShown = null; if (value is not null) { SearchText = ""; SelectedLink = null; } RefreshRows(); NotifyFolder(); ShowPermissions(); }
    partial void OnSearchTextChanged(string value) { RefreshRows(); ShowPermissions(); }
    partial void OnSelectedRowChanged(FileRow? value) { if (value is not null) SelectedLink = value.Link; NotifyReplacement(); ShowPermissions(); }

    private void NotifyFolder() { RenameFolderCommand.NotifyCanExecuteChanged(); RemoveFolderCommand.NotifyCanExecuteChanged(); FolderPermissionsCommand.NotifyCanExecuteChanged(); }

    public override void Activated() { BuildTree(); RefreshRows(); Permissions?.Activated(); ShowPermissions(); _ = Workspace.CheckMirrorsAsync(); }
    public override void ProjectChanged() { base.ProjectChanged(); if (!IsCurrent) return; BuildTree(); RefreshRows(); ShowPermissions(); }
    public override void Touched() => Permissions?.Touched();
    public override void Reveal(string itemId)
    {
        if (Model.Files.FirstOrDefault(f => f.Id == itemId) is { } file) { SelectedFolder = Find(Roots, file.DirectoryId); SelectedRow = Rows.FirstOrDefault(r => r.Item == file); }
        else if (Model.FolderSources.FirstOrDefault(f => f.Id == itemId) is { } link) { SelectedFolder = Find(Roots, link.DirectoryId); SelectedLink = link; }
        else SelectedFolder = Find(Roots, itemId) ?? SelectedFolder;
    }

    // ---- Tree --------------------------------------------------------------------------------------------------------------

    /// <summary>The files and subfolders of a mirrored directory, by folder. Empty when the directory is missing.</summary>
    private sealed class MirrorContents
    {
        private readonly Dictionary<string, List<string>> files = new(StringComparer.OrdinalIgnoreCase), folders = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<string> All { get; }

        public MirrorContents(FolderSource mirror, string folder)
        {
            All = [.. ProjectResolver.EnumerateFiles(mirror, folder)];
            foreach (var path in All) { var parent = Parent(path); AddTo(files, parent, path); AddFolder(parent); }
            foreach (var path in ProjectResolver.EnumerateEmptyFolders(mirror, folder)) AddFolder(path);
        }
        public IReadOnlyList<string> Files(string folder) => files.GetValueOrDefault(folder) ?? [];
        public IReadOnlyList<string> Folders(string folder) => folders.GetValueOrDefault(folder) ?? [];
        private readonly HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
        private void AddFolder(string path) { if (path.Length == 0 || !known.Add(path)) return; AddTo(folders, Parent(path), path); AddFolder(Parent(path)); }
        private static string Parent(string path) => path.LastIndexOf('/') is >= 0 and var i ? path[..i] : "";
        private static void AddTo(Dictionary<string, List<string>> map, string key, string value) { if (!map.TryGetValue(key, out var list)) map[key] = list = []; list.Add(value); }
    }
    private Dictionary<string, MirrorContents> contents = [];

    /// <summary>Reads mirrored directories and updates the tree in place so expansion and selection survive.</summary>
    private void BuildTree()
    {
        contents = Model.FolderSources.DistinctBy(l => l.Id).ToDictionary(l => l.Id, l => new MirrorContents(l, Workspace.Paths.Resolve(l.SourceFolder)));
        var ids = Model.Directories.Select(d => d.Id).ToHashSet();
        // Folders with the name "." are the same place as the one around them, so they are shown as one.
        var same = Model.Directories.Where(d => d.Name == ".").Select(d => (Item: d, Of: Model.GetSameFolder(d))).Where(p => p.Of != p.Item).ToDictionary(p => p.Item.Id, p => p.Of);
        var members = Model.Directories.Where(d => same.ContainsKey(d.Id)).ToLookup(d => same[d.Id].Id);
        var children = Model.Directories.Where(d => d.Id != DirectoryExtensions.Root && !same.ContainsKey(d.Id)).ToLookup(d => d.ParentId is { } p && p != DirectoryExtensions.Root && p != d.Id && ids.Contains(p) ? same.GetValueOrDefault(p)?.Id ?? p : "");
        var counts = Model.Files.CountBy(f => f.DirectoryId).ToDictionary();
        var secured = Model.Permissions.Where(p => p.Target == PermissionTarget.Folder).Select(p => p.TargetId).ToHashSet();
        var mirrors = Model.FolderSources.ToLookup(l => l.DirectoryId, l => new MirrorPlace(l, ""));
        var seen = new HashSet<string>();
        // Folders that a custom action of an opened package puts somewhere else are shown there.
        var set = Workspace.IsProject ? [] : Model.Directories.Select(d => new SetPlace(d, Model.FindSetPath(d)?.Split('\\') ?? [], 0)).Where(s => s.Parts.Length > 0).ToList();
        var moved = set.Select(s => s.Item).ToHashSet();
        Merge(Roots, "", [], set);
        void Merge(ObservableCollection<FolderNode> nodes, string? parent, IReadOnlyList<MirrorPlace> places, IReadOnlyList<SetPlace> inside)
        {
            // Subfolders on the disk join a folder of the project that has the same name.
            var below = places.SelectMany(p => contents[p.Mirror.Id].Folders(p.Path).Select(f => p with { Path = f })).GroupBy(p => p.Path[(p.Path.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var wanted = new List<(DirectoryItem? Item, string Name, IReadOnlyList<MirrorPlace> Places, IReadOnlyList<SetPlace> Inside, bool IsSet)>();
            if (parent is not null)
                foreach (var d in children[parent].Where(d => !moved.Contains(d) && seen.Add(d.Id)))
                    wanted.Add((d, d.Label(), below.Remove(d.Name, out var onDisk) ? [.. onDisk, .. mirrors[d.Id]] : [.. mirrors[d.Id]], [], false));
            wanted.AddRange(below.Select(b => ((DirectoryItem?)null, b.Key, (IReadOnlyList<MirrorPlace>)b.Value, (IReadOnlyList<SetPlace>)[], false)));
            foreach (var group in inside.GroupBy(s => s.Parts[s.Depth], StringComparer.OrdinalIgnoreCase))
            {
                foreach (var end in group.Where(s => s.Depth == s.Parts.Length - 1 && seen.Add(s.Item.Id))) wanted.Add((end.Item, end.Parts[^1], [.. mirrors[end.Item.Id]], [], true));
                List<SetPlace> further = [.. group.Where(s => s.Depth < s.Parts.Length - 1).Select(s => s with { Depth = s.Depth + 1 })];
                if (further.Count == 0) continue;
                var name = WellKnownFolders.Find(group.Key)?.DisplayName ?? group.Key;
                var there = wanted.FindIndex(w => w.Item?.Id == group.Key || (WellKnownFolders.Find(group.Key) is null && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
                if (there >= 0) wanted[there] = wanted[there] with { Inside = further }; else wanted.Add((null, name, [], further, false));
            }
            wanted = [.. wanted.OrderBy(w => WellKnownFolders.Find(w.Item?.Id ?? PlaceOf(w.Inside)) is null).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)];
            var old = nodes.ToHashSet();
            var had = nodes.ToHashSet();
            var byItem = nodes.Where(n => n.Item is not null).ToLookup(n => n.Item!);
            var byName = nodes.ToLookup(n => n.Name, StringComparer.OrdinalIgnoreCase);
            var now = new List<FolderNode>();
            foreach (var (top, name, own, further, isSet) in wanted)
            {
                List<DirectoryItem> all = top is null ? [] : [top, .. members[top.Id]];
                // The innermost is the one that the package installs to.
                var item = top is null || WellKnownFolders.Find(top.Id) is not null ? top : all.FirstOrDefault(d => d.Id == PackageProject.InstallDirId) ?? all[^1];
                // A mirrored folder becomes one of the project when something is added to it.
                var node = (item is null ? null : byItem[item].FirstOrDefault(old.Contains)) ?? byName[name].FirstOrDefault(n => old.Contains(n) && (n.Item is null || item is null));
                if (node is null) node = new(name); else old.Remove(node);
                (node.Item, node.Same, node.Name, node.Mirrors, node.IsMirrored) = (item, all, name, own, own.Any(p => p.Path.Length > 0));
                (node.Place, node.IsSet, node.Inside) = (item is null ? PlaceOf(further) : null, isSet, further);
                node.HasPermissions = all.Any(d => secured.Contains(d.Id));
                node.FileCount = all.Sum(d => counts.GetValueOrDefault(d.Id)) + own.Sum(p => contents[p.Mirror.Id].Files(p.Path).Count);
                now.Add(node);
            }
            for (var i = nodes.Count - 1; i >= 0; i--) if (old.Contains(nodes[i])) nodes.RemoveAt(i);
            for (var i = 0; i < now.Count; i++)
                if (i >= nodes.Count || nodes[i] != now[i]) { if (had.Contains(now[i])) nodes.Move(nodes.IndexOf(now[i]), i); else nodes.Insert(i, now[i]); }
            foreach (var node in now) Merge(node.Children, node.Same.FirstOrDefault()?.Id, node.Mirrors, node.Inside);
        }
        if (SelectedFolder is { } open && !Contains(Roots, open)) SelectedFolder = Find(Roots, open.Id) ?? Usual();
        static string? PlaceOf(IReadOnlyList<SetPlace> inside) => inside.Count == 0 ? null : string.Join('\\', inside[0].Parts.Take(inside[0].Depth));
        static bool Contains(IEnumerable<FolderNode> nodes, FolderNode node) => nodes.Any(n => n == node || Contains(n.Children, node));
    }

    private static FolderNode? FirstWithFiles(IEnumerable<FolderNode> nodes) => nodes.Select(n => n.FileCount > 0 ? n : FirstWithFiles(n.Children)).FirstOrDefault(n => n is not null);

    public static FolderNode? Find(IEnumerable<FolderNode> nodes, string id)
    {
        foreach (var node in nodes) if (node.Holds(id)) return node; else if (Find(node.Children, id) is { } found) { node.IsExpanded = true; return found; }
        return null;
    }

    private void RefreshRows()
    {
        var selected = SelectedRow;
        var result = new List<FileRow>();
        var search = SearchText.Trim();
        var here = SelectedFolder?.Same.Select(d => d.Id).ToHashSet() ?? [];
        var secured = Model.Permissions.Where(p => p.Target == PermissionTarget.File).Select(p => p.TargetId).ToHashSet();
        foreach (var f in Model.Files.Where(f => search.Length > 0 ? f.Name.Contains(search, StringComparison.OrdinalIgnoreCase) : here.Contains(f.DirectoryId)))
        {
            var info = f.SourcePath.Length > 0 ? new FileInfo(Workspace.Paths.Resolve(f.SourcePath)) : null;
            result.Add(new(f, f.Name, info is { Exists: true } ? info.Length : f.Size, f.Version ?? "", f.SourcePath.Length == 0 ? "In the package" : info is { Exists: true } ? f.SourcePath : "Missing: " + f.SourcePath, null, secured.Contains(f.Id)));
        }
        // A file listed on its own takes the place of the mirrored one, here as in the package.
        var own = result.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var places = search.Length > 0 ? Model.FolderSources.Select(l => new MirrorPlace(l, "")) : SelectedFolder?.Mirrors ?? [];
        foreach (var (link, path) in places.Where(p => contents.ContainsKey(p.Mirror.Id)))
        {
            var folder = Workspace.Paths.Resolve(link.SourceFolder);
            var files = search.Length > 0 ? contents[link.Id].All.Where(p => p.Contains(search, StringComparison.OrdinalIgnoreCase)) : contents[link.Id].Files(path);
            foreach (var file in files.Take(5000))
            {
                var name = search.Length > 0 ? file.Replace('/', '\\') : Path.GetFileName(file);
                // It may have gone since the directory was read.
                if ((search.Length > 0 || !own.Contains(name)) && new FileInfo(Path.Combine(folder, file)) is { Exists: true } info) result.Add(new(null, name, info.Length, "", path.Length > 0 && search.Length == 0 ? Path.Combine(link.SourceFolder, path.Replace('/', '\\')) : link.SourceFolder, link));
            }
        }
        // The same rows stay, or the box that the user is typing in would lose the focus.
        List<FileRow> rows = [.. result.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
        if (!rows.SequenceEqual(Rows)) Rows = rows;
        Links = search.Length > 0 ? [] : [.. SelectedFolder?.Mirrors.Select(m => m.Mirror).Distinct() ?? []];
        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => r.Item == selected.Item && r.Name == selected.Name && r.Link == selected.Link);
        if (SelectedLink is not null && !Model.FolderSources.Contains(SelectedLink)) SelectedLink = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(FolderPath));
    }

    private void Refresh() { BuildTree(); RefreshRows(); NotifyFolder(); }

    // ---- Permissions -----------------------------------------------------------------------------------------------------------

    /// <summary>The editor of the Permissions page, which this page shows for the selected file or folder.</summary>
    public PermissionsPage? Permissions => Workspace.Page<PermissionsPage>();
    [ObservableProperty] public partial bool HasPermissions { get; set; }
    /// <summary>What the user chose for this folder. Until then, only a folder that has permissions shows them.</summary>
    private bool? folderShown;
    public bool IsFolderShown => SelectedFile is null && SelectedLink is null && SearchText.Length == 0 && Workspace.ShowMsi && CanSecureFolder() && (folderShown ?? SelectedFolder!.HasPermissions);
    public bool CanSetPermissions => Workspace.ShowMsi && (SelectedFile is not null || IsFolderShown);

    /// <summary>Shows or hides the permissions of the folder beside the list.</summary>
    [RelayCommand(CanExecute = nameof(CanSecureFolder))]
    private void FolderPermissions()
    {
        folderShown = !IsFolderShown;
        SelectedRow = null;
        SelectedLink = null;
        ShowPermissions();
    }
    private bool CanSecureFolder() => SelectedFolder is { IsWellKnown: false };

    [RelayCommand]
    private void ChangePermissions()
    {
        if (!CanSetPermissions) return;
        if (SelectedFile is { } file) Permissions!.EditFor(PermissionTarget.File, file.Id);
        else { folderShown = true; Permissions!.EditFor(PermissionTarget.Folder, TargetFolder); }
        Refresh();
        ShowPermissions();
    }

    [RelayCommand]
    private void RemovePermissions()
    {
        if (!HasPermissions) return;
        if (SelectedFile is null) folderShown = true;
        Permissions!.Editor.RemoveCommand.Execute(null);
        Refresh();
        ShowPermissions();
    }

    /// <summary>Points the editor at what is selected here.</summary>
    public void ShowPermissions()
    {
        var item = !CanSetPermissions ? null : SelectedFile is { } file ? Permissions?.Find(PermissionTarget.File, file.Id) : Permissions?.Find(PermissionTarget.Folder, SelectedFolder!.Id);
        if (item is not null && Permissions!.Editor.Selected != item) Permissions.Editor.SelectById(item.Id);
        HasPermissions = item is not null;
        foreach (var name in (string[])[nameof(Permissions), nameof(IsFolderShown), nameof(CanSetPermissions), nameof(HasSelection)]) OnPropertyChanged(name);
    }

    private void Forget(IReadOnlyCollection<FileItem> files)
    {
        Permissions?.RemoveFor(PermissionTarget.File, files.Select(f => f.Id).ToHashSet());
        foreach (var file in files) Model.Files.Remove(file);
    }

    // ---- Adding --------------------------------------------------------------------------------------------------------------

    /// <summary>Where added things go. In a mirrored subfolder that makes the folder part of the project.</summary>
    private string TargetFolder => SelectedFolder switch
    {
        { Item: { } item } => item.Id,
        { Mirrors: [var place, ..] } => place.Path.Split('/').Aggregate(place.Mirror.DirectoryId, (id, name) => Model.GetOrAddChild(id, name).Id),
        { Place: { } path } => Model.GetOrAddDirectory(path).Id,
        _ => Model.GetOrAddDirectory(PackageProject.InstallDirId).Id
    };

    [RelayCommand]
    private async Task AddFiles() => AddPaths(await Shell.PickFilesAsync("Add files", true, FileKind.Any));

    /// <summary>Mirrors a directory with all its subfolders. It is read again at every build, so new files are picked up automatically.</summary>
    [RelayCommand]
    private async Task LinkFolder()
    {
        if (await Shell.PickFolderAsync("Choose a directory to mirror") is { } folder) Link(folder);
    }

    private void Link(string folder)
    {
        var link = new FolderSource { Id = Names.UniqueId(Path.GetFileName(folder.TrimEnd('\\', '/')) + "_files", Model.FolderSources.Select(f => f.Id)), SourceFolder = Workspace.Relative(folder), DirectoryId = TargetFolder };
        Model.FolderSources.Add(link);
        Refresh();
        SelectedFolder?.IsExpanded = true;
        _ = Workspace.CheckMirrorsAsync();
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
                "Mirror puts the contents and all subfolders here, and picks up changes at every build. Add once lists the files as they are now.", "Mirror", "Add once", "Cancel");
            if (answer is 2 or -1) return;
            if (answer == 0) { foreach (var folder in folders) Link(folder); paths = [.. paths.Except(folders)]; }
        }
        AddPaths(paths);
    }

    public void AddPaths(IReadOnlyList<string> paths)
    {
        var target = TargetFolder;
        var ids = Model.Files.Select(f => f.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Looking through all files for each new one takes long when there are thousands.
        var known = new Dictionary<(string, string), FileItem>();
        foreach (var file in Model.Files) known.TryAdd((file.DirectoryId, file.Name.ToUpperInvariant()), file);
        FileItem? last = null;
        foreach (var path in paths) if (Directory.Exists(path)) AddTree(path, Model.GetOrAddChild(target, Path.GetFileName(path.TrimEnd('\\', '/'))).Id); else if (File.Exists(path)) Add(path, target);
        Refresh();
        if (paths.Any(Directory.Exists)) SelectedFolder?.IsExpanded = true;
        if (last is not null && paths.Count == 1) SelectedRow = Rows.FirstOrDefault(r => r.Item == last);

        void AddTree(string folder, string directory)
        {
            foreach (var file in Directory.EnumerateFiles(folder)) Add(file, directory);
            foreach (var child in Directory.EnumerateDirectories(folder)) AddTree(child, Model.GetOrAddChild(directory, Path.GetFileName(child)).Id);
        }
        void Add(string path, string directory)
        {
            var name = Path.GetFileName(path);
            if (known.TryGetValue((directory, name.ToUpperInvariant()), out var existing)) { last = existing; Replace(existing, path); return; }
            var id = Names.UniqueId(name, ids);
            ids.Add(id);
            Model.Files.Add(last = new() { Id = id, Name = name, DirectoryId = directory, SourcePath = Workspace.Relative(path), Size = new FileInfo(path).Length });
            known[(directory, name.ToUpperInvariant())] = last;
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
        Forget(files);
        SelectedRow = null;
        Refresh();
    }

    [RelayCommand] private void EditLink(FolderSource link) { SelectedRow = null; SelectedLink = link; }
    [RelayCommand] private void RemoveLink(FolderSource link) { Model.FolderSources.Remove(link); SelectedRow = null; SelectedLink = null; Refresh(); }
    [RelayCommand] private async Task ChangeLinkFolder() { if (SelectedLink is { } link && await Shell.PickFolderAsync("Choose a directory to mirror") is { } folder) { link.SourceFolder = Workspace.Relative(folder); Refresh(); _ = Workspace.CheckMirrorsAsync(); } }

    [RelayCommand]
    private async Task NewFolder()
    {
        if (await Shell.PromptAsync("New folder", $"Name of the folder inside {FolderPath}", "", "Create") is not { Length: > 0 } name) return;
        var id = TargetFolder;
        foreach (var part in name.Split('\\', '/').Where(p => p.Trim().Length > 0)) id = Model.GetOrAddChild(id, Names.FileSystemSafe(part.Trim())).Id;
        BuildTree();
        SelectedFolder = Find(Roots, id);
    }

    private bool CanRename() => SelectedFolder is { IsWellKnown: false, IsPartOfMirror: false, IsSet: false, Item: not null };
    [RelayCommand(CanExecute = nameof(CanRename))]
    private async Task RenameFolder()
    {
        if (SelectedFolder is not { Same: [var item, ..] } || await Shell.PromptAsync("Rename folder", "New name", item.Name, "Rename") is not { Length: > 0 } name) return;
        item.Name = Names.FileSystemSafe(name);
        Refresh();
    }

    private bool CanRemoveFolder() => SelectedFolder is { IsInstallFolder: false, IsPartOfMirror: false, Place: null };
    [RelayCommand(CanExecute = nameof(CanRemoveFolder))]
    private async Task RemoveFolder()
    {
        if (SelectedFolder is not { } node) return;
        var all = new HashSet<string>();
        Collect(node);
        if (all.Contains(PackageProject.InstallDirId)) { Shell.Notify("The install folder is inside this folder, so it cannot be removed."); return; }
        var files = Model.Files.Where(f => all.Contains(f.DirectoryId)).ToList();
        if (Model.Shortcuts.Any(s => all.Contains(s.DirectoryId))) { Shell.Notify("A shortcut is placed in this folder. Move or remove the shortcut first."); return; }
        if (Model.Links.Any(l => all.Contains(l.DirectoryId))) { Shell.Notify("A link is placed in this folder. Remove it on the page Junctions and symlinks first."); return; }
        if (files.Count > 0 && await Shell.AskAsync($"Remove {node.Name}?", $"{files.Count} file{(files.Count == 1 ? " is" : "s are")} removed from the package with it. Files on disk are not touched.", "Remove", "Cancel") != 0) return;
        Forget(files);
        Permissions?.RemoveFor(PermissionTarget.Folder, all);
        foreach (var link in Model.FolderSources.Where(f => all.Contains(f.DirectoryId)).ToList()) Model.FolderSources.Remove(link);
        foreach (var directory in Model.Directories.Where(d => all.Contains(d.Id)).ToList()) Model.Directories.Remove(directory);
        BuildTree();
        SelectedFolder = Usual();
        void Collect(FolderNode n) { all.Add(n.Id); all.UnionWith(n.Same.Select(d => d.Id)); foreach (var c in n.Children) Collect(c); }
    }

    public IReadOnlyList<WellKnownFolder> Locations => WellKnownFolders.All;
    [RelayCommand]
    private void AddLocation(WellKnownFolder folder)
    {
        var item = Model.GetOrAddDirectory(folder.Id);
        BuildTree();
        SelectedFolder = Find(Roots, item.Id);
    }

    private bool CanExtract() => IsPackage && Selection.Any(r => r.Item is not null);
    [RelayCommand(CanExecute = nameof(CanExtract))]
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
            ? Path.Combine([folder, .. Model.GetFolderNames(f.DirectoryId).Skip(Workspace.Document is MsixDocument && Model.GetDirectoryChain(f.DirectoryId).Any(d => d.Id == PackageProject.InstallDirId) ? 1 : 0).Select(Names.FileSystemSafe), Names.FileSystemSafe(f.Name)])
            : Path.Combine(folder, Names.FileSystemSafe(f.Name)));
        return Shell.RunAsync("Extracting files", (progress, cancel) => Task.Run(() =>
        {
            if (Workspace.Document is MsiDocument msi) msi.ExtractFiles(f => targets.GetValueOrDefault(f.Id), cancel, progress);
            else if (Workspace.Document is MsixDocument msix) msix.ExtractFiles(f => targets.GetValueOrDefault(f.Id), cancel, progress);
        }, cancel));
    }
}
