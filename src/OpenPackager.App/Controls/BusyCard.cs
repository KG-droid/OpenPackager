using System.Numerics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;

namespace OpenPackager.App.Controls;

/// <summary>
/// Covers what is behind it and says what the app is busy with. Its animations belong to the thread that draws, so they go on while the thread
/// of the window is busy. That is also why it can wait a moment before it appears: nothing flashes when the work is short.
/// </summary>
public sealed class BusyCard : Border
{
    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<BusyCard, string?>(nameof(Text));
    /// <summary>What the app is doing. Nothing is shown when it is empty.</summary>
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private readonly TextBlock text = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Panel ring = new() { Width = 22, Height = 22 };

    public BusyCard()
    {
        IsVisible = false;
        // An arc of three quarters.
        var arc = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M11,2 A9,9 0 1 1 2,11"), StrokeThickness = 2.5, StrokeLineCap = PenLineCap.Round };
        arc[!Shape.StrokeProperty] = this.GetResourceObservable("Op.Accent").ToBinding();
        ring.Children.Add(arc);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { ring, text } };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty) return;
        if (Text is { Length: > 0 }) text.Text = Text;
        var was = IsVisible;
        IsVisible = Text is { Length: > 0 };
        if (IsVisible && !was) Animate();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); if (IsVisible) Animate(); }

    private void Animate()
    {
        if (ElementComposition.GetElementVisual(this) is not { } all || ElementComposition.GetElementVisual(ring) is not { } turning) return;
        var appear = all.Compositor.CreateScalarKeyFrameAnimation();
        appear.InsertKeyFrame(0, 0);
        appear.InsertKeyFrame(0.6f, 0, new LinearEasing());
        appear.InsertKeyFrame(1, 1, new LinearEasing());
        appear.Duration = TimeSpan.FromMilliseconds(300);
        all.StartAnimation("Opacity", appear);

        turning.CenterPoint = new((float)ring.Width / 2, (float)ring.Height / 2, 0);
        var turn = turning.Compositor.CreateScalarKeyFrameAnimation();
        turn.InsertKeyFrame(0, 0);
        turn.InsertKeyFrame(1, MathF.Tau, new LinearEasing());
        turn.Duration = TimeSpan.FromSeconds(0.9);
        turn.IterationBehavior = AnimationIterationBehavior.Forever;
        turning.StartAnimation("RotationAngle", turn);
    }

    /// <summary>Does work that only the thread of the window can do, with a card in front of it until the result is drawn.</summary>
    /// <param name="show">Sets the text of the card, and clears it with an empty one.</param>
    public static async Task RunAsync(Action<string> show, string text, Action work)
    {
        show(text);
        try
        {
            await Drawn();
            work();
            await Drawn();
        }
        finally { show(""); }
        // Drawing goes before this priority.
        static async Task Drawn() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
