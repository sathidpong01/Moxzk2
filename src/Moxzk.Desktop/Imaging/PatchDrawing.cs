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
        foreach (var id in _images.Keys.Where(id => page?.Patches.Any(p => p.Id == id && p == _images[id].Patch) != true).ToArray())
        { _images[id].Image.Dispose(); _images.Remove(id); }
        var tiles = page?.Paint.ToDictionary(tile => (tile.X, tile.Y)) ?? [];
        foreach (var key in _paint.Keys.Where(key => tiles.GetValueOrDefault(key) != _paint[key].Tile).ToArray())
        { _paint[key].Image.Dispose(); _paint.Remove(key); }
        if (page is null) return;
        foreach (var patch in page.Patches)
            if (!_images.ContainsKey(patch.Id))
            {
                using var stream = new MemoryStream(patch.Image.ToArray(), false);
                _images.Add(patch.Id, (patch, new Bitmap(stream)));
            }
        foreach (var (key, tile) in tiles)
            if (!_paint.ContainsKey(key))
            {
                using var stream = new MemoryStream(tile.Image.ToArray(), false);
                _paint.Add(key, (tile, new Bitmap(stream)));
            }
    }
    public void Draw(DrawingContext context, PageDocument page, bool showPaint, PaintStroke? stroke, bool showPatches = true)
    {
        if (!showPatches) return;
        foreach (var patch in page.Patches)
        {
            var image = _images[patch.Id].Image;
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
