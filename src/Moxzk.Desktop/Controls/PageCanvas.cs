using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop.Controls;

public sealed partial class PageCanvas : Control
{
    private const double PageMargin = 32;
    private const double ZoomBarClearance = 56;
    private readonly Dictionary<Guid, (double Scale, Vector Offset, Size Size, bool Fit)> _viewports = new();
    private readonly Dictionary<Guid, (TextObject Key, TextLayout Layout, int[] InsertedBreaks, SolidColorBrush Fill, SolidColorBrush Outline)> _layouts = new();
    private readonly PatchDrawing _patches = new();
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.Parse("#6D9FFF")).ToImmutable();
    private static readonly IBrush SelectionFill = new SolidColorBrush(Color.Parse("#206D9FFF")).ToImmutable();
    private static readonly IBrush RegionBrush = new SolidColorBrush(Color.Parse("#E8B75D")).ToImmutable();
    internal static readonly Color PreservedRegionColor = Color.Parse("#8E95A0");
    private static readonly IBrush PreservedRegionBrush = new SolidColorBrush(PreservedRegionColor).ToImmutable();
    private static readonly DashStyle PreservedRegionDashStyle = new([5, 4], 0);
    private static readonly IBrush SearchHighlight = new SolidColorBrush(Color.Parse("#88FFD53D")).ToImmutable();
    private static readonly IBrush ActiveSearchHighlight = new SolidColorBrush(Color.Parse("#CCFF9D35")).ToImmutable();
    private static Cursor? s_arrowCursor;
    private static Cursor? s_handCursor;
    private static Cursor? s_crossCursor;
    private static Cursor? s_ibeamCursor;
    private double _penScale;
    private Pen _searchPen = new(SearchHighlight, 3);
    private Pen _activeSearchPen = new(ActiveSearchHighlight, 4);
    private Pen _regionPen = new(RegionBrush, 1);
    private Pen _selectedRegionPen = new(RegionBrush, 2);
    private Pen _preservedRegionPen = new(PreservedRegionBrush, 1.25, PreservedRegionDashStyle);
    private Pen _selectedPreservedRegionPen = new(SelectionBrush, 2, PreservedRegionDashStyle);
    private Pen _selectionPen = new(SelectionBrush, 1.5);
    private Pen _overflowPen = new(Brushes.OrangeRed, 1.5);
    private Pen _marqueePen = new(SelectionBrush, 1);
    private Pen _paintOuterPen = new(Brushes.Black, 2.5);
    private Pen _paintInnerPen = new(Brushes.White, 1);
    private (string Query, SearchField Field, bool MatchCase, Guid? ObjectId, int Offset, SearchField? ActiveField) _search = ("", SearchField.Lettering, false, null, 0, null);
    private EditorDocument? _document;
    private Guid _documentId;
    private PageDocument? _page;
    private Bitmap? _image;
    private Vector _offset;
    private bool _fitViewport = true;
    private Point _pointerStart;
    private TextObject? _dragStart;
    internal TextObject? LetteringResizePreview { get; private set; }
    private SourceRegion? _regionDrag;
    private Point? _regionAnchor;
    private Rect? _regionPreview;
    private Point? _selectionAnchor;
    private Rect? _selectionPreview;
    private Guid[] _selectionBase = [];
    private PageDocument? _moveStart;
    private PageDocument? _movePreview;
    private HashSet<Guid> _moveIds = [];
    private Vector _moveDelta;
    private Guid? _moveHit;
    private bool _panning;
    private bool _resizing;
    private bool _rotating;
    private TextObject? _rotationPreview;
    internal event Action<TextObject?>? RotationPreviewChanged;
    internal bool IsTransformingLettering => IsResizingLettering || _rotating;
    private bool CanRotate => !AddMode && !RegionMode && !PanMode && PaintMode == PaintTool.None && !IsPopupColorSampling;
    private Point RotationHandle(Rect bounds) => new(bounds.Center.X, bounds.Top - 24 / Scale);

    private void PreviewRotation(Point pointer, KeyModifiers modifiers)
    {
        var start = _dragStart!;
        var center = PageToScreen(TextBounds(start).Center);
        var delta = pointer - center;
        if (((Vector)delta).Length < 1) return;
        var initial = _pointerStart - center;
        var degrees = start.Angle.GetValueOrDefault() +
            (Math.Atan2(delta.Y, delta.X) - Math.Atan2(initial.Y, initial.X)) * 180 / Math.PI;
        degrees = modifiers.HasFlag(KeyModifiers.Shift) ? Math.Round(degrees / 15) * 15 : Math.Round(degrees, 1);
        degrees = LetteringAngle.Normalize(degrees);
        _rotationPreview = degrees == start.Angle.GetValueOrDefault() ? start : start with { Angle = degrees };
        RotationPreviewChanged?.Invoke(_rotationPreview);
        InvalidateVisual();
    }
    private bool _space;
    private bool _addMode;
    private bool _panMode;
    private bool _regionMode;
    private bool _compareOriginal;
    private IPointer? _capturedPointer;

    public bool CompareOriginal
    {
        get => _compareOriginal;
        set
        {
            var next = value && _page is { } page && (!page.Patches.IsEmpty || !page.Paint.IsEmpty);
            if (_compareOriginal == next) return;
            EndInteraction();
            _compareOriginal = next;
            if (_compareOriginal && PaintMode is PaintTool.Brush or PaintTool.Eraser or PaintTool.Restore or PaintTool.RestoreAll) ResetPaintTool();
            QueueColorHover();
            UpdateCursor();
            InvalidateVisual();
        }
    }

    public PageCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "พื้นที่แก้ไขหน้า");
        AutomationProperties.SetHelpText(this, "V เลือกและย้าย · ลากวงกลมเหนือกรอบเพื่อหมุน · Shift ล็อกทีละ 15° · ลากมุมขวาล่างเพื่อปรับขนาดกรอบและตัวอักษร · Esc ยกเลิกการลาก · ลากพื้นที่ว่างเพื่อเลือกหลายข้อความ · ลากข้อความที่เลือกเพื่อย้ายทั้งชุด · ลูกศรขยับ 1 px · Shift+ลูกศรขยับ 10 px · Ctrl+คลิกเพิ่ม/เอาออก · Ctrl+A เลือกทั้งหมด · Delete ลบ · R กรอบต้นฉบับ · T ข้อความ · B แปรง · I ดูดสี · E ยางลบ · Space+ลากเลื่อนหน้า");
    }

    public double Scale { get; private set; } = 1;
    internal string DefaultFontFamily { get; set; } = TextObject.DefaultFontFamily;
    public bool IsEditingSelection => _dragStart is not null || _regionDrag is not null || _regionAnchor is not null || _selectionAnchor is not null || _moveStart is not null || _paintStroke is not null;
    public event Action? EditGestureEnded;
    public event Action? EditSourceRequested;
    public bool SelectedTextOverflows => (LetteringResizePreview ?? _document?.SelectedText) is { } text && _page is { } page && TextFitting.Overflows(page, text, GetLayout(text));
    internal bool IsResizingLettering => _resizing && _dragStart is not null;
    public bool AddMode
    {
        get => _addMode;
        set { EndInteraction(); _addMode = value; if (value) { _panMode = _regionMode = false; ResetPaintTool(); } UpdateCursor(); }
    }
    public bool PanMode
    {
        get => _panMode;
        set { EndInteraction(); _panMode = value; if (value) { _addMode = _regionMode = false; ResetPaintTool(); } UpdateCursor(); }
    }
    public bool RegionMode
    {
        get => _regionMode;
        set { EndInteraction(); _regionMode = value; if (value) { _addMode = _panMode = false; ResetPaintTool(); } UpdateCursor(); InvalidateVisual(); }
    }
    public bool IsPanActive => _panMode || _space || _panning;
    public event Action? ViewChanged;
    internal event Action? ViewportChanged;
    internal event Action? LetteringPreviewChanged;
    internal event Action? LetteringResizePreviewChanged;
    public event Action? EditTextRequested;

    internal SourceRegion? SourceAt(Point point)
    {
        var position = ScreenToPage(point);
        return _document?.SelectedRegion is { } selected && RegionBounds(selected).Contains(position)
            ? selected : _page?.Regions.LastOrDefault(region => RegionBounds(region).Contains(position));
    }

    internal TextObject? LetteringAt(Point point) => TextAtPagePosition(ScreenToPage(point));

    private TextObject? TextAtPagePosition(Point position) => _page?.Texts.LastOrDefault(text => TextBounds(text).Contains(text.Rotation(true).Transform(position)));

    internal void SetSearchHighlight(string query, SearchField field, bool matchCase, Guid? objectId = null, int offset = 0, SearchField? activeField = null)
    {
        var next = (query, field, matchCase, objectId, offset, activeField);
        if (_search == next) return;
        _search = next;
        InvalidateVisual();
    }

    public void ShowPage(EditorDocument document, Bitmap? image)
    {
        _document = document;
        if (IsTransformingLettering && (document.SelectedText != _dragStart || document.HasMultipleTexts || document.SelectedRegionId is not null))
            EndInteraction();
        if (_moveStart is not null && (document.SelectedPage != _moveStart || document.SelectedRegionId is not null ||
            !_moveIds.SetEquals(document.SelectedTexts.Select(t => t.Id)))) EndInteraction();
        if (_documentId != document.DocumentId)
        {
            EndInteraction();
            ClearColorSampler();
            ClearLayouts();
            _viewports.Clear();
            _documentId = document.DocumentId;
            _page = null;
            _image = null;
            _space = _panMode = _addMode = _regionMode = false;
            ResetPaintTool();
        }
        var page = document.SelectedPage;
        if (_page?.Id != page?.Id || _paintStroke is { Restoring: true } && document.Revision != _restoreRevision)
        {
            _restoreGeneration++;
            if (_paintStroke is { Restoring: true }) EndInteraction();
        }
        CheckColorSampleSource(page);
        if (_paintStroke is { Page: var original } && (page is null || original.Id != page.Id ||
            !original.Artwork.Equals(page.Artwork) || original.Paint != page.Paint || original.Patches != page.Patches))
            EndInteraction();
        var letteringChanged = page?.Texts != _page?.Texts;
        if (letteringChanged)
            _deferPageOutlines = page?.Texts.Sum(t => t.OutlineWidth > 0 ? (long)t.Text.Length : 0) >= DensePageOutlineTextLength;
        if (page?.Id != _page?.Id)
        {
            EndInteraction();
            _comparePaint = false;
            _compareOriginal = false;
            _paintHover = null;
            if (_page is not null) _viewports[_page.Id] = (Scale, _offset, Bounds.Size, _fitViewport);
            ClearLayouts();
            _page = page;
            _image = image;
            if (page is not null && _viewports.TryGetValue(page.Id, out var view) && !view.Fit)
            {
                _fitViewport = false;
                SetViewport(view.Scale, ConstrainOffset(view.Offset + new Vector((Bounds.Width - view.Size.Width) / 2,
                    (Bounds.Height - view.Size.Height) / 2), view.Scale));
            }
            else FitPage();
            ViewChanged?.Invoke();
        }
        else { _page = page; _image = image; }
        if (page is null || page.Paint.IsEmpty) _comparePaint = false;
        if ((page is null || page.Patches.IsEmpty) && PaintMode is PaintTool.Restore or PaintTool.RestoreAll)
            ResetPaintTool();
        if (page is null || (page.Patches.IsEmpty && page.Paint.IsEmpty)) _compareOriginal = false;
        if (letteringChanged && _page is not null)
        {
            foreach (var id in _layouts.Keys.Where(id => !_page.Texts.Any(t => t.Id == id)).ToArray())
            {
                _layouts[id].Layout.Dispose();
                _layouts.Remove(id);
                CancelOutline(id);
            }
            foreach (var text in _page.Texts)
                if (_outlines.TryGetValue(text.Id, out var outline) && outline.Width != text.OutlineWidth)
                    CancelOutline(text.Id);
        }
        _patches.Update(_page);
        InvalidateVisual();
    }

    public Point ScreenToPage(Point point) => new((point.X - _offset.X) / Scale, (point.Y - _offset.Y) / Scale);
    public Point PageToScreen(Point point) => new(point.X * Scale + _offset.X, point.Y * Scale + _offset.Y);

    internal Rect? SelectedLetteringOnScreen()
    {
        if (_document is not { SelectedRegionId: null, SelectedTextId: not null } document) return null;
        var viewport = new Rect(Bounds.Size);
        var selection = _movePreview is { } preview
            ? preview.Texts.Where(text => _moveIds.Contains(text.Id))
            : LetteringResizePreview is { } resized ? [resized] : document.SelectedTexts;
        Rect? group = null;
        foreach (var text in selection)
        {
            var bounds = text.RotatedBounds();
            var screen = new Rect(PageToScreen(bounds.TopLeft), PageToScreen(bounds.BottomRight));
            if (viewport.Intersects(screen)) group = group?.Union(screen) ?? screen;
        }
        return group;
    }

    public void Reveal(Rect bounds, bool zoomIn = false)
    {
        EndInteraction();
        _fitViewport = false;
        var scale = Scale;
        if (zoomIn && bounds.Width > 0 && bounds.Height > 0)
        {
            var inspectionScale = Math.Min(1.5, Math.Min(Bounds.Width * 0.65 / bounds.Width, Bounds.Height * 0.55 / bounds.Height));
            scale = Math.Max(scale, inspectionScale);
        }
        SetViewport(scale, ConstrainOffset(new Vector(Bounds.Width / 2 - bounds.Center.X * scale,
            Bounds.Height / 2 - bounds.Center.Y * scale), scale));
        ViewChanged?.Invoke();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_page is null) return;
        EndInteraction();
        if (_fitViewport) FitPage();
        else SetViewport(Scale, ConstrainOffset(_offset + new Vector((e.NewSize.Width - e.PreviousSize.Width) / 2,
            (e.NewSize.Height - e.PreviousSize.Height) / 2), Scale));
        InvalidateVisual();
    }

    internal bool FollowsPageSize => _fitViewport;
    internal bool GestureActive => IsEditingSelection || _panning;

    internal void RestoreReadingPosition(double scale, Point center)
    {
        if (_page is null || scale is not (>= 0.02 and <= 8) ||
            !double.IsFinite(center.X) || !double.IsFinite(center.Y)) return;
        _fitViewport = false;
        SetViewport(scale, ConstrainOffset(new Vector(Bounds.Width / 2 - center.X * scale,
            Bounds.Height / 2 - center.Y * scale), scale));
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    public void FitPage()
    {
        _fitViewport = true;
        if (_page is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        EndInteraction();
        var scale = Math.Clamp(Math.Min((Bounds.Width - 2 * PageMargin) / _page.PixelWidth,
            (Bounds.Height - 2 * PageMargin) / _page.PixelHeight), 0.02, 8);
        SetViewport(scale, new((Bounds.Width - _page.PixelWidth * scale) / 2,
            (Bounds.Height - _page.PixelHeight * scale) / 2));
        ViewChanged?.Invoke();
    }

    public void ZoomAt(Point anchor, double factor)
    {
        if (_page is null || IsEditingSelection || _panning) return;
        _fitViewport = false;
        var pagePoint = ScreenToPage(anchor);
        var scale = Math.Clamp(Scale * factor, 0.02, 8);
        SetViewport(scale, ConstrainOffset(new Vector(anchor.X - pagePoint.X * scale, anchor.Y - pagePoint.Y * scale), scale));
        ViewChanged?.Invoke();
    }

    private Vector ConstrainOffset(Vector offset, double scale)
    {
        if (_page is null || Bounds.Width <= 0 || Bounds.Height <= 0) return offset;
        return new(LimitAxis(offset.X, Bounds.Width, _page.PixelWidth * scale),
            LimitAxis(offset.Y, Bounds.Height, _page.PixelHeight * scale, ZoomBarClearance));
    }

    private static double LimitAxis(double offset, double viewport, double artwork, double endClearance = 0)
    {
        var center = (viewport - artwork) / 2;
        // Scroll across oversized artwork, or keep smaller artwork near the center.
        var travel = Math.Max(0, -center) + Math.Min(PageMargin, viewport / 4);
        var minimum = Math.Min(center - travel, viewport - artwork - Math.Min(endClearance, viewport / 4));
        return Math.Clamp(offset, minimum, center + travel);
    }

    private void PanBy(Vector delta)
    {
        var offset = ConstrainOffset(_offset + delta, Scale);
        if (offset == _offset) return;
        _fitViewport = false;
        SetViewport(Scale, offset);
    }

    private void SetViewport(double scale, Vector offset)
    {
        if (Scale == scale && _offset == offset) return;
        Scale = scale;
        _offset = offset;
        InvalidateVisual();
        ViewportChanged?.Invoke();
    }

    private void EnsureScaledPens()
    {
        if (_penScale == Scale) return;
        _penScale = Scale;
        _searchPen = new(SearchHighlight, 3 / Scale);
        _activeSearchPen = new(ActiveSearchHighlight, 4 / Scale);
        _regionPen = new(RegionBrush, 1 / Scale);
        _selectedRegionPen = new(RegionBrush, 2 / Scale);
        _preservedRegionPen = new(PreservedRegionBrush, 1.25 / Scale, PreservedRegionDashStyle);
        _selectedPreservedRegionPen = new(SelectionBrush, 2 / Scale, PreservedRegionDashStyle);
        _selectionPen = new(SelectionBrush, 1.5 / Scale);
        _overflowPen = new(Brushes.OrangeRed, 1.5 / Scale);
        _marqueePen = new(SelectionBrush, 1 / Scale);
        _paintOuterPen = new(Brushes.Black, 2.5 / Scale);
        _paintInnerPen = new(Brushes.White, 1 / Scale);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_page is null || _image is null) return;
        EnsureScaledPens();
        using (context.PushTransform(new Matrix(Scale, 0, 0, Scale, _offset.X, _offset.Y)))
        {
            var page = _movePreview ?? _page;
            if ((_rotationPreview ?? AnglePreview) is { } previewAngle && page.Texts.FirstOrDefault(t => t.Id == previewAngle.Id) is { } original)
                page = page with { Texts = page.Texts.Replace(original, previewAngle) };
            if (LetteringResizePreview is { } resized)
                page = page with { Texts = page.Texts.Replace(_dragStart!, resized) };
            var visible = new Rect(ScreenToPage(new Point()), ScreenToPage(new Point(Bounds.Width, Bounds.Height)));
            PageDrawing.Draw(context, page, _image, GetColoredLayout, _patches, visible, !_comparePaint && !_compareOriginal, _paintStroke,
                _letteringColorPreview is null ? null : PreviewLetteringColor, GetOutline, !_compareOriginal, GetOutlineBrush);
            if (_popupColorSample is not null && PaintMode == PaintTool.None) DrawPaintPointer(context, visible);
            if (PaintMode != PaintTool.None)
            {
                DrawPaintPointer(context, visible);
                return;
            }
            var searchSource = _search.Field != SearchField.Lettering && _search.Query.Length > 0;
            foreach (var region in _page.Regions)
            {
                var found = searchSource && HasSearchMatch(region.Source);
                if (!RegionMode && !found && region.Id != _document?.SourceOfSelection?.Id) continue;
                var bounds = RegionBounds(region);
                if (found) context.DrawRectangle(null, region.Id == _search.ObjectId ? _activeSearchPen : _searchPen,
                    bounds.Inflate(2 / Scale));
                var isSelected = _document?.IsRegionSelected(region.Id) == true;
                var isPreserved = region.Kind == TextRegionKind.BackgroundText;
                if (isPreserved && isSelected)
                    context.FillRectangle(SelectionFill, bounds);
                var pen = isPreserved
                    ? (isSelected ? _selectedPreservedRegionPen : _preservedRegionPen)
                    : (isSelected ? _selectedRegionPen : _regionPen);
                context.DrawRectangle(null, pen, bounds);
                if (isSelected && _document?.HasRegionGroup != true)
                    context.DrawRectangle(isPreserved ? SelectionBrush : RegionBrush, null, HandleBounds(bounds));
            }
            if (_regionPreview is { } preview) context.DrawRectangle(null, _selectedRegionPen, preview);
            HashSet<Guid>? selectedIds = null;
            Guid? singleSelectedId = null;
            if (_selectionPreview is { } selection)
                selectedIds = SelectionIn(selection).ToHashSet();
            else if (_document?.SelectedRegionId is null)
            {
                if (_document?.HasMultipleTexts == true)
                    selectedIds = _document.SelectedTexts.Select(t => t.Id).ToHashSet();
                else
                    singleSelectedId = _document?.SelectedTextId;
            }
            HashSet<Guid>? linkedTextIds = null;
            if (searchSource && !page.Regions.IsEmpty)
            {
                linkedTextIds = [];
                foreach (var r in page.Regions)
                    if (r.TextId is { } tid) linkedTextIds.Add(tid);
            }
            foreach (var text in page.Texts)
            {
                var bounds = TextBounds(text);
                if (!visible.Intersects(text.RotatedBounds())) continue;
                using var rotation = context.PushTransform(text.Rotation());
                var selected = singleSelectedId == text.Id || selectedIds?.Contains(text.Id) == true;
                var layout = GetLayout(text);
                if (_search.Field != SearchField.Source && HasSearchMatch(text.Text))
                    DrawSearchMatches(context, text, layout, bounds);
                if (searchSource && HasSearchMatch(text.Source) && linkedTextIds?.Contains(text.Id) != true)
                    context.DrawRectangle(null, _search.ActiveField == SearchField.Source && text.Id == _search.ObjectId
                        ? _activeSearchPen : _searchPen, bounds.Inflate(2 / Scale));
                var overflow = TextFitting.Overflows(page, text, layout);
                if (selected || overflow)
                    context.DrawRectangle(null, overflow ? _overflowPen : _selectionPen, bounds);
                if (selected && _document?.HasMultipleTexts == false && _selectionAnchor is null)
                {
                    context.DrawRectangle(SelectionBrush, null, HandleBounds(bounds));
                    if (CanRotate)
                    {
                        var handle = RotationHandle(bounds);
                        context.DrawLine(_selectionPen, new Point(bounds.Center.X, bounds.Top), handle);
                        context.DrawEllipse(Brushes.White, _selectionPen, handle, 5 / Scale, 5 / Scale);
                    }
                }
            }
            if (ShowFrameWork && page.HasEvidence && !_compareOriginal)
                DrawTranslationWarnings(context, page, visible);
            if (_selectionPreview is { } marquee)
                context.DrawRectangle(SelectionFill, _marqueePen, marquee);
        }
    }

    internal TextObject? AnglePreview { get; set; }
    internal bool ShowFrameWork { get; set; } = true;
    internal Processing.WorkflowRecipe FrameRecipe { get; set; } = Processing.WorkflowRecipe.FullAutomatic;
    private readonly FormattedText _reviewLabel = new("ตรวจกรอบ", System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.Black);
    private readonly FormattedText _changedLabel = new(TranslationBasis.Warning, System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.Black);
    private readonly FormattedText _changedMarker = new("!", System.Globalization.CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, Typeface.Default, 12, Brushes.Black);

    private void DrawTranslationWarnings(DrawingContext context, PageDocument page, Rect visible)
    {
        var review = FrameWork.ForPage(page, FrameRecipe).Where(f => f.Review).Select(f => f.Id).ToHashSet();
        var links = page.Regions.Where(r => r.TextId.HasValue).ToDictionary(r => r.TextId!.Value);
        using var screen = context.PushTransform(Matrix.CreateScale(1 / Scale, 1 / Scale));
        foreach (var text in page.Texts)
        {
            var region = links.GetValueOrDefault(text.Id);
            var changed = TranslationBasis.Changed(page, text, region?.Source ?? text.Source);
            if (!changed && !review.Contains(region?.Id ?? text.Id)) continue;
            var rect = region != null && (RegionMode || region.Id == _document?.SelectedRegionId)
                ? RegionBounds(region) : text.RotatedBounds();
            if (!rect.Intersects(visible)) continue;
            var label = _document?.SelectedTextId == text.Id ? changed ? _changedLabel : _reviewLabel : _changedMarker;
            double width = label.Width + 12, height = label.Height + 4;
            double x = Math.Clamp(rect.Left * Scale, visible.Left * Scale, Math.Max(visible.Left * Scale, visible.Right * Scale - width));
            double y = Math.Max(visible.Top * Scale, rect.Top * Scale - height - 3);
            context.DrawRectangle(Brushes.Gold, null, new Rect(x, y, width, height), 4, 4);
            context.DrawText(label, new Point(x + 6, y + 2));
        }
    }

    private TextLayout GetLayout(TextObject text)
    {
        var key = text with { X = 0, Y = 0, Height = 0, Source = "", Color = 0, OutlineWidth = 0, OutlineColor = 0 };
        if (_layouts.TryGetValue(text.Id, out var cached))
        {
            if (cached.Key == key) return cached.Layout;
            cached.Layout.Dispose();
            CancelOutline(text.Id);
        }
        var fill = new SolidColorBrush(Color.FromUInt32(text.Color));
        var outline = new SolidColorBrush(Color.FromUInt32(text.OutlineColor));
        var layout = PageDrawing.CreateTextLayout(text, out var insertedBreaks, fill);
        _layouts[text.Id] = (key, layout, insertedBreaks, fill, outline);
        return layout;
    }

    private TextLayout GetColoredLayout(TextObject text)
    {
        var layout = GetLayout(text);
        var fill = _layouts[text.Id].Fill;
        var color = Color.FromUInt32(text.Color);
        if (fill.Color != color) fill.Color = color;
        return layout;
    }

    private IBrush GetOutlineBrush(TextObject text)
    {
        var outline = _layouts[text.Id].Outline;
        var color = Color.FromUInt32(text.OutlineColor);
        if (outline.Color != color) outline.Color = color;
        return outline;
    }

    private bool HasSearchMatch(string value) => _search.Query.Length > 0 && value.Contains(_search.Query, TextSearch.Comparison(_search.MatchCase));

    private void DrawSearchMatches(DrawingContext context, TextObject text, TextLayout layout, Rect bounds)
    {
        var breaks = _layouts[text.Id].InsertedBreaks;
        var origin = new Vector(bounds.X, bounds.Y) + TextFitting.DrawingOffset(text, layout);
        var start = 0;
        var breakIndex = 0;
        using var clip = context.PushClip(bounds);
        while ((start = text.Text.IndexOf(_search.Query, start, TextSearch.Comparison(_search.MatchCase))) >= 0)
        {
            var end = start + _search.Query.Length;
            while (breakIndex < breaks.Length && breaks[breakIndex] <= start) breakIndex++;
            var layoutStart = start + breakIndex;
            while (breakIndex < breaks.Length && breaks[breakIndex] < end) breakIndex++;
            var brush = _search.ActiveField == SearchField.Lettering && text.Id == _search.ObjectId && start == _search.Offset ? ActiveSearchHighlight : SearchHighlight;
            foreach (var area in layout.HitTestTextRange(layoutStart, end + breakIndex - layoutStart))
            {
                var shift = LineShiftAt(layout, area.Center.Y);
                context.FillRectangle(brush, area.Translate(origin + new Vector(0, shift)));
            }
            start = end;
        }
    }

    private static double LineShiftAt(TextLayout layout, double centerY)
    {
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            if (centerY <= y + line.Height)
                return PageDrawing.LineBaselineShift(layout, line);
            y += line.Height;
        }
        return 0.0;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_page is null || _document is null) return;
        if (_moveStart is not null || _paintStroke is not null || IsTransformingLettering) { e.Handled = true; return; }
        Focus();
        var point = e.GetCurrentPoint(this);
        _pointerStart = point.Position;
        if (_popupColorSample is not null && point.Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            TakeColorSample(ScreenToPage(point.Position));
            return;
        }
        if (point.Properties.IsMiddleButtonPressed || point.Properties.IsLeftButtonPressed && (_space || PanMode))
            _panning = true;
        else if (point.Properties.IsLeftButtonPressed && PaintMode != PaintTool.None)
        {
            e.Handled = true;
            if (!BeginPaint(point.Position, e.KeyModifiers)) return;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            var position = ScreenToPage(point.Position);
            if (RegionMode)
            {
                var selectedRegion = _document.SelectedRegion;
                _resizing = selectedRegion is not null && ((Vector)(PageToScreen(RegionBounds(selectedRegion).BottomRight) - point.Position)).Length <= 10;
                var region = _resizing ? selectedRegion : _page.Regions.LastOrDefault(r => RegionBounds(r).Contains(position));
                if (region is not null)
                {
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
                    {
                        var ids = _document.SelectedRegions.Select(r => r.Id).ToHashSet();
                        if (!ids.Add(region.Id)) ids.Remove(region.Id);
                        _document.SelectRegions(ids);
                        _resizing = false;
                        e.Handled = true;
                        return;
                    }
                    _document.SelectRegion(region.Id);
                    if (e.ClickCount == 2) { EditSourceRequested?.Invoke(); e.Handled = true; return; }
                    _regionDrag = region;
                    _document.BeginEdit();
                }
                else
                {
                    if (!new Rect(0, 0, _page.PixelWidth, _page.PixelHeight).Contains(position)) return;
                    _document.SelectText(null);
                    _regionAnchor = position;
                }
            }
            else if (AddMode)
            {
                if (!new Rect(0, 0, _page.PixelWidth, _page.PixelHeight).Contains(position)) return;
                var created = _document.AddText(position.X, position.Y, DefaultFontFamily);
                AddMode = false;
                if (created) EditTextRequested?.Invoke();
                e.Handled = true;
                return;
            }
            else
            {
                var additive = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                var selected = _document.SelectedText;
                _resizing = !additive && !_document.HasMultipleTexts && _document.SelectedRegionId is null &&
                    selected is not null && ((Vector)(PageToScreen(selected.Rotation().Transform(TextBounds(selected).BottomRight)) - point.Position)).Length <= 10;
                _rotating = !_resizing && !additive && CanRotate && !_document.HasMultipleTexts &&
                    _document.SelectedRegionId is null && selected is not null &&
                    ((Vector)(PageToScreen(selected.Rotation().Transform(RotationHandle(TextBounds(selected)))) - point.Position)).Length <= 10;
                var hit = _resizing || _rotating ? selected : TextAtPagePosition(position);
                if (additive && hit is not null)
                {
                    _document.ToggleTextSelection(hit.Id);
                    e.Handled = true;
                    return;
                }
                if (hit is null)
                {
                    _document.EndEdit();
                    _selectionAnchor = position;
                    _selectionBase = additive && _document.SelectedRegionId is null ? _document.SelectedTexts.Select(t => t.Id).ToArray() : [];
                }
                else if (e.ClickCount == 2 && !_resizing && !_rotating)
                {
                    _document.SelectText(hit.Id);
                    EditTextRequested?.Invoke();
                    e.Handled = true;
                    return;
                }
                else
                {
                    if (_document.HasMultipleTexts && _document.SelectedTexts.Any(t => t.Id == hit.Id))
                    {
                        _document.EndEdit();
                        _moveStart = _page;
                        _moveIds = _document.SelectedTexts.Select(t => t.Id).ToHashSet();
                        _moveHit = hit.Id;
                    }
                    else
                    {
                        _document.SelectText(hit.Id);
                        _dragStart = hit;
                        if (_resizing || _rotating) _document.EndEdit();
                        else _document.BeginEdit();
                    }
                }
            }
        }
        else return;
        e.Pointer.Capture(this);
        _capturedPointer = e.Pointer;
        UpdateCursor();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var positionOnCanvas = e.GetPosition(this);
        var delta = positionOnCanvas - _pointerStart;
        if (_panning)
        {
            _pointerStart = positionOnCanvas;
            PanBy(delta);
        }
        else if (PaintMode != PaintTool.None || _popupColorSample is not null)
        {
            _paintHover = positionOnCanvas;
            _paintSampling = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
            _paintStroke?.Add(ScreenToPage(positionOnCanvas));
            QueueColorHover();
            InvalidateVisual();
        }
        else if (_moveStart is { } original)
        {
            _moveDelta = new Vector(delta.X / Scale, delta.Y / Scale);
            if (_movePreview is not null || ((Vector)delta).Length >= 4)
            {
                _movePreview = LetteringMovement.Translate(original, _moveIds, _moveDelta.X, _moveDelta.Y);
                LetteringPreviewChanged?.Invoke();
            }
            InvalidateVisual();
        }
        else if (_selectionAnchor is { } start)
        {
            _selectionPreview = ((Vector)delta).Length >= 4 ? new Rect(start, ScreenToPage(e.GetPosition(this))).Normalize() : null;
            InvalidateVisual();
        }
        else if (_regionAnchor is { } anchor && _page is not null)
        {
            var position = ScreenToPage(e.GetPosition(this));
            position = new Point(Math.Clamp(position.X, 0, _page.PixelWidth), Math.Clamp(position.Y, 0, _page.PixelHeight));
            _regionPreview = new Rect(anchor, position).Normalize();
            InvalidateVisual();
        }
        else if (_regionDrag is { } region && _document is not null && _page is not null)
        {
            _document.UpdateRegion(_resizing
                ? region with { Width = Math.Clamp(region.Width + delta.X / Scale, 1, _page.PixelWidth - region.X),
                    Height = Math.Clamp(region.Height + delta.Y / Scale, 1, _page.PixelHeight - region.Y) }
                : region with { X = Math.Clamp(region.X + delta.X / Scale, 0, _page.PixelWidth - region.Width),
                    Y = Math.Clamp(region.Y + delta.Y / Scale, 0, _page.PixelHeight - region.Height) });
        }
        else if (_dragStart is { } text && _document is not null && _page is not null)
        {
            if (_rotating) PreviewRotation(positionOnCanvas, e.KeyModifiers);
            else if (_resizing)
            {
                var preview = ResizeLettering(text, _page, delta / Scale);
                if (preview == LetteringResizePreview) return;
                LetteringResizePreview = preview;
                LetteringResizePreviewChanged?.Invoke();
                InvalidateVisual();
            }
            else _document.UpdateText(text with { X = Math.Clamp(text.X + delta.X / Scale, 0, Math.Max(0, _page.PixelWidth - text.Width)),
                Y = Math.Clamp(text.Y + delta.Y / Scale, 0, Math.Max(0, _page.PixelHeight - text.Height)) });
        }
    }

    private static TextObject? ResizeLettering(TextObject text, PageDocument page, Vector delta)
    {
        static double ResizeAxis(double start, double change, double available) => change == 0 ? start :
            Math.Clamp(start + change, Math.Min(24, Math.Min(start, available)), available);

        delta = text.RotateDelta(delta, true);
        var width = ResizeAxis(text.Width, delta.X, page.PixelWidth - text.X);
        var height = ResizeAxis(text.Height, delta.Y, page.PixelHeight - text.Y);
        if (width == text.Width && height == text.Height) return null;
        var scale = Math.Sqrt(width / text.Width * (height / text.Height));
        var size = Math.Clamp(text.FontSize * scale, Math.Min(TextFitting.MinimumAutomaticFontSize, text.FontSize), 999);
        var half = new Vector((width - text.Width) / 2, (height - text.Height) / 2);
        var shift = text.RotateDelta(half, false) - half;
        return text with { Width = width, Height = height, FontSize = size,
            X = Math.Clamp(text.X + shift.X, 0, Math.Max(0, page.PixelWidth - width)),
            Y = Math.Clamp(text.Y + shift.Y, 0, Math.Max(0, page.PixelHeight - height)) };
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_paintStroke is not null)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) CompletePaint(e.GetPosition(this));
            return;
        }
        if (_rotating)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (_rotationPreview is not null || e.GetPosition(this) != _pointerStart)
                PreviewRotation(e.GetPosition(this), e.KeyModifiers);
            EndInteraction(commitTransform: true);
            e.Handled = true;
            return;
        }
        if (IsResizingLettering && _page is { } page)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            LetteringResizePreview = ResizeLettering(_dragStart!, page, (e.GetPosition(this) - _pointerStart) / Scale);
            EndInteraction(commitTransform: true);
            e.Handled = true;
            return;
        }
        if (_moveStart is { } original)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var ids = _moveIds;
            var moved = _movePreview is not null;
            var delta = _moveDelta;
            var hit = _moveHit;
            EndInteraction();
            if (_document?.SelectedPage == original && _document.SelectedRegionId is null && ids.SetEquals(_document.SelectedTexts.Select(t => t.Id)))
            {
                if (moved) _document!.TranslateSelectedTexts(delta.X, delta.Y);
                else _document!.SelectText(hit);
            }
            return;
        }
        if (_selectionAnchor is not null)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            var ids = _selectionPreview is { } selection ? SelectionIn(selection).ToArray() : _selectionBase;
            EndInteraction();
            _document?.SelectTexts(ids);
            return;
        }
        var preview = _regionPreview;
        var create = _regionAnchor is not null && preview is { Width: >= 1, Height: >= 1 } bounds && bounds.Width * Scale >= 4 && bounds.Height * Scale >= 4;
        EndInteraction();
        if (create && preview is { } region)
        {
            if (_document?.AddRegion(region.X, region.Y, region.Width, region.Height) == true)
                EditSourceRequested?.Invoke();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _capturedPointer = null;
        FinishGesture();
    }

    public void EndInteraction() => EndInteraction(commitTransform: false);

    private void EndInteraction(bool commitTransform)
    {
        var pointer = _capturedPointer;
        _capturedPointer = null;
        FinishGesture(commitTransform);
        pointer?.Capture(null);
    }

    private void FinishGesture(bool commitTransform = false)
    {
        var wasDragging = IsEditingSelection;
        var transformStart = IsTransformingLettering ? _dragStart : null;
        var rotated = _rotating;
        var transformed = _rotationPreview ?? LetteringResizePreview;
        _rotationPreview = null;
        _rotating = false;
        _paintStroke?.Dispose();
        _paintStroke = null;
        _dragStart = null;
        LetteringResizePreview = null;
        _regionDrag = null;
        _regionAnchor = null;
        _regionPreview = null;
        _selectionAnchor = null;
        _selectionPreview = null;
        _selectionBase = [];
        _moveStart = _movePreview = null;
        _moveIds = [];
        _moveDelta = default;
        _moveHit = null;
        _panning = false;
        _resizing = false;
        if (wasDragging)
        {
            if (transformStart is null) _document?.EndEdit();
            else if (commitTransform && transformed is not null && _document is { SelectedRegionId: null, HasMultipleTexts: false } document &&
                     document.DocumentId == _documentId && document.SelectedPageId == _page?.Id && document.SelectedText == transformStart)
            {
                document.EndEdit();
                document.UpdateText(transformed);
            }
            else if (!rotated) LetteringResizePreviewChanged?.Invoke();
            if (rotated) RotationPreviewChanged?.Invoke(_document?.SelectedText);
            EditGestureEnded?.Invoke();
        }
        InvalidateVisual();
        UpdateCursor();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_page is null || IsEditingSelection || _panning) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) ZoomAt(e.GetPosition(this), Math.Pow(1.15, e.Delta.Y));
        else PanBy(new Vector(e.Delta.X * 48, e.Delta.Y * 48));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (HandlePaintKey(e)) return;
        if (e.Key == Key.Escape && (_selectionAnchor is not null || _moveStart is not null || IsTransformingLettering))
        {
            EndInteraction();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.A && !AddMode && !RegionMode && !PanMode && PaintMode == PaintTool.None)
        {
            EndInteraction();
            _document?.SelectTexts(_page?.Texts.Select(t => t.Id) ?? []);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift) return;
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && !IsEditingSelection && !IsPanActive && !AddMode && !RegionMode && PaintMode == PaintTool.None &&
            _document is { SelectedRegionId: null, SelectedText: not null })
        {
            var step = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
            _document.TranslateSelectedTexts(e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0,
                e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Space) { _space = true; UpdateCursor(); e.Handled = true; }
        else if (e.Key == Key.Escape) { AddMode = false; RegionMode = false; _document?.SelectText(null); e.Handled = true; }
        else if (e.Key == Key.T) { AddMode = true; e.Handled = true; }
        else if (e.Key == Key.R) { RegionMode = true; e.Handled = true; }
        else if (e.Key == Key.V) { AddMode = false; PanMode = false; RegionMode = false; if (_document?.SelectedRegionId is not null || _document?.HasRegionGroup == true) _document.SelectText(_document.SelectedTextId); e.Handled = true; }
        else if (e.Key == Key.H) { PanMode = true; e.Handled = true; }
        else if (PaintMode != PaintTool.None && e.Key is Key.Delete or Key.Enter) e.Handled = true;
        else if (e.Key == Key.Delete) { EndInteraction(); _document?.DeleteSelection(); e.Handled = true; }
        else if (e.Key == Key.Enter && RegionMode && _document?.SelectedRegion is not null)
        { EditSourceRequested?.Invoke(); e.Handled = true; }
        else if (e.Key == Key.Enter && RegionMode && _page is not null)
        {
            var center = ScreenToPage(new Point(Bounds.Width / 2, Bounds.Height / 2));
            var width = Math.Min(260, _page.PixelWidth);
            var height = Math.Min(140, _page.PixelHeight);
            if (_document?.AddRegion(Math.Clamp(center.X - width / 2, 0, _page.PixelWidth - width),
                Math.Clamp(center.Y - height / 2, 0, _page.PixelHeight - height), width, height) == true)
                EditSourceRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && AddMode && _page is not null)
        {
            var center = ScreenToPage(new Point(Bounds.Width / 2, Bounds.Height / 2));
            var created = _document?.AddText(center.X - 130, center.Y - 70, DefaultFontFamily);
            AddMode = false;
            if (created == true) EditTextRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _document?.SelectedText is not null && !_document.HasMultipleTexts) { EditTextRequested?.Invoke(); e.Handled = true; }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) { _space = false; UpdateCursor(); }
        if (e.Key is Key.LeftAlt or Key.RightAlt) { _paintSampling = false; InvalidateVisual(); }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_rotating) EndInteraction();
        _space = false;
        _paintSampling = false;
        UpdateCursor();
    }

    private static Cursor GetCursor(StandardCursorType type) => type switch
    {
        StandardCursorType.Hand => s_handCursor ??= new Cursor(StandardCursorType.Hand),
        StandardCursorType.Cross => s_crossCursor ??= new Cursor(StandardCursorType.Cross),
        StandardCursorType.Ibeam => s_ibeamCursor ??= new Cursor(StandardCursorType.Ibeam),
        _ => s_arrowCursor ??= Cursor.Default
    };

    private void UpdateCursor()
    {
        var next = GetCursor(_popupColorSample is not null ? StandardCursorType.Cross :
            IsPanActive ? StandardCursorType.Hand : RegionMode || PaintMode != PaintTool.None ? StandardCursorType.Cross : AddMode ? StandardCursorType.Ibeam : StandardCursorType.Arrow);
        if (!ReferenceEquals(Cursor, next)) Cursor = next;
        if (PaintMode != PaintTool.None) InvalidateVisual();
        ViewChanged?.Invoke();
    }
    private static Rect TextBounds(TextObject text) => new(text.X, text.Y, text.Width, text.Height);
    private IEnumerable<Guid> SelectionIn(Rect bounds) => _selectionBase.Concat(
        _page?.Texts.Where(t => t.Intersects(bounds)).Select(t => t.Id) ?? []);
    private static Rect RegionBounds(SourceRegion region) => new(region.X, region.Y, region.Width, region.Height);
    private Rect HandleBounds(Rect bounds) => new(bounds.BottomRight - new Vector(4 / Scale, 4 / Scale), new Size(8 / Scale, 8 / Scale));
    public void ClearLayouts()
    {
        ClearOutlines();
        _patches.Dispose();
        ClearColorSampler();
        foreach (var entry in _layouts.Values) entry.Layout.Dispose();
        _layouts.Clear();
    }
}
