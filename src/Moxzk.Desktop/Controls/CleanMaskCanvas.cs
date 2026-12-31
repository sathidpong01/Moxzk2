using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Moxzk.Desktop.Cleaning;

namespace Moxzk.Desktop.Controls;

public sealed class CleanMaskCanvas : Control, IDisposable
{
    private static readonly Pen CursorPen = new(Brushes.DodgerBlue, 1.5);
    private Bitmap? _image;
    private WriteableBitmap? _overlay;
    private byte[] _mask = [], _pixels = [];
    private int _width, _height;
    private Point _cursor, _previous;
    private IPointer? _pointer;
    private bool _erase;
    private const int HistoryLimit = 30;
    private readonly List<byte[]> _undo = [], _redo = [];
    private bool _recordedStroke;
    internal bool CanUndo => _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;

    // A mask is binary. Store one bit per pixel, without retaining the BGRA overlay.
    private byte[] Snapshot()
    {
        var bits = new byte[(_mask.Length + 7) / 8];
        for (var i = 0; i < _mask.Length; i++)
            if (_mask[i] != 0) bits[i >> 3] |= (byte)(1 << (i & 7));
        return bits;
    }

    private void Remember()
    {
        if (_undo.Count == HistoryLimit) _undo.RemoveAt(0);
        _undo.Add(Snapshot());
        _redo.Clear();
    }

    internal void Undo() => Restore(_undo, _redo);
    internal void Redo() => Restore(_redo, _undo);

    private void Restore(List<byte[]> from, List<byte[]> to)
    {
        if (from.Count == 0) return;
        _pointer?.Capture(null);
        to.Add(Snapshot());
        var bits = from[^1];
        from.RemoveAt(from.Count - 1);
        for (var i = 0; i < _mask.Length; i++)
            SetPixel(i, (bits[i >> 3] & (1 << (i & 7))) == 0);
        MarkAllDirty();
        Changed();
    }

    private int _dirtyTop = int.MaxValue;
    private int _dirtyBottom = -1;
    public int Revision { get; private set; }
    public double BrushSize { get; set; } = 24;
    public bool Erase { get; set; }
    public bool HasMask => _mask.Any(b => b != 0);
    public Bitmap? Original => _image;
    public event Action? MaskChanged;
    public byte[] CaptureMask() => (byte[])_mask.Clone();

