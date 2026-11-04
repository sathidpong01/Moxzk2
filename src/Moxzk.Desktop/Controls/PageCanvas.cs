using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Controls;

public sealed class PageCanvas : Control
{
    private readonly Dictionary<Guid, (double Scale, Vector Offset, Size Size)> _viewports = new();
    private readonly Dictionary<Guid, (TextObject Key, TextLayout Layout)> _layouts = new();
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.Parse("#6D9FFF"));
    private EditorDocument? _document;
    private PageDocument? _page;
    private Bitmap? _image;
    private Vector _offset;
    private Point _pointerStart;
    private Vector _panStart;
    private TextObject? _dragStart;
    private bool _panning;
    private bool _resizing;
    private bool _space;
    private bool _addMode;
    private bool _panMode;
    private IPointer? _capturedPointer;

    public PageCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Page canvas: V select, T add text, Space drag to pan");
    }

    public double Scale { get; private set; } = 1;
    public bool SelectedTextOverflows => _document?.SelectedText is { } text && GetLayout(text).Height > text.Height;
    public bool AddMode
    {
        get => _addMode;
        set { EndInteraction(); _addMode = value; if (value) _panMode = false; UpdateCursor(); }
    }
    public bool PanMode
    {
        get => _panMode;
        set { EndInteraction(); _panMode = value; if (value) _addMode = false; UpdateCursor(); }
    }
    public bool IsPanActive => _panMode || _space || _panning;
    public event Action? ViewChanged;
    public event Action? EditTextRequested;

    public void ShowPage(EditorDocument document, Bitmap? image)
    {
        _document = document;
        var page = document.SelectedPage;
        if (page?.Id != _page?.Id)
        {
            EndInteraction();
            if (_page is not null) _viewports[_page.Id] = (Scale, _offset, Bounds.Size);
            ClearLayouts();
            _page = page;
            _image = image;
            if (page is not null && _viewports.TryGetValue(page.Id, out var view))
            {
                Scale = view.Scale;
                _offset = view.Offset + new Vector((Bounds.Width - view.Size.Width) / 2, (Bounds.Height - view.Size.Height) / 2);
            }
            else FitPage();
            ViewChanged?.Invoke();
        }
        else _page = page;
        if (_page is not null)
            foreach (var id in _layouts.Keys.Where(id => !_page.Texts.Any(t => t.Id == id)).ToArray())
            {
                _layouts[id].Layout.Dispose();
                _layouts.Remove(id);
            }
        InvalidateVisual();
    }

    public Point ScreenToPage(Point point) => new((point.X - _offset.X) / Scale, (point.Y - _offset.Y) / Scale);
    public Point PageToScreen(Point point) => new(point.X * Scale + _offset.X, point.Y * Scale + _offset.Y);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_page is null) return;
        EndInteraction();
        if (e.PreviousSize.Width <= 0 || e.PreviousSize.Height <= 0) FitPage();
        else _offset += new Vector((e.NewSize.Width - e.PreviousSize.Width) / 2,
            (e.NewSize.Height - e.PreviousSize.Height) / 2);
        InvalidateVisual();
    }

    public void FitPage()
    {
        if (_page is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        EndInteraction();
        Scale = Math.Clamp(Math.Min((Bounds.Width - 64) / _page.PixelWidth,
            (Bounds.Height - 64) / _page.PixelHeight), 0.02, 8);
        _offset = new((Bounds.Width - _page.PixelWidth * Scale) / 2,
            (Bounds.Height - _page.PixelHeight * Scale) / 2);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void ZoomAt(Point anchor, double factor)
    {
        if (_page is null || _dragStart is not null || _panning) return;
        var pagePoint = ScreenToPage(anchor);
        Scale = Math.Clamp(Scale * factor, 0.02, 8);
        _offset = new(anchor.X - pagePoint.X * Scale, anchor.Y - pagePoint.Y * Scale);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (_page is null || _image is null) return;
        using (context.PushTransform(new Matrix(Scale, 0, 0, Scale, _offset.X, _offset.Y)))
        {
            var pageBounds = new Rect(0, 0, _page.PixelWidth, _page.PixelHeight);
            context.FillRectangle(Brushes.White, pageBounds);
            context.DrawImage(_image, new Rect(_image.Size), pageBounds);
            using (context.PushClip(pageBounds))
                foreach (var text in _page.Texts)
                {
                    var bounds = TextBounds(text);
                    if (!new Rect(Bounds.Size).Intersects(new Rect(PageToScreen(bounds.TopLeft), bounds.Size * Scale)))
                        continue;
                    using (context.PushClip(bounds)) GetLayout(text).Draw(context, bounds.TopLeft);
                }
            if (_document?.SelectedText is { } selected)
            {
                var bounds = TextBounds(selected);
                var overflow = SelectedTextOverflows;
                var pen = new Pen(overflow ? Brushes.OrangeRed : SelectionBrush, 1.5 / Scale);
                context.DrawRectangle(null, pen, bounds);
                context.DrawRectangle(SelectionBrush, null, new Rect(bounds.BottomRight - new Vector(4 / Scale, 4 / Scale), new Size(8 / Scale, 8 / Scale)));
            }
        }
    }

    private TextLayout GetLayout(TextObject text)
    {
        var key = text with { X = 0, Y = 0, Height = 0, Source = "" };
        if (_layouts.TryGetValue(text.Id, out var cached))
        {
            if (cached.Key == key) return cached.Layout;
            cached.Layout.Dispose();
        }
        var layout = new TextLayout(text.Text, new Typeface(text.FontFamily, weight: text.Bold ? FontWeight.Bold : FontWeight.Normal),
            text.FontSize, new SolidColorBrush(Color.FromUInt32(text.Color)),
            textAlignment: (TextAlignment)text.Alignment, textWrapping: TextWrapping.Wrap,
            maxWidth: text.Width, lineHeight: text.FontSize * text.LineSpacing / 100);
        _layouts[text.Id] = (key, layout);
        return layout;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_page is null || _document is null) return;
        Focus();
        var point = e.GetCurrentPoint(this);
        _pointerStart = point.Position;
        if (point.Properties.IsMiddleButtonPressed || point.Properties.IsLeftButtonPressed && (_space || PanMode))
        {
            _panning = true;
            _panStart = _offset;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            var position = ScreenToPage(point.Position);
            if (AddMode)
            {
                if (!new Rect(0, 0, _page.PixelWidth, _page.PixelHeight).Contains(position)) return;
                _document.AddText(position.X, position.Y);
                AddMode = false;
                EditTextRequested?.Invoke();
                e.Handled = true;
                return;
            }
            var selected = _document.SelectedText;
            _resizing = selected is not null && ((Vector)(PageToScreen(TextBounds(selected).BottomRight) - point.Position)).Length <= 10;
            var hit = _resizing ? selected : _page.Texts.LastOrDefault(t => TextBounds(t).Contains(position));
            _document.SelectText(hit?.Id);
            if (e.ClickCount == 2 && hit is not null)
            {
                EditTextRequested?.Invoke();
                e.Handled = true;
                return;
            }
            _dragStart = hit;
            if (hit is not null) _document.BeginEdit();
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
        var delta = e.GetPosition(this) - _pointerStart;
        if (_panning)
        {
            _offset = _panStart + delta;
            InvalidateVisual();
        }
        else if (_dragStart is { } text && _document is not null && _page is not null)
        {
            _document.UpdateText(_resizing
                ? text with { Width = Math.Clamp(text.Width + delta.X / Scale, Math.Min(24, _page.PixelWidth - text.X), _page.PixelWidth - text.X),
                    Height = Math.Clamp(text.Height + delta.Y / Scale, Math.Min(24, _page.PixelHeight - text.Y), _page.PixelHeight - text.Y) }
                : text with { X = Math.Clamp(text.X + delta.X / Scale, 0, Math.Max(0, _page.PixelWidth - text.Width)),
                    Y = Math.Clamp(text.Y + delta.Y / Scale, 0, Math.Max(0, _page.PixelHeight - text.Height)) });
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndInteraction();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _capturedPointer = null;
        FinishGesture();
    }

    public void EndInteraction()
    {
        FinishGesture();
        var pointer = _capturedPointer;
        _capturedPointer = null;
        pointer?.Capture(null);
    }

    private void FinishGesture()
    {
        var wasDragging = _dragStart is not null;
        _dragStart = null;
        _panning = false;
        _resizing = false;
        if (wasDragging) _document?.EndEdit();
        UpdateCursor();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_page is null || _dragStart is not null || _panning) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) ZoomAt(e.GetPosition(this), Math.Pow(1.15, e.Delta.Y));
        else { _offset += new Vector(e.Delta.X * 48, e.Delta.Y * 48); InvalidateVisual(); }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift) return;
        if (e.Key == Key.Space) { _space = true; UpdateCursor(); e.Handled = true; }
        else if (e.Key == Key.Escape) { AddMode = false; _document?.SelectText(null); e.Handled = true; }
        else if (e.Key == Key.T) { AddMode = true; e.Handled = true; }
        else if (e.Key == Key.V) { AddMode = false; PanMode = false; e.Handled = true; }
        else if (e.Key == Key.H) { PanMode = true; e.Handled = true; }
        else if (e.Key == Key.Delete) { _document?.DeleteText(); e.Handled = true; }
        else if (e.Key == Key.Enter && AddMode && _page is not null)
        {
            var center = ScreenToPage(new Point(Bounds.Width / 2, Bounds.Height / 2));
            _document?.AddText(center.X - 130, center.Y - 70);
            AddMode = false;
            EditTextRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _document?.SelectedText is not null) { EditTextRequested?.Invoke(); e.Handled = true; }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) { _space = false; UpdateCursor(); }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _space = false;
        UpdateCursor();
    }

    private void UpdateCursor()
    {
        Cursor = new Cursor(IsPanActive ? StandardCursorType.Hand : AddMode ? StandardCursorType.Ibeam : StandardCursorType.Arrow);
        ViewChanged?.Invoke();
    }
    private static Rect TextBounds(TextObject text) => new(text.X, text.Y, text.Width, text.Height);
    public void ClearLayouts()
    {
        foreach (var entry in _layouts.Values) entry.Layout.Dispose();
        _layouts.Clear();
    }
}
