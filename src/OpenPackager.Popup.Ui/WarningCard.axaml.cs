using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>Warns that an installation is about to start, and lets people put it off until a time they choose.</summary>
public sealed partial class WarningCard : UserControl
{
    private const double InnerWidth = 304;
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

    public WarningContent Warning
    {
        get => content;
        set { content = value; Fill(); }
    }

    private void Fill()
    {
        var accent = Color.TryParse(content.Accent, out var parsed) ? parsed : DefaultAccent;
        var brush = new SolidColorBrush(accent);
        var onAccent = Luminance(accent) > 0.4 ? Brushes.Black : Brushes.White;
        (TabShape.Fill, Bar.Background, Continue.Background, Delay.Background) = (brush, brush, brush, brush);
        (Continue.Foreground, Delay.Foreground) = (onAccent, onAccent);
        (CompanyLogo.Source, Tab.IsVisible) = (content.CompanyLogo, content.CompanyLogo is not null);
        (ProductIcon.Source, ProductIcon.IsVisible) = (content.ProductIcon, content.ProductIcon is not null);
        ProductName.Text = content.ProductName;
        (Version.Text, Version.IsVisible) = ("Version " + content.Version, content.Version.Length > 0);
        ActionText.Text = content.Action;
        ActionIcon.Data = WarningIcons.Find(content.Icon);
        Message.Inlines = [.. Format(content.Message)];
        ProgramsBox.IsVisible = content.Programs.Count > 0;
        Programs.Children.Clear();
        Programs.Children.AddRange(content.Programs.Select(ProgramTile));
        var canDelay = content.DaysLeft is not null;
        Later.IsVisible = canDelay;
        Grid.SetColumn(Continue, canDelay ? 2 : 0);
        Grid.SetColumnSpan(Continue, canDelay ? 1 : 3);
        DaysLeft.Text = content.DaysLeft switch { null => "This cannot be delayed any more.", 0 => "Today is the last day you can delay this.", 1 => "You can delay this until tomorrow.", var days => $"You can delay this for up to {days} days." };
        SetRemaining(TimeSpan.FromMinutes(content.Minutes));
        ShowPicker(false);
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
            : content.DaysLeft is null ? $"The {action} starts by itself in {time}." : $"If you do not choose, the {action} starts in {time}.";
        Bar.Width = InnerWidth * Math.Clamp(left.TotalMinutes / Math.Max(1, content.Minutes), 0, 1);
        Bar.HorizontalAlignment = HorizontalAlignment.Left;
        if (Picker.IsVisible) RefreshPicker();
    }

    // ---- Choosing a time ----------------------------------------------------------------------------------------------

    private DateTime LastDay => Clock().Date.AddDays(content.DaysLeft ?? 0);
    private bool CanDelay => chosen > Clock() && chosen.Date <= LastDay;

    public void OpenPicker()
    {
        // Half an hour from now, on a round five minutes.
        var start = Clock().AddMinutes(30);
        chosen = start.Date.AddMinutes(Math.Ceiling(start.TimeOfDay.TotalMinutes / 5) * 5);
        if (chosen.Date > LastDay) chosen = LastDay.AddMinutes(23 * 60 + 55);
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
        PickerTitle.Text = $"When should the {content.Action.ToLower(culture)} start? You will see this message again then.";
        Hour.Text = chosen.ToString(twelve ? "%h" : "HH", culture);
        Minute.Text = chosen.ToString("mm", culture);
        (HalfDay.Text, HalfDay.IsVisible) = (chosen.ToString("tt", culture), twelve);
        var today = Clock().Date;
        var count = Math.Min(content.DaysLeft ?? 0, 13) + 1;
        if (Days.Children.Count != count || !Equals(Days.Tag, today))
        {
            Days.Tag = today;
            Days.Children.Clear();
            for (var i = 0; i < count; i++)
            {
                var date = today.AddDays(i);
                var button = new Button { Classes = { "day" }, Tag = date, Content = i switch { 0 => "Today", 1 => "Tomorrow", < 7 => date.ToString("dddd", culture), _ => date.ToString("ddd d MMM", culture) } };
                button.Click += (_, _) => { chosen = date + chosen.TimeOfDay; RefreshPicker(); };
                Days.Children.Add(button);
            }
        }
        foreach (var button in Days.Children.OfType<Button>())
        {
            var selected = Equals(button.Tag, chosen.Date);
            if (selected) { button.Background = Delay.Background; button.Foreground = Delay.Foreground; }
            else { button.ClearValue(BackgroundProperty); button.ClearValue(ForegroundProperty); }
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        PickerNote.Text = chosen <= Clock() ? "This time has passed. Choose a later one."
            : chosen.Date == LastDay && LastDay > today ? "This is the last day. It cannot be delayed again after that." : "";
        PickerNote.IsVisible = PickerNote.Text.Length > 0;
        Delay.IsEnabled = CanDelay;
    }

    // ---- Text and color -----------------------------------------------------------------------------------------------

    /// <summary>Reads **bold** and *italic*. A star without a partner stays a star.</summary>
    public static IEnumerable<Run> Format(string text)
    {
        bool bold = false, italic = false;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '*') continue;
            var two = i + 1 < text.Length && text[i + 1] == '*';
            var open = two ? bold : italic;
            if (!open && text.IndexOf(two ? "**" : "*", i + (two ? 2 : 1), StringComparison.Ordinal) < 0) { if (two) i++; continue; }
            if (i > start) yield return Piece(start, i);
            if (two) { bold = !bold; i++; } else italic = !italic;
            start = i + 1;
        }
        if (start < text.Length) yield return Piece(start, text.Length);
        Run Piece(int from, int to)
        {
            var run = new Run(text[from..to]);
            if (bold) run.FontWeight = FontWeight.Bold;
            if (italic) run.FontStyle = FontStyle.Italic;
            return run;
        }
    }

    private static double Luminance(Color color)
    {
        static double Part(byte value) { var c = value / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        return 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);
    }
}
