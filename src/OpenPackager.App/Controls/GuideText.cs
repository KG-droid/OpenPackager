using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace OpenPackager.App.Controls;

/// <summary>Shows a topic of the guide.</summary>
public sealed partial class GuideText : StackPanel
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<GuideText, string?>(nameof(Text));
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public GuideText() => Spacing = 10;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty) return;
        Children.Clear();
        foreach (var line in (Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal)) { Children.Add(new TextBlock { Text = line[4..], FontSize = 15, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) }); continue; }
            var item = Item().Match(line);
            var body = Paragraph(line[item.Length..]);
            if (!item.Success) { Children.Add(body); continue; }
            var mark = new TextBlock { Text = item.Value.StartsWith('-') ? "\u2022" : item.Value.Trim(), Width = 22, LineHeight = 21 };
            mark.Bind(TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable("Op.Accent"));
            DockPanel.SetDock(mark, Dock.Left);
            Children.Add(new DockPanel { Children = { mark, body } });
        }
    }

    private static SelectableTextBlock Paragraph(string text)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        foreach (var part in Parts().Split(text))
        {
            if (part.Length == 0) continue;
            block.Inlines!.Add(part switch
            {
                ['*', '*', .., '*', '*'] => new Run(part[2..^2]) { FontWeight = FontWeight.SemiBold },
                ['`', .., '`'] => new Run(part[1..^1]) { FontFamily = new("Cascadia Mono, Consolas, monospace"), FontSize = 12.5 },
                _ => new Run(part)
            });
        }
        return block;
    }

    [GeneratedRegex(@"^(- |\d+\. )")] private static partial Regex Item();
    [GeneratedRegex(@"(\*\*.+?\*\*|`[^`]+`)")] private static partial Regex Parts();
}
