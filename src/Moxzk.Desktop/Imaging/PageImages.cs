using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

// One UI-thread owner per open document. A bitmap can outlive its page only while cached.
internal sealed class PageImages : IDisposable
{
    internal const long Budget = 128L * 1024 * 1024;
    private const long ThumbnailBudget = 24L * 1024 * 1024;
    private readonly Dictionary<Guid, Bitmap> _full = [];
    private readonly Dictionary<Guid, Bitmap> _small = [];
    private readonly Dictionary<Guid, long> _used = [];
    private readonly Dictionary<Image, Guid> _visible = [];
    private long _clock;
    private Guid? _current;
    private bool _disposed;
    private bool _running;
    private Task _pumpTask = Task.CompletedTask;
    private PageDocument[] _nearby = [];
    private readonly HashSet<Guid> _failed = [];
    private readonly HashSet<Guid> _failedThumbnails = [];
    private Func<Guid, PageDocument?>? _lookup;
    private Action<Guid, Bitmap?>? _ready;

    internal long Bytes => _full.Values.Sum(Size);
    internal bool Idle => !_running && _pumpTask.IsCompleted;
    internal bool Failed => _current is { } id && _failed.Contains(id);
    internal void Invalidate(Guid id)
    {
        foreach (var (view, target) in _visible)
            if (target == id) view.Source = null;
        if (_full.Remove(id, out var image)) image.Dispose();
        if (_small.Remove(id, out var thumbnail)) thumbnail.Dispose();
        _used.Remove(id);
    }

    private static long Size(Bitmap image) => 4L * image.PixelSize.Width * image.PixelSize.Height;

    public void Add(ImportedPage image, bool thumbnailOnly = false)
    {
        var id = image.Document.Id;
        _used[id] = ++_clock;
        if (thumbnailOnly || !_full.TryAdd(id, image.Image)) image.Image.Dispose();
        if (!_small.TryAdd(id, image.Thumbnail)) image.Thumbnail.Dispose();
        foreach (var (view, target) in _visible)
            if (target == id) view.Source = _small[id];
        Trim();
    }

    private void AddThumbnail(Guid id, Bitmap thumbnail)
    {
        _used[id] = ++_clock;
        if (!_small.TryAdd(id, thumbnail)) thumbnail.Dispose();
        foreach (var (view, target) in _visible)
            if (target == id) view.Source = _small[id];
        Trim();
    }

    private void Trim()
    {
        while (Bytes > Budget)
        {
            var id = _full.Keys.Where(id => id != _current).MinBy(id => (_nearby.Any(p => p.Id == id), _used[id]));
            _full[id].Dispose();
            _full.Remove(id);
        }
        while (_small.Values.Sum(Size) > ThumbnailBudget)
        {
            var candidates = _small.Keys.Where(id => !_visible.ContainsValue(id)).ToArray();
            if (candidates.Length == 0) break;
            var id = candidates.MinBy(id => _used[id]);
            _small[id].Dispose();
            _small.Remove(id);
        }
    }

    public void Bind(Image view, Guid? id)
    {
        _visible.Remove(view);
        view.Source = null;
        if (_disposed) return;
        if (id is null) { Trim(); return; }
        _visible[view] = id.Value;
        _used[id.Value] = ++_clock;
        view.Source = _small.GetValueOrDefault(id.Value);
        Pump();
    }

    internal static IEnumerable<int> NearbyIndices(IReadOnlyList<PageDocument> pages, int index)
    {
        if (index < 0) yield break;
        long available = Budget;
        foreach (var offset in new[] { 0, 1, -1, 2, -2 })
        {
            var i = index + offset;
            if (i < 0 || i >= pages.Count) continue;
            var bytes = 4L * pages[i].PixelWidth * pages[i].PixelHeight;
            if (bytes > available) continue;
            available -= bytes;
            yield return i;
        }
    }

    public Bitmap? Select(IReadOnlyList<PageDocument> pages, PageDocument? selected,
        Func<Guid, PageDocument?> lookup, Action<Guid, Bitmap?> ready, bool reordered)
    {
        _lookup = lookup;
        _ready = ready;
        if (_current != selected?.Id || reordered)
        {
            _failed.Clear();
            _failedThumbnails.Clear();
            _current = selected?.Id;
            var index = selected is null ? -1 : Enumerable.Range(0, pages.Count).First(i => pages[i].Id == selected.Id);
            _nearby = NearbyIndices(pages, index).Select(i => pages[i]).ToArray();
            foreach (var page in _nearby.Reverse()) _used[page.Id] = ++_clock;
            Pump();
        }
        return selected is null ? null : _full.GetValueOrDefault(selected.Id);
    }

    // Recompute the next job after each decode. Rapid navigation never queues an entire book.
    private void Pump()
    {
        if (_disposed || _running || !_pumpTask.IsCompleted || _lookup is null) return;
        _pumpTask = PumpAsync();
    }

    private async Task PumpAsync()
    {
        if (_disposed || _running || _lookup is null) return;
        _running = true;
        try
        {
            while (!_disposed)
            {
                var page = _nearby.FirstOrDefault(p => !_full.ContainsKey(p.Id) && !_failed.Contains(p.Id));
                var thumbnailOnly = page is null;
                page ??= _visible.Values.Where(id => !_small.ContainsKey(id) && !_failedThumbnails.Contains(id) && !_failed.Contains(id))
                    .Select(_lookup).FirstOrDefault(p => p is not null);
                if (page is null) break;
                if (thumbnailOnly)
                {
                    Bitmap thumbnail;
                    try { thumbnail = await ImageImport.DecodeThumbnailAsync(page); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        if (_disposed) return;
                        // Selection can change while the thumbnail decoder is running.
                        // A thumbnail failure must not suppress the full-size decode.
                        if (_lookup(page.Id)?.Artwork.Equals(page.Artwork) == true)
                            _failedThumbnails.Add(page.Id);
                        Trace.WriteLine($"Thumbnail {page.Id}: {ex.Message}");
                        continue;
                    }
                    if (_disposed || _lookup(page.Id)?.Artwork.Equals(page.Artwork) != true) { thumbnail.Dispose(); continue; }
                    AddThumbnail(page.Id, thumbnail);
                    continue;
                }
                ImportedPage image;
                try { image = await ImageImport.DecodeAsync(page); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    if (_disposed) return;
                    if (_lookup(page.Id)?.Artwork.Equals(page.Artwork) != true) continue;
                    Trace.WriteLine($"Page {page.Id}: {ex.Message}");
                    _failed.Add(page.Id);
                    if (_current == page.Id) _ready?.Invoke(page.Id, null);
                    continue;
                }
                if (_disposed || _lookup(page.Id)?.Artwork.Equals(page.Artwork) != true) { image.Dispose(); continue; }
                var nearby = _nearby.Any(p => p.Id == page.Id);
                Add(image, !nearby);
                if (_current == page.Id) _ready?.Invoke(page.Id, _full[page.Id]);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Page image pump failed: {ex}");
        }
        finally { _running = false; }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var view in _visible.Keys) view.Source = null;
        _visible.Clear();
        foreach (var bitmap in _full.Values) bitmap.Dispose();
        foreach (var bitmap in _small.Values) bitmap.Dispose();
        _full.Clear();
        _small.Clear();
        _nearby = [];
    }
}
