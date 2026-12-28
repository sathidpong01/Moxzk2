using System.Threading.Channels;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private McpWindowRegistry? _mcpRegistry;
    private McpPipeHost? _mcpHost;
    private McpWorkspaceBridge? _mcpBridge;
    private McpBackgroundPipelineQueue? _mcpPipeline;
    private bool _mcpEventsWired;
    private bool _mcpBusy;

    internal sealed record McpPipelineWorkItem(
        Guid DocumentId,
        Guid PageId,
        PageDocument ExpectedPage,
        string ArtworkHash,
        IReadOnlySet<Guid> CreatedTextIds,
        bool RunClean,
        bool RunFit,
        AssistantRunPlan? Plan);

    internal sealed record McpPipelineWorkResult(
        IReadOnlyList<(CleanTarget Target, CleanPatch Patch)> Patches,
        IReadOnlyList<TextObject> FitTargets,
        IReadOnlyDictionary<Guid, double> FitSizes,
        IReadOnlyDictionary<Guid, int>? VerticalShifts = null);

    internal sealed class McpBackgroundPipelineQueue : IDisposable
    {
        private readonly MainWindow _window;
        private readonly object _gate = new();
        private Channel<McpPipelineWorkItem>? _channel;
        private Task? _workerTask;
        private CancellationTokenSource? _cts;
        private readonly Dictionary<Guid, McpPipelineWorkItem> _latest = [];
        private readonly HashSet<Guid> _failed = [];
        private int _pending;

        public void ClearFailure(Guid pageId)
        {
            lock (_gate) _failed.Remove(pageId);
        }

        public string? Status(Guid pageId)
        {
            lock (_gate)
                return _latest.ContainsKey(pageId) ? "pending" : _failed.Contains(pageId) ? "failed" : null;
        }

        private void Finish(McpPipelineWorkItem item, bool success)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_latest.GetValueOrDefault(item.PageId), item))
                {
                    _latest.Remove(item.PageId);
                    if (!success) _failed.Add(item.PageId);
                }
                Interlocked.Decrement(ref _pending);
            }
        }
        private int _completed;
        private int _skipped;
        private string? _lastError;
        private bool _disposed;

        internal Func<McpPipelineWorkItem, CancellationToken, Task<McpPipelineWorkResult>>? WorkOverride { get; set; }

        public int PendingCount => Volatile.Read(ref _pending);
        public int CompletedCount => Volatile.Read(ref _completed);
        public int SkippedCount => Volatile.Read(ref _skipped);
        public string? LastError => Volatile.Read(ref _lastError);

        public McpBackgroundPipelineQueue(MainWindow window) => _window = window;

        public void Enqueue(McpPipelineWorkItem item)
        {
            if (!item.RunClean && !item.RunFit) return;
            lock (_gate)
            {
                if (_disposed) return;
                if (_channel is null || _workerTask is null || _workerTask.IsCompleted || _cts is null || _cts.IsCancellationRequested)
                {
                    _cts?.Dispose();
                    _cts = new CancellationTokenSource();
                    _channel = Channel.CreateUnbounded<McpPipelineWorkItem>(new UnboundedChannelOptions
                    {
                        SingleReader = true,
                        SingleWriter = false
                    });
                    var reader = _channel.Reader;
                    var token = _cts.Token;
                    _workerTask = Task.Run(() => RunWorkerAsync(reader, token));
                }
                if (!_channel.Writer.TryWrite(item)) throw new InvalidOperationException("คิว Clean/Fit ปิดแล้ว");
                _latest[item.PageId] = item;
                _failed.Remove(item.PageId);
                Interlocked.Increment(ref _pending);
            }
        }

        public void CancelAll()
        {
            CancellationTokenSource? cts;
            Channel<McpPipelineWorkItem>? channel;
            lock (_gate)
            {
                cts = _cts;
                channel = _channel;
                _latest.Clear();
                _failed.Clear();
                _cts = null;
                _channel = null;
            }
            channel?.Writer.TryComplete();
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
            cts?.Dispose();
        }

        public async Task DrainAsync(CancellationToken token = default)
        {
            Task? worker;
            Channel<McpPipelineWorkItem>? channel;
            lock (_gate)
            {
                worker = _workerTask;
                channel = _channel;
                channel?.Writer.TryComplete();
                _channel = null;
            }
            if (worker is null) return;
            await worker.WaitAsync(token).ConfigureAwait(false);
        }

        private async Task RunWorkerAsync(ChannelReader<McpPipelineWorkItem> reader, CancellationToken token)
        {
            try
            {
                await foreach (var item in reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    var success = false;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        var stillValid = await Dispatcher.UIThread.InvokeAsync(() => CanApplyItem(item, out _));
                        if (!stillValid)
                        {
                            Interlocked.Increment(ref _skipped);
                            continue;
                        }

                        var result = WorkOverride is not null
                            ? await WorkOverride(item, token).ConfigureAwait(false)
                            : await ComputeDefaultAsync(item, token).ConfigureAwait(false);

                        token.ThrowIfCancellationRequested();
                        var applied = await CommitWhenIdleAsync(token, () =>
                        {
                            if (token.IsCancellationRequested || !CanApplyItem(item, out var currentPage))
                                return false;

                            var ok = true;
                            if (item.RunClean && result.Patches.Count > 0)
                            {
                                var currentPatches = result.Patches
                                    .Where(p => _window.Document.IsCurrentCleanTarget(p.Target))
                                    .ToArray();
                                if (currentPatches.Length > 0 && _window.Document.TryApplyCleanBatch(currentPatches))
                                {
                                    currentPage = _window.Document.Pages.First(p => p.Id == item.PageId);
                                    item.Plan?.Advance(currentPage);
                                }
                            }
                            if (item.RunClean)
                            {
                                ok = !currentPage!.Regions.Any(r => LocalClean.NeedsClean(currentPage, r));
                                if (ok) item.Plan?.Advance(currentPage, WorkflowStep.Clean);
                            }
                            if (item.RunFit && result.FitTargets.Count > 0 &&
                                (result.FitSizes.Count > 0 || result.VerticalShifts is { Count: > 0 }))
                            {
                                if (_window.Document.TryApplyWorkflowFit(item.PageId, result.FitTargets, result.FitSizes, result.VerticalShifts))
                                {
                                    currentPage = _window.Document.Pages.First(p => p.Id == item.PageId);
                                    item.Plan?.Advance(currentPage);
                                }
                                else return false;
                            }
                            if (item.RunFit && ok) item.Plan?.Advance(currentPage!, WorkflowStep.Fit);
                            return ok;
                        });

                        success = applied;
                        if (applied) Interlocked.Increment(ref _completed);
                        else Interlocked.Increment(ref _skipped);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref _skipped);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Volatile.Write(ref _lastError, ex.Message);
                        Interlocked.Increment(ref _skipped);
                    }
                    finally
                    {
                        Finish(item, success);
                        if (item.Plan is not null && !token.IsCancellationRequested)
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (_window.AssistantPlan == item.Plan && !_window._closed)
                                    _window.RefreshAssistantProgress();
                            });
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                // Cancellation can arrive after DrainAsync closed the writer. The worker
                // still owns the reader and must retire every item left in that channel.
                while (reader.TryRead(out var abandoned))
                {
                    Finish(abandoned, false);
                    Interlocked.Increment(ref _skipped);
                }
            }
        }

        // OCR or a save on another page may briefly own the document. Keep the computed
        // result until commits are safe, then revalidate the exact page on the UI thread.
        private async Task<bool> CommitWhenIdleAsync(CancellationToken token, Func<bool> commit)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var applied = await Dispatcher.UIThread.InvokeAsync<bool?>(() =>
                    _window._closed ? false : _window.McpIsBusyOrProcessing ? null : commit());
                if (applied.HasValue) return applied.Value;
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }

        private bool CanApplyItem(McpPipelineWorkItem item, out PageDocument? currentPage)
        {
            currentPage = null;
            if (_window._closed || _window.Document.DocumentId != item.DocumentId) return false;
            if (_window.McpIsUserEditingSelectedPage(item.PageId)) return false;
            if (item.Plan is not null && _window.AssistantPlan != item.Plan) return false;
            currentPage = _window.Document.Pages.FirstOrDefault(p => p.Id == item.PageId);
            if (currentPage is null) return false;
            if (!ReferenceEquals(currentPage, item.ExpectedPage)) return false;
            return string.Equals(ArtworkHash(currentPage), item.ArtworkHash, StringComparison.Ordinal);
        }

        private static async Task<McpPipelineWorkResult> ComputeDefaultAsync(McpPipelineWorkItem item, CancellationToken token)
        {
            var page = item.ExpectedPage;
            var patches = new List<(CleanTarget Target, CleanPatch Patch)>();
            if (item.RunClean)
            {
                var regions = page.Regions
                    .Where(r => r.Kind != TextRegionKind.BackgroundText && LocalClean.NeedsClean(page, r))
                    .OrderBy(r => r.Kind == TextRegionKind.Balloon).ToArray();
                var projectedPatches = regions.Sum(r => Math.Max(1, LocalClean.GetTileBounds(page, r).Length));
                if (page.Patches.Length + projectedPatches <= 128)
                {
                    foreach (var region in regions)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            var results = await LocalClean.CleanRegionAutoAsync(page, region, token, includePreview: false).ConfigureAwait(false);
                            var target = new CleanTarget(item.DocumentId, page, region);
                            foreach (var result in results) patches.Add((target, result.Patch));
                        }
                        catch (CleanException) { }
                    }
                }
            }

            var fitTargets = item.RunFit
                ? page.Texts.Where(t => (item.CreatedTextIds.Count == 0 || item.CreatedTextIds.Contains(t.Id)) && FrameWork.CanFit(page, t)).ToArray()
                : [];
            var cleaned = patches.Count == 0 ? page : page with
            {
                Patches = page.Patches.AddRange(patches.Select(p => p.Patch))
            };
            var (sizes, shifts, _) = MeasureFit(cleaned, fitTargets, true, token);
            return new McpPipelineWorkResult(patches, fitTargets, sizes, shifts);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }
            CancelAll();
        }
    }

    internal void ClearPipelineFailure(Guid pageId) => _mcpPipeline?.ClearFailure(pageId);
    internal string? PipelineStatus(Guid pageId) => _mcpPipeline?.Status(pageId);
    internal McpBackgroundPipelineQueue McpPipeline => _mcpPipeline ??= new McpBackgroundPipelineQueue(this);

    internal void EnqueueMcpPipelinePage(Guid documentId, PageDocument committedPage, IEnumerable<Guid> createdTextIds,
        bool runClean, bool runFit, AssistantRunPlan? plan = null)
    {
        if (_closed || (!runClean && !runFit)) return;
        McpPipeline.Enqueue(new McpPipelineWorkItem(
            documentId,
            committedPage.Id,
            committedPage,
            ArtworkHash(committedPage),
            createdTextIds.ToHashSet(),
            runClean,
            runFit,
            plan));
    }

    internal void CancelMcpPipeline() => _mcpPipeline?.CancelAll();
    internal Task DrainMcpPipelineAsync(CancellationToken token = default) =>
        _mcpPipeline is null ? Task.CompletedTask : _mcpPipeline.DrainAsync(token);

    internal async Task<(bool Ok, int PreppedPages, string? Error)> PreRunLocalPrepAsync(
        IReadOnlySet<Guid> pageIds,
        WorkflowRecipe recipe,
        CancellationToken token)
    {
        if (pageIds.Count == 0) return (true, 0, null);
        if (!McpCanRunLocalStep)
            return (false, 0, "แอปกำลังประมวลผลหรือติดหน้าต่างยืนยันอยู่");
        var localRecipe = AssistantRunPlan.LocalPrep(recipe);
        if (localRecipe.Detect == StepPolicy.Skip && localRecipe.Read == StepPolicy.Skip)
            return (true, 0, null);
        try
        {
            var run = await McpRunLocalStepAsync(pageIds, localRecipe, token);
            var applied = run?.Jobs.Count(j => j.State == WorkflowJobState.Applied) ?? 0;
            return (true, applied, null);
        }
        catch (OperationCanceledException)
        {
            return (false, 0, "ยกเลิกการเตรียมกรอบและอ่านข้อความในเครื่องแล้ว");
        }
        catch (Exception ex)
        {
            return (false, 0, ex.Message);
        }
    }

    internal bool IsMcpHostRunning => _mcpHost?.IsRunning == true;
    internal bool IsMcpBusy => _mcpBusy;
    internal McpWorkspaceBridge? ActiveMcpBridge => _mcpBridge;
    internal event Action? McpHostStateChanged;

    internal string McpProjectName =>
        string.IsNullOrWhiteSpace(_projectPath)
            ? "โปรเจกต์ใหม่"
            : Path.GetFileNameWithoutExtension(_projectPath);

    internal string McpLanguage => _translationPreferences.Language;
    internal string McpDefaultFontFamily => _applicationPreferences.DefaultFontFamily;
    internal int McpImageRequestMiB => _applicationPreferences.ImageRequestMiB;
    internal bool McpIsBusyOrProcessing => IsProcessing || _guidedPreparingWork || _fileOperation || _importing || _closed;
    internal bool McpCanRunLocalStep => !IsProcessing && !_guidedPreparingWork && BatchAvailable && !GuidedPagesLocked;

    internal bool McpIsUserEditingSelectedPage(Guid pageId) =>
        Document.SelectedPageId == pageId && (Canvas.IsEditingSelection || Canvas.GestureActive);

    internal WorkflowRecipe McpBuildLocalStepRecipe(WorkflowStep step) =>
        GuidedRecipe.ForSingleStep(step, forceLocalReader: true) with { Translate = StepPolicy.Skip };

    internal async Task<WorkflowRun?> McpRunLocalStepAsync(
        IReadOnlySet<Guid> pageIds,
        WorkflowRecipe recipe,
        CancellationToken token)
    {
        using var reg = token.Register(() => Dispatcher.UIThread.Post(() => _automationCancellation?.Cancel()));
        token.ThrowIfCancellationRequested();
        var before = _automationRun;
        await StartAutomationAsync(pageIds, recipe, inWorkspace: true, singleStep: true, mcpStep: true);
        if (_automationRun is not { McpStep: true } run || ReferenceEquals(before, run) || !pageIds.SetEquals(run.Pages))
            throw new InvalidOperationException("เริ่มงานตามหน้าที่ระบุไม่ได้ · ตรวจโปรเจกต์แล้วลองใหม่");
        return run;
    }

    internal void McpFocusCanvasTarget(Guid pageId, Guid? regionId, Guid? textId)
    {
        var page = Document.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;

        Document.SelectPage(page.Id);

        if (regionId is { } rid && page.Regions.FirstOrDefault(r => r.Id == rid) is { } region)
        {
            Document.SelectRegion(region.Id);
            Canvas.Reveal(new Rect(region.X, region.Y, region.Width, region.Height), zoomIn: true);
        }
        else if (textId is { } tid && page.Texts.FirstOrDefault(t => t.Id == tid) is { } text)
        {
            Document.SelectText(text.Id);
            Canvas.Reveal(new Rect(text.X, text.Y, text.Width, text.Height), zoomIn: true);
        }
    }

    partial void OnInitializeMcpHost(bool enabled) => InitializeMcpHost(enabled);
    partial void OnSetMcpHostEnabled(bool enabled) => SetMcpHostEnabled(enabled);
    partial void OnShutdownMcpHost() => ShutdownMcpHost();

    internal void InitializeMcpHost(bool enabled)
    {
        if (!_mcpEventsWired)
        {
            _mcpEventsWired = true;
            Document.Changed += OnMcpWindowStateUpdated;
            Activated += OnMcpWindowActivated;
            Closed += OnMcpWindowClosed;
            AddHandler(KeyDownEvent, HandleAssistantInstallKeyDown, RoutingStrategies.Tunnel);
        }

        SetMcpHostEnabled(enabled);
    }

    internal void SetMcpHostEnabled(bool enabled)
    {
        if (_closed) return;

        if (!enabled)
        {
            ShutdownMcpHost();
            return;
        }

        if (_mcpHost is { IsRunning: true })
        {
            PublishMcpWindowSnapshot();
            return;
        }

        var registry = new McpWindowRegistry();
        registry.PublishFailed += () => Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && registry == _mcpRegistry)
                Notify(ToastActivity.Settings, ToastKind.Warning, "ลงทะเบียนหน้าต่าง MCP ไม่สำเร็จ",
                    "ผู้ช่วยอาจหาหน้าต่างนี้ไม่พบ · ตรวจพื้นที่ว่างและสิทธิ์เขียนโฟลเดอร์ของแอป");
        });
        var bridge = new McpWorkspaceBridge(this);
        var host = new McpPipeHost(registry.PipeName, bridge.HandleAsync);
        host.BusyChanged += OnMcpBusyChanged;

        _mcpRegistry = registry;
        _mcpBridge = bridge;
        _mcpHost = host;
        _mcpBusy = false;

        host.Start();
        PublishMcpWindowSnapshot();
        RaiseMcpHostStateChanged();
    }

    internal void ShutdownMcpHost()
    {
        InvalidateAssistant();
        CancelMcpPipeline();
        var host = _mcpHost;
        var registry = _mcpRegistry;
        var hadHost = host is not null || registry is not null || _mcpBridge is not null || _mcpBusy;

        _mcpHost = null;
        _mcpRegistry = null;
        _mcpBridge = null;
        _mcpBusy = false;

        if (host is not null)
        {
            host.BusyChanged -= OnMcpBusyChanged;
            host.Dispose();
        }

        registry?.Dispose();

        if (hadHost)
            RaiseMcpHostStateChanged();
    }

    internal string BuildAntigravityPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds, WorkflowRecipe? recipe = null, bool isLocalPrepped = false) =>
        new AssistantPrompts(Document, McpProjectName).BuildAntigravityPrompt(scopeLabel, pageIds, recipe ?? GuidedRecipe, isLocalPrepped);

    internal IReadOnlyList<string> BuildStatelessWindowPrompts(string scopeLabel, IReadOnlyList<Guid> pageIds, WorkflowRecipe? recipe = null, int windowSize = McpProtocol.BatchPages, bool isLocalPrepped = false) =>
        new AssistantPrompts(Document, McpProjectName).BuildStatelessWindowPrompts(scopeLabel, pageIds, recipe ?? GuidedRecipe, windowSize, isLocalPrepped);

    internal string BuildPolishPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds) =>
        new AssistantPrompts(Document, McpProjectName).BuildPolishPrompt(scopeLabel, pageIds);

    internal Task<(bool Success, string Message)> InstallAntigravityMcpAsync(CancellationToken token = default) =>
        McpAntigravitySetup.InstallAsync(token);

    internal string GetAntigravityMcpConfigJson() =>
        McpAntigravitySetup.GetConfigJson();

    private void OnMcpWindowStateUpdated()
    {
        if (_assistantPreparation is not null && _preparingDocument != Document.DocumentId ||
            AssistantPlan is { } plan && plan.DocumentId != Document.DocumentId)
        {
            CancelMcpPipeline();
            InvalidateAssistant();
        }
        PublishMcpWindowSnapshot();
    }

    private void OnMcpWindowActivated(object? sender, EventArgs e) => PublishMcpWindowSnapshot();

    private void OnMcpWindowClosed(object? sender, EventArgs e)
    {
        ShutdownMcpHost();
    }

    private void OnMcpBusyChanged(bool busy)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            _mcpBusy = busy;
            RaiseMcpHostStateChanged();
        });
    }

    private void PublishMcpWindowSnapshot()
    {
        if (_closed || _mcpRegistry is not { } registry) return;
        _ = registry.PublishAsync(Document.DocumentId, McpProjectName, _projectPath, Document.Pages.Length);
    }

    private void RaiseMcpHostStateChanged()
    {
        NotifyMcpHostStateChanged(IsMcpHostRunning, IsMcpBusy);
        McpHostStateChanged?.Invoke();
    }
}
