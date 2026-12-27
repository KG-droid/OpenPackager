using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace OpenPackager.Popup.Ui;

/// <summary>Warns that an installation is about to start, and lets people put it off until a later time on the same day.</summary>
public sealed partial class WarningCard : UserControl
{
    private static readonly Color DefaultAccent = Color.Parse("#255FD9");

    private WarningContent content = new();

    public WarningCard()
    {
        InitializeComponent();
        FinalIcon.Data = WarningIcons.Find("Warning");
        Continue.Click += (_, _) => Decided?.Invoke(null);
        // On the last day people first read that it is the last one.
        Later.Click += (_, _) => { if (content.DaysLeft == 1) Show(FinalNotice); else OpenPicker(); };
        Understood.Click += (_, _) => OpenPicker();
        Back.Click += (_, _) => Show(Question);
        Delay.Click += (_, _) => { if (CanDelay) Decided?.Invoke(Chosen); };
        Time.Changed += RefreshPicker;
        ActualThemeVariantChanged += (_, _) => ShowProductIcon();
    }

    /// <summary>The time to wait until, or null to go ahead now.</summary>
    public event Action<DateTime?>? Decided;

    /// <summary>The clock. Tests and pictures set their own.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;

    /// <summary>The day the message appeared on, which is the only one that can be chosen. Today when it is not set.</summary>
    public DateTime? Day { get; set; }

    public WarningContent Warning
    {
        get => content;
        set { content = value; Fill(); }
    }

    private void Fill()
    {
        var accent = Color.TryParse(content.Accent, out var parsed) ? parsed : DefaultAccent;
        var (brush, onAccent) = (new SolidColorBrush(accent), Readable(accent));
        (TabShape.Fill, Bar.Accent) = (brush, new SolidColorBrush(Vivid(accent)));
        foreach (var button in (Button[])[Later, Continue, Back, Delay]) (button.Background, button.Foreground) = (brush, new SolidColorBrush(onAccent));
        CompanyLogo.Source = LogoOutline.Apply(content.CompanyLogo, accent, onAccent);
        (Tab.IsVisible, NoTab.IsVisible) = (content.CompanyLogo is not null, content.CompanyLogo is null);
        ShowProductIcon();
        ProductName.Text = content.ProductName;
        (Version.Text, Version.IsVisible) = ("Version: " + content.Version, content.Version.Length > 0);
        ActionText.Text = content.Action;
        ActionIcon.Data = WarningIcons.Find(content.Icon);
        var message = RichText.Fill(content.Message, content.ProductName, content.Version);
        Message.Inlines = [.. message.Select(Format)];
        Programs.IsVisible = content.Programs.Count > 0;
        Programs.Show(content.Programs.Select(ProgramTile));
        SetRemaining(TimeSpan.FromMinutes(content.Minutes));
        Show(Question);
    }

    /// <summary>It stands on the card itself, so its outline depends on the theme.</summary>
    private void ShowProductIcon()
    {
        var back = ActualThemeVariant == ThemeVariant.Dark ? Color.Parse("#161616") : Colors.White;
        (ProductIcon.Source, ProductIcon.IsVisible) = (LogoOutline.Apply(content.ProductIcon, back, Readable(back)), content.ProductIcon is not null);
    }

    /// <summary>Black or white, whichever can be read on the color.</summary>
    private static Color Readable(Color back) => (0.299 * back.R + 0.587 * back.G + 0.114 * back.B) / 255 > 0.5 ? Colors.Black : Colors.White;

    /// <summary>The same color with more strength, for the bar.</summary>
    private static Color Vivid(Color color) => color.ToHsv() is var hsv && hsv.S == 0 ? new HsvColor(1, 0, 0.6, hsv.V).ToRgb() : new HsvColor(1, hsv.H, hsv.S + (1 - hsv.S) * 0.6, hsv.V).ToRgb();

    private static Run Format(RichTextRun piece)
    {
        var run = new Run(piece.Text);
        if (piece.Style.Bold) run.FontWeight = FontWeight.Bold;
        if (piece.Style.Italic) run.FontStyle = FontStyle.Italic;
        if (piece.Style.Size is { } size) run.FontSize = size;
        if (piece.Style.Color is { } color) run.Foreground = new SolidColorBrush(ReadableColors.Clamp(color));
        return run;
    }

    private static Control ProgramTile(AffectedProgram program) => new StackPanel
    {
        Spacing = 2, [ToolTip.TipProperty] = program.Name,
        Children =
        {
            program.Icon is { } icon ? new Image { Source = icon, Height = 35 }
                : new Border { Height = 35, Width = 35, Child = new Avalonia.Controls.Shapes.Path { Data = WarningIcons.Find("Application"), Fill = Brushes.Gray, Stretch = Stretch.Uniform, Margin = new(3) } },
            new TextBlock { Text = program.Name, FontSize = 10, MaxWidth = 130, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
        }
    };

    /// <summary>Moves the countdown.</summary>
    public void SetRemaining(TimeSpan left)
    {
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        // Shortly before midnight, no time is left to choose.
        var canDelay = content.DaysLeft > 0 && LastTime > Clock();
        var time = left.TotalSeconds > 59 ? $"{Math.Ceiling(left.TotalMinutes)}min" : $"{Math.Ceiling(left.TotalSeconds)}s";
        Countdown.Text = $"{(canDelay ? "If no choice is made, the" : "The")} {content.Action} will {(content.ContinuesByItself ? "Continue" : "Skip")} after the timer below expires in {time}";
        Bar.Value = 100 * Math.Clamp(left.TotalMinutes / Math.Max(1, content.Minutes), 0, 1);
        Later.IsVisible = canDelay;
        var days = content.DaysLeft == 1 ? "1 day remaining" : $"{content.DaysLeft} days remaining";
        ToolTip.SetTip(Later, days);
        AutomationProperties.SetHelpText(Later, days);
        if (!Question.IsVisible && !canDelay) Show(Question);
        if (Picker.IsVisible) RefreshPicker();
    }

    // ---- Choosing a time ----------------------------------------------------------------------------------------------

    private DateTime LastTime => (Day ?? Clock()).Date.AddMinutes(24 * 60 - 1);
    private DateTime Chosen => (Day ?? Clock()).Date + Time.Time;
    private bool CanDelay => Chosen > Clock() && Chosen <= LastTime;

    public void OpenPicker()
    {
        // Half an hour from now, but still today.
        var later = Clock().AddMinutes(30);
        Time.Time = later > LastTime ? LastTime.TimeOfDay : later.TimeOfDay;
        Show(Picker);
        RefreshPicker();
    }

    private void Show(Control page)
    {
        Time.IsOpen = false;
        foreach (var each in (Control[])[Question, FinalNotice, Picker]) each.IsVisible = each == page;
    }

    private void RefreshPicker() => (Delay.IsEnabled, PickerNote.IsVisible) = (CanDelay, !CanDelay);
}
