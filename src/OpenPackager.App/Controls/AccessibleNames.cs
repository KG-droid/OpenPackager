using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace OpenPackager.App.Controls;

/// <summary>Gives buttons and list items the name of the text they show, so that screen readers and test tools do not read out the name of a class.</summary>
internal static class AccessibleNames
{
    public static void Register()
    {
        Control.LoadedEvent.AddClassHandler<Button>(Name);
        Control.LoadedEvent.AddClassHandler<ListBoxItem>(Name);
        Control.LoadedEvent.AddClassHandler<ComboBoxItem>(Name);
        Control.LoadedEvent.AddClassHandler<TreeViewItem>(Name);
        Control.LoadedEvent.AddClassHandler<TextBox>(Box);
        Control.LoadedEvent.AddClassHandler<ComboBox>(Box);
        Control.LoadedEvent.AddClassHandler<VariableTextBox>(Box);
    }

    /// <summary>A box that is not alone in its field, or has none.</summary>
    private static void Box(Control box, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(AutomationProperties.GetName(box)) && (box.FindAncestorOfType<Field>()?.Label ?? (box as TextBox)?.PlaceholderText ?? (box as VariableTextBox)?.PlaceholderText) is { Length: > 0 } name) AutomationProperties.SetName(box, name);
    }

    private static void Name(Control control, RoutedEventArgs e)
    {
        if (control is { Name: "PART_SecondaryButton", TemplatedParent: SplitButton }) AutomationProperties.SetName(control, "More");
        if (!string.IsNullOrEmpty(AutomationProperties.GetName(control)) || control is ContentControl { Content: string }) return;
        // The text may change, for example while an item is renamed.
        if (control.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsVisible && !string.IsNullOrEmpty(t.Text)) is { } text) control.Bind(AutomationProperties.NameProperty, text.GetObservable(TextBlock.TextProperty));
        else if (ToolTip.GetTip(control) is string tip) AutomationProperties.SetName(control, tip);
    }
}
