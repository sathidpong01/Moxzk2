using System.Diagnostics;
using Avalonia;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop.Controls;

public sealed partial class PageCanvas
{
    private const int LongOutlineTextLength = 32;
    private const int DensePageOutlineTextLength = 160;
    private bool _deferPageOutlines;

    private sealed class OutlineRequest(TextLayout layout, double width, Rect coverage)
    {
        public TextLayout Layout { get; } = layout;
        public double Width { get; } = width;
        public Rect Coverage { get; } = coverage;
        public CancellationTokenSource? Cancellation { get; set; } = new();
        public PageDrawing.PreparedOutline Outline { get; set; }
        public bool Failed { get; set; }
    }

    private static readonly SemaphoreSlim OutlineWorkers = new(2);
    private readonly Dictionary<Guid, OutlineRequest> _outlines = new();

    private PageDrawing.PreparedOutline GetOutline(TextObject text, TextLayout layout, Rect page)
    {
        // Position only affects outlines that could cover the entire page.
        var coverage = text.OutlineWidth >= Math.Max(page.Width, page.Height) / 2 ? page : default;
        if (_outlines.TryGetValue(text.Id, out var previous) &&
            previous.Layout == layout && previous.Width == text.OutlineWidth && previous.Coverage == coverage)
            return previous.Failed ? PageDrawing.PrepareOutline(text, layout, page) : previous.Outline;

        CancelOutline(text.Id);
        // Typical speech bubbles are cheap. Long passages and full pages need many native path unions.
        if (text.Text.Length < LongOutlineTextLength && !_deferPageOutlines)
            return PageDrawing.PrepareOutline(text, layout, page);
        var request = new OutlineRequest(layout, text.OutlineWidth, coverage);
        _outlines.Add(text.Id, request);
        _ = PrepareOutlineAsync(text, page, request);
        return default;
    }

    private async Task PrepareOutlineAsync(TextObject text, Rect page, OutlineRequest request)
    {
        var cancellation = request.Cancellation!;
        var token = cancellation.Token;
        PageDrawing.PreparedOutline outline = default;
        var failed = false;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            outline = await Task.Run(async () =>
            {
                await OutlineWorkers.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    using var layout = PageDrawing.CreateTextLayout(text);
                    return PageDrawing.PrepareOutline(text, layout, page, token);
                }
                finally { OutlineWorkers.Release(); }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceWarning("Could not prepare lettering outline in the background: {0}", error.GetType().Name);
            failed = true;
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                request.Cancellation = null;
                if (!token.IsCancellationRequested)
                {
                    request.Outline = outline;
                    request.Failed = failed;
                    InvalidateVisual();
                }
                cancellation.Dispose();
            }, DispatcherPriority.Background);
        }
    }

    private void CancelOutline(Guid id)
    {
        if (_outlines.Remove(id, out var request)) request.Cancellation?.Cancel();
    }

    private void ClearOutlines()
    {
        foreach (var request in _outlines.Values) request.Cancellation?.Cancel();
        _outlines.Clear();
    }
}
