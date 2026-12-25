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
    private bool _overlayDirty;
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
        _overlay = new WriteableBitmap(new PixelSize(_width, _height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        _cursor = new(_width / 2.0, _height / 2.0); Revision = 0; _overlayDirty = true; InvalidateVisual();
    }
    public void ClearMask()
    { Array.Clear(_mask); Array.Clear(_pixels); Changed(); }

    public bool AddMask(ReadOnlySpan<byte> mask)
    {
        if (_image is null || mask.Length != _mask.Length) throw new ArgumentException("Mask must match the current Clean area.", nameof(mask));
        var changed = false;
        for (var i = 0; i < mask.Length; i++)
            if (mask[i] != 0 && _mask[i] == 0) { SetPixel(i, false); changed = true; }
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
        if (_overlayDirty)
        {
            using var buffer = _overlay.Lock();
            for (var y = 0; y < _height; y++) Marshal.Copy(_pixels, y * _width * 4, buffer.Address + y * buffer.RowBytes, _width * 4);
            _overlayDirty = false;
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
        for (var y = Math.Max(0, (int)Math.Floor(point.Y - radius)); y < Math.Min(_height, (int)Math.Ceiling(point.Y + radius)); y++)
        for (var x = Math.Max(0, (int)Math.Floor(point.X - radius)); x < Math.Min(_width, (int)Math.Ceiling(point.X + radius)); x++)
            if ((x + .5 - point.X) * (x + .5 - point.X) + (y + .5 - point.Y) * (y + .5 - point.Y) <= radius * radius)
            {
                SetPixel(y * _width + x, erase);
            }
    }
    private void SetPixel(int index, bool erase)
    {
        _mask[index] = erase ? (byte)0 : (byte)255;
        _pixels[index * 4] = 255; _pixels[index * 4 + 1] = 60; _pixels[index * 4 + 2] = 80; _pixels[index * 4 + 3] = erase ? (byte)0 : (byte)110;
    }
    private void Changed() { Revision++; _overlayDirty = true; InvalidateVisual(); MaskChanged?.Invoke(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_image is null) return;
        var p = e.GetCurrentPoint(this); var point = ToImage(p.Position);
        if (point.X < 0 || point.Y < 0 || point.X >= _width || point.Y >= _height || (!p.Properties.IsLeftButtonPressed && !p.Properties.IsRightButtonPressed)) return;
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
        else if (e.Key is Key.Space or Key.Delete) { Stamp(_cursor, Erase || e.Key == Key.Delete); Changed(); e.Handled = true; }
    }
    public void Dispose()
    {
        _pointer?.Capture(null); _pointer = null;
        _image?.Dispose(); _image = null; _overlay?.Dispose(); _overlay = null;
        _mask = []; _pixels = [];
    }
}
