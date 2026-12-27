using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal sealed class PatchDrawing : IDisposable
{
    private readonly Dictionary<Guid, (CleanPatch Patch, Bitmap Image)> _images = new();
    private readonly Dictionary<(int X, int Y), (PaintTile Tile, Bitmap Image)> _paint = new();
    public void Update(PageDocument? page)
    {
        if (page is null)
        {
            Dispose();
            return;
        }
        if (_images.Count > 0)
        {
            List<Guid>? stale = null;
            foreach (var (id, entry) in _images)
            {
                var keep = false;
                foreach (var p in page.Patches)
                    if (p.Id == id && p == entry.Patch) { keep = true; break; }
                if (!keep) (stale ??= []).Add(id);
            }
            if (stale is not null)
                foreach (var id in stale)
                { _images[id].Image.Dispose(); _images.Remove(id); }
        }
        foreach (var patch in page.Patches)
            if (!_images.ContainsKey(patch.Id))
            {
                using var stream = SkiaBuffers.OpenReadStream(patch.Image);
                _images.Add(patch.Id, (patch, new Bitmap(stream)));
            }
        if (page.Paint.IsEmpty)
        {
            foreach (var entry in _paint.Values) entry.Image.Dispose();
            _paint.Clear();
            return;
        }
        var tiles = page.Paint.ToDictionary(tile => (tile.X, tile.Y));
        if (_paint.Count > 0)
        {
            List<(int X, int Y)>? stale = null;
            foreach (var (key, entry) in _paint)
                if (tiles.GetValueOrDefault(key) != entry.Tile) (stale ??= []).Add(key);
            if (stale is not null)
                foreach (var key in stale)
                { _paint[key].Image.Dispose(); _paint.Remove(key); }
        }
        foreach (var (key, tile) in tiles)
            if (!_paint.ContainsKey(key))
            {
                using var stream = SkiaBuffers.OpenReadStream(tile.Image);
                _paint.Add(key, (tile, new Bitmap(stream)));
            }
    }
    public void Draw(DrawingContext context, PageDocument page, bool showPaint, PaintStroke? stroke, bool showPatches = true)
    {
        if (!showPatches) return;
        foreach (var patch in page.Patches)
        {
            var image = stroke?.CleanPreview(patch.Id) ?? _images[patch.Id].Image;
            context.DrawImage(image, new Rect(image.Size), new Rect(patch.X, patch.Y, patch.Width, patch.Height));
        }
        if (!showPaint) return;
        foreach (var tile in page.Paint)
            if (stroke?.Contains(tile.X, tile.Y) != true)
                DrawPaintTile((tile.X, tile.Y), _paint[(tile.X, tile.Y)].Image);
        if (stroke is not null)
            foreach (var (origin, image) in stroke.Preview) DrawPaintTile(origin, image);

        void DrawPaintTile((int X, int Y) origin, Bitmap image) =>
            context.DrawImage(image, new Rect(image.Size), new Rect(new Point(origin.X, origin.Y), image.Size));
    }
    public void Dispose()
    {
        foreach (var entry in _images.Values) entry.Image.Dispose();
        foreach (var entry in _paint.Values) entry.Image.Dispose();
        _images.Clear();
        _paint.Clear();
    }
}
