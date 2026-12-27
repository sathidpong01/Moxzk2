using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal sealed partial class PaintStroke
{
    private readonly Dictionary<Guid, Tile> _clean = [];
    private Guid? _locked;
    internal bool Restoring => restore != PaintTool.None;
    internal Bitmap? CleanPreview(Guid id) => _clean.GetValueOrDefault(id)?.Preview;

    private void Restore(Point from, Point to, Rect area, SKPaint brush, double radius)
    {
        var nearest = double.PositiveInfinity;
        Guid? first = null;
        for (int i = Page.Patches.Length - 1; i >= 0; i--)
        {
            var patch = Page.Patches[i];
            if (_locked.HasValue && _locked != patch.Id ||
                !area.Intersects(new Rect(patch.X, patch.Y, patch.Width, patch.Height))) continue;
            if (!_clean.TryGetValue(patch.Id, out var tile))
            {
                using var decoded = SKBitmap.Decode(patch.Image.Span);
                var original = new SKBitmap(patch.Width, patch.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var target = new SKCanvas(original);
                target.Clear(SKColors.Transparent);
                target.DrawBitmap(decoded, 0, 0);
                tile = new Tile(original);
                _clean.Add(patch.Id, tile);
            }
            RenderTile(tile, patch.X, patch.Y, brush, to, radius);
            if (_locked.HasValue || restore == PaintTool.RestoreAll) continue;
            var distance = FirstContact(tile, patch, from, to, radius);
            if (distance < nearest) { nearest = distance; first = patch.Id; }
        }
        if (restore != PaintTool.Restore || _locked.HasValue) return;
        _locked = first;
        foreach (var id in _clean.Keys.Where(id => id != first).ToArray())
        {
            _clean[id].Dispose();
            _clean.Remove(id);
        }
    }

    // Resolve a fast drag by distance along the segment. Ties keep the upper layer.
    private static double FirstContact(Tile tile, CleanPatch patch, Point from, Point to, double radius)
    {
        var a = tile.Original.GetPixelSpan();
        var b = tile.Pixels.GetPixelSpan();
        var delta = to - from;
        var length = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        var nearest = double.PositiveInfinity;
        for (int i = 3; i < a.Length; i += 4)
        {
            if (a[i] == b[i]) continue;
            if (length == 0) return 0;
            double x = patch.X + i / 4 % patch.Width + .5 - from.X;
            double y = patch.Y + i / 4 / patch.Width + .5 - from.Y;
            var along = (x * delta.X + y * delta.Y) / length;
            var across = (x * delta.Y - y * delta.X) / length;
            var distance = along - Math.Sqrt(Math.Max(0, radius * radius - across * across));
            if (distance <= 0) return 0;
            nearest = Math.Min(nearest, distance);
        }
        return nearest;
    }

    internal ImmutableArray<CleanPatch> CompleteRestore()
    {
        var result = Page.Patches;
        for (int i = 0; i < result.Length; i++)
        {
            var patch = result[i];
            if (!_clean.TryGetValue(patch.Id, out var tile) ||
                tile.Original.GetPixelSpan().SequenceEqual(tile.Pixels.GetPixelSpan())) continue;
            // Keep the transparent patch and its bounds so automatic Clean still sees a completed region.
            using var png = tile.Pixels.Encode(SKEncodedImageFormat.Png, 100);
            if (png is null || png.Size > 4 * 1024 * 1024) throw new InvalidDataException();
            result = result.SetItem(i, patch with { Image = png.ToArray() });
        }
        return result;
    }
}