    public CleanMaskCanvas()
    {
        Focusable = true; ClipToBounds = true;
        AutomationProperties.SetName(this, "มาสก์สำหรับลบข้อความ · ลากเพื่อระบาย · คลิกขวาแล้วลากเพื่อลบ · ลูกศรเลื่อนแปรง · Space เพื่อระบาย · Delete เพื่อลบ · Shift+ลูกศรเลื่อนทีละ 10 พิกเซล");
    }
    public void SetArea(CleanArea area)
    {
        Dispose();
        using var input = new MemoryStream(area.Image, false);
        _image = new Bitmap(input); _width = area.Width; _height = area.Height;
        _mask = new byte[_width * _height]; _pixels = new byte[_mask.Length * 4];
        _overlay = new WriteableBitmap(new PixelSize(_width, _height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        _cursor = new(_width / 2.0, _height / 2.0); Revision = 0; MarkAllDirty(); InvalidateVisual();
    }
    public void ClearMask()
    {
        if (!HasMask) return;
        _pointer?.Capture(null);
        Remember();
        Array.Clear(_mask); Array.Clear(_pixels); MarkAllDirty(); Changed();
    }

    public bool AddMask(ReadOnlySpan<byte> mask, bool recordHistory = true)
    {
        if (_image is null || mask.Length != _mask.Length) throw new ArgumentException("Mask must match the current Clean area.", nameof(mask));
        var changed = false;
        for (var y = 0; y < _height; y++)
        {
            var rowOffset = y * _width;
            var rowChanged = false;
            for (var x = 0; x < _width; x++)
            {
                var i = rowOffset + x;
                if (mask[i] == 0 || _mask[i] != 0) continue;
                if (!changed && !rowChanged && recordHistory) Remember();
                SetPixel(i, false);
                rowChanged = true;
            }
            if (rowChanged) { MarkDirtyRow(y); changed = true; }
        }
        if (changed) Changed();
        return changed;
    }

    private (double Scale, Point Offset) View()
    {
        var scale = Math.Min(Bounds.Width / Math.Max(1, _width), Bounds.Height / Math.Max(1, _height));
        return (Math.Max(.001, scale), new((Bounds.Width - _width * scale) / 2, (Bounds.Height - _height * scale) / 2));
    }
    public Point ImageToScreen(Point point) { var (s, o) = View(); return new(o.X + point.X * s, o.Y + point.Y * s); }
    private Point ToImage(Point point) { var (s, o) = View(); return new((point.X - o.X) / s, (point.Y - o.Y) / s); }
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (_image is null || _overlay is null) return;
        if (_dirtyTop <= _dirtyBottom)
        {
            var top = Math.Max(0, _dirtyTop);
            var bottom = Math.Min(_height - 1, _dirtyBottom);
            var rowBytes = _width * 4;
            using var buffer = _overlay.Lock();
            if (buffer.RowBytes == rowBytes)
                Marshal.Copy(_pixels, top * rowBytes, buffer.Address + top * buffer.RowBytes, (bottom - top + 1) * rowBytes);
            else
                for (var y = top; y <= bottom; y++)
                    Marshal.Copy(_pixels, y * rowBytes, buffer.Address + y * buffer.RowBytes, rowBytes);
            _dirtyTop = int.MaxValue;
            _dirtyBottom = -1;
        }
        var (scale, offset) = View();
        var bounds = new Rect(offset, new Size(_width * scale, _height * scale));
        context.DrawImage(_image, new Rect(_image.Size), bounds);
        context.DrawImage(_overlay, new Rect(_overlay.Size), bounds);
        var center = ImageToScreen(_cursor);
        context.DrawEllipse(null, CursorPen, center, BrushSize * scale / 2, BrushSize * scale / 2);
    }
    private void Stamp(Point point, bool erase)
    {
        var radius = Math.Clamp(BrushSize, 1, 150) / 2;
        var r2 = radius * radius;
        var minY = Math.Max(0, (int)Math.Floor(point.Y - radius));
        var maxY = Math.Min(_height, (int)Math.Ceiling(point.Y + radius));
        var minX = Math.Max(0, (int)Math.Floor(point.X - radius));
        var maxX = Math.Min(_width, (int)Math.Ceiling(point.X + radius));
        for (var y = minY; y < maxY; y++)
        {
            var dy = y + .5 - point.Y;
            var rowOffset = y * _width;
            var rowChanged = false;
            for (var x = minX; x < maxX; x++)
            {
                var dx = x + .5 - point.X;
                if (dx * dx + dy * dy > r2 || (_mask[rowOffset + x] != 0) != erase) continue;
                if (!_recordedStroke) { Remember(); _recordedStroke = true; }
                SetPixel(rowOffset + x, erase);
                rowChanged = true;
            }
            if (rowChanged) MarkDirtyRow(y);
        }
    }
    private bool SetPixel(int index, bool erase)
    {
        var target = erase ? (byte)0 : (byte)255;
        if (_mask[index] == target) return false;
        _mask[index] = target;
        var offset = index * 4;
        if (erase)
        {
            _pixels[offset] = 0; _pixels[offset + 1] = 0; _pixels[offset + 2] = 0; _pixels[offset + 3] = 0;
        }
        else
        {
            // Premultiplied BGRA8888 equivalent of RGBA(255, 60, 80, 110).
            _pixels[offset] = 35; _pixels[offset + 1] = 26; _pixels[offset + 2] = 110; _pixels[offset + 3] = 110;
        }
        return true;
    }
    private void MarkDirtyRow(int y)
    {
        if (y < _dirtyTop) _dirtyTop = y;
        if (y > _dirtyBottom) _dirtyBottom = y;
    }
    private void MarkAllDirty()
    {
        if (_height > 0) { _dirtyTop = 0; _dirtyBottom = _height - 1; }
    }
    private void Changed() { Revision++; InvalidateVisual(); MaskChanged?.Invoke(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_image is null) return;
        var p = e.GetCurrentPoint(this); var point = ToImage(p.Position);
        if (point.X < 0 || point.Y < 0 || point.X >= _width || point.Y >= _height || (!p.Properties.IsLeftButtonPressed && !p.Properties.IsRightButtonPressed)) return;
        if (_pointer is not null) return;
        _recordedStroke = false;
        Focus(); _pointer = e.Pointer; _pointer.Capture(this); _erase = Erase || p.Properties.IsRightButtonPressed;
        _previous = _cursor = point; Stamp(point, _erase); Changed(); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _cursor = ToImage(e.GetPosition(this));
        _cursor = new(Math.Clamp(_cursor.X, 0, Math.Max(0, _width - 1)), Math.Clamp(_cursor.Y, 0, Math.Max(0, _height - 1)));
        if (_pointer is not null)
        {
            var distance = ((Vector)(_cursor - _previous)).Length;
            var steps = Math.Max(1, (int)Math.Ceiling(distance / Math.Max(1, BrushSize / 4)));
            for (var i = 1; i <= steps; i++) Stamp(_previous + (_cursor - _previous) * (i / (double)steps), _erase);
            _previous = _cursor; Changed();
        }
        else InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    { base.OnPointerReleased(e); _pointer?.Capture(null); _pointer = null; e.Handled = true; }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    { base.OnPointerCaptureLost(e); _pointer = null; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_image is null) return;
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var delta = e.Key switch { Key.Left => new Vector(-step, 0), Key.Right => new Vector(step, 0), Key.Up => new Vector(0, -step), Key.Down => new Vector(0, step), _ => default };
        if (delta != default) { _cursor += delta; _cursor = new(Math.Clamp(_cursor.X, 0, _width - 1), Math.Clamp(_cursor.Y, 0, _height - 1)); InvalidateVisual(); e.Handled = true; }
        else if (e.Key is Key.Space or Key.Delete && _pointer is null)
        {
            _recordedStroke = false;
            Stamp(_cursor, Erase || e.Key == Key.Delete);
            if (_recordedStroke) Changed();
            e.Handled = true;
        }
    }
    public void Dispose()
    {
        _pointer?.Capture(null); _pointer = null;
        _image?.Dispose(); _image = null; _overlay?.Dispose(); _overlay = null;
        _undo.Clear(); _redo.Clear();
        _mask = []; _pixels = [];
        _width = _height = 0; _dirtyTop = int.MaxValue; _dirtyBottom = -1;
    }
}
