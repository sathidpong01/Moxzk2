using System.Text;
using Avalonia;
using Avalonia.Threading;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private McpWindowRegistry? _mcpRegistry;
    private McpPipeHost? _mcpHost;
    private McpWorkspaceBridge? _mcpBridge;
    private bool _mcpEventsWired;
    private bool _mcpBusy;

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
    internal bool McpCanRunLocalStep => !IsProcessing && !_guidedPreparingWork && BatchAvailable;

    internal bool McpIsUserEditingSelectedPage(Guid pageId) =>
        Document.SelectedPageId == pageId && (Canvas.IsEditingSelection || Canvas.GestureActive);

    internal WorkflowRecipe McpBuildLocalStepRecipe(WorkflowStep step)
    {
        var localReader = GuidedRecipe.Reader == ReadingEngine.Google ? ReadingEngine.Local : GuidedRecipe.Reader;
        return GuidedRecipe with
        {
            Detect = step == WorkflowStep.Detect ? StepPolicy.Automatic : StepPolicy.Skip,
            Read = step == WorkflowStep.Read ? StepPolicy.Automatic : StepPolicy.Skip,
            Translate = StepPolicy.Skip,
            Clean = step == WorkflowStep.Clean ? StepPolicy.Automatic : StepPolicy.Skip,
            Fit = step == WorkflowStep.Fit ? StepPolicy.Automatic : StepPolicy.Skip,
            Reader = localReader
        };
    }

    internal async Task<WorkflowRun?> McpRunLocalStepAsync(
        IReadOnlySet<Guid> pageIds,
        WorkflowRecipe recipe,
        CancellationToken token)
    {
        using var reg = token.Register(() => Dispatcher.UIThread.Post(() => _automationCancellation?.Cancel()));
        await StartAutomationAsync(pageIds, recipe, inWorkspace: true, singleStep: true);
        return _automationRun;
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

    internal string BuildAntigravityPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ช่วยแปลมังงะในโปรเจกต์ Moxzk \"{McpProjectName}\" ผ่าน MCP server `moxzk`");
        sb.AppendLine($"- documentId: {Document.DocumentId}");
        sb.AppendLine($"- ขอบเขต: {scopeLabel}");

        if (pageIds.Count > 0)
        {
            sb.AppendLine("- หน้าที่ต้องทำ:");
            var pageIndexMap = new Dictionary<Guid, (int Index, string Name)>();
            for (var i = 0; i < Document.Pages.Length; i++)
                pageIndexMap[Document.Pages[i].Id] = (i + 1, Document.Pages[i].Name);

            foreach (var id in pageIds)
            {
                if (pageIndexMap.TryGetValue(id, out var info))
                    sb.AppendLine($"  - หน้า {info.Index} ({info.Name}): `{id}`");
                else
                    sb.AppendLine($"  - `{id}`");
            }
        }

        sb.AppendLine();
        sb.AppendLine("ขั้นตอนการทำงาน:");
        sb.AppendLine("1. เรียก `get_project_overview` และ `get_story_context` เพื่อตรวจบริบทเรื่องและคำศัพท์");
        sb.AppendLine("2. สำหรับแต่ละหน้า เรียก `get_page_translation_packet` (กรอบเรียงตามลำดับอ่านมังงะขวาไปซ้าย พร้อมพิกัด x/y และกรอบบอลลูนที่อ่านว่าง `needsVisualOcr: true`) เรียก `get_visual_context` เพื่อตรวจภาพต้นฉบับ แก้ OCR ด้วย `update_source_text` หรือลบกรอบซ้ำ/ขยะด้วย `delete_region`");
        sb.AppendLine("3. แปลเป็นภาษาไทยที่เป็นธรรมชาติตามโทนเรื่องและขนาดช่องคำพูด (ดู `estimatedThaiChars`) โดยไม่เขียนทับคำแปลเดิมเว้นแต่จะสั่งให้แปลใหม่");
        sb.AppendLine("4. ส่งคำแปลกลับด้วย `apply_page_translation` (ใช้ `sourceStamp` ล่าสุด) หากผลตอบกลับมี `overflowingFrames` หรือ `smallFontFrames` ให้ย่อข้อความภาษาไทยให้กระชับและตรวจภาพที่เรนเดอร์ด้วย `get_visual_context(includeOverlay: true)`");
        sb.Append("5. ห้ามลบหน้าหรือบันทึกทับไฟล์ `.moxzk` โดยตรง");
        return sb.ToString();
    }

    internal Task<(bool Success, string Message)> InstallAntigravityMcpAsync(CancellationToken token = default) =>
        McpAntigravitySetup.InstallAsync(token);

    internal string GetAntigravityMcpConfigJson() =>
        McpAntigravitySetup.GetConfigJson();

    private void OnMcpWindowStateUpdated() => PublishMcpWindowSnapshot();

    private void OnMcpWindowActivated(object? sender, EventArgs e) => PublishMcpWindowSnapshot();

    private void OnMcpWindowClosed(object? sender, EventArgs e) => ShutdownMcpHost();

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
