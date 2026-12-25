using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Controls;

public sealed class DetectionPreview : Control, IDisposable
{
    private static readonly Pen ExistingPen = new(Brushes.Goldenrod, 1);
    private static readonly Pen IncludedPen = new(Brushes.DodgerBlue, 1.5);
    private static readonly Pen ActiveIncludedPen = new(Brushes.DodgerBlue, 3);
    private static readonly Pen ExcludedPen = new(Brushes.Gray, 1.5);
    private static readonly Pen ActiveExcludedPen = new(Brushes.Gray, 3);
    private readonly List<FormattedText> _labels = [];
    private Bitmap? _image;
    private IReadOnlyList<SourceRegion> _existing = [];
    private IReadOnlyList<(DetectedRegion Box, bool Included)> _candidates = [];
    private int _active = -1;
    private double _zoom = 1;
    private Vector _pan;
    private Point? _drag;
    private IPointer? _panPointer;
    public event Action<int>? CandidateClicked;

    public void SetPage(PageDocument page)
    {
        Dispose();
        using var input = Imaging.SkiaBuffers.OpenReadStream(page.Artwork);
        _image = new Bitmap(input); _existing = page.Regions;
        InvalidateVisual();
    }

    public void SetCandidates(IReadOnlyList<(DetectedRegion Box, bool Included)> candidates, int active)
    { _candidates = candidates; _active = active; InvalidateVisual(); }

    private Rect ImageBounds => _image is null ? default : new Rect(
        (Bounds.Width - _image.PixelSize.Width * Scale) / 2 + _pan.X, (Bounds.Height - _image.PixelSize.Height * Scale) / 2 + _pan.Y,
        _image.PixelSize.Width * Scale, _image.PixelSize.Height * Scale);
    private double Scale => _image is null ? 1 : Math.Max(.0001, Math.Min(Bounds.Width / _image.PixelSize.Width, Bounds.Height / _image.PixelSize.Height) * _zoom);
    private Rect Project(double x, double y, double width, double height) => new(ImageBounds.X + x * Scale, ImageBounds.Y + y * Scale, width * Scale, height * Scale);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_image is null) return;
        context.DrawImage(_image, ImageBounds);
        foreach (var r in _existing) context.DrawRectangle(null, ExistingPen, Project(r.X, r.Y, r.Width, r.Height));
        for (var i = 0; i < _candidates.Count; i++)
        {
            var (box, included) = _candidates[i];
            var bounds = Project(box.X, box.Y, box.Width, box.Height);
            if (!new Rect(Bounds.Size).Intersects(bounds)) continue;
            var brush = included ? Brushes.DodgerBlue : Brushes.Gray;
            var pen = included
                ? (i == _active ? ActiveIncludedPen : IncludedPen)
                : (i == _active ? ActiveExcludedPen : ExcludedPen);
            context.DrawRectangle(null, pen, bounds);
            while (_labels.Count <= i)
                _labels.Add(new FormattedText((_labels.Count + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.White));
            var label = _labels[i];
            var origin = new Point(Math.Clamp(bounds.X, 0, Math.Max(0, Bounds.Width - label.Width - 6)), Math.Max(0, bounds.Y - 18));
            context.FillRectangle(brush, new Rect(origin, new Size(label.Width + 6, 18)));
            context.DrawText(label, origin + new Vector(3, 1));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed || e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        { _drag = e.GetPosition(this); _panPointer = e.Pointer; e.Pointer.Capture(this); e.Handled = true; return; }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var at = e.GetPosition(this);
        for (var i = _candidates.Count - 1; i >= 0; i--)
        {
            var b = _candidates[i].Box;
            if (!Project(b.X, b.Y, b.Width, b.Height).Inflate(4).Contains(at)) continue;
            CandidateClicked?.Invoke(i); e.Handled = true; return;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is not { } previous) return;
        var at = e.GetPosition(this); _pan += at - previous; _drag = at; InvalidateVisual(); e.Handled = true;
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    { base.OnPointerReleased(e); if (_drag is null) return; _drag = null; e.Pointer.Capture(null); e.Handled = true; }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    { base.OnPointerCaptureLost(e); _drag = null; _panPointer = null; }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    { base.OnPointerWheelChanged(e); ZoomAt(e.GetPosition(this), Math.Pow(1.2, Math.Clamp(e.Delta.Y, -4, 4))); e.Handled = true; }
    public void ZoomAt(Point anchor, double factor)
    {
        if (_image is null) return;
        var pagePoint = (anchor - ImageBounds.TopLeft) / Scale;
        _zoom = Math.Clamp(_zoom * factor, 1, 12);
        _pan += anchor - (ImageBounds.TopLeft + pagePoint * Scale); InvalidateVisual();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.D0) { _zoom = 1; _pan = default; }
        else if (e.Key == Key.Add || e.Key == Key.OemPlus) ZoomAt(new(Bounds.Width / 2, Bounds.Height / 2), 1.2);
        else if (e.Key == Key.Subtract || e.Key == Key.OemMinus) ZoomAt(new(Bounds.Width / 2, Bounds.Height / 2), 1 / 1.2);
        else if (e.Key == Key.Left) _pan += new Vector(40, 0);
        else if (e.Key == Key.Right) _pan += new Vector(-40, 0);
        else if (e.Key == Key.Up) _pan += new Vector(0, 40);
        else if (e.Key == Key.Down) _pan += new Vector(0, -40);
        else return;
        InvalidateVisual(); e.Handled = true;
    }

    public void Dispose()
    { _panPointer?.Capture(null); _panPointer = null; _image?.Dispose(); _image = null; _existing = []; _candidates = []; _active = -1; _zoom = 1; _pan = default; _drag = null; }
}
