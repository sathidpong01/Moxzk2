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
        const int maxInlinePages = 20;
        var sb = new StringBuilder();
        sb.AppendLine($"แปลมังงะโปรเจกต์ \"{McpProjectName}\" ผ่าน MCP `moxzk` ตามกติกา `moxzk-translator`");
        sb.AppendLine($"- documentId: {Document.DocumentId}");
        sb.AppendLine($"- ขอบเขต: {scopeLabel}");

        if (pageIds.Count > 0)
        {
            var pageIndexMap = new Dictionary<Guid, int>(Document.Pages.Length);
            for (var i = 0; i < Document.Pages.Length; i++)
                pageIndexMap[Document.Pages[i].Id] = i + 1;

            sb.AppendLine($"- หน้าที่ต้องทำ ({pageIds.Count} หน้า):");
            foreach (var id in pageIds.Take(maxInlinePages))
            {
                if (pageIndexMap.TryGetValue(id, out var index))
                    sb.AppendLine($"  - หน้า {index}: `{id}`");
                else
                    sb.AppendLine($"  - `{id}`");
            }
            if (pageIds.Count > maxInlinePages)
                sb.AppendLine($"  - และอีก {pageIds.Count - maxInlinePages} หน้า (ดึง pageIds ทั้งหมดในขอบเขตจาก `get_project_overview`)");
        }

        sb.AppendLine();
        sb.AppendLine("ขั้นตอน:");
        recipe ??= GuidedRecipe;
        var stepNum = 1;
        sb.AppendLine($"{stepNum++}. ทำเฉพาะ pageIds ในขอบเขต ห้ามใช้ scope all/current หรือแปลทับ เรียก `get_project_overview` และ `get_story_context` ก่อน");
        if (recipe.Detect == StepPolicy.Automatic)
            sb.AppendLine($"   - เรียก `run_local_step` step `detect` เฉพาะหน้าที่ยังไม่มีกรอบ");
        if (recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"   - เรียก `run_local_step` step `ocr` เฉพาะหน้าที่มีกรอบว่าง");
        sb.AppendLine($"{stepNum++}. ดึงชุดละ 3–5 หน้าด้วย `get_pages_translation_packet` (ชุดถัดไปส่ง `compact: true`) ส่ง `packetStamp` ทุกครั้งที่ใช้รหัสสั้น `f1..fN` และดึงใหม่หลังแก้");
        if (recipe.Detect == StepPolicy.Automatic && recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"{stepNum++}. ตรวจ `visualReview` ด้วย `get_pages_visual_context` / `get_visual_context` แล้วแก้ด้วย `apply_visual_review`, `update_source_text`, `preserve_artwork` หรือ `delete_region` ตามจริง ดูภาพเต็มทุกหน้าเพื่อหาบทพูดตกหล่น ตรวจ checkDuplicate ก่อนแปล รวมเฉพาะคำพูดเดียวกัน เพิ่มบทพูดที่เห็นชัดด้วย regionId=new และ bounds พิกเซลต้นฉบับ");
        else if (recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"{stepNum++}. ตรวจกรอบว่างหรือข้อความอ่านผิดด้วย `get_visual_context` แล้วแก้ต้นฉบับด้วย `update_source_text` โดยไม่ปรับหรือลบกรอบ");
        else
            sb.AppendLine($"{stepNum++}. ดูภาพ `get_visual_context(pageId, maxWidth=640)` เฉพาะเมื่อต้องเช็กฉากหรือผู้พูด");
        sb.AppendLine($"{stepNum++}. แปลไทยให้กระชับเป็นธรรมชาติตามพื้นที่กรอบ อ่านประโยคต่อกันข้ามกรอบ รักษามุกและจังหวะแก้คำพูด ไม่แปลซ้ำ ส่ง `apply_pages_translation` พร้อม `sourceStamp`, `packetStamp` และ `memory` (เมื่อเปิดสะสมบริบท)");
        if (recipe.Translate == StepPolicy.Review)
            sb.AppendLine($"{stepNum++}. เตรียมกรอบและอ่านให้ครบทุกหน้าก่อนส่งร่างแปล ส่งครบทุกกรอบต่อหน้าในครั้งเดียว เมื่อ `pendingReview` เป็นจริงให้รอผู้ใช้ยืนยันบน Canvas");
        else
        {
            if (recipe.Clean == StepPolicy.Automatic) sb.AppendLine($"   - เรียก `run_local_step` step `clean` ตาม pageIds ที่แปลแล้ว");
            if (recipe.Fit == StepPolicy.Automatic && recipe.Clean != StepPolicy.Review)
                sb.AppendLine($"   - เรียก `run_local_step` step `fit` ตาม pageIds ที่แปลแล้ว");
            sb.AppendLine($"{stepNum++}. ตรวจ `review_rendered_pages` ทีละ 1–5 หน้า ใช้ `get_pages_visual_context` (`includeOverlay: true` เมื่อจำเป็น) ตรวจทุกจุดที่ `dialogueReviewRequired` รวมกรอบที่ไม่อยู่ในภาพชุดแรก หากพบปัญหาที่ยืนยันแล้ว (`textCollision`, `artworkCollision`, `overflow`, `smallFont`, `awkwardLineBreak` หรือความคมชัดต่ำบน `complexBackground`) ให้เรียก `adjust_lettering` แก้ได้ 1 รอบต่อหน้าเฉพาะหน้าที่พบปัญหา (เฉพาะกรอบที่สร้างในรอบนี้) แล้วเรียก `review_rendered_pages` ซ้ำเฉพาะหน้าที่แก้ จากนั้นรายงานเฉพาะปัญหาที่ยังเหลือโดยแยกจุดที่ยืนยันแล้วออกจาก false positive / จุดที่ยังไม่ตรวจ และชี้จุดแรกด้วย `focus_canvas_target`");
        }
        sb.Append($"{stepNum}. ห้ามลบหน้าหรือเขียนทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
        return sb.ToString();
    }

    internal string BuildPolishPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds)
    {
        const int maxInlinePages = 20;
        var sb = new StringBuilder();
        sb.AppendLine($"ตรวจและจัดหน้ามังงะงานเดิมในโปรเจกต์ \"{McpProjectName}\" ผ่าน MCP `moxzk`");
        sb.AppendLine($"- documentId: {Document.DocumentId}");
        sb.AppendLine($"- ขอบเขต: {scopeLabel} (เฉพาะหน้าที่แปลวางข้อความไว้แล้ว)");

        if (pageIds.Count > 0)
        {
            var pageIndexMap = new Dictionary<Guid, int>(Document.Pages.Length);
            for (var i = 0; i < Document.Pages.Length; i++)
                pageIndexMap[Document.Pages[i].Id] = i + 1;

            sb.AppendLine($"- หน้าที่ต้องตรวจ ({pageIds.Count} หน้า):");
            foreach (var id in pageIds.Take(maxInlinePages))
            {
                if (pageIndexMap.TryGetValue(id, out var index))
                    sb.AppendLine($"  - หน้า {index}: `{id}`");
                else
                    sb.AppendLine($"  - `{id}`");
            }
            if (pageIds.Count > maxInlinePages)
                sb.AppendLine($"  - และอีก {pageIds.Count - maxInlinePages} หน้า (ดึง pageIds ทั้งหมดในขอบเขตจาก `get_project_overview`)");
        }

        sb.AppendLine();
        sb.AppendLine("ขั้นตอน:");
        sb.AppendLine("1. เรียก `get_project_overview` และ `get_story_context` เพื่ออ่านข้อมูลอย่างเดียว ห้ามเรียก `update_story_context`, `run_local_step`, `apply_visual_review` หรือ `apply_pages_translation`");
        sb.AppendLine("2. เรียก `review_rendered_pages` ทีละ 1–5 หน้า และใช้ `get_pages_visual_context` (`includeOverlay: true` เมื่อจำเป็น) เพื่อตรวจจุดที่ชน ล้น ตัวอักษรเล็ก ตัดบรรทัดไม่สวย ความคมชัดต่ำบน `complexBackground` หรือจัดวางไม่สมดุล");
        sb.AppendLine("3. เรียก `adjust_lettering` (แก้ได้สูงสุด 1 รอบต่อหน้าเฉพาะหน้าที่พบปัญหา) เพื่อขยับกรอบ (`dx`/`dy`), ปรับขนาด (`width`/`height`/`fontSize`), เพิ่มหรือปรับขอบขาว (`outlineWidth`/`outlineColor`) หรือเกลาคำแปลไทยให้กระชับพอดี โดยคงความหมายและชื่อเฉพาะเดิม");
        sb.AppendLine("4. เรียก `review_rendered_pages` ซ้ำเฉพาะหน้าที่แก้เพื่อยืนยันผลลัพธ์");
        sb.AppendLine("5. สรุปสิ่งที่แก้แล้วและจุดที่ยังเหลือโดยแยกปัญหาภาพที่ยืนยันแล้วออกจาก false positive / จุดที่ยังไม่ตรวจ แล้วชี้จุดแรกที่ยังเหลือด้วย `focus_canvas_target`");
        sb.Append("6. ห้ามลบหน้าหรือเขียนทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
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
