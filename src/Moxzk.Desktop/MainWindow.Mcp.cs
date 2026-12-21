using System.Text;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    internal bool McpCanRunLocalStep => !IsProcessing && !_guidedPreparingWork && BatchAvailable && !GuidedPagesLocked;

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

    internal string BuildAntigravityPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds, WorkflowRecipe? recipe = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ช่วยแปลมังงะในโปรเจกต์ Moxzk \"{McpProjectName}\" ผ่าน MCP server `moxzk` โดยทำตามคู่มือและกติกาใน skill `moxzk-translator`");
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
        recipe ??= GuidedRecipe;
        sb.AppendLine("ทำเฉพาะ pageIds ที่ระบุ ห้ามใช้ scope all หรือ current ห้ามแปลทับ ใช้ get_project_overview และ get_story_context เพื่อตรวจบริบท");
        if (recipe.Detect == StepPolicy.Automatic) sb.AppendLine("ใช้ run_local_step detect เฉพาะหน้าที่ยังไม่มีกรอบ");
        if (recipe.Read == StepPolicy.Automatic) sb.AppendLine("ใช้ run_local_step ocr เฉพาะหน้าที่มีกรอบว่าง");
        sb.AppendLine("1. ดึงข้อมูลแบบชุดทีละ 3–5 หน้าด้วย `get_pages_translation_packet` (ชุดแรกใช้ค่าปกติ ชุดถัดไปส่ง `compact: true` เพื่อประหยัด token) กรอบเรียงตามลำดับอ่านมังงะขวาไปซ้ายพร้อมรหัสสั้น `f1`, `f2`, ... ใช้ `packetStamp` ของหน้านั้นทุกครั้งที่อ้างรหัสสั้น และดึงหน้าใหม่หลังแก้ไข");
        if (recipe.Detect == StepPolicy.Automatic && recipe.Read == StepPolicy.Automatic)
            sb.AppendLine("2. ใช้ `get_pages_visual_context` และ `apply_visual_review` เมื่อมีหลายหน้า/กรอบ ส่ง `packetStamp` ต่อหน้า ตรวจผลรายหน้าแล้วดึง packet ใหม่ ตรวจ `visualReview` แม้ไม่มีกรอบรอแปล ตรวจ `checkColumns` และ `overlapsDialogue` เทียบภาพ แล้วใช้ `bounds` ในพิกัดหน้าจริงให้ครบทุกคอลัมน์และไม่บังฟุริงานะก่อน `preserveArtwork` ใช้ `mergeRegions` กับ `newSource` เพื่อรวมกรอบชนิดเดียวกัน หรือ `deleteRegion` เฉพาะกรอบซ้ำหรือตรวจผิด ใช้ `get_visual_context(pageId, regionIds)` รวมภาพ 1–9 กรอบตามหมายเลข ตรวจคำอุทาน ลายมือ SFX และตัวอักษรอ่านผิด แก้ข้อความด้วย `update_source_text` ใช้ `preserve_artwork` สำหรับเอฟเฟกต์ที่ควรเก็บ หากไม่แน่ใจให้เว้นภาพไว้และแจ้งตรวจ");
        if (recipe.Detect == StepPolicy.Automatic && recipe.Read == StepPolicy.Automatic)
            sb.AppendLine("ตรวจภาพเต็มทุกหน้าและ checkDuplicate ก่อนแปล เพิ่มบทพูดที่ตกหล่นด้วย regionId=new และ bounds พิกเซลต้นฉบับ");
        else sb.AppendLine("   เปิดภาพรวม `get_visual_context(pageId, maxWidth=640)` เมื่อเปลี่ยนฉาก พบตัวละครใหม่ หรือความหมายขึ้นกับภาพ เก็บข้อเท็จจริงที่เห็นชัดใน `memory.summary` และชื่อใน `memory.terms` เมื่อเปิดสะสมบริบท");
        sb.AppendLine("3. อ่านประโยคข้ามกรอบ รักษามุกและจังหวะแก้คำพูด ไม่แปลซ้ำ แปลไทยให้เป็นธรรมชาติตามอารมณ์และพื้นที่ตามกติกา `moxzk-translator` ระบุ `kind` เป็น `sound_effect` หรือ `aside` หากเหมาะสม รักษาคำและชื่อเฉพาะ ส่ง `apply_pages_translation` พร้อม `sourceStamp` และ `packetStamp` ของแต่ละหน้า ห้ามทับคำแปลที่รับแล้วโดยไม่ได้รับอนุญาต");
        if (recipe.Translate == StepPolicy.Review)
            sb.AppendLine("เตรียมกรอบและอ่านให้ครบทุกหน้าตามขั้นที่อนุญาตก่อนส่งร่างแปล ส่งครบทุกกรอบของแต่ละหน้าครั้งเดียว เมื่อ pendingReview เป็นจริงให้รอผู้ใช้ตรวจบน Canvas ห้ามส่งซ้ำ");
        else
        {
            if (recipe.Clean == StepPolicy.Automatic) sb.AppendLine("ใช้ run_local_step clean ตาม pageIds ที่แปลเสร็จ");
            if (recipe.Fit == StepPolicy.Automatic && recipe.Clean != StepPolicy.Review)
                sb.AppendLine("ใช้ run_local_step fit ตาม pageIds ที่แปลเสร็จ");
            sb.AppendLine("ตรวจ review_rendered_pages ครั้งละ 1–5 หน้า ตรวจ overflow และภาพทุกจุดที่ dialogueReviewRequired รวมกรอบที่ไม่อยู่ในภาพชุดแรก แล้วรายงานจุดค้าง");
        }
        sb.Append("5. ห้ามลบหน้าหรือบันทึกทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
        return sb.ToString();
    }

    internal Task<(bool Success, string Message)> InstallAntigravityMcpAsync(CancellationToken token = default) =>
        McpAntigravitySetup.InstallAsync(token);

    internal string GetAntigravityMcpConfigJson() =>
        McpAntigravitySetup.GetConfigJson();

    private void OnMcpWindowStateUpdated()
    {
        if (_assistantPreparation is not null && _preparingDocument != Document.DocumentId ||
            AssistantPlan is { } plan && plan.DocumentId != Document.DocumentId)
            InvalidateAssistant();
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
