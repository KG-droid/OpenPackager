using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PopupBox = Avalonia.Controls.Primitives.Popup;

namespace OpenPackager.App.Controls;

/// <summary>Text that is replaced by something else later, such as [ProductName].</summary>
/// <param name="Token">What stands in the text, brackets included.</param>
/// <param name="Name">What people see and search for.</param>
/// <param name="Value">What it is now, as far as that is known.</param>
public sealed record Variable(string Token, string Name, string Description, string Value = "")
{
    /// <summary>For screen readers and test tools.</summary>
    public override string ToString() => Value.Length > 0 ? $"{Name}, {Description}, {Value}" : $"{Name}, {Description}";
}

/// <summary>The variables that work in a box, and how they are written there.</summary>
public sealed partial class VariableSet(VariableSyntax syntax, Func<IReadOnlyList<Variable>> variables, Func<string, Variable?>? others = null)
{
    public static VariableSet None { get; } = new(VariableSyntax.Property, () => []);
    private readonly Lazy<IReadOnlyList<Variable>> all = new(variables);
    private readonly Lazy<Dictionary<string, Variable>> byToken = new(() => { var found = new Dictionary<string, Variable>(); foreach (var v in variables()) found.TryAdd(v.Token, v); return found; });

    public VariableSyntax Syntax { get; } = syntax;
    public IReadOnlyList<Variable> All => all.Value;
    public string Opening => Syntax == VariableSyntax.Property ? "[" : "$";

    /// <summary>The variable that is written like this, or null. Some work but are not in the list, such as every environment variable.</summary>
    public Variable? Find(string token) => byToken.Value.GetValueOrDefault(token) ?? others?.Invoke(token);

    /// <summary>The next known variable in a text.</summary>
    public (int Start, Variable Variable)? Next(string text, int from)
    {
        var (open, close) = Syntax == VariableSyntax.Property ? ("[", ']') : ("${", '}');
        for (var start = text.IndexOf(open, from, StringComparison.Ordinal); start >= 0; start = text.IndexOf(open, start + 1, StringComparison.Ordinal))
            if (text.IndexOf(close, start) is > 0 and var end && Find(text[start..(end + 1)]) is { } variable) return (start, variable);
        return null;
    }

    /// <summary>Where a variable begins that is still being typed at the end of this text, and what has been typed of it.</summary>
    public (int Start, string Typed)? Unfinished(string text) =>
        (Syntax == VariableSyntax.Property ? Property() : Reference()).Match(text) is { Success: true } m ? (m.Index, m.Groups[1].Value) : null;

