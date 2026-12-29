using System.Text;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Mcp;

internal sealed class AssistantPrompts(EditorDocument document, string projectName)
{
    private const string FrameGuidance =
        "- สถานะกรอบ: ใช้ workCounts และ work/frameWork ตาม regionId/textId ทำ *State=Pending ในสิทธิ์ ข้าม Done/Skipped รอ Waiting แจ้ง Review · " +
        "sourceChanged=true คงคำแปลแล้วแจ้งเจ้าของ · manualOverride=true รักษารูปแบบ · คง angle (รวม 0) ไม่ใช้ suggestedAngle เอง · cleanIssue ให้แจ้ง/เทียบภาพ ไม่ Clean ซ้ำ";

    private const string DialogueStyle = "อ่านข้ามกรอบ เลี่ยงสำนวนนิยายแปลตรงตัว วัยรุ่นยุคนี้ใช้ภาษาพูดและศัพท์ตามเทรนด์ตาม thaiGuidance ไม่ซ้ำคำหรือผิดธีม";
    private const string TranslationScope = "- แปลเฉพาะ translate=true ที่ translateState=Pending";

    private void AppendPages(StringBuilder sb, IReadOnlyList<Guid> pageIds, string action)
    {
        const int maxInlinePages = 20;
        if (pageIds.Count > 0)
        {
            var pageIndexMap = new Dictionary<Guid, int>(document.Pages.Length);
            for (var i = 0; i < document.Pages.Length; i++)
                pageIndexMap[document.Pages[i].Id] = i + 1;

            sb.AppendLine($"- หน้าที่ต้อง{action} ({pageIds.Count} หน้า):");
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
    }

    internal string BuildAntigravityPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds, WorkflowRecipe recipe, bool isLocalPrepped = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"แปลมังงะโปรเจกต์ \"{projectName}\" ผ่าน MCP `moxzk` ตามกติกา `moxzk-translator`");
        sb.AppendLine($"- documentId: {document.DocumentId}");
        sb.AppendLine($"- ขอบเขต: {scopeLabel}");

