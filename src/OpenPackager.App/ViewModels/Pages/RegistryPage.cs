using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenPackager.App.Controls;
using OpenPackager.App.Services;
using OpenPackager.Core.Models;
using OpenPackager.Core.Services;

namespace OpenPackager.App.ViewModels.Pages;

public sealed partial class KeyNode(RegistryRoot root, string path, string name) : ObservableObject, ITreeNode
{
    public RegistryRoot Root { get; } = root;
    /// <summary>Path below the root, or empty for the root itself.</summary>
    public string Path { get; } = path;
    public string Name { get; } = name;
    public bool IsRoot => Path.Length == 0;
    [ObservableProperty] public partial bool IsExpanded { get; set; }
    public ObservableCollection<KeyNode> Children { get; } = [];
    IReadOnlyList<ITreeNode> ITreeNode.Below => Children;
}

public sealed partial class RegistryPage : PageViewModel
{
    public RegistryPage(WorkspaceViewModel workspace) : base(workspace)
    {
        BuildTree();
        foreach (var root in Roots) LongTree.OpenSingles(root);
        SelectedKey = Roots[0];
    }

    /// <summary>Opens the same keys as on the page that this one replaces.</summary>
    public void OpenLike(RegistryPage old)
    {
        var open = new HashSet<(RegistryRoot, string)>();
        foreach (var root in old.Roots) Collect(root);
        foreach (var root in Roots) Apply(root);
        void Collect(KeyNode node) { if (node.IsExpanded) open.Add((node.Root, node.Path)); foreach (var child in node.Children) Collect(child); }
        void Apply(KeyNode node) { node.IsExpanded = open.Contains((node.Root, node.Path)); foreach (var child in node.Children) Apply(child); }
    }

    public override string Key => "registry";
    public override string Title => "Registry";
    public override string Description => "Keys and values to write. Import a .reg file to add many at once.";
    public override string Icon => "Registry";
    public override string Group => "Contents";
    public override int Count => Model.Registry.Count;