    /// <summary>Those that match, names first. Spaces do not count, so "product name" also finds ProductName.</summary>
    public IReadOnlyList<Variable> Search(string typed)
    {
        const int most = 200;
        var wanted = Plain(typed);
        if (wanted.Length == 0) return [.. All.Take(most)];
        return [.. All.Select(v => (Variable: v, Rank: Rank(Plain(v.Name)) is < 3 and var r ? r : Has(v.Description) || Has(v.Token) ? 3 : 4)).Where(v => v.Rank < 4).OrderBy(v => v.Rank).Select(v => v.Variable).Take(most)];
        int Rank(string name) => name.Equals(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ? 1 : name.Contains(wanted, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
        bool Has(string text) => Plain(text).Contains(wanted, StringComparison.OrdinalIgnoreCase);
        static string Plain(string text) => text.Replace(" ", "");
    }

    // [\[] stands for the bracket itself.
    [GeneratedRegex(@"(?<!\[\\)\[([^\[\]{}\\""\r\n]{0,60})$")] private static partial Regex Property();
    [GeneratedRegex(@"(?:\$\{?|\{)([^{}$\\""\r\n]{0,60})$")] private static partial Regex Reference();
}

public enum VariableSyntax
{
    /// <summary>[ProductName], as Windows Installer writes it.</summary>
    Property,
    /// <summary>${Name}, filled in while building.</summary>
    Reference
}

/// <summary>What a <see cref="VariableList"/> needs from the box it helps with.</summary>
public interface IVariableHost
{
    /// <summary>Has the keyboard while the list is open.</summary>
    Control Input { get; }
    /// <summary>What <see cref="CaretArea"/> is measured in.</summary>
    Control Surface { get; }
    Rect CaretArea { get; }
    int Caret { get; }
    string TextBefore(int offset);
    bool IsReadOnly { get; }
    void Replace(int start, int length, string text);
    event EventHandler? TextChanged;
    event EventHandler? CaretMoved;
}

/// <summary>
/// The searchable list of variables that opens at the caret while one is typed, or with Ctrl+Space. The keyboard stays in the box.
/// </summary>
public sealed class VariableList
{
    private readonly IVariableHost host;
    private readonly Func<VariableSet> source;
    private readonly ListBox list;
    private readonly PopupBox popup;
    private VariableSet set = VariableSet.None;
    /// <summary>What will be replaced begins here.</summary>
    private int start;
    private int current;
    /// <summary>Opened without typing the opening character.</summary>
    private bool asked;
    /// <summary>Escape was pressed for the variable that begins here.</summary>
    private int dismissed = -1;
    private bool waiting;
    private TopLevel? top;

    public static VariableList Attach(TextEditor editor, Func<VariableSet> source) => new(new EditorHost(editor), source);
    /// <summary>Also for boxes that derive from TextBox. The variable is inserted as if it was typed.</summary>
    public static VariableList Attach(TextBox box, Func<VariableSet> source) => new(new TextBoxHost(box), source);

    public VariableList(IVariableHost host, Func<VariableSet> source)
    {
        (this.host, this.source) = (host, source);
        list = new ListBox { Focusable = false, MaxHeight = 292, Padding = new(4), Background = Brushes.Transparent, BorderThickness = default, ItemTemplate = new FuncDataTemplate<Variable>((v, _) => v is null ? null : Row(v)) };
        list.Classes.AddRange(["items", "variables"]);
        AutomationProperties.SetName(list, "Variables");
        var frame = new Border { Child = list, Width = 380 };
        frame.Classes.Add("variables");
        popup = new PopupBox
        {
            Child = frame, PlacementTarget = host.Surface, Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = PopupAnchor.BottomLeft, PlacementGravity = PopupGravity.BottomRight,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX, IsLightDismissEnabled = false
        };
        // It takes its colours from the box.
        ((ISetLogicalParent)popup).SetParent(host.Input);
        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) => { if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is Variable v) { Insert(v); e.Handled = true; } }, RoutingStrategies.Bubble, true);
        host.Input.AddHandler(InputElement.KeyDownEvent, (_, e) => HandleKey(e), RoutingStrategies.Tunnel);
        host.Input.LostFocus += (_, _) => Close();
        host.Input.DetachedFromVisualTree += (_, _) => Close();
        host.TextChanged += (_, _) =>
        {
            if (waiting || !host.Input.IsFocused) return;
            // The box has to be laid out first.
            waiting = true;
            Dispatcher.UIThread.Post(() => { if (waiting) Update(true); }, DispatcherPriority.Background);
        };
        host.CaretMoved += (_, _) => { if (IsOpen && !waiting) Update(false); };
    }

    public bool IsOpen => popup.IsOpen;
    public IReadOnlyList<Variable> Shown => list.ItemsSource as IReadOnlyList<Variable> ?? [];

    /// <summary>The rows that are on the screen.</summary>
    public IReadOnlyList<Control> Items => [.. list.GetRealizedContainers()];

    /// <summary>Opens the list where the caret is. What is typed next searches it.</summary>
    public void Open()
    {
        if (host.IsReadOnly) return;
        if (!host.Input.IsFocused) host.Input.Focus();
        dismissed = -1;
        set = source();
        var before = host.TextBefore(host.Caret);
        if (set.Unfinished(before) is { } open) { asked = false; Show(open.Start, open.Typed); }
        if (!IsOpen) { asked = true; Show(host.Caret, ""); }
    }

    public void Close()
    {
        waiting = asked = false;
        if (!popup.IsOpen) return;
        popup.IsOpen = false;
        if (top is not null) { top.RemoveHandler(InputElement.PointerPressedEvent, OnPressed); top.PropertyChanged -= OnTop; top = null; }
    }

    private void Update(bool typed)
    {
        waiting = false;
        if (host.IsReadOnly || !host.Input.IsFocused) { Close(); return; }
        var before = host.TextBefore(host.Caret);
        if (asked && IsOpen)
        {
            if (before.Length >= start && before[start..] is { Length: < 60 } search && !search.AsSpan().ContainsAny("[]{}$\r\n")) { Show(start, search); return; }
            Close();
        }
        if (!IsOpen) set = source();
        if (set.Unfinished(before) is not { } open) { dismissed = -1; Close(); return; }
        if (open.Start == dismissed || !typed && !IsOpen) return;
        dismissed = -1;
        Show(open.Start, open.Typed);
    }

    private void Show(int at, string search)
    {
        var found = set.Search(search);
        if (found.Count == 0) { Close(); return; }
        start = at;
        if (!found.SequenceEqual(Shown)) list.ItemsSource = found;
        Choose(0);
        if (popup.IsOpen) return;
        popup.PlacementRect = host.CaretArea;
        popup.IsOpen = true;
        if ((top = TopLevel.GetTopLevel(host.Input)) is null) return;
        top.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, true);
        top.PropertyChanged += OnTop;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e) { if (e.Source is not Visual v || popup.Child is not { } child || v != child && !child.IsVisualAncestorOf(v)) Close(); }
    private void OnTop(object? sender, AvaloniaPropertyChangedEventArgs e) { if (e.Property == TopLevel.ClientSizeProperty) Close(); }

    /// <summary>Takes the keys that move through the list. For a box that would use them itself before the list sees them.</summary>
    public void HandleKey(KeyEventArgs e)
    {
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.Control }) { Open(); e.Handled = true; return; }
        // Fast typing can be ahead of the list.
        if (waiting && e.Key is Key.Enter or Key.Tab or Key.Up or Key.Down or Key.Escape) Update(true);
        if (!IsOpen || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Up: Move(-1); break;
            case Key.Down: Move(1); break;
            case Key.PageUp: Move(-5); break;
            case Key.PageDown: Move(5); break;
            case Key.Escape: dismissed = asked ? -1 : start; Close(); break;
            case Key.Enter or Key.Tab: Insert(Shown[current]); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int by)
    {
        var (count, next) = (Shown.Count, current + by);
        Choose(Math.Abs(by) == 1 ? (next + count) % count : Math.Clamp(next, 0, count - 1));
    }

    private void Choose(int index)
    {
        list.SelectedIndex = current = index;
        list.ScrollIntoView(index);
    }

    private void Insert(Variable variable)
    {
        var (from, to) = (start, host.Caret);
        Close();
        host.Replace(from, Math.Max(0, to - from), variable.Token);
        // Replacing text is not typing.
        waiting = false;
        host.Input.Focus();
    }

    private static Control Row(Variable v)
    {
        var name = new TextBlock { Text = v.Name, FontWeight = FontWeight.Medium, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var value = new TextBlock { Text = v.Value.ReplaceLineEndings(" "), Margin = new(12, 0, 0, 0), MaxWidth = 170, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis };
        value.Classes.Add("detail");
        DockPanel.SetDock(value, Dock.Right);
        var description = new TextBlock { Text = v.Description };
        description.Classes.Add("detail");
        return new StackPanel { Children = { new DockPanel { Children = { value, name } }, description } };
    }

    private sealed class EditorHost : IVariableHost
    {
        private readonly TextEditor editor;
        private TextArea Area => editor.TextArea;
        public EditorHost(TextEditor editor)
        {
            this.editor = editor;
            editor.TextChanged += (_, e) => TextChanged?.Invoke(this, e);
            Area.Caret.PositionChanged += (_, e) => CaretMoved?.Invoke(this, e);
        }
        public Control Input => Area;
        public Control Surface => Area.TextView;
        public Rect CaretArea { get { Area.TextView.EnsureVisualLines(); return Area.Caret.CalculateCaretRectangle().Translate(-Area.TextView.ScrollOffset).Inflate(new Thickness(0, 0, 0, 3)); } }
        public int Caret => editor.CaretOffset;
        // A variable is written on one line.
        public string TextBefore(int offset) => editor.Document.GetText(0, offset);
        public bool IsReadOnly => editor.IsReadOnly;
        public void Replace(int start, int length, string text)
        {
            if (!Area.Selection.IsEmpty && length == 0) (start, length) = (Area.Selection.SurroundingSegment.Offset, Area.Selection.SurroundingSegment.Length);
            Area.ClearSelection();
            editor.Document.Replace(start, length, text);
            editor.CaretOffset = start + text.Length;
            Area.Caret.BringCaretToView();
        }
        public event EventHandler? TextChanged, CaretMoved;
    }

    private sealed class TextBoxHost : IVariableHost
    {
        private readonly TextBox box;
        private TextPresenter? Presenter => box.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        public TextBoxHost(TextBox box)
        {
            this.box = box;
            box.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) TextChanged?.Invoke(this, EventArgs.Empty);
                else if (e.Property == TextBox.CaretIndexProperty) CaretMoved?.Invoke(this, EventArgs.Empty);
            };
        }
        public Control Input => box;
        public Control Surface => box;
        public Rect CaretArea => Presenter is { } p && p.TextLayout.HitTestTextPosition(box.CaretIndex) is var at && p.TranslatePoint(at.Position, box) is { } place ? new Rect(place, new Size(1, at.Height + 3)) : new Rect(box.Bounds.Size);
        public int Caret => box.CaretIndex;
        public string TextBefore(int offset) => (box.Text ?? "")[..Math.Min(offset, box.Text?.Length ?? 0)];
        public bool IsReadOnly => box.IsReadOnly;
        public void Replace(int start, int length, string text)
        {
            if (length > 0 || box.SelectionStart == box.SelectionEnd) (box.SelectionStart, box.SelectionEnd) = (start, start + length);
            box.SelectedText = text;
        }
        public event EventHandler? TextChanged, CaretMoved;
    }
}