        if (recipe.Translate == StepPolicy.Automatic && pageIds.Count > 0)
            sb.AppendLine($"- ผู้ใช้อนุมัติครบ {pageIds.Count} หน้าแล้ว ทำทุกชุดต่อเนื่องโดยไม่ถาม ใช้ pages จาก `get_project_overview` ตาม index จด pageId ที่เสร็จ/ติดขัด แก้ pendingFrameIds และ deferredPages ตามภาพ แล้วลองซ้ำเฉพาะหน้าที่ค้าง");
        if (recipe.Translate == StepPolicy.Automatic && document.Pages.Any(p => !p.Texts.IsEmpty))
            sb.AppendLine("- ทำต่อจากงานที่บันทึกไว้ เริ่มแต่ละหน้าที่ resumeAt ใน `get_project_overview` ข้ามขั้นก่อนหน้า clean/fit ทำเฉพาะงานในเครื่องและตรวจผล ไม่ดึง packet หรือแปลใหม่ translate แปลเฉพาะกรอบค้าง");
        AppendPages(sb, pageIds, "ทำ");
        sb.AppendLine(FrameGuidance);
        sb.AppendLine(TranslationScope);
        sb.AppendLine();
        sb.AppendLine("ขั้นตอน:");
        var stepNum = 1;
        sb.AppendLine($"{stepNum++}. ทำเฉพาะ pageIds ในขอบเขต ห้ามใช้ scope all/current หรือแปลทับ เรียก `get_project_overview` และ `get_story_context` (อ่าน `storyBible` ด้วย)");
        if (!isLocalPrepped)
        {
            if (recipe.Detect == StepPolicy.Automatic)
                sb.AppendLine($"   - เรียก `run_local_step` step `detect` เฉพาะหน้าที่ยังไม่มีกรอบ");
            if (recipe.Read == StepPolicy.Automatic)
                sb.AppendLine($"   - เรียก `run_local_step` step `ocr` เฉพาะหน้าที่ workCounts.readPending > 0");
        }
        sb.AppendLine($"{stepNum++}. ดึงชุดละ 1–{McpProtocol.BatchPages} หน้าด้วย `get_pages_translation_packet` (เพดาน ~{McpProtocol.BatchMaxFrames} กรอบ · หาก `batchTruncated=true` ให้ดึง `deferredPageIds` ต่อ · `compact: true` ยังเก็บ `thaiGuidance` และ `neighboringDialogue` เสมอ) ส่ง `packetStamp` กับรหัส `f1..fN` และดึงใหม่หลังแก้");
        if (recipe.Detect == StepPolicy.Automatic && recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"{stepNum++}. ตรวจ `visualReview` และภาพเต็มทุกหน้าด้วย `get_pages_visual_context` แก้ด้วย `apply_visual_review`, `update_source_text`, `preserve_artwork` หรือ `delete_region` ตามจริง ตรวจ checkDuplicate เพิ่มบทพูดตกหล่นด้วย regionId=new และ bounds พิกเซลต้นฉบับ");
        else if (recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"{stepNum++}. ตรวจกรอบว่างหรือข้อความอ่านผิดด้วย `get_visual_context` แล้วแก้ต้นฉบับด้วย `update_source_text` โดยไม่ปรับหรือลบกรอบ");
        else
            sb.AppendLine($"{stepNum++}. ดูภาพ `get_visual_context(pageId, maxWidth={McpWorkspaceBridge.DefaultFullPageVisualMaxWidth})` เฉพาะเมื่อต้องเช็กฉากหรือผู้พูด");
        sb.AppendLine($"{stepNum++}. แปลไทยพอดีกรอบ รักษามุกและจังหวะ {DialogueStyle} ส่ง apply_pages_translation พร้อม sourceStamp, packetStamp, memory (เมื่อเปิด) และ storyBible (characters, settingAndArcs, glossary ≤4,000 ตัวอักษร ไม่ทับบันทึกเจ้าของ)");
        if (recipe.Translate == StepPolicy.Review)
            sb.AppendLine($"{stepNum++}. เตรียมกรอบและอ่านให้ครบทุกหน้าก่อนส่งร่างแปล ส่งครบทุกกรอบที่รอแปลต่อหน้าในครั้งเดียว เมื่อ `pendingReview` เป็นจริงให้รอผู้ใช้ยืนยันบน Canvas");
        else
        {
            sb.AppendLine(PipelineInstructions);
            if (recipe.Clean == StepPolicy.Automatic) sb.AppendLine($"   - เรียก `run_local_step` step `clean` เฉพาะหน้าที่ไม่ได้เข้าคิวและยังค้างขั้นนี้");
            if (recipe.Fit == StepPolicy.Automatic && recipe.Clean != StepPolicy.Review)
                sb.AppendLine($"   - เรียก `run_local_step` step `fit` เฉพาะหน้าที่ไม่ได้เข้าคิวและยังค้างขั้นนี้");
            sb.AppendLine($"{stepNum++}. ตรวจ `review_rendered_pages` ทีละ 1–{McpProtocol.BatchPages} หน้า ใช้ `get_pages_visual_context` (`includeOverlay` เมื่อจำเป็น) ตรวจทุก `dialogueReviewRequired` ปัญหาที่ยืนยันแล้ว (`textCollision`, `artworkCollision`, `overflow`, `smallFont`, `awkwardLineBreak`, ความคมชัดต่ำบน `complexBackground`) แก้ด้วย `adjust_lettering` 1 รอบต่อหน้าเฉพาะกรอบรอบนี้ แล้ว review ซ้ำเฉพาะหน้าที่แก้");
            if (recipe.Translate == StepPolicy.Automatic && pageIds.Count > 0)
                sb.AppendLine($"   - ถ้ามีหน้าค้าง ให้เริ่มชุดถัดไปทันทีจากข้อ 1 เก็บ QA ไว้สรุปท้ายงาน เคารพคำสั่งหยุดและ pendingReview ตรวจ get_project_overview ให้ครบ {pageIds.Count} หน้า แยกสำเร็จ ไม่มีบทพูด ติดขัด และยังไม่ได้ทำ");
            sb.AppendLine("   - จบขอบเขตแล้วรายงานปัญหาที่เหลือ แยกยืนยันแล้ว false positive และยังไม่ตรวจ ชี้จุดแรกด้วย `focus_canvas_target`");
        }
        sb.Append($"{stepNum}. ห้ามลบหน้าหรือเขียนทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
        return sb.ToString();
    }

    private const string PipelineInstructions =
        "ตรวจ pipelineQueued และ queuedPageIds รายหน้า ห้ามสั่ง Clean/Fit ซ้ำกับคิวเบื้องหลัง " +
        "review_rendered_pages ส่งภาพเฉพาะหน้าที่พร้อม ถ้า status=pending ให้ทำหน้าอื่นต่อทันที ไม่วนรอ " +
        "หาก failed ให้บันทึกปัญหา ก่อนจบชุดดู get_project_overview ตรวจ reviewState=ready ที่ค้างในรอบนี้ด้วย review_rendered_pages เท่านั้น " +
        "ตรวจยอดกรอบค้างของชุดนี้และทำต่อเฉพาะที่ยังขาด";

