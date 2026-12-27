using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OpenPackager.Popup.Ui;

/// <summary>A button with the time, which opens the face of a clock: first the hour, then the minute. The same as in the popup of Suite Creator.</summary>
public sealed partial class ClockTimePicker : UserControl
{
    private const double Center = 100, Radius = 78;
    private readonly List<TextBlock> numbers = [];
    private TimeSpan time;
    private bool minutes, dragging;

    public ClockTimePicker()
    {
        InitializeComponent();
        Open.IsCheckedChanged += (_, _) =>
        {
            if (Open.IsChecked == true) Show(false);
            Drop.IsOpen = Open.IsChecked == true;
        };
        Drop.Closed += (_, _) => Open.IsChecked = false;
        Done.Click += (_, _) => Drop.IsOpen = false;
        Hour.Click += (_, _) => Show(false);
        Minute.Click += (_, _) => Show(true);
        Am.Click += (_, _) => Choose(TimeSpan.FromHours(time.Hours % 12) + TimeSpan.FromMinutes(time.Minutes));
        Pm.Click += (_, _) => Choose(TimeSpan.FromHours(time.Hours % 12 + 12) + TimeSpan.FromMinutes(time.Minutes));
        Face.PointerPressed += (_, e) => { dragging = true; e.Pointer.Capture(Face); Point(e); };
        Face.PointerMoved += (_, e) => { if (dragging) Point(e); };
        Face.PointerReleased += (_, e) =>
        {
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
            Point(e);
            if (!minutes) Show(true);
        };
        Face.PointerWheelChanged += (_, e) => { Turn(e.Delta.Y > 0 ? 1 : -1); e.Handled = true; };
        Face.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Right or Key.Down or Key.Left)) return;
            Turn(e.Key is Key.Up or Key.Right ? 1 : -1);
            e.Handled = true;
        };
        Show(false);
    }

    /// <summary>Raised when the person chooses another time.</summary>
    public event Action? Changed;

    public TimeSpan Time
    {
        get => time;
        set { time = new(value.Hours, value.Minutes, 0); Refresh(); }
    }

    public bool IsOpen { get => Drop.IsOpen; set => Open.IsChecked = value; }

    private void Choose(TimeSpan value)
    {
        Time = value;
        Changed?.Invoke();
    }

    private void Turn(int steps)
    {
        const int day = 24 * 60;
        Choose(TimeSpan.FromMinutes(((int)time.TotalMinutes + steps * (minutes ? 1 : 60) + day) % day));
    }

    /// <summary>Takes the hour or the minute in the direction of the pointer.</summary>
    private void Point(PointerEventArgs e)
    {
        var at = e.GetPosition(Face);
        var turn = Math.Atan2(at.X - Center, Center - at.Y) / (2 * Math.PI);
        if (turn < 0) turn++;
        Choose(minutes ? new(time.Hours, (int)Math.Round(turn * 60) % 60, 0) : new((int)Math.Round(turn * 12) % 12 + (time.Hours >= 12 ? 12 : 0), time.Minutes, 0));
    }

    /// <summary>Puts the hours or the minutes on the face.</summary>
    private void Show(bool showMinutes)
    {
        minutes = showMinutes;
        Face.Children.RemoveAll(numbers);
        numbers.Clear();
        for (var i = 0; i < 12; i++)
        {
            var value = minutes ? i * 5 : i == 0 ? 12 : i;
            var (x, y) = Place(i / 12.0);
            var number = new TextBlock { Text = value.ToString(minutes ? "00" : "0"), Tag = value, Classes = { "number" } };
            Canvas.SetLeft(number, x - 13);
            Canvas.SetTop(number, y - 10);
            numbers.Add(number);
        }
        Face.Children.AddRange(numbers);
        (Hour.FontWeight, Minute.FontWeight) = minutes ? (FontWeight.Normal, FontWeight.Bold) : (FontWeight.Bold, FontWeight.Normal);
        Refresh();
    }

    private void Refresh()
    {
        var (hour, afternoon) = (time.Hours % 12 == 0 ? 12 : time.Hours % 12, time.Hours >= 12);
        Open.Content = $"{hour:00}:{time.Minutes:00} {(afternoon ? "PM" : "AM")}";
        (Hour.Content, Minute.Content) = (hour.ToString(), time.Minutes.ToString("00"));
        (Am.IsChecked, Pm.IsChecked) = (!afternoon, afternoon);
        var (x, y) = Place(minutes ? time.Minutes / 60.0 : hour / 12.0);
        Hand.EndPoint = new(x, y);
        Canvas.SetLeft(Knob, x - 15);
        Canvas.SetTop(Knob, y - 15);
        var nearest = minutes ? (int)Math.Round(time.Minutes / 5.0) * 5 % 60 : hour;
        foreach (var number in numbers) number.Classes.Set("selected", number.Tag is int value && value == nearest);
        AutomationProperties.SetName(Open, $"Time: {Open.Content}");
        AutomationProperties.SetName(Hour, $"Hour: {hour}");
        AutomationProperties.SetName(Minute, $"Minute: {time.Minutes}");
        AutomationProperties.SetName(Face, minutes ? "Minutes. Use the arrow keys." : "Hours. Use the arrow keys.");
    }

    private static (double X, double Y) Place(double turn) => (Center + Radius * Math.Sin(turn * 2 * Math.PI), Center - Radius * Math.Cos(turn * 2 * Math.PI));
}
