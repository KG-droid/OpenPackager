using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using OpenPackager.App.ViewModels;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Controls;

/// <summary>A text box for an MSI condition that says in words what it means, with a button that helps to build one.</summary>
public class ConditionBox : UserControl
{
    protected override Type StyleKeyOverride => typeof(UserControl);
    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<ConditionBox, string?>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<ConditionUse> UseProperty = AvaloniaProperty.Register<ConditionBox, ConditionUse>(nameof(Use));
    /// <summary>Set once on a parent; every ConditionBox below uses it.</summary>
    public static readonly AttachedProperty<WorkspaceViewModel?> WorkspaceProperty = AvaloniaProperty.RegisterAttached<ConditionBox, Control, WorkspaceViewModel?>("Workspace", inherits: true);
    public static WorkspaceViewModel? GetWorkspace(Control control) => control.GetValue(WorkspaceProperty);
    public static void SetWorkspace(Control control, WorkspaceViewModel? value) => control.SetValue(WorkspaceProperty, value);
    public string? Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public ConditionUse Use { get => GetValue(UseProperty); set => SetValue(UseProperty, value); }

    private readonly TextBox text = new() { PlaceholderText = "Always", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock meaning = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Button build = new() { Content = "Build a condition" };

    public ConditionBox()
    {
        text.Classes.Add("mono");
        meaning.Classes.Add("muted");
        text.Bind(TextBox.TextProperty, new Binding(nameof(Value)) { Source = this, Mode = BindingMode.TwoWay });
        text.Bind(Avalonia.Automation.AutomationProperties.NameProperty, this.GetObservable(Avalonia.Automation.AutomationProperties.NameProperty));
        build.Click += async (_, _) =>
        {
            if (GetWorkspace(this) is not { } workspace) return;
            var builder = new ConditionBuilder(workspace.Model, workspace.UpgradeProperty, Use, Value ?? "");
            if (await workspace.Shell.ShowAsync("Build a condition", builder, "Use this condition")) SetCurrentValue(ValueProperty, builder.Text);
        };
        Content = new StackPanel { Spacing = 6, Children = { text, meaning, build } };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == WorkspaceProperty)
            meaning.Text = GetWorkspace(this) is { } workspace ? new ConditionRules(workspace.Model, workspace.UpgradeProperty).Describe(Value ?? "") : "";
    }
}