    internal IReadOnlyList<string> BuildStatelessWindowPrompts(
        string scopeLabel,
        IReadOnlyList<Guid> pageIds,
        WorkflowRecipe recipe,
        int windowSize = McpProtocol.BatchPages,
        bool isLocalPrepped = false)
    {
        var windows = AssistantRunPlan.PartitionWindows(pageIds, windowSize);
        var prompts = new List<string>(windows.Count);
        for (var i = 0; i < windows.Count; i++)
            prompts.Add(BuildStatelessWindowPrompt(scopeLabel, i + 1, windows.Count, windows[i], recipe, isLocalPrepped));
        return prompts;
    }

    internal string BuildStatelessWindowPrompt(
        string scopeLabel,
        int windowIndex,
        int totalWindows,
        IReadOnlyList<Guid> windowPageIds,
        WorkflowRecipe recipe,
        bool isLocalPrepped = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"แปลมังงะโปรเจกต์ \"{projectName}\" (หน้าต่างอิสระชุดที่ {windowIndex}/{totalWindows}) ผ่าน MCP `moxzk` ตามกติกา `moxzk-translator`");
        sb.AppendLine($"- documentId: {document.DocumentId}");
        sb.AppendLine($"- ขอบเขตทั้งหมด: {scopeLabel} · ชุดนี้รับผิดชอบเฉพาะ {windowPageIds.Count} หน้าด้านล่าง (ห้ามแปลข้ามชุด ใช้ได้เฉพาะ review_rendered_pages สำหรับหน้าพร้อมตรวจจากชุดก่อนในรอบนี้)");
        AppendPages(sb, windowPageIds, "ทำในชุดนี้");
        sb.AppendLine(FrameGuidance);
        sb.AppendLine(TranslationScope);
        sb.AppendLine();
        sb.AppendLine("ขั้นตอน (บริบทหน้าต่างใหม่ — ไม่สะสมภาพข้ามชุด):");
        var stepNum = 1;
        sb.AppendLine($"{stepNum++}. เรียก `get_project_overview` และ `get_story_context` เพื่ออ่าน `notes`, `glossary` ของเจ้าของเรื่อง และ `storyBible` ล่าสุด (เจ้าของเรื่องมีสิทธิ์เหนือกว่าเสมอ)");
        sb.AppendLine("เริ่มตาม resumeAt รายหน้า ข้ามขั้นก่อนหน้าเสมอ clean/fit ทำเฉพาะ run_local_step ที่เหลือตามลำดับ ไม่ดึง packet ไม่แก้ OCR ไม่แปลซ้ำ ส่วน translate แปลเฉพาะกรอบค้าง");
        if (!isLocalPrepped)
        {
            if (recipe.Detect == StepPolicy.Automatic)
                sb.AppendLine("   - เรียก `run_local_step` step `detect` เฉพาะหน้าที่ยังไม่มีกรอบในชุดนี้");
            if (recipe.Read == StepPolicy.Automatic)
                sb.AppendLine("   - เรียก `run_local_step` step `ocr` เฉพาะหน้าที่ workCounts.readPending > 0 ในชุดนี้");
        }
        sb.AppendLine($"{stepNum++}. เรียก `get_pages_translation_packet` ด้วย `pageIds` เฉพาะหน้าที่รอแปลของชุดนี้ (เพดาน ~{McpProtocol.BatchMaxFrames} กรอบ · หาก `batchTruncated=true` ให้ดึง `deferredPageIds` ต่อ) ระบบจะแนบ `thaiGuidance`, `storyBible` และ `neighboringDialogue` (2 หน้าก่อนหน้า) เสมอแม้ส่ง `compact: true`");
        if (recipe.Detect == StepPolicy.Automatic && recipe.Read == StepPolicy.Automatic)
            sb.AppendLine($"{stepNum++}. ตรวจ `visualReview` ด้วย `get_pages_visual_context` / `get_visual_context` และดูภาพเต็มทุกหน้าเพื่อหาบทพูดตกหล่นหรือคอลัมน์แนวตั้งที่อาจหายไป แก้กรอบ/OCR ด้วย `apply_visual_review` (รวม `regionId=new` พร้อม bounds พิกเซลต้นฉบับสำหรับบทพูดที่เห็นชัดว่าตกหล่น, `mergeRegions`, `preserveArtwork`, `deleteRegion`) หรือ `update_source_text` ก่อนแปล");
        sb.AppendLine($"{stepNum++}. แปลไทยเฉพาะกรอบที่รอแปลในชุด {DialogueStyle} แล้วส่ง `apply_pages_translation` พร้อม `sourceStamp`, `packetStamp`, `memory` และ **`storyBible`** ที่อัปเดตตัวละครและน้ำเสียง (`characters`), ฉากและโครงเรื่องย่อ (`settingAndArcs`), และศัพท์ใหม่ (`glossary`) รวม ≤4,000 ตัวอักษร เพื่อให้หน้าต่างชุดถัดไปรับบริบทต่อได้ครบถ้วน");
        if (recipe.Translate == StepPolicy.Review)
            sb.AppendLine($"{stepNum++}. เมื่อ `pendingReview=true` ให้หยุดรอผู้ใช้ตรวจบน Canvas");
        else
            sb.AppendLine($"{stepNum++}. {PipelineInstructions} ส่งต่อหน้าที่ pending ให้ชุดถัดไปโดยไม่รอ");
        sb.Append($"{stepNum}. ห้ามทำเกินขอบเขตชุดนี้ ห้ามลบหน้า หรือเขียนทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
        return sb.ToString();
    }

