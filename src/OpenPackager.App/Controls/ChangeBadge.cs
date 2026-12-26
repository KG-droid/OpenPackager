using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenPackager.Core.Services;

namespace OpenPackager.App.Controls;

/// <summary>Says whether something was added, removed or changed.</summary>
public sealed class ChangeBadge : Border
{
    public static readonly StyledProperty<ChangeKind> KindProperty = AvaloniaProperty.Register<ChangeBadge, ChangeKind>(nameof(Kind), ChangeKind.Changed);
    public ChangeKind Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    private readonly TextBlock text = new() { FontSize = 11, FontWeight = FontWeight.SemiBold, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };

    public ChangeBadge() { (Child, CornerRadius, Padding, Width) = (text, new(4), new(6, 1), 68); Update(); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty && text is not null) Update();
    }

    private void Update()
    {
        text.Text = Kind.ToString();
        var color = Kind switch { ChangeKind.Added => "Op.Success", ChangeKind.Removed => "Op.Error", _ => "Op.Accent" };
        text[!TextBlock.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(color);
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Op.Hover");
    }
}
