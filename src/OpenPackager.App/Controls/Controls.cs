using System.Collections;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenPackager.Core.Models;

namespace OpenPackager.App.Controls;

/// <summary>A form row: label, editor and an optional explanation.</summary>
public class Field : ContentControl
{
    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<Field, string?>(nameof(Label));
    public static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<Field, string?>(nameof(Hint));
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Hint { get => GetValue(HintProperty); set => SetValue(HintProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Screen readers announce the label with the editor it belongs to.
        if ((change.Property == LabelProperty || change.Property == ContentProperty) && Content is Control editor && Label is not null)
            Avalonia.Automation.AutomationProperties.SetName(editor, Label);
    }
}

/// <summary>What a list page needs to offer for <see cref="ListDetail"/> to drive it.</summary>
public interface IListEditor
{
    event Action? Added;
    ICommand AddCommand { get; }
    ICommand RemoveCommand { get; }
    ICommand DuplicateCommand { get; }
    string AddLabel { get; }
    string EmptyTitle { get; }
    string EmptyText { get; }
    string SearchText { get; set; }
    bool IsEmpty { get; }
    bool HasSelection { get; }
}

public class ListDetail : TemplatedControl
{
    public static readonly StyledProperty<IListEditor?> EditorProperty = AvaloniaProperty.Register<ListDetail, IListEditor?>(nameof(Editor));
    public static readonly StyledProperty<Control?> ListProperty = AvaloniaProperty.Register<ListDetail, Control?>(nameof(List));
    public static readonly StyledProperty<Control?> DetailProperty = AvaloniaProperty.Register<ListDetail, Control?>(nameof(Detail));
    public static readonly StyledProperty<Control?> ToolsProperty = AvaloniaProperty.Register<ListDetail, Control?>(nameof(Tools));
    public static readonly StyledProperty<Control?> EmptyToolsProperty = AvaloniaProperty.Register<ListDetail, Control?>(nameof(EmptyTools));
    public static readonly StyledProperty<double> DetailWidthProperty = AvaloniaProperty.Register<ListDetail, double>(nameof(DetailWidth), 380);
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<ListDetail, Geometry?>(nameof(Icon));
    public IListEditor? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }
    public Control? List { get => GetValue(ListProperty); set => SetValue(ListProperty, value); }
    public Control? Detail { get => GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public Control? Tools { get => GetValue(ToolsProperty); set => SetValue(ToolsProperty, value); }
    public Control? EmptyTools { get => GetValue(EmptyToolsProperty); set => SetValue(EmptyToolsProperty, value); }
    public double DetailWidth { get => GetValue(DetailWidthProperty); set => SetValue(DetailWidthProperty, value); }
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    private IListEditor? watched;
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Watch(Editor); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { base.OnDetachedFromVisualTree(e); Watch(null); }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EditorProperty && this.IsAttachedToVisualTree()) Watch(Editor);
        else if (change.Property == ListProperty && List is { } list)
            RowMenu.Attach(list, new RowAction("Duplicate", "Icon.Copy", () => Editor?.DuplicateCommand), new RowAction("Remove", "Icon.Delete", () => Editor?.RemoveCommand, RowMenu.Delete));
    }

    private void Watch(IListEditor? editor)
    {
        if (watched is not null) watched.Added -= FillIn;
        if ((watched = editor) is not null) watched.Added += FillIn;
    }

    private void FillIn() => Dispatcher.UIThread.Post(() =>
    {
        if (Detail?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) is not { } box) return;
        box.Focus();
        box.SelectAll();
    }, DispatcherPriority.Background);

    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Delete removes the item unless the user is typing in a text box, which handles the key itself.
        if (e.Handled || e.Key != Avalonia.Input.Key.Delete || e.Source is TextBox or AvaloniaEdit.Editing.TextArea || Editor?.RemoveCommand.CanExecute(null) != true) return;
        Editor.RemoveCommand.Execute(null);
        e.Handled = true;
    }
}

public class FormatBadge : TemplatedControl
{
    public static readonly StyledProperty<PackageFormats> FormatsProperty = AvaloniaProperty.Register<FormatBadge, PackageFormats>(nameof(Formats), PackageFormats.Msi);
    public PackageFormats Formats { get => GetValue(FormatsProperty); set => SetValue(FormatsProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != FormatsProperty) return;
        PseudoClasses.Set(":msix", Formats == PackageFormats.Msix);
        PseudoClasses.Set(":both", Formats == PackageFormats.Both);
    }
}

public sealed record Choice(string Id, string Name, string Detail = "") { public override string ToString() => Name; }

/// <summary>
/// A combo box that picks an item by its key. Unlike binding SelectedValue, it never clears the bound value when the
/// list of choices is refreshed.
/// </summary>
public class ChoiceBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);
    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<ChoiceBox, string?>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    private bool updating;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == ItemsSourceProperty) Select();
        else if (change.Property == SelectedItemProperty && !updating && SelectedItem is Choice choice && choice.Id != (Value ?? "")) Value = choice.Id;
    }

    private void Select()
    {
        updating = true;
        try { SelectedItem = (ItemsSource as IEnumerable)?.OfType<Choice>().FirstOrDefault(c => c.Id == (Value ?? "")); }
        finally { updating = false; }
    }
}

/// <summary>A text box for a file or folder, with a browse button. Chosen paths become relative to the project when possible.</summary>
public class PathBox : TemplatedControl
{
    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<PathBox, string?>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<Services.FileKind?> KindProperty = AvaloniaProperty.Register<PathBox, Services.FileKind?>(nameof(Kind));
    public static readonly StyledProperty<string?> PlaceholderProperty = AvaloniaProperty.Register<PathBox, string?>(nameof(Placeholder));
    /// <summary>Set once on a parent; every PathBox below uses it to shorten paths.</summary>
    public static readonly AttachedProperty<Func<string, string>?> RelativizeProperty = AvaloniaProperty.RegisterAttached<PathBox, Control, Func<string, string>?>("Relativize", inherits: true);
    public static Func<string, string>? GetRelativize(Control control) => control.GetValue(RelativizeProperty);
    public static void SetRelativize(Control control, Func<string, string>? value) => control.SetValue(RelativizeProperty, value);
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    /// <summary>The files to offer, or null to choose a folder.</summary>
    public Services.FileKind? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public string? Placeholder { get => GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<Button>("PART_Browse") is { } button) button.Click += async (_, _) => await BrowseAsync();
    }

    private async Task BrowseAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var chosen = Kind is null
            ? (await storage.OpenFolderPickerAsync(new() { Title = "Choose a folder" })).FirstOrDefault()?.Path
            : (await storage.OpenFilePickerAsync(new() { Title = "Choose a file", FileTypeFilter = [new(Kind.Name) { Patterns = Kind.Patterns }] })).FirstOrDefault()?.Path;
        if (chosen is { IsAbsoluteUri: true, IsFile: true }) Value = GetRelativize(this)?.Invoke(chosen.LocalPath) ?? chosen.LocalPath;
    }
}
