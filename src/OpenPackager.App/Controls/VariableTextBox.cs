using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using OpenPackager.App.Services;

namespace OpenPackager.App.Controls;

/// <summary>
/// A text box where variables such as [ProductName] look like one piece and can be searched for. The text itself keeps them as
/// they are written, so a project looks the same as with an ordinary text box.
/// </summary>
public class VariableTextBox : ContentControl
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<VariableTextBox, string?>(nameof(Text), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<string?> PlaceholderTextProperty = TextBox.PlaceholderTextProperty.AddOwner<VariableTextBox>();
    public static readonly StyledProperty<bool> IsReadOnlyProperty = AvaloniaProperty.Register<VariableTextBox, bool>(nameof(IsReadOnly));
    public static readonly StyledProperty<bool> AcceptsReturnProperty = AvaloniaProperty.Register<VariableTextBox, bool>(nameof(AcceptsReturn));
    public static readonly StyledProperty<TextWrapping> TextWrappingProperty = AvaloniaProperty.Register<VariableTextBox, TextWrapping>(nameof(TextWrapping));
    /// <summary>Which variables work here. They come from the project of <see cref="ConditionBox.WorkspaceProperty"/>.</summary>
    public static readonly StyledProperty<VariableUse> UseProperty = AvaloniaProperty.Register<VariableTextBox, VariableUse>(nameof(Use));
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? PlaceholderText { get => GetValue(PlaceholderTextProperty); set => SetValue(PlaceholderTextProperty, value); }
    public bool IsReadOnly { get => GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public bool AcceptsReturn { get => GetValue(AcceptsReturnProperty); set => SetValue(AcceptsReturnProperty, value); }
    public TextWrapping TextWrapping { get => GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }
    public VariableUse Use { get => GetValue(UseProperty); set => SetValue(UseProperty, value); }

    private readonly TextBlock placeholder = new() { Name = "Placeholder", IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button insert = new() { Name = "Insert", Content = new PathIcon { Width = 15, Height = 15, [!PathIcon.DataProperty] = new DynamicResourceExtension("Icon.Environment") }, Focusable = false, Width = 28, Height = 24, MinHeight = 24, Padding = default, Margin = new(0, 4, 4, 4), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Cursor = new(StandardCursorType.Arrow) };
    private VariableSet variables = VariableSet.None;
    private bool updating;

    public TextEditor Editor { get; }
    public VariableList List { get; }
    /// <summary>The variables in the text, in order.</summary>
    public IReadOnlyList<Variable> Variables
    {
        get
        {
            var found = new List<Variable>();
            var text = Editor.Text;
            for (var next = variables.Next(text, 0); next is var (at, variable); next = variables.Next(text, at + variable.Token.Length)) found.Add(variable);
            return found;
        }
    }

    public VariableTextBox()
    {
        Focusable = false;
        Editor = new PlainEditor { Name = "Editor", Focusable = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        var options = Editor.Options;
        options.EnableHyperlinks = options.EnableEmailHyperlinks = options.AllowScrollBelowDocument = options.EnableRectangularSelection = options.CutCopyWholeLine = false;
        var area = Editor.TextArea;
        // The frame shows where the keyboard is.
        area.FocusAdorner = null;
        area.TextView.ElementGenerators.Add(new Pills(this));
        area.Bind(AutomationProperties.NameProperty, this.GetObservable(AutomationProperties.NameProperty));
        List = VariableList.Attach(Editor, () => { Refresh(); return variables; });
        area.AddHandler(KeyDownEvent, OnEditorKey, RoutingStrategies.Tunnel);
        area.GotFocus += (_, _) => { PseudoClasses.Set(":focused", true); Refresh(); };
        area.LostFocus += (_, _) => { PseudoClasses.Set(":focused", false); area.ClearSelection(); };
        area.Caret.PositionChanged += (_, _) => KeepOutside();
        Editor.TextChanged += (_, _) =>
        {
            placeholder.IsVisible = Editor.Document.TextLength == 0;
            if (updating) return;
            updating = true;
            try { SetCurrentValue(TextProperty, Editor.Text); } finally { updating = false; }
        };
        insert.Classes.Add("quiet");
        AutomationProperties.SetName(insert, "Insert a variable");
        insert.Click += (_, _) => { if (List.IsOpen) List.Close(); else List.Open(); };
        DockPanel.SetDock(insert, Dock.Right);
        Content = new Panel { Children = { new Border { Name = "Frame" }, new DockPanel { Name = "Inside", Children = { insert, new Panel { Name = "Space", Children = { placeholder, Editor } } } } } };
        ContextFlyout = Menu();
        Layout();
        Refresh();
    }

    /// <summary>Puts the cursor into the box and selects everything.</summary>
    public void FocusAll()
    {
        Editor.TextArea.Focus(NavigationMethod.Tab);
        Editor.SelectAll();
    }

    /// <summary>Asks again which variables there are, because the project may have changed.</summary>
    public void Refresh()
    {
        var before = Variables;
        variables = ConditionBox.GetWorkspace(this) is { } workspace ? ProjectVariables.For(workspace, Use) : VariableSet.None;
        insert.IsVisible = Use != VariableUse.None && !IsReadOnly;
        ToolTip.SetTip(insert, $"Insert a variable (type {variables.Opening} or press Ctrl+Space)");
        if (!before.SequenceEqual(Variables)) Editor.TextArea.TextView.Redraw();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (Editor is null) return;
        if (change.Property == TextProperty)
        {
            if (updating || Editor.Text == (Text ?? "")) return;
            // Another item was selected, or the project was undone.
            updating = true;
            try { Editor.Text = Text ?? ""; Editor.Document.UndoStack.ClearAll(); Refresh(); } finally { updating = false; }
        }
        else if (change.Property == PlaceholderTextProperty) placeholder.Text = PlaceholderText;
        else if (change.Property == UseProperty || change.Property == ConditionBox.WorkspaceProperty) Refresh();
        else if (change.Property == IsReadOnlyProperty) { Editor.IsReadOnly = IsReadOnly; Refresh(); }
        else if (change.Property == AcceptsReturnProperty || change.Property == TextWrappingProperty) Layout();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Refresh(); }

    // The space around the text belongs to it.
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Editor.TextArea.Focus();
        if (Editor.TextArea.TextView.GetPosition(e.GetPosition(Editor.TextArea.TextView) + Editor.TextArea.TextView.ScrollOffset) is null) Editor.CaretOffset = Editor.Document.TextLength;
        e.Handled = true;
    }

    private void Layout()
    {
        Editor.WordWrap = TextWrapping != TextWrapping.NoWrap;
        PseudoClasses.Set(":tall", AcceptsReturn || Editor.WordWrap);
    }

    private void OnEditorKey(object? sender, KeyEventArgs e)
    {
        List.HandleKey(e);
        if (e.Handled) return;
        // Tab goes to the next box, and a dialog may want the Enter key, as with an ordinary text box. The editor would type them.
        if (e.Key == Key.Enter && !AcceptsReturn || e is { Key: Key.Tab, KeyModifiers: KeyModifiers.None or KeyModifiers.Shift })
        {
            e.Handled = true;
            (Parent as Interactive)?.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers, Source = this });
            return;
        }
        if (e is { Key: Key.V, KeyModifiers: KeyModifiers.Control } or { Key: Key.Insert, KeyModifiers: KeyModifiers.Shift }) { Paste(); e.Handled = true; }
    }

    private async void Paste()
    {
        if (IsReadOnly || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard || await clipboard.TryGetTextAsync() is not { Length: > 0 } text) return;
        if (!AcceptsReturn) text = text.TrimEnd('\r', '\n').ReplaceLineEndings(" ");
        Editor.TextArea.Selection.ReplaceSelectionWithText(text);
        Editor.TextArea.Caret.BringCaretToView();
    }

    private MenuFlyout Menu()
    {
        MenuItem Item(string text, Key key, Action click) { var item = new MenuItem { Header = text, InputGesture = new(key, KeyModifiers.Control) }; item.Click += (_, _) => click(); return item; }
        var (cut, copy, paste, variable) = (Item("Cut", Key.X, () => Editor.Cut()), Item("Copy", Key.C, () => Editor.Copy()), Item("Paste", Key.V, Paste), Item("Insert a variable", Key.Space, () => List.Open()));
        var menu = new MenuFlyout { Items = { cut, copy, paste, new Separator(), variable } };
        menu.Opening += (_, _) => (cut.IsEnabled, copy.IsEnabled, paste.IsEnabled, variable.IsEnabled) = (!IsReadOnly && Editor.SelectionLength > 0, Editor.SelectionLength > 0, !IsReadOnly, !IsReadOnly && Use != VariableUse.None);
        return menu;
    }

    /// <summary>The caret is before or after a variable, never in it.</summary>
    private void KeepOutside()
    {
        var caret = Editor.CaretOffset;
        if (caret > Editor.Document.TextLength) return;
        var line = Editor.Document.GetLineByOffset(caret);
        var (text, column) = (Editor.Document.GetText(line), caret - line.Offset);
        for (var next = variables.Next(text, 0); next is var (at, variable) && at < column; next = variables.Next(text, at + variable.Token.Length))
            if (at + variable.Token.Length > column) { Editor.CaretOffset = line.Offset + at + variable.Token.Length; return; }
    }

    /// <summary>Draws each known variable as one piece. The caret, Backspace and the selection take it as one character.</summary>
    private sealed class Pills(VariableTextBox owner) : VisualLineElementGenerator
    {
        private (int Start, Variable Variable)? Next(int offset)
        {
            var end = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            if (offset >= end) return null;
            return owner.variables.Next(CurrentContext.Document.GetText(offset, end - offset), 0) is var (at, variable) ? (offset + at, variable) : null;
        }

        public override int GetFirstInterestedOffset(int startOffset) => Next(startOffset)?.Start ?? -1;

        public override VisualLineElement? ConstructElement(int offset)
        {
            if (Next(offset) is not var (start, variable) || start != offset) return null;
            var pill = new Border { Child = new TextBlock { Text = variable.Name } };
            pill.Classes.Add("variable");
            // Level with the text around it, so that the line does not grow.
            TextBlock.SetBaselineOffset(pill, 13);
            ToolTip.SetTip(pill, variable.Value.Length > 0 ? $"{variable.Token}\n{variable.Description}\n{variable.Value}" : $"{variable.Token}\n{variable.Description}");
            return new InlineObjectElement(variable.Token.Length, pill);
        }
    }

    private sealed class PlainEditor() : TextEditor(new PlainArea())
    {
        protected override Type StyleKeyOverride => typeof(TextEditor);
    }

    /// <summary>Tells screen readers and test tools what is in the box.</summary>
    private sealed class PlainArea : TextArea
    {
        protected override Type StyleKeyOverride => typeof(TextArea);
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(PlainArea area) : ControlAutomationPeer(area), IValueProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
            protected override string GetClassNameCore() => "TextBox";
            public bool IsReadOnly => area.ReadOnlySectionProvider.CanInsert(0) is false;
            public string? Value => area.Document?.Text;
            public void SetValue(string? value) { if (!IsReadOnly && area.Document is { } document) document.Text = value ?? ""; }
        }
    }
}