    public ObservableCollection<KeyNode> Roots { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TreeSelection))] public partial KeyNode? SelectedKey { get; set; }
    /// <summary>For the tree, which reports "nothing" whenever it is taken off the screen.</summary>
    public KeyNode? TreeSelection { get => SelectedKey; set { if (value is not null) SelectedKey = value; } }
    [ObservableProperty] public partial IReadOnlyList<RegistryItem> Values { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(IsKeyAction), nameof(ValueHint), nameof(ValueVariables))]
    public partial RegistryItem? Selected { get; set; }
    [ObservableProperty] public partial string SearchText { get; set; } = "";
    public bool HasSelection => Selected is not null;
    public bool IsKeyAction => Selected?.KeyAction is not null;
    public bool IsEmpty => Values.Count == 0;
    public string KeyPath => SearchText.Length > 0 ? "Search results" : SelectedKey is null ? "" : SelectedKey.IsRoot ? Text.Of(SelectedKey.Root) : $"{Text.Of(SelectedKey.Root)}\\{SelectedKey.Path}";
    public string ValueHint => Selected?.Type switch
    {
        RegistryValueType.DWord => "A whole number, or hexadecimal such as 0x1F.", RegistryValueType.Binary => "Hexadecimal bytes, for example 01 A0 FF.", RegistryValueType.MultiString => "One entry per line.",
        _ => "Type [ to insert something setup fills in, such as [INSTALLDIR]."
    };
    /// <summary>An MSIX only knows the install folder. Numbers can come from a property, bytes cannot.</summary>
    public VariableUse ValueVariables => Selected?.Type switch
    {
        RegistryValueType.Binary => VariableUse.None, RegistryValueType.DWord => Model.Formats.HasFlag(PackageFormats.Msi) ? VariableUse.Given : VariableUse.None,
        _ => Model.Formats.HasFlag(PackageFormats.Msi) ? VariableUse.Installed : VariableUse.InstallFolder
    };
    /// <summary>An MSIX takes the name of a key as it is.</summary>
    public VariableUse KeyVariables => Model.Formats == PackageFormats.Msi ? VariableUse.Installed : VariableUse.None;
    public IReadOnlyList<RegistryItem> Selection { get; set; } = [];

    partial void OnSelectedKeyChanged(KeyNode? value) { if (value is not null) SearchText = ""; RefreshValues(); RemoveKeyCommand.NotifyCanExecuteChanged(); RenameKeyCommand.NotifyCanExecuteChanged(); }
    partial void OnSearchTextChanged(string value) => RefreshValues();
    partial void OnSelectedChanged(RegistryItem? oldValue, RegistryItem? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnItem;
        if (newValue is not null) newValue.PropertyChanged += OnItem;
        void OnItem(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(RegistryItem.Type)) { OnPropertyChanged(nameof(ValueHint)); OnPropertyChanged(nameof(ValueVariables)); } }
    }

    public override void Activated() => Refresh();
    public override void ProjectChanged() { base.ProjectChanged(); if (IsCurrent) Refresh(); }
    public override void Reveal(string itemId)
    {
        if (Model.Registry.FirstOrDefault(r => r.Id == itemId) is not { } item) return;
        SelectedKey = Find(item.Root, item.Key);
        Selected = item;
    }

    private void Refresh()
    {
        BuildTree();
        if (SelectedKey is { } key && !Contains(Roots, key))
        {
            // Undo took the key away, or put it back as a new one.
            var path = key.Path;
            while (Find(key.Root, path) is null && path.Length > 0) path = path.LastIndexOf('\\') is > 0 and var i ? path[..i] : "";
            SelectedKey = Find(key.Root, path) ?? Roots[0];
        }
        RefreshValues();
        static bool Contains(IEnumerable<KeyNode> nodes, KeyNode node) => nodes.Any(n => n == node || Contains(n.Children, node));
    }

    private void BuildTree()
    {
        var roots = new List<RegistryRoot> { RegistryRoot.LocalMachine, RegistryRoot.CurrentUser, RegistryRoot.ClassesRoot };
        roots.AddRange(Model.Registry.Select(r => r.Root).Distinct().Except(roots).Order());
        for (var i = Roots.Count - 1; i >= 0; i--) if (!roots.Contains(Roots[i].Root)) Roots.RemoveAt(i);
        foreach (var root in roots)
        {
            var node = Roots.FirstOrDefault(r => r.Root == root);
            if (node is null) Roots.Add(node = new(root, "", Text.Of(root)));
            Merge(node, [.. Model.Registry.Where(r => r.Root == root).Select(r => r.Key.Trim('\\')).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)]);
        }
        static void Merge(KeyNode node, List<string> paths)
        {
            // paths are relative to the node.
            var groups = paths.Where(p => p.Length > 0).GroupBy(p => p.IndexOf('\\') is >= 0 and var i ? p[..i] : p, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var names = groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = node.Children.Count - 1; i >= 0; i--) if (!names.Contains(node.Children[i].Name)) node.Children.RemoveAt(i);
            for (var i = 0; i < groups.Count; i++)
            {
                var name = groups[i].Key;
                if (i >= node.Children.Count || !node.Children[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase)) node.Children.Insert(i, new(node.Root, node.IsRoot ? name : $"{node.Path}\\{name}", name));
                Merge(node.Children[i], [.. groups[i].Select(p => p.Length > name.Length ? p[(name.Length + 1)..] : "")]);
            }
        }
    }

    private KeyNode? Find(RegistryRoot root, string path)
    {
        var node = Roots.FirstOrDefault(r => r.Root == root);
        foreach (var part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node is null) return null;
            node.IsExpanded = true;
            node = node.Children.FirstOrDefault(c => c.Name.Equals(part, StringComparison.OrdinalIgnoreCase));
        }
        return node;
    }

    private void RefreshValues()
    {
        var selected = Selected;
        var search = SearchText.Trim();
        List<RegistryItem> wanted = [.. Model.Registry.Where(r => search.Length > 0 ? $"{r.Key}\\{r.Name} {r.Value}".Contains(search, StringComparison.OrdinalIgnoreCase)
            : SelectedKey is not null && r.Root == SelectedKey.Root && r.Key.Trim('\\').Equals(SelectedKey.Path, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
        if (!wanted.SequenceEqual(Values)) Values = wanted;
        Selected = selected is not null && wanted.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(KeyPath));
    }

    private string NewId() => Names.UniqueId("reg_" + Guid.NewGuid().ToString("N")[..12], Model.Registry.Select(r => r.Id));

    [RelayCommand]
    private async Task NewKey()
    {
        var parent = SelectedKey ?? Roots[0];
        var initial = parent.IsRoot ? $"SOFTWARE\\{Model.Product.Manufacturer}\\{Model.Product.Name}" : "";
        if (await Shell.PromptAsync("New key", $"Key inside {(parent.IsRoot ? Text.Of(parent.Root) : parent.Name)}. Use \\ to create several levels.", initial, "Create") is not { } name) return;
        name = name.Trim().Trim('\\');
        if (name.Length == 0) return;
        var path = parent.IsRoot ? name : $"{parent.Path}\\{name}";
        // An empty key needs a row of its own. It goes away once the key has a value.
        if (!Model.Registry.Any(r => r.Root == parent.Root && (r.Key.Equals(path, StringComparison.OrdinalIgnoreCase) || r.Key.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))))
            Model.Registry.Add(new() { Id = NewId(), Root = parent.Root, Key = path, KeyAction = "+" });
        BuildTree();
        SelectedKey = Find(parent.Root, path);
    }

    [RelayCommand]
    private async Task NewValue(RegistryValueType type)
    {
        if (SelectedKey is null or { IsRoot: true })
        {
            await NewKey();
            if (SelectedKey is null or { IsRoot: true }) return;
        }
        var key = SelectedKey;
        var name = "New value";
        for (var i = 2; Values.Any(v => v.Name == name); i++) name = $"New value {i}";
        var item = new RegistryItem { Id = NewId(), Root = key.Root, Key = key.Path, Name = Values.Any(v => v.KeyAction is null) || type != RegistryValueType.String ? name : "", Type = type, Value = type == RegistryValueType.DWord ? "0" : "" };
        foreach (var placeholder in Values.Where(v => v is { KeyAction: "+", IsImported: false }).ToList()) Model.Registry.Remove(placeholder);
        Model.Registry.Add(item);
        Refresh();
        Selected = item;
        Workspace.RequestField("Name");
    }

    private bool CanChangeKey() => SelectedKey is { IsRoot: false };
    private List<RegistryItem> Under(KeyNode node) => [.. Model.Registry.Where(r => r.Root == node.Root && (r.Key.Trim('\\') + "\\").StartsWith(node.Path + "\\", StringComparison.OrdinalIgnoreCase))];

    [RelayCommand(CanExecute = nameof(CanChangeKey))]
    private async Task RenameKey()
    {
        if (SelectedKey is not { } node || await Shell.PromptAsync("Rename key", "New name", node.Name, "Rename") is not { Length: > 0 } name) return;
        var path = node.Path[..^node.Name.Length] + name.Trim('\\', ' ');
        foreach (var item in Under(node)) item.Key = path + item.Key.Trim('\\')[node.Path.Length..];
        BuildTree();
        SelectedKey = Find(node.Root, path);
    }

    [RelayCommand(CanExecute = nameof(CanChangeKey))]
    private async Task RemoveKey()
    {
        if (SelectedKey is not { } node) return;
        var items = Under(node);
        if (items.Count > 1 && await Shell.AskAsync($"Remove {node.Name}?", $"{items.Count} entries are removed from the package.", "Remove", "Cancel") != 0) return;
        foreach (var item in items) Model.Registry.Remove(item);
        BuildTree();
        SelectedKey = node.Path.LastIndexOf('\\') is > 0 and var i ? Find(node.Root, node.Path[..i]) ?? Roots[0] : Roots.FirstOrDefault(r => r.Root == node.Root);
    }

    [RelayCommand]
    private void RemoveValues()
    {
        foreach (var item in Selection.ToList()) Model.Registry.Remove(item);
        Refresh();
    }

    [RelayCommand]
    private async Task Import()
    {
        if ((await Shell.PickFilesAsync("Import registry file", false, FileKind.Reg)).FirstOrDefault() is { } path) await ImportFileAsync(path);
    }

    public async Task ImportFileAsync(string path)
    {
        List<RegistryItem> items;
        List<string> skipped;
        try { items = RegFile.Parse(await File.ReadAllTextAsync(path), out skipped); }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException) { await Shell.AskAsync("The file could not be read", ex.Message, "OK"); return; }
        // Looking through all values for each new one takes long when there are thousands.
        var known = Model.Registry.Where(r => r.KeyAction is null).GroupBy(Place).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var item in items)
        {
            if (known.Remove(Place(item), out var before)) foreach (var old in before) Model.Registry.Remove(old);
            item.Id = "reg_" + Guid.NewGuid().ToString("N");
            Model.Registry.Add(item);
            if (item.KeyAction is null) known[Place(item)] = [item];
        }
        static (RegistryRoot, string, string) Place(RegistryItem r) => (r.Root, r.Key.ToUpperInvariant(), r.Name.ToUpperInvariant());
        BuildTree();
        if (items.Count > 0) SelectedKey = Find(items[0].Root, items[0].Key);
        if (skipped.Count > 0) await Shell.AskAsync($"Imported {items.Count} value{(items.Count == 1 ? "" : "s")}", "These lines were skipped:\n\n" + string.Join('\n', skipped.Take(12)) + (skipped.Count > 12 ? $"\nand {skipped.Count - 12} more" : ""), "OK");
        else Shell.Notify($"Imported {items.Count} value{(items.Count == 1 ? "" : "s")}.");
    }
}
