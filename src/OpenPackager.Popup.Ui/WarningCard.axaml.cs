using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>Warns that an installation is about to start, and lets people put it off until a later time on the same day.</summary>
public sealed partial class WarningCard : UserControl
{
    private static readonly Color DefaultAccent = Color.Parse("#255FD9");

    private WarningContent content = new();
    private DateTime chosen;

    public WarningCard()
    {
        InitializeComponent();
        Continue.Click += (_, _) => Decided?.Invoke(null);
        Later.Click += (_, _) => OpenPicker();
        Back.Click += (_, _) => ShowPicker(false);
        Delay.Click += (_, _) => { if (CanDelay) Decided?.Invoke(chosen); };
        HourUp.Click += (_, _) => Move(60);
        HourDown.Click += (_, _) => Move(-60);
        MinuteUp.Click += (_, _) => Move(5);
        MinuteDown.Click += (_, _) => Move(-5);
        HourBox.PointerWheelChanged += (_, e) => { Move(e.Delta.Y > 0 ? 60 : -60); e.Handled = true; };
        MinuteBox.PointerWheelChanged += (_, e) => { Move(e.Delta.Y > 0 ? 5 : -5); e.Handled = true; };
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
        var brush = new SolidColorBrush(accent);
        var onAccent = ReadableColors.Luminance(accent) > 0.4 ? Brushes.Black : Brushes.White;
        (TabShape.Fill, Bar.Accent, Continue.Background, Delay.Background) = (brush, brush, brush, brush);
        (Continue.Foreground, Delay.Foreground) = (onAccent, onAccent);
        (CompanyLogo.Source, Tab.IsVisible) = (content.CompanyLogo, content.CompanyLogo is not null);
        (ProductIcon.Source, ProductIcon.IsVisible) = (content.ProductIcon, content.ProductIcon is not null);
        ProductName.Text = content.ProductName;
        (Version.Text, Version.IsVisible) = ("Version " + content.Version, content.Version.Length > 0);
        ActionText.Text = content.Action;
        ActionIcon.Data = WarningIcons.Find(content.Icon);
        var message = RichText.Fill(content.Message, content.ProductName, content.Version);
        Message.Inlines = [.. message.Select(Format)];
        // Large letters need lines that grow with them.
        Message.LineHeight = message.Any(r => r.Style.Size > Message.FontSize) ? double.NaN : 19;
        ProgramsBox.IsVisible = content.Programs.Count > 0;
        Programs.Children.Clear();
        Programs.Children.AddRange(content.Programs.Select(ProgramTile));
        SetRemaining(TimeSpan.FromMinutes(content.Minutes));
        ShowPicker(false);
    }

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
        Width = 74, Spacing = 4,
        Children =
        {
            program.Icon is { } icon ? new Image { Source = icon, Width = 30, Height = 30 }
                : new Border { Width = 30, Height = 30, Child = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M3,5 H27 V25 H3 Z M3,10 H27"), Stroke = Brushes.Gray, StrokeThickness = 2 } },
            new TextBlock { Text = program.Name, FontSize = 11, MaxLines = 2, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, [ToolTip.TipProperty] = program.Name }
        }
    };

    /// <summary>Moves the countdown.</summary>
    public void SetRemaining(TimeSpan left)
    {
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        var time = left.TotalMinutes > 1 ? $"{Math.Ceiling(left.TotalMinutes)} minutes" : left.TotalSeconds > 59 ? "1 minute" : $"{Math.Ceiling(left.TotalSeconds)} seconds";
        var action = content.Action.ToLower(CultureInfo.CurrentCulture);
        Countdown.Text = !content.ContinuesByItself ? $"If you do not choose within {time}, you will be asked again another time."
            : $"The {action} starts by itself in {time}.";
        Bar.Value = 100 * Math.Clamp(left.TotalMinutes / Math.Max(1, content.Minutes), 0, 1);
        // Shortly before midnight, no time is left to choose.
        var canDelay = content.CanDelay && LastTime > Clock();
        Later.IsVisible = canDelay;
        Grid.SetColumn(Continue, canDelay ? 2 : 0);
        Grid.SetColumnSpan(Continue, canDelay ? 1 : 3);
        DelayNote.Text = canDelay ? "You can delay this until later today." : "This cannot be delayed any more.";
        if (Picker.IsVisible && !canDelay) ShowPicker(false);
        if (Picker.IsVisible) RefreshPicker();
    }

    // ---- Choosing a time ----------------------------------------------------------------------------------------------

    private DateTime LastTime => (Day ?? Clock()).Date.AddMinutes(23 * 60 + 55);
    private bool CanDelay => chosen > Clock() && chosen <= LastTime;

    public void OpenPicker()
    {
        // Half an hour from now, on a round five minutes, but still today.
        var now = Clock();
        chosen = now.Date.AddMinutes(Math.Ceiling((now.TimeOfDay.TotalMinutes + 30) / 5) * 5);
        if (chosen > LastTime) chosen = LastTime;
        ShowPicker(true);
        RefreshPicker();
    }

    private void ShowPicker(bool visible) => (Picker.IsVisible, Question.IsVisible) = (visible, !visible);

    /// <summary>Turns the clock without changing the day.</summary>
    private void Move(int minutes)
    {
        const int day = 24 * 60;
        chosen = chosen.Date.AddMinutes(((int)chosen.TimeOfDay.TotalMinutes + minutes + day) % day);
        RefreshPicker();
    }

    private void RefreshPicker()
    {
        var culture = CultureInfo.CurrentCulture;
        var twelve = culture.DateTimeFormat.ShortTimePattern.Contains('h');
        PickerTitle.Text = $"When should the {content.Action.ToLower(culture)} start today? You will see this message again then.";
        Hour.Text = chosen.ToString(twelve ? "%h" : "HH", culture);
        Minute.Text = chosen.ToString("mm", culture);
        (HalfDay.Text, HalfDay.IsVisible) = (chosen.ToString("tt", culture), twelve);
        PickerNote.Text = CanDelay ? "" : "This time has passed. Choose a later one.";
        PickerNote.IsVisible = PickerNote.Text.Length > 0;
        Delay.IsEnabled = CanDelay;
    }
}
