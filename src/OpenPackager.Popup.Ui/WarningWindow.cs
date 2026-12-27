using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenPackager.Popup.Ui;

/// <summary>The card in the corner of the screen, above everything else, with its countdown running.</summary>
public sealed class WarningWindow : Window
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly DispatcherTimer timer;
    private bool done;

    public WarningWindow(WarningContent content)
    {
        Title = content.ProductName;
        (Topmost, ShowInTaskbar, CanResize, SizeToContent) = (true, false, false, SizeToContent.WidthAndHeight);
        (WindowDecorations, WindowStartupLocation) = (WindowDecorations.None, WindowStartupLocation.Manual);
        (Background, TransparencyLevelHint) = (Brushes.Transparent, [WindowTransparencyLevel.Transparent]);
        // Appearing while someone types must not turn a key press into an answer.
        ShowActivated = false;
        Card = new() { Day = DateTime.Today, Warning = content };
        Content = Card;
        Card.Decided += until => Finish(new(until is null ? WarningAnswer.Continue : WarningAnswer.Later, until));
        var limit = TimeSpan.FromMinutes(content.Minutes);
        timer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) =>
        {
            // Errors in a timer are dropped without a word. This way they end the program, and the installer knows.
            Dispatcher.UIThread.Post(() => Card.SetRemaining(limit - clock.Elapsed));
            if (clock.Elapsed >= limit) Finish(new(WarningAnswer.TimeIsUp, null));
        });
        Opened += (_, _) => { Place(); timer.Start(); };
        SizeChanged += (_, _) => Place();
        ScalingChanged += (_, _) => Place();
        // Alt+F4 is not an answer.
        Closing += (_, e) => e.Cancel = !done && e.CloseReason == WindowCloseReason.WindowClosing && !AllowClosing;
    }

    public WarningCard Card { get; }
    /// <summary>For trying the popup out.</summary>
    public bool AllowClosing { get; init; }
    public event Action<WarningResult>? Finished;

    private void Finish(WarningResult result)
    {
        if (done) return;
        done = true;
        timer.Stop();
        // The answer counts, whatever happens to the window.
        Finished?.Invoke(result);
        // Closing ends the program. A screen reader that pressed the button gets its reply first.
        Dispatcher.UIThread.Post(Close, DispatcherPriority.Background);
    }

    private void Place()
    {
        if (Screens.Primary is not { } screen) return;
        var size = PixelSize.FromSize(ClientSize, screen.Scaling);
        Position = new(screen.WorkingArea.Right - size.Width - 5, screen.WorkingArea.Bottom - size.Height - 5);
    }
}

public enum WarningAnswer { Continue, Later, TimeIsUp }

public sealed record WarningResult(WarningAnswer Answer, DateTime? Until);
