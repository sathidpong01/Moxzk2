using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Controls;
using CanvasPanel = Avalonia.Controls.Canvas;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private static readonly TimeSpan FirstMotionFrame = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan SurfaceRevealTime = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan ReviewCueTime = TimeSpan.FromMilliseconds(300);
    private readonly DispatcherTimer _guidedActivityDelay = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private int _reviewCueVersion;

    private void InitializeWorkspaceFeedback()
    {
        _guidedActivityDelay.Tick += (_, _) =>
        {
            _guidedActivityDelay.Stop();
            GuidedActivity.IsIndeterminate = ClientAreaAnimation.Enabled;
            GuidedActivity.Value = GuidedActivity.IsIndeterminate ? 0 : GuidedActivity.Maximum;
            GuidedActivity.IsVisible = true;
        };
        Canvas.ViewportChanged += ClearCanvasReviewCue;
        Canvas.ViewChanged += ClearCanvasReviewCue;
        foreach (var button in new[] { GeometryButton, HelpButton, GuidedOptions, GuidedOpenNotes })
        {
            if (button.Flyout is Flyout { Content: Control body } flyout)
                flyout.Opened += (_, _) => RevealWorkspaceSurface(body, offsetY: 4);
        }
    }

    private void UpdateGuidedActivity(bool working)
    {
        if (!working)
        {
            _guidedActivityDelay.Stop();
            GuidedActivity.IsIndeterminate = false;
            GuidedActivity.IsVisible = false;
        }
        else if (!GuidedActivity.IsVisible && !_guidedActivityDelay.IsEnabled)
            _guidedActivityDelay.Start();
    }

    private void SetWorkspaceSurfaceVisible(Control surface, bool visible, double offsetX = 0)
    {
        if (surface.IsVisible == visible) return;
        surface.IsVisible = visible;
        if (visible) RevealWorkspaceSurface(surface, offsetX);
    }

    private void RevealWorkspaceSurface(Control surface, double offsetX = 0, double offsetY = 0)
    {
        if (!ClientAreaAnimation.Enabled) return;
        var offset = new TranslateTransform(offsetX, offsetY);
        surface.Transitions = null;
        surface.RenderTransform = offset;
        surface.Opacity = 0.72;
        DispatcherTimer.RunOnce(() =>
        {
            if (_closed || !ReferenceEquals(surface.RenderTransform, offset)) return;
            surface.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = SurfaceRevealTime }];
            offset.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.XProperty, Duration = SurfaceRevealTime, Easing = new CubicEaseOut() },
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = SurfaceRevealTime, Easing = new CubicEaseOut() },
            ];
            surface.Opacity = 1;
            offset.X = offset.Y = 0;
        }, FirstMotionFrame);
    }

    private void ShowCanvasReviewCue(Rect bounds)
    {
        if (!ClientAreaAnimation.Enabled || bounds.Width <= 0 || bounds.Height <= 0) return;
        var page = Document.SelectedPageId;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || page != Document.SelectedPageId || Canvas.IsEditingSelection) return;
            var topLeft = Canvas.PageToScreen(bounds.TopLeft);
            var bottomRight = Canvas.PageToScreen(bounds.BottomRight);
            var cueBounds = new Rect(topLeft, bottomRight).Inflate(2).Intersect(new Rect(Canvas.Bounds.Size));
            if (cueBounds.Width <= 0 || cueBounds.Height <= 0) return;

            var version = ++_reviewCueVersion;
            CanvasPanel.SetLeft(CanvasReviewCue, cueBounds.X);
            CanvasPanel.SetTop(CanvasReviewCue, cueBounds.Y);
            CanvasReviewCue.Width = cueBounds.Width;
            CanvasReviewCue.Height = cueBounds.Height;
            CanvasReviewCue.Transitions = null;
            CanvasReviewCue.Opacity = 0.85;
            CanvasReviewCue.IsVisible = true;
            DispatcherTimer.RunOnce(() =>
            {
                if (_closed || version != _reviewCueVersion) return;
                CanvasReviewCue.Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = ReviewCueTime }];
                CanvasReviewCue.Opacity = 0;
            }, FirstMotionFrame);
            DispatcherTimer.RunOnce(() =>
            {
                if (version == _reviewCueVersion) ClearCanvasReviewCue();
            }, FirstMotionFrame + ReviewCueTime);
        }, DispatcherPriority.Loaded);
    }

    private void ClearCanvasReviewCue()
    {
        if (!CanvasReviewCue.IsVisible) return;
        ++_reviewCueVersion;
        CanvasReviewCue.IsVisible = false;
        CanvasReviewCue.Transitions = null;
    }
}