    internal string BuildPolishPrompt(string scopeLabel, IReadOnlyList<Guid> pageIds)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ตรวจและจัดหน้ามังงะงานเดิมในโปรเจกต์ \"{projectName}\" ผ่าน MCP `moxzk`");
        sb.AppendLine($"- documentId: {document.DocumentId}");
        sb.AppendLine($"- ขอบเขต: {scopeLabel} (เฉพาะหน้าที่แปลวางข้อความไว้แล้ว)");

        AppendPages(sb, pageIds, "ตรวจ");
        sb.AppendLine(FrameGuidance);
        sb.AppendLine(DialogueStyle);
        sb.AppendLine("1. อ่าน get_project_overview และ get_story_context แล้วใช้ get_pages_translation_packet ตามลำดับจนครบทุกหน้าในขอบเขต รวม deferredPageIds แม้ไม่มีงาน Pending อ่าน existingTranslation ทุกกรอบรวม additionalLettering เทียบต้นฉบับและบทข้างเคียง แม้ translate=false หรือไม่มีปัญหาจัดหน้า");
        sb.AppendLine("เกลาประโยคที่แข็ง ติดสำนวนนิยายแปลตรงตัว (เช่น สรรพนาม ฉัน/นาย/เธอ ที่เกร็ง คำเชื่อมภาษาเขียน หรือหางเสียง สินะ/ซะแล้วสิ/ล่ะ) หรือผิดเสียงตัวละคร ให้เป็นภาษาพูดที่ลื่นและทันสมัยตามยุคของเรื่อง คงประโยคที่เข้าปากดีอยู่แล้ว ชื่อ ศัพท์เฉพาะ ความหมาย ระดับความสุภาพและคำสั่งเจ้าของ ข้ามและรายงาน sourceChanged=true หรือกรอบที่ตีความไม่มั่นใจ ห้ามแปลช่องว่าง แก้ต้นฉบับ เปลี่ยนบริบท ใช้ replaceExisting หรือเรียก run_local_step, apply_visual_review, apply_page_translation, apply_pages_translation, update_story_context");
        sb.AppendLine($"2. เรียก `review_rendered_pages` ทีละ 1–{McpProtocol.BatchPages} หน้า และใช้ `get_pages_visual_context` (`includeOverlay: true` เมื่อจำเป็น) เพื่อตรวจจุดที่ชน ล้น ตัวอักษรเล็ก ตัดบรรทัดไม่สวย ความคมชัดต่ำบน `complexBackground` หรือจัดวางไม่สมดุล");
        sb.AppendLine("3. รวมคำที่เกลาและจุดจัดหน้าที่พบจริงใน adjust_lettering ครั้งเดียวต่อหน้า เฉพาะกรอบที่ต้องแก้ (สูงสุด 32 กรอบ รายงานส่วนเกิน) ใช้ work.textId ส่ง expectedText ตรงกับ existingTranslation และ text ที่เกลาแล้ว คง angle และรูปแบบ manualOverride ไม่ขยับหรือเปลี่ยนขนาดเองเมื่อแก้แค่คำ");
        sb.AppendLine("4. เรียก `review_rendered_pages` ซ้ำเฉพาะหน้าที่แก้เพื่อยืนยันผลลัพธ์");
        sb.AppendLine("5. สรุปหน้าที่อ่านแล้ว จำนวนกรอบที่แก้สำเร็จ ตัวอย่างก่อนและหลัง จุดที่ข้ามหรือยังไม่ได้ตรวจ แยกปัญหาภาพที่ยืนยันแล้วออกจาก false positive แล้วชี้จุดแรกที่ยังเหลือด้วย `focus_canvas_target`");
        sb.Append("6. ห้ามลบหน้าหรือเขียนทับไฟล์ `.mzk` / `.moxzk` โดยตรง");
        return sb.ToString();
    }
}
