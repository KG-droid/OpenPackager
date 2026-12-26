using System.Xml;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace OpenPackager.App.Controls;

/// <summary>A PowerShell editor with line numbers and colours that follow the light or dark theme.</summary>
public class CodeBox : TextEditor
{
    private static readonly Lazy<IHighlightingDefinition> Light = new(() => LoadColours("Light")), Dark = new(() => LoadColours("Dark"));
    public static readonly StyledProperty<string?> CodeProperty = AvaloniaProperty.Register<CodeBox, string?>(nameof(Code), defaultBindingMode: BindingMode.TwoWay);
    public string? Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }
    protected override Type StyleKeyOverride => typeof(TextEditor);
    private bool updating;

    public CodeBox()
    {
        Classes.Add("code");
        ShowLineNumbers = true;
        Options.IndentationSize = 4;
        Options.ConvertTabsToSpaces = true;
        Options.EnableHyperlinks = Options.EnableEmailHyperlinks = false;
        TextArea.Bind(AutomationProperties.NameProperty, this.GetObservable(AutomationProperties.NameProperty));
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    /// <summary>Adds a line of code below the one the cursor is on.</summary>
    public void InsertLine(string code)
    {
        var line = Document.GetLineByOffset(Math.Min(CaretOffset, Document.TextLength));
        var text = line.Length == 0 ? code : "\n" + code;
        var at = line.EndOffset;
        Document.Insert(at, text);
        CaretOffset = at + text.Length;
        TextArea.Focus();
    }

    private void ApplyTheme() => SyntaxHighlighting = (ActualThemeVariant == ThemeVariant.Dark ? Dark : Light).Value;

    private static IHighlightingDefinition LoadColours(string theme)
    {
        using var reader = XmlReader.Create(AssetLoader.Open(new($"avares://OpenPackager/Assets/Syntax/PowerShell{theme}.xshd")));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (updating) return;
        updating = true;
        try { SetCurrentValue(CodeProperty, Text); } finally { updating = false; }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != CodeProperty || updating || Text == (Code ?? "")) return;
        // Another action was selected, or the project was undone.
        updating = true;
        try { Text = Code ?? ""; } finally { updating = false; }
    }
}
