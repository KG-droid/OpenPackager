using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;

namespace OpenPackager.App.Controls;

/// <summary>Something with others below it in a <see cref="LongTree"/>. Its list of others has to say when it changes.</summary>
public interface ITreeNode : INotifyPropertyChanged
{
    string Name { get; }
    bool IsExpanded { get; set; }
    IReadOnlyList<ITreeNode> Below { get; }
}

/// <summary>A line of the tree that is not inside a closed one.</summary>
public sealed class TreeRow(ITreeNode node, int level) : AvaloniaObject
{
    public static readonly DirectProperty<TreeRow, bool> HasBelowProperty = AvaloniaProperty.RegisterDirect<TreeRow, bool>(nameof(HasBelow), r => r.HasBelow);
    public ITreeNode Node { get; } = node;
    public int Level { get; } = level;
    public double Indent => Level * 14;
    public bool HasBelow { get; internal set => SetAndRaise(HasBelowProperty, ref field, value); }
    /// <summary>What typing the first letters looks for.</summary>
    public override string ToString() => Node.Name;
}

/// <summary>
/// A tree for tens of thousands of folders or keys. The one of Avalonia makes controls for everything that is open, which takes seconds. This one is a list,
/// and a list only makes controls for the lines on the screen.
/// </summary>
public sealed class LongTree : ListBox
{
    public static readonly StyledProperty<IEnumerable?> NodesProperty = AvaloniaProperty.Register<LongTree, IEnumerable?>(nameof(Nodes));
    public static readonly StyledProperty<ITreeNode?> SelectedNodeProperty = AvaloniaProperty.Register<LongTree, ITreeNode?>(nameof(SelectedNode), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<IDataTemplate?> NodeTemplateProperty = AvaloniaProperty.Register<LongTree, IDataTemplate?>(nameof(NodeTemplate));

    /// <summary>The ones at the top.</summary>
    public IEnumerable? Nodes { get => GetValue(NodesProperty); set => SetValue(NodesProperty, value); }
    public ITreeNode? SelectedNode { get => GetValue(SelectedNodeProperty); set => SetValue(SelectedNodeProperty, value); }
    /// <summary>What a line shows behind its arrow.</summary>
    public IDataTemplate? NodeTemplate { get => GetValue(NodeTemplateProperty); set => SetValue(NodeTemplateProperty, value); }

    private readonly AvaloniaList<TreeRow> rows = [];
    private readonly Dictionary<ITreeNode, TreeRow> known = new(ReferenceEqualityComparer.Instance);
    private bool isAttached, isWaiting, isUpdating;

    public LongTree()
    {
        // Styles know it as a ListBox, so they need this to tell it apart.
        Classes.Add("longtree");
        ItemsSource = rows;
    }

    protected override Type StyleKeyOverride => typeof(ListBox);
    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) => new LongTreeItem();
    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) => NeedsContainer<LongTreeItem>(item, out recycleKey);
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        if (item is TreeRow row) AutomationProperties.SetName(container, row.Node.Name);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); isAttached = true; Listen(Nodes, true); Update(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        isAttached = false;
        Listen(Nodes, false);
        foreach (var node in known.Keys) Watch(node, false);
        known.Clear();
        // Nobody chose "nothing".
        isUpdating = true;
        rows.Clear();
        isUpdating = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == NodesProperty && isAttached) { Listen(change.GetOldValue<IEnumerable?>(), false); Listen(Nodes, true); Update(); }
        else if (change.Property == SelectedNodeProperty && isAttached && !isUpdating) { Update(); ShowSelected(); }
        else if (change.Property == SelectedItemProperty && !isUpdating && SelectedItem is TreeRow row) SetCurrentValue(SelectedNodeProperty, row.Node);
    }

    // ---- Lines -------------------------------------------------------------------------------------------------------------------

    private void Listen(object? list, bool on)
    {
        if (list is not INotifyCollectionChanged changing) return;
        changing.CollectionChanged -= OnChanged;
        if (on) changing.CollectionChanged += OnChanged;
    }

    private void Watch(ITreeNode node, bool on)
    {
        node.PropertyChanged -= OnNode;
        if (on) node.PropertyChanged += OnNode;
        Listen(node.Below, on);
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => Later();

    private void OnNode(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ITreeNode.IsExpanded)) Later();
        else if (e.PropertyName == nameof(ITreeNode.Name) && sender is ITreeNode node && known.TryGetValue(node, out var row) && ContainerFromItem(row) is { } container) AutomationProperties.SetName(container, node.Name);
    }

    /// <summary>Many changes in a row become one.</summary>
    private void Later()
    {
        if (isWaiting) return;
        isWaiting = true;
        Dispatcher.UIThread.Post(() => { isWaiting = false; if (isAttached) Update(); }, DispatcherPriority.Render);
    }

    /// <summary>Brings the lines in step with what is open. Those that stay are not touched, so the list keeps its place.</summary>
    private void Update()
    {
        var wanted = new List<TreeRow>();
        foreach (var node in Nodes?.OfType<ITreeNode>() ?? []) Add(node, 0);

        var same = 0;
        while (same < rows.Count && same < wanted.Count && rows[same] == wanted[same]) same++;
        var end = 0;
        while (end < rows.Count - same && end < wanted.Count - same && rows[^(end + 1)] == wanted[^(end + 1)]) end++;
        var (gone, added) = (rows.Count - same - end, wanted.Count - same - end);

        isUpdating = true;
        try
        {
            if (gone > 0)
            {
                var stay = wanted.ToHashSet();
                foreach (var row in rows.GetRange(same, gone)) if (!stay.Contains(row)) { Watch(row.Node, false); if (known.GetValueOrDefault(row.Node) == row) known.Remove(row.Node); }
                rows.RemoveRange(same, gone);
            }
            if (added > 0) rows.InsertRange(same, wanted.GetRange(same, added));
            Select();
        }
        finally { isUpdating = false; }

        void Add(ITreeNode node, int level)
        {
            if (!known.TryGetValue(node, out var row) || row.Level != level) { known[node] = row = new(node, level); Watch(node, true); }
            row.HasBelow = node.Below.Count > 0;
            wanted.Add(row);
            if (node.IsExpanded) foreach (var child in node.Below) Add(child, level + 1);
        }
    }

    private void Select()
    {
        var row = SelectedNode is { } node ? known.GetValueOrDefault(node) : null;
        if (SelectedItem == row) return;
        // The list would jump to it when all that happened is that something above was opened.
        AutoScrollToSelectedItem = false;
        SelectedItem = row;
        AutoScrollToSelectedItem = true;
    }

    private void ShowSelected() { if (SelectedItem is { } row) ScrollIntoView(row); }

    // ---- Opening and closing -----------------------------------------------------------------------------------------------------

    /// <summary>Opens or closes a line. A folder that only has one other in it is opened along with the one around it.</summary>
    internal void Toggle(TreeRow row, bool open)
    {
        if (!row.HasBelow || row.Node.IsExpanded == open) return;
        // What was selected would be out of sight.
        if (!open && SelectedNode is { } selected && selected != row.Node && IsBelow(row, selected)) SetCurrentValue(SelectedNodeProperty, row.Node);
        if (open) Open(row.Node); else row.Node.IsExpanded = false;
        Update();
    }

    public static void Open(ITreeNode node)
    {
        for (; ; node = node.Below[0]) { node.IsExpanded = true; if (node.Below.Count != 1) return; }
    }

    /// <summary>Opens what leads to the first place with a choice. The rest stays closed.</summary>
    public static void OpenSingles(ITreeNode node)
    {
        for (; node.Below.Count == 1; node = node.Below[0]) node.IsExpanded = true;
    }

    private bool IsBelow(TreeRow row, ITreeNode node)
    {
        if (!known.TryGetValue(node, out var other)) return false;
        for (var i = rows.IndexOf(row) + 1; i > 0 && i < rows.Count && rows[i].Level > row.Level; i++) if (rows[i] == other) return true;
        return false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && SelectedItem is TreeRow row)
        {
            switch (e.Key)
            {
                case Key.Right or Key.Add when row.HasBelow && !row.Node.IsExpanded: Toggle(row, true); e.Handled = true; break;
                case Key.Right when row.HasBelow: Go(rows.IndexOf(row) + 1); e.Handled = true; break;
                case Key.Left or Key.Subtract when row.HasBelow && row.Node.IsExpanded: Toggle(row, false); e.Handled = true; break;
                case Key.Left when row.Level > 0: var at = rows.IndexOf(row); while (rows[at].Level >= row.Level) at--; Go(at); e.Handled = true; break;
                case Key.Right or Key.Left: e.Handled = true; break;
            }
        }
        if (!e.Handled) base.OnKeyDown(e);

        void Go(int index) { SelectedIndex = index; ScrollIntoView(index); ContainerFromIndex(index)?.Focus(NavigationMethod.Directional); }
    }

    private sealed class Peer(LongTree owner) : ListBoxAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;
    }
}

