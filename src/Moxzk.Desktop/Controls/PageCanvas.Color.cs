using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop.Controls;

public sealed partial class PageCanvas
{
    private (IReadOnlySet<Guid> Targets, uint Rgb, bool Outline)? _letteringColorPreview;
    private Action<uint?>? _popupColorSample;
    private PageDocument? _sampleSource;
    private PageColorSampler? _colorSampler;
    private Point? _pendingSample;
    private uint? _hoverSample;
    private bool _sampleFramePending;
    private int _sampleGeneration;
    internal uint? PaintColorPreview { get; set; }
    internal bool IsPopupColorSampling => _popupColorSample is not null;
    private bool IsSamplingColor => IsPopupColorSampling ||
        PaintMode == PaintTool.Eyedropper || PaintMode != PaintTool.None && _paintSampling && _paintStroke is null;

    internal void SetLetteringColorPreview(IReadOnlySet<Guid>? targets, uint rgb = 0, bool outline = false)
    {
        if (_letteringColorPreview is null && targets is null) return;
        _letteringColorPreview = targets is null ? null : (targets, rgb, outline);
        // Avalonia coalesces invalidations until the next render. Only the latest color is drawn.
        InvalidateVisual();
    }

    private TextObject PreviewLetteringColor(TextObject text)
    {
        if (_letteringColorPreview is not { } preview || !preview.Targets.Contains(text.Id)) return text;
        return preview.Outline
            ? text with { OutlineColor = TypographyChange.WithRgb(text.OutlineColor, preview.Rgb) }
            : text with { Color = TypographyChange.WithRgb(text.Color, preview.Rgb) };
    }

    internal void SetPopupColorSampling(Action<uint?>? completion)
    {
        if (_popupColorSample is null && completion is null) return;
        if (completion is not null) EndInteraction();
        _popupColorSample = completion;
        _pendingSample = null;
        _hoverSample = null;
        if (completion is not null)
        {
            _paintHover = null;
            PrepareColorSampler();
            Focus();
        }
        UpdateCursor();
        InvalidateVisual();
    }

    private void ClearColorSampler()
    {
        _sampleGeneration++;
        _sampleSource = null;
        _pendingSample = null;
        _hoverSample = null;
        _colorSampler?.Dispose();
        _colorSampler = null;
    }

    private void CheckColorSampleSource(PageDocument? page)
    {
        if (_sampleSource is not { } source) return;
        if (page is not null && page.Id == source.Id && page.Artwork.Equals(source.Artwork) &&
            page.Patches == source.Patches && page.Paint == source.Paint) return;
        ClearColorSampler();
    }

    private void PrepareColorSampler()
    {
        if (_sampleSource is not null || _page is not { } page) return;
        _sampleSource = page;
        _ = PrepareAsync(page, _sampleGeneration);
    }

    private async Task PrepareAsync(PageDocument page, int generation)
    {
        PageColorSampler sampler;
        try
        {
            sampler = await Task.Run(() => new PageColorSampler(page));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Color sampler preparation failed: {ex}");
            if (_sampleGeneration == generation)
            {
                _sampleSource = null;
                _pendingSample = null;
            }
            return;
        }
        if (_sampleGeneration != generation)
        {
            sampler.Dispose();
            return;
        }
        _colorSampler = sampler;
        if (_pendingSample is { } point)
        {
            _pendingSample = null;
            TakeColorSample(point);
        }
        QueueColorHover();
    }

    private void QueueColorHover()
    {
        if (!IsSamplingColor) return;
        PrepareColorSampler();
        if (_sampleFramePending || _colorSampler is null || TopLevel.GetTopLevel(this) is not { } topLevel) return;
        _sampleFramePending = true;
        topLevel.RequestAnimationFrame(_ =>
        {
            _sampleFramePending = false;
            if (!IsSamplingColor || _paintHover is not { } point) return;
            _hoverSample = _colorSampler?.Sample(ScreenToPage(point), AveragePaintSample, !_comparePaint && !_compareOriginal, !_compareOriginal);
            InvalidateVisual();
        });
    }

    private void TakeColorSample(Point pagePoint)
    {
        if (_page is not { } page || !new Rect(0, 0, page.PixelWidth, page.PixelHeight).ContainsExclusive(pagePoint)) return;
        if (_colorSampler is null)
        {
            _pendingSample = pagePoint;
            PrepareColorSampler();
            return;
        }
        if (_colorSampler.Sample(pagePoint, AveragePaintSample, !_comparePaint && !_compareOriginal, !_compareOriginal) is not { } color) return;
        if (_popupColorSample is { } completion)
        {
            SetPopupColorSampling(null);
            completion(color);
        }
        else PaintColorPicked?.Invoke(color);
    }
}
