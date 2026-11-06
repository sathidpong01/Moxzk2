using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal sealed class PatchDrawing : IDisposable
{
    private readonly Dictionary<Guid, (CleanPatch Patch, Bitmap Image)> _images = new();
    public void Update(PageDocument? page)
    {
        foreach (var id in _images.Keys.Where(id => page?.Patches.Any(p => p.Id == id && p == _images[id].Patch) != true).ToArray())
        { _images[id].Image.Dispose(); _images.Remove(id); }
        if (page is null) return;
        foreach (var patch in page.Patches)
            if (!_images.ContainsKey(patch.Id))
            {
                using var stream = new MemoryStream(patch.Image.ToArray(), false);
                _images.Add(patch.Id, (patch, new Bitmap(stream)));
            }
    }
    public void Draw(DrawingContext context, PageDocument page)
    {
        foreach (var patch in page.Patches)
        {
            var image = _images[patch.Id].Image;
            context.DrawImage(image, new Rect(image.Size), new Rect(patch.X, patch.Y, patch.Width, patch.Height));
        }
    }
    public void Dispose() { foreach (var entry in _images.Values) entry.Image.Dispose(); _images.Clear(); }
}