public sealed class LongTreeItem : ListBoxItem
{
    protected override Type StyleKeyOverride => typeof(ListBoxItem);
    private TreeRow? Row => DataContext as TreeRow;
    private LongTree? Tree => ItemsControl.ItemsControlFromItemContainer(this) as LongTree;

    public LongTreeItem() => DoubleTapped += (_, e) =>
    {
        // Two quick clicks on the arrow already open and close it.
        if ((e.Source as Visual)?.FindAncestorOfTypeOrSelf<Avalonia.Controls.Primitives.ToggleButton>() is null) Toggle(Row?.Node.IsExpanded == false);
    };

    private void Toggle(bool open) { if (Row is { } row) Tree?.Toggle(row, open); }
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>Screen readers and test tools see the line of a tree that can be opened.</summary>
    private sealed class Peer(LongTreeItem owner) : ListItemAutomationPeer(owner), IExpandCollapseProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;
        public ExpandCollapseState ExpandCollapseState => owner.Row is not { HasBelow: true } row ? ExpandCollapseState.LeafNode : row.Node.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        public bool ShowsMenu => false;
        public void Expand() => owner.Toggle(true);
        public void Collapse() => owner.Toggle(false);
    }
}

/// <summary>The arrow of a line. It asks the tree, which also opens what is alone below.</summary>
public sealed class TreeArrow : Avalonia.Controls.Primitives.ToggleButton
{
    protected override void Toggle()
    {
        if (DataContext is TreeRow row && Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<LongTree>(this) is { } tree) tree.Toggle(row, !row.Node.IsExpanded);
    }
}

internal static class VisualSearch
{
    public static T? FindAncestorOfTypeOrSelf<T>(this Visual visual) where T : Visual => visual as T ?? Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<T>(visual);
}
