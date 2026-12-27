using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop.Controls;

public sealed partial class PageCanvas
{
    private readonly SolidColorBrush _paintSwatchBrush = new();
    private PaintStroke? _paintStroke;
    private long _restoreRevision;
    private bool _encodingRestore;
    private int _restoreGeneration;
    internal event Action<string>? RestoreMessage;
    private Point? _paintHover;
    private bool _paintSampling;
    private bool _comparePaint;

    internal PaintTool PaintMode { get; private set; }
    internal uint PaintColor { get; set; } = 0xFFFFFFFF;
    internal double PaintSize { get; set; } = 24;
    internal double PaintHardness { get; set; } = 1;
    internal double PaintOpacity { get; set; } = 1;
    internal bool AveragePaintSample { get; set; }
    internal bool ComparingPaint => _comparePaint;
    internal event Action<uint>? PaintColorPicked;

    internal void SetPaintTool(PaintTool tool)
    {
        if (tool != PaintTool.None && _page is null) return;
        EndInteraction();
        _pendingSample = null;
        PaintMode = tool;
        if (tool != PaintTool.None)
        {
            _addMode = _panMode = _regionMode = false;
            if (tool != PaintTool.Eyedropper) { _comparePaint = false; _compareOriginal = false; }
        }
        if (tool == PaintTool.Eyedropper) PrepareColorSampler();
        UpdateCursor();
        InvalidateVisual();
    }

    private void ResetPaintTool()
    {
        PaintMode = PaintTool.None;
        _paintSampling = false;
        _paintHover = null;
        _pendingSample = null;
    }

    internal void SetPaintComparison(bool compare)
    {
        EndInteraction();
        _comparePaint = compare && _page is { Paint.IsEmpty: false };
        if (_comparePaint && PaintMode is PaintTool.Brush or PaintTool.Eraser or PaintTool.Restore or PaintTool.RestoreAll) ResetPaintTool();
        QueueColorHover();
        UpdateCursor();
        InvalidateVisual();
    }

    private bool BeginPaint(Point screenPoint, KeyModifiers modifiers)
    {
        if (_page is not { } page || _image is null) return false;
        var position = ScreenToPage(screenPoint);
        if (!new Rect(0, 0, page.PixelWidth, page.PixelHeight).ContainsExclusive(position)) return false;
        _paintHover = screenPoint;
        _paintSampling = modifiers.HasFlag(KeyModifiers.Alt);
        if (PaintMode == PaintTool.Eyedropper || _paintSampling)
        {
            TakeColorSample(position);
            InvalidateVisual();
            return false;
        }
        if (_comparePaint || _compareOriginal) return false;
        if (_encodingRestore)
        {
            RestoreMessage?.Invoke("กำลังบันทึกเส้นคืนภาพ กรุณารอสักครู่");
            return false;
        }
        _document?.EndEdit();
        _restoreRevision = _document?.Revision ?? -1;
        _paintStroke = new(_documentId, page, PaintColor, PaintSize, PaintHardness, PaintOpacity, PaintMode == PaintTool.Eraser,
            PaintMode is PaintTool.Restore or PaintTool.RestoreAll ? PaintMode : PaintTool.None);
        _paintStroke.Add(position);
        InvalidateVisual();
        return true;
    }

    private async void CompletePaint(Point screenPoint)
    {
        if (_paintStroke is not { } stroke) return;
        _paintStroke = null;
        using (stroke)
        {
            EndInteraction();
            stroke.Add(ScreenToPage(screenPoint));
            if (!stroke.Restoring)
                _document?.TryApplyPaint(stroke.DocumentId, stroke.Page, stroke.Complete(), stroke.IsEraser);
            else
            {
                var revision = _restoreRevision;
                var generation = _restoreGeneration;
                _encodingRestore = true;
                try
                {
                    var patches = await Task.Run(stroke.CompleteRestore);
                    if (generation == _restoreGeneration && patches != stroke.Page.Patches &&
                        _document?.TryRestoreClean(stroke.DocumentId, revision, stroke.Page, patches) == true &&
                        !stroke.Page.Paint.IsEmpty)
                        RestoreMessage?.Invoke("คืนเฉพาะ Clean แล้ว หากสียังบังอยู่ ลองกดดูภาพก่อนทาสี");
                }
                catch (InvalidDataException) { RestoreMessage?.Invoke("บันทึกเส้นคืนภาพไม่ได้ ภาพเดิมยังอยู่"); }
                finally { _encodingRestore = false; }
            }
        }
        EditGestureEnded?.Invoke();
    }

    private bool HandlePaintKey(KeyEventArgs e)
    {
        if (_encodingRestore && e.Key == Key.Escape) _restoreGeneration++;
        if (_popupColorSample is { } completion)
        {
            if (e.Key == Key.Escape)
            {
                SetPopupColorSampling(null);
                completion(null);
            }
            else if (e.Key == Key.Enter && _page is not null)
                TakeColorSample(ScreenToPage(_paintHover ?? new Point(Bounds.Width / 2, Bounds.Height / 2)));
            else if (e.KeyModifiers != KeyModifiers.None) return false;
            e.Handled = true;
            return true;
        }
        if (PaintMode != PaintTool.None && e.Key is Key.LeftAlt or Key.RightAlt)
        {
            _paintSampling = true;
            QueueColorHover();
            InvalidateVisual();
            return false;
        }
        if (_page is null || e.KeyModifiers != KeyModifiers.None) return false;
        var tool = e.Key switch
        {
            Key.B => PaintTool.Brush,
            Key.I => PaintTool.Eyedropper,
            Key.E => PaintTool.Eraser,
            _ => PaintTool.None,
        };
        if (tool == PaintTool.None && (PaintMode == PaintTool.None || e.Key is not (Key.Escape or Key.V))) return false;
        SetPaintTool(tool);
        e.Handled = true;
        return true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _paintHover = null;
        _hoverSample = null;
        InvalidateVisual();
    }

    private void DrawPaintPointer(DrawingContext context, Rect visible)
    {
        if (IsPanActive && _popupColorSample is null || _paintHover is not { } screen || _page is not { } page) return;
        var position = ScreenToPage(screen);
        if (!visible.Contains(position) || !new Rect(0, 0, page.PixelWidth, page.PixelHeight).ContainsExclusive(position)) return;
        var sampling = IsSamplingColor;
        if ((_comparePaint || _compareOriginal) && !sampling) return;
        var radius = sampling ? 4 / Scale : PaintSize / 2;
        context.DrawEllipse(null, _paintOuterPen, position, radius, radius);
        context.DrawEllipse(null, _paintInnerPen, position, radius, radius);
        if ((sampling ? _hoverSample : PaintColorPreview) is { } color)
        {
            var swatch = Color.FromUInt32(color);
            if (_paintSwatchBrush.Color != swatch) _paintSwatchBrush.Color = swatch;
            context.DrawRectangle(_paintSwatchBrush, _paintInnerPen,
                new Rect(position + new Vector(10 / Scale, 10 / Scale), new Size(14 / Scale, 14 / Scale)), 2 / Scale, 2 / Scale);
        }
    }
}
