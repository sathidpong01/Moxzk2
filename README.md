# Moxzk — Avalonia

Windows desktop development branch for Moxzk, a personal comic translation and lettering editor. This branch uses C#/.NET and Avalonia. The current Python application's UI is the starting reference.

For the current whole-app status, remaining gaps, deferred work and recommended next priorities, read [the revised development plan](docs/APP_FLOW.md) (10 November 2026). Dated verification notes record what each checkpoint actually checked.

This is a fresh application. It saves editable `.moxzk` projects containing page artwork and text. Old `.mxpr` files and Python settings do not need importing or migration.

The first working editor flow imports PNG/JPEG/WebP/BMP pages, shows thumbnails, switches pages, zooms at the pointer and pans with Space+drag. Place text, edit source/page text, move or resize its frame, and change font, size, black/white color, alignment, bold and line spacing. Canvas, inspector and floating toolbar share document history with Undo/Redo. Text and viewport survive page switches.

Editing, reviewed current-page detection, selected-region/chosen-page OCR and reviewed single/multi-region Clean run locally in C# with document data independent of Avalonia controls. Selected source text and explicitly chosen pages' untranslated frames can be translated through direct Ollama Cloud requests from C#; there is no Python bridge or localhost server. Batch detection and automatic processing chains remain unavailable.

Source regions have their own image coordinates, separate from lettering. Draw a crop without adding placeholder text, read/review its English/Latin source or enter it manually, then translate to create linked lettering. Moving or resizing either frame leaves the other intact.

Project save/reopen and source-resolution PNG/ordered ZIP export are implemented. The document header shows unsaved changes; New, Open and Close offer Save / Discard / Cancel. A failed write keeps the existing file and unsaved work. Image import accepts files up to 64 MB and decoded pages up to 32 million pixels.

**ภาษาไทย:** นำเข้าภาพ อ่าน OCR English/Latin จากกรอบที่เลือก ตรวจแก้และยืนยันต้นฉบับ สั่งแปลผ่าน Ollama Cloud ระบาย mask เพื่อ Clean แบบดูตัวอย่างก่อนใช้ผล แก้ข้อความ บันทึก/เปิด `.moxzk` และส่งออก PNG/ZIP ได้แล้ว มีคิวเลือกหลายหน้าเพื่อแปลกรอบที่มีต้นฉบับแต่ยังไม่มีคำแปล พร้อมหยุด รายงาน และลองงานที่เหลือ เจ้าของรายงานว่าแปลสองหน้าจริง เปลี่ยนหน้าระหว่างแปล และ export ได้แล้ว กรอบคำแปลที่สร้างใหม่จะย่ออักษรให้พอดีพื้นที่เดิม มีปุ่มย่ออักษรสำหรับงานเดิม และตรวจข้อความล้นก่อนส่งออก ตรวจจับกรอบหน้านี้ได้โดยตรวจผลก่อนเพิ่ม แต่ยังไม่มีการสั่ง OCR/แปล/Clean ต่อเนื่องอัตโนมัติ

เพิ่มคิว OCR หลายกรอบแล้ว: กด ▶ เลือก **อ่าน OCR กรอบที่ต้นฉบับว่าง** เลือกหน้า แล้วเริ่มอ่านในเครื่อง ตรวจแก้ผลและยืนยันทีละกรอบหรือใช้ผลที่พร้อมทั้งหมดได้ ปิดหน้าตรวจแล้วเปิดรายงานกลับมาต่อได้โดยฉบับแก้ยังอยู่ อ่านได้สูงสุด 256 กรอบต่อคิว รองรับ English/Latin ใช้กรอบที่ลากเองหรือยืนยันจากการตรวจจับหน้านี้ได้ การแปลยังเป็นคำสั่งแยกหลังยืนยัน OCR

## Detect source regions on the current page

1. Select a page and click the first processing icon, **ตรวจจับกรอบต้นฉบับหน้านี้**. First use offers an explicit **ดาวน์โหลดโมเดล 11 MB และตรวจจับ**, or **ติดตั้งโมเดลจากไฟล์** using the supported [publisher model](https://huggingface.co/ogkalu/comic-text-and-bubble-detector/blob/16e8a622f91fabc6b5b65c96d32d1183f8843546/detector-v4-s_int8.onnx). Size and SHA-256 must match the pinned version. Models are cached outside projects; page artwork never leaves the computer.
2. Detection reads original artwork locally. Navigate and edit while it runs; the toolbar Stop cancels without changing content. This checkpoint supports page aspect ratios up to **3.5:1**, at most 32 million pixels, and **256** new candidates. Long strips need manual regions or prior image splitting.
3. Review the numbered boxes. Blue boxes are included, gray boxes excluded, and gold boxes are existing source regions. Substantial overlaps with existing regions are excluded automatically. Use checkboxes or click a box to change inclusion. Mouse wheel or +/- zooms the preview; right/middle drag or arrow keys pans, and Ctrl+0 fits the page while the image has focus.
4. The initial list sorts by top edge then left edge; it does not infer story reading order. Select a row and use the up/down icons to arrange the desired OCR/translation order. Existing source-region order stays unchanged; new regions append in this chosen order.
5. Choose **เพิ่มกรอบที่เลือก**. All included crops are added to their original page as one Undo edit, without source/output placeholders. Cancel/Escape adds nothing. Existing source, lettering and Clean patches remain intact. Region geometry changes, page removal (even followed by Undo) or project replacement invalidate pending results.
6. Run selected/batch OCR separately, review/accept its source, then translate as before. Detection does not accept OCR, translate or create Clean masks. Accepted regions save/reopen in the existing `.moxzk` format; detection overlays never export. See [scope](docs/DETECTION.md) and [checks](docs/verification/detection.md).

## Clean a selected area

1. Select a gold source region or its linked lettering, then click the Clean icon. A separate editor shows the current artwork in that crop with 96 px of context on each side. The area including context must fit within 1024 × 1024 source pixels; split larger jobs into smaller regions.
2. Click the text-in-corners icon **เตรียม mask ข้อความ / Suggest text mask**, or paint the parts to remove yourself. The helper uses the already bundled text detector on the current composed crop, then adds proposed line areas only inside the selected source frame. It keeps existing manual strokes and needs no new model download or cloud request. Inspect the red areas before creating a preview: the proposal can include artwork or miss text. Adjust brush diameter in image pixels; right-drag or the eraser toggle removes mask, and the trash icon clears it. The mask stays temporary. Keyboard on the left image: arrows move the brush, Shift+arrows move 10 px, Space paints, Delete erases.
3. Choose **สร้างตัวอย่าง**. First use offers **ดาวน์โหลดโมเดล 206 MB และสร้างตัวอย่าง** from the model publisher; progress and Stop are available. If the download host is unavailable, use **ติดตั้งโมเดลจากไฟล์…** with the supported [publisher's LaMa ONNX model](https://huggingface.co/ogkalu/lama-manga-onnx-dynamic). Both paths check the exact supported SHA-256 and cache the model separately from projects. No page images or masks are uploaded; inference uses the CPU in C#.
4. Compare the right image with the original using **ดูภาพก่อน Clean**. Editing mask invalidates the preview and requires regeneration. Stop retains mask for retry. Cancel/Escape discards the temporary session.
5. Choose **ใช้ผล Clean** to add one undoable raster patch. Original artwork/source dialogue and lettering remain independent. Only painted pixels change; OCR continues reading original artwork. New Clean previews include previously accepted patches. Save/reopen and PNG/ZIP export include accepted patches, with lettering above them.

Projects allow at most 128 patches per page. Mask assistance is an explicit action for one selected region; it does not fill on opening, generate or accept Clean automatically. Stop/error/no new detected pixels retains the draft and any compatible prior preview. Editing the mask while preparation runs cancels the old result. Adding new pixels invalidates the old preview. Clean remains preview-first; output quality on complex texture requires inspection. The separate multi-region queue below reuses these tools. Unbounded whole-page inpainting and GPU selection remain unavailable. See [manual Clean checks](docs/verification/manual-clean.md) and [mask-assistance checks](docs/verification/clean-mask-assist.md).

**ช่วยเตรียม mask:** เลือกกรอบ → เปิด Clean → กดไอคอนเตรียม mask ข้อความ → ตรวจพื้นที่สีแดง ระบายเพิ่มหรือลบส่วนเกิน → สร้างตัวอย่าง → เปรียบเทียบ → ใช้ผล Clean ตัวช่วยเก็บส่วนที่ระบายเองไว้ และยังต้องยืนยันผลก่อนภาพในโปรเจกต์จะเปลี่ยน

## Clean multiple regions in one queue

1. Click ▶ in the processing toolbar, choose **เตรียม mask และ Clean หลายกรอบ**, select pages and start preparation. Existing source regions are required; this does not run detection/OCR/translation. The dialog shows counts, a **32-region** first-in-order limit and **64 MiB** retained-draft limit before Start. Choose fewer pages for larger jobs. A single page with more than 32 regions still needs the existing single-region Clean tool for its remaining regions; this checkpoint has no automatic continuation offset.
2. The Clean editor opens with a left result list. Click a row's text to inspect its mask/preview; its checkbox includes/excludes that region for generation/acceptance. Paint/erase/clear or use mask assistance as before. Switching rows and **กลับไปแก้งาน** retain independent drafts. The report icon reopens the latest queue. Preparation failures remain visible; **เตรียมงานที่เหลือ** retries failed/unread compatible regions. Empty masks can be painted manually or excluded.
3. Choose **สร้างตัวอย่างที่เลือกทั้งคิว** after inspecting masks. First use explicitly offers the 206 MB LaMa download. Work runs sequentially; navigation, page insertion/reordering and Stop remain available. Completed previews/drafts survive Stop. Generating again handles included nonempty masks without a ready preview. Single-region Generate remains available inside review. Editing one mask invalidates only that preview.
4. Inspect each preview with Before/After and uncheck unwanted results. Previews depict one region against the captured page baseline; selected patches compose together when accepted. Included masks must not overlap: erase shared pixels or exclude a duplicate region before generation/acceptance.
5. Choose **ใช้ผลที่เลือกและจบคิว** to apply the selected **ready** previews together as **one Undo step**. Unready/failed/excluded items are not applied, and that run ends. Undo/Redo restores/removes the whole accepted set without inference. Page/source/lettering order and original artwork stay intact; accepted patches persist/export. Closing review alone accepts nothing.

All results target captured document/page/artwork/patch/region geometry. Removing a target or changing relevant inputs invalidates unfinished work even across Undo; newly imported regions/pages do not join a running queue. New/Open/Close clears session drafts, and starting a new Clean queue replaces old drafts with notice in the run dialog. An exhausted draft budget reports the item without discarding existing drafts. See [scope](docs/BATCH_CLEAN.md) and [verification](docs/verification/batch-clean.md).

**Clean หลายกรอบ:** กด ▶ → เลือกเตรียม mask และ Clean หลายกรอบ → เลือกหน้า → ตรวจแก้ mask แต่ละกรอบและติ๊กเฉพาะที่ต้องการ → สร้างตัวอย่างที่เลือกทั้งคิว → ตรวจผล → ใช้ผลที่เลือกและจบคิว Undo จะย้อนทั้งชุดที่ยืนยันพร้อมกัน ปิดหน้าตรวจแล้วเปิดรายงานกลับมาต่อได้โดยร่างยังอยู่

## Read a selected source region

1. Draw/select a gold source frame with **R**. Click the OCR icon in the top toolbar. Linked lettering can also be selected to read its associated source crop; standalone lettering needs a source region first.
2. OCR reads the original artwork inside that crop locally. The bundled PP-OCRv5 recognizer supports **English/Latin** for this checkpoint; Japanese, Chinese, Korean and Thai OCR are not implemented. It needs no API key, image upload, Python or model download at app startup.
3. Compare the crop with the current accepted source, edit recognition mistakes, then choose **ใช้เป็นต้นฉบับ**. Cancel or **Esc** discards the suggestion. Reading alone changes no document content. Accepting changes only source in one Undo step; it neither erases existing output nor translates automatically.
4. Click Translate to create/update linked lettering, then edit and export normally. Draw the crop close to dialogue: balloon borders and artwork can produce stray characters, so check each result.

Use the stop icon to cancel OCR. Navigation remains available during reading; review identifies the originating page/crop. Source/crop changes, removed regions and replaced documents invalidate old results. A save made before acceptance keeps its captured content, and a later accepted source remains unsaved. The two-minute deadline and failures retain existing work. The model files in `models/v5` must stay beside the built app; the locked dependency copies them during build. See [OCR verification and limits](docs/verification/selected-ocr.md).

## Read existing source regions across pages

1. Draw or detect/confirm gold source regions first. Click the processing toolbar's play icon, choose **อ่าน OCR กรอบที่ต้นฉบับว่าง**, then choose current/all/individual pages. The dialog shows eligible counts before Start. This uses the same local **English/Latin** models as selected OCR, with no key or upload.
2. Start reads existing regions whose accepted source is blank, sequentially in captured project/region order. Each run holds at most **256** results with bounded crop previews. Larger selections read their first 256 eligible regions; after accepting those, start another run for remaining blank source. Existing source, lettering and Clean patches stay intact.
3. Continue navigating/editing during reading. Stop keeps completed suggestions; failed or unread items can be explicitly retried. Inserted/reordered pages never redirect results or add work to that run. Removed regions/pages and changed source/crop geometry invalidate their items, including across Undo.
4. Review opens after reading. Select each result, compare its crop, edit recognition mistakes and choose **ใช้เป็นต้นฉบับ** for one result or **ใช้ผลที่พร้อมทั้งหมด** for all currently valid, nonempty suggestions. Inspect results before accepting all. Each acceptance changes only source in its own Undo step; nothing translates automatically.
5. **กลับไปแก้งาน** or Escape retains review drafts. The report icon reopens the latest batch operation; retry reads only compatible failed/unread items. Starting a new OCR run replaces the old run's unaccepted drafts, as indicated before Start. New/Open/Close clears this temporary session. Only accepted source enters saves; suggestions and preview images never enter `.moxzk` or exports.
6. After accepting source, reopen play, choose the translation operation and select pages to translate their blank output. OCR and translation are separate explicit actions.

See [batch OCR scope](docs/BATCH_OCR.md) and [verification](docs/verification/batch-ocr.md). OCR needs existing accepted regions, drawn manually or confirmed from current-page detection. Clean remains a separate explicit reviewed operation.

## Typography across frames

To format a chosen group on the current page, use the Select tool (**V**) and **Ctrl+click** lettering frames to add/remove them. **Ctrl+A** selects all lettering when the canvas or Layers list has focus. In Layers, **Ctrl+click** selects individual text rows and **Shift+click** selects a range; open Properties to format the selected group. Source crops remain a single selection. A plain canvas click returns to editing one frame; Escape clears the selection.

You can also **hold the left mouse button on empty canvas space and drag a rectangle** across lettering. Blue preview borders identify frames touched by the rectangle, including partial overlaps; release selects them. Drag in either direction, or hold **Ctrl while starting the drag** to add to the existing selection. Escape during the drag cancels and keeps the previous selection. Hand/Space panning and drawing source crops keep their existing tools. The rectangle is an editor aid and does not change the project or appear in export.

To **move the selected group**, drag from inside any selected lettering frame. Positions preview together; release applies the move as one Undo/Redo step. The group stops together at the page edge, preserving spacing. **Escape during a group drag cancels**; changing page/tool or losing pointer capture also discards the preview. A click without dragging returns to one frame. With the canvas focused in Select mode, **arrow keys move selected lettering by 1 source pixel; Shift+arrow moves 10 pixels**. Text fields and lists keep their own keys. Source crops stay in place. See [movement checks](docs/verification/lettering-movement.md).

The inspector and floating toolbar apply only the typography field you change to every selected frame: font, size, B/I/U, alignment, color, outline width/color or line spacing. Different values appear as **— / Mixed**, with an indeterminate style button and an empty font query. Outline/spacing sliders and numeric inputs synchronize after editing. Closing a live popover retains its changes; one Undo restores the whole group's original individual values and Redo reapplies them. Selection itself does not dirty the project. Text/source editing, numeric geometry/resizing and selected-region processing require a single frame. The existing page/project style-copy action also requires one template frame. See [multiple-selection checks](docs/verification/multi-typography.md).

**Fit selected lettering:** select a group and press the existing **T-in-corners** icon in Properties or the floating toolbar. Each frame gets its own reduced font size using the existing Thai/Latin glyph measurement; an already fitting frame keeps its size. The minimum remains 12 source pixels, or a user's already smaller size. Frames that cannot fit retain their original size and are counted in the status; their red overflow warning and export protection remain. All successful reductions apply together as one Undo/Redo step. Calculation runs in the background; **Stop**, changing selection/page/project or editing the document cancels the unapplied result. Source crops, geometry, styles and wording stay intact. See [selected-group Fit checks](docs/verification/group-fit.md).

**Delete selected lettering:** select one or multiple lettering frames, then use the trash icon in Properties/the floating toolbar, or **Delete** while the canvas or Layers list has focus. Only selected lettering is removed; linked gold source regions keep their accepted OCR and become available for translation again. Clean patches, unselected lettering and other pages stay intact. One Undo restores the complete set, original stacking/links and selection; Redo removes that same set. A standalone lettering object's own source is removed with it. Delete inside a text/font input keeps its normal editing behavior. Source-region selection stays separate: deleting a gold region retains its lettering and accepted source as standalone text. See [deletion checks](docs/verification/group-deletion.md).

**Arrange selected lettering:** in Layers, select one or multiple lettering rows and use the existing up/down or double-chevron buttons. Forward/backward moves each selected run across one neighboring unselected layer; front/back moves the selected set to that end. The selected frames keep their relative stacking, and unselected frames keep theirs, including when the selection has gaps. List rows follow the actual front-to-back result and retain the full selection. Layers-only **Alt+↑/↓** and **Alt+Shift+↑/↓** perform the same operations. One Undo/Redo restores/reapplies the whole order change. Source regions keep their separate reading order; wording, positions, typography and Clean patches stay intact. See [group arrangement checks](docs/verification/group-layers.md).

**ตัวเอียงและขีดเส้นใต้:** เลือกกรอบคำแปลแล้วกด I หรือ U ในแถบคุณสมบัติหรือแถบลอย ใช้กับข้อความทั้งกรอบ ปุ่มทั้งสองแถบแสดงสถานะเดียวกัน และ Undo/Redo ได้ รูปแบบนี้บันทึกในโปรเจกต์และส่งออก PNG/ZIP ด้วย

**ใช้รูปแบบหลายกรอบ:** เลือกกรอบคำแปลที่มีรูปแบบตามต้องการ → กดไอคอนรูปชั้นข้าง **ข้อความและภาษา** → เลือกทุกข้อความในหน้านี้หรือทั้งโปรเจกต์ ใช้ฟอนต์ ขนาด สี ตัวหนา ตัวเอียง ขีดเส้นใต้ การจัดแนว และระยะบรรทัดเดียวกัน Undo ครั้งเดียวจะย้อนทั้งชุด ข้อความ ต้นฉบับ ตำแหน่ง และขนาดกรอบยังอยู่เดิม ควรตรวจกรอบสีแดงหลังใช้รูปแบบ เพราะฟอนต์ที่ใหญ่ขึ้นอาจทำให้ข้อความล้นได้

## Story context and glossary

**Owner acceptance, 8 November:** the corrected automatic context and complete translation flow were tested successfully in the actual app. Clean mask speed remains an open issue, deferred at the owner's request; see [known issues](docs/KNOWN_ISSUES.md).

Open the speech-bubbles icon on the right inspector. **บริบทสะสมอัตโนมัติ** is the project’s on/off switch (initially on). When on, page translation returns a short story summary and name/term spellings in the same request as the translations; compatible memory from preceding pages feeds the next page. No separate analysis/review step is required. When off, translation neither reads nor adds automatic memory; retained records are not deleted. The page’s own dialogue and your manually entered context still apply. Changing the switch while translating stops unfinished work; start a new queue with the chosen mode. The switch is undoable and saved with the project.

Automatic context appears by originating page in this same pane and follows the current page or nearest preceding record. It is used automatically: there is no confirmation button. The application retains a bounded window of earlier page notes and original dialogue, rather than relying on the latest model summary alone. Missing/invalid model summaries use clearly labeled original-source context. The trash icon removes only the selected automatic record, also undoable. Records whose source, preceding page order or owner guidance changed remain inspectable but are excluded from new requests. Re-enabling memory can reuse compatible retained records. Owner notes copied by an earlier build remain intact; AI never rewrites them.

Enter character relationships, preferred pronouns and tone under **บริบทเรื่อง**, and names/terms under **คลังคำศัพท์**, for example `Robin → โรบิน`. Each owner field supports 8,000 characters. Owner guidance takes priority in the prompt; spelling adherence is guidance to the model, not post-translation string replacement. Corrections may need review with the actual model.

Manual edits share project Undo/Redo and need **Ctrl+S** to persist, including before importing images. New clears project context; Open restores the loaded project’s own data. A run captures owner guidance/model/language at Start, while accepted automatic memory advances per page; owner edits during work remain intact and affect new runs. Context is sent to Ollama Cloud only with explicit translation requests, and never appears in image export. See [scope](docs/STORY_CONTEXT.md) and [page/context verification](docs/verification/page-translation-context.md).

## Translate selected text

1. Open the translation-settings gear beside the model selector. Enter an [Ollama Cloud API key](https://ollama.com/settings/keys), load the model list using the refresh icon, choose a model/output language and save. Thai is the initial output language. Model availability and inference quota depend on the account; listing a model is not an inference test.
2. Draw/select a source region (**R**, then drag), or add/select a standalone text object. Enter its source dialogue in the inspector and click the translation icon in the top toolbar. A region's first successful translation creates linked lettering; later translations update that output while preserving its layout/style. The command applies to the one captured selection, including when output is nonempty.
3. Edit the result normally. Only the selected frame is writable. This correction action reads applicable context but does not replace the page summary with a one-frame summary. Undo/Redo restores the previous/resulting text without another request, and cancels active translation before restoring history. Source edits do not automatically launch translation.

The page’s accepted dialogue for reference, selected source, translation instructions and applicable owner/automatic context are sent to `https://ollama.com/api/chat`; page images are not uploaded. Requests do not retry automatically. Use the stop icon to cancel; empty, failed, truncated, cancelled or stale replies retain existing work. A reply targets its original document/page/object and source-to-lettering link. Changes to its source/output or removal of that link prevent replacement, while navigation and unrelated geometry/style edits remain usable. A reply arriving during a lettering/region gesture waits for release and becomes a separate history edit.

API keys are stored in the current user's Windows Credential Manager, under `Moxzk.Avalonia.OllamaCloud`, and are not shown again in the settings field. Leave that field blank to keep the key; the trash icon explicitly forgets it. Model/output-language preferences are saved in `%LOCALAPPDATA%/Moxzk/Avalonia/translation.json`. Neither preferences nor credentials are embedded in `.moxzk`. This does not import Python settings. The toolbar model selector switches among names loaded during the current session; refresh the list in settings when needed.

The integration is covered with controlled HTTP responses and real Windows credential-storage checks. On 5 November 2026 the owner reported entering a real API key and receiving a translation. This confirms the live success path; translation quality across representative pages and real quota/error handling remain unverified. See [selected translation verification](docs/verification/selected-translation.md).

## Translate untranslated frames across pages

1. Draw regions and enter or review/accept source first. Configure the model/key through the gear. This operation does not run detection, OCR or Clean.
2. Click the play icon on the processing toolbar and choose **แปลเป็นชุดต่อหน้า**. Select current/all/individual pages; counts, model/language and memory mode appear before **เริ่มแปล**.
3. One ordinary page is one AI request containing its accepted dialogue. Frames with nonblank output are reference-only and retain manual translations. Frames with blank output are writable; linked source appears once. Results map by stable IDs rather than returned order or filenames.
4. Requests proceed page by page. Completed translations and automatic memory publish together as **one Undo step per page**. Navigation and independent geometry/typography edits remain usable. The report shows page/chunk progress. New pages do not silently join a captured queue.
5. Stop retains completed pages and rejects late output. Service/response failure stops further requests; explicit retry resumes compatible unfinished work without repeating completed pages/chunks. Invalid source/output/context dependencies or a changed preceding page order stop the affected suffix; start a new queue for the remaining work instead of applying stale results.
6. Large pages split automatically at the application’s 64-frame/20,000-character request bounds, with available neighboring reference and staged memory. The complete page still publishes atomically. Oversized individual fields or more than 200,000 output characters per page fail clearly without truncating work. No automatic cloud retry or JSON-repair call is made.
7. Undo/Redo cancels active translation and restores exact saved page/context values without AI requests. New/Open/Close cancel old runs. Save captures completed page/context content; later results remain dirty. Temporary queues/chunk staging are not persisted.

New lettering retains existing fitting/overflow protection, and existing manual typography is preserved. A complete valid translation set can still apply if optional automatic memory is invalid; the report explains that original-source context was used instead. Missing/duplicate/extra translation IDs or a malformed translation array reject the page. See [page translation](docs/PAGE_TRANSLATION.md) and [carryover/live verification](docs/verification/story-carryover-fix.md). Actual gemma4:31b checks completed all 34 transcribed dialogue frames from the supplied seven pages without context confirmation. This checks the request/response flow, not guaranteed story interpretation or visual speaker recognition: only accepted text is sent, not page images.

## Fit lettering to its frame

The **outlined T** icon next to text color now opens live outline controls. Set outer width in source-image pixels (**0 turns it off**; values above 20 are supported) and choose black or white. It applies to the whole lettering object, including its underline. Escape/outside close keeps live edits; Undo/Redo restores them. The existing current-page/project typography action copies outline width and color too. The outline grows outside the lettering frame, clipped only at page edges. Changing it does not move, wrap or shrink the text. Fit/export overflow checks apply to the text fill; outline alone does not block export. See [outline verification](docs/verification/text-outline.md).

Thick outlines use a solid expanded silhouette, avoiding white gaps around small dots and Thai marks such as the owner-reported MN Kha Ki example. Existing saved outline settings use the corrected renderer when reopened; no text recreation or project-format change is needed.

Font family is an editable search field: type part of a name, delete/retype as needed, then use the mouse or ↑/↓ and Enter to choose a result. Search text is temporary; an unmatched query does not change the saved font. Font size has visible up/down buttons, arrow-key adjustment and mouse-wheel adjustment while its editor has focus. Hovering over an unfocused size field retains normal scrolling. See [font controls verification](docs/verification/font-controls.md).

Outline width and line spacing use the same flat up/down buttons as font size. Each popover also has a horizontal slider, synchronized both ways with its number and the live page preview. The outline slider starts at 0–100 px and expands for larger typed values, keeping its range steady while open. Line spacing uses the existing 50–300% range. Closing or Escape retains edits; Undo/Redo restores both the value and slider position. These controls edit existing saved typography fields.

- When translation creates new linked lettering, it measures the actual shaped/wrapped output and reduces the initial font if needed. This applies to both selected translation and the page queue. Source-region coordinates, original artwork and Clean patches are unchanged. It does not detect balloon boundaries or expand the frame into surrounding artwork.
- For existing projects, select the lettering or its linked source region and click the **T inside corners** icon beside Geometry/Delete. The same command is in the floating lettering toolbar. It shrinks the current font only, keeping content, frame, font family, alignment, bold and spacing. One Undo restores the previous size. Opening a project and retranslating existing lettering do not silently resize user typography.
- Automatic fitting does not reduce below 12 source-image pixels. A manually chosen smaller font is retained as its own lower bound. If the frame cannot fit at that size, enlarge the lettering frame or adjust typography. The complete translation is retained; selected status/queue reports flag unresolved overflow.
- Text drawing accounts for actual glyph ink overhang so Thai marks/bold edges do not get clipped just because their advance measurements fit. Canvas, fitting and export share this measurement/placement behavior.
- PNG/ZIP export checks its current-page/all-pages scope before opening the picker. On overflow it selects the first offending page/text and reports how to fix it. The export service also rejects overflow and preserves any existing destination file. Project saving still accepts unfinished layout. Previously exported PNGs must be exported again from the editable project after correction.
- Overflowing lettering keeps a red outline on the visible canvas even when unselected. It disappears after correction and never appears in exported artwork. Export warnings identify a **กรอบคำแปลลำดับที่ N** (lettering frame number), not a total count of problems. The owner confirmed native Fit/Undo/Redo and export rejection; Thai word breaking still needs layout-quality work.

See [lettering fitting verification](docs/verification/lettering-fit.md). Matching fonts are still needed on other machines; fitting does not guarantee aesthetic balloon layout or readability at every zoom.

## Find and replace across the project

1. Click the right inspector's magnifier or **Ctrl+F**. Enter literal text, choose **Source** or **Lettering**, and optionally enable Match case. Search is local, with no API key or cloud request. Accepted source on a linked region is counted once; standalone source is included.
2. Select a result to switch to its original page/frame and center it in the canvas. **F3 / Shift+F3** move forward/back through displayed results. Page/frame numbers follow current order, while stable identities keep duplicate filenames and page moves safe. Open Properties to edit the selected frame normally.
3. Enter replacement text. The right-arrow icon replaces **all occurrences in the selected frame**; the layers icon replaces **all project matches** in the chosen Source/Lettering field. An empty replacement deletes matches. Each command is one Undo/Redo step, including Replace all. Geometry, typography, artwork, Clean patches, source/lettering links and page order remain intact. Replacement does not retranslate or auto-fit text; existing overflow checks still apply.
4. Results refresh after document edits and reordering. The summary counts all occurrences/frames; at most the first **500 matching frames** are listed. **Replace all includes undisplayed matches.** Preparation rejects conflicting edits instead of overwriting them. New/Open clears temporary queries/results; accepted changes save/export normally. Search/replacement inputs have local text Undo and never enter the project.

Matching uses literal ordinal text, optionally case-sensitive; no regex or whole-word matching. Inputs allow up to 2,000 characters. Oversized replacements are rejected as a whole; existing project save-size limits remain. See [scope](docs/TEXT_SEARCH.md) and [verification](docs/verification/text-search.md).

## Projects and export

- **Ctrl+N** creates an empty project. **Ctrl+Shift+O** opens `.moxzk`; the folder icon does the same.
- **Ctrl+S** saves; **Ctrl+Shift+S** saves a separate copy. The first save asks for a location. Saves are manual; there is no autosave yet.
- Each `.moxzk` is a ZIP containing a versioned JSON manifest and embedded original image bytes. Text identities, source/page text, positions, frame sizes, typography and page order survive reopening. Source image files are not needed after saving the project.
- Saves use format **version 8**, adding outline width/color while retaining italic/underline flags, source regions, links, Clean patches, owner Story context, the accumulation switch and per-page automatic memory. Versions 1–7 open with their actual content intact: version 6 retains automatic context/switch values, version 5 retains owner notes, and earlier formats supply their missing context defaults. Older files without italic/underline open with both off. Obsolete prototype display numbering is ignored. Their next save writes version 8, which previous builds cannot reopen. Use Save As to retain an older-format copy when needed.
- Opening validates the whole project and image dimensions before replacing current work. Unsaved changes require Save, Discard or Cancel. Cancelling or failing a save keeps the current project open. New edits made during a save remain marked unsaved.
- The export icon opens **Current page · PNG** or **All pages · ZIP**. Output uses source pixel dimensions and the canvas text layout, without selection handles or editor controls. ZIP filenames are numbered in page order, including duplicate source filenames.
- Exporting does not save the editable project or clear its unsaved marker. A small footer cancel control stops active file operations; failed/cancelled writes retain the previous destination.

See [project format and limits](docs/PROJECT_FORMAT.md) and [save/open/export verification](docs/verification/projects-and-export.md). Projects store font names, not font files; another machine needs matching fonts for identical typography.

## Editing

- Import: image-plus icon in the left rail, add-images icon above the page list, the empty-workspace action, or **Ctrl+O**. Choose multiple page images; these actions append them to the current workspace.
- Manage pages: select the page that should follow the new images, then use the insert-page icon below the thumbnail list. The chosen page is captured before the picker opens; navigation during import does not move that insertion point. Use the up/down icons to move the selected page, or **Alt+↑/↓** while the page list has focus. The remove icon or **Delete** in the list removes a page from the project without deleting the source file. Undo/Redo restores these edits, including lettering, source regions and Clean patches. Page numbers and ZIP export follow the current list order; existing text stays attached to its page, including when filenames repeat. See [page management verification](docs/verification/page-management.md).
- Add text: **T**, then click the page. **Enter** places it in the viewport without a mouse. Type in the right inspector.
- Drag/drop pages: drag image files from Windows into the thumbnail list. The blue line marks the insertion gap; the upper/lower half of a thumbnail inserts before/after it, and blank space below the last page appends. Multiple dropped images sort by filename using numeric order (2 before 10); picker imports keep the returned selection order. Drag an existing thumbnail to move that page. Holding near the top/bottom scrolls the list. Dropping creates one Undo step, keeps existing lettering/source/Clean content with its page and never moves/deletes source files. Non-image files/folders are ignored; unreadable images are reported while valid images are retained. The insert/up/down buttons remain keyboard alternatives.
- Source regions: the framed-lines icon at the right of the editing tools, or **R**. Drag in either direction to create a gold frame; source entry receives focus. In this mode drag an existing region to move it, its bottom-right handle to resize it, or double-click/Enter to edit source. With no region selected, **Enter** creates one in the viewport. **Esc** cancels a draft and clears selection. **V** selects/moves lettering instead. The Layers tab lists both regions and text, including overlapping items; geometry inputs edit the selected frame.
- Linked content: selecting either frame shows the same source. The output field/typography become available after a successful translation creates lettering. Deleting a source region retains its lettering and transfers accepted source to it; deleting linked lettering retains the source region for another translation. Both actions undo. Source frames never appear in exported artwork.
- Select/move: **V**, then click/drag a text frame. Double-click or **Enter** edits its text. **Delete** removes the selected object when the canvas has focus.
- Resize: drag the bottom-right corner, or open the geometry icon beside the selected object's name. The Layers tab selects overlapping text; the Properties tab returns to editing.
- Formatting: font and size share one row. Color, outline, alignment, B/I/U and line-spacing controls use icons; color, outline, line spacing and geometry open live popovers. Closing or Escape retains edits; Undo reverses them. Inspector and floating-toolbar active states stay synchronized.
- Arrange lettering: open **Layers**, select one or multiple lettering rows and use the single up/down arrows to move one layer, or double chevrons to go to the front/back, retaining the selected set's internal order. Lettering rows display **frontmost first**, below the source-region rows. Gold source regions retain their order and do not enable these commands. Each move is one Undo/Redo edit and preserves text, style, geometry, links, artwork and Clean patches. While the Layers list has focus, **Alt+↑/↓** moves one layer and **Alt+Shift+↑/↓** moves to the front/back; these are separate from page-list shortcuts and do not act while typing or using the canvas. Overlap selection, save/open and PNG/ZIP use the same layer order. See [scope](docs/LETTERING_LAYERS.md) and [group verification](docs/verification/group-layers.md).
- Zoom/pan: **Ctrl+wheel**, **Space+drag**, middle drag, the hand tool (**H**), or the zoom bar. **V** returns to selection. **Ctrl+0** fits the page. A regular wheel scrolls the canvas.
- Layers show the **actual text content**, with accepted source prefixed **ต้นฉบับ ·**. Long captions stay on one line with **…**; hover to see the complete text. Blank lettering/source has an explicit fallback. Captions update when content changes, and the actual row follows its text during arrangement, retaining selection. The selected-object caption in Properties also uses text content. These are previews, with no separate names or numbering stored in the project.
- History: **Ctrl+Z**, **Ctrl+Shift+Z** or **Ctrl+Y**. Typing and dragging are grouped edits. Undo reveals the originating page. Space and Delete keep normal text-editing behavior inside the inspector.
- A red frame and an inspector message indicate text exceeding its frame height. Italic, underline and outline are implemented; text-fill overflow blocks export while exterior outlines are allowed.
- **F1** or the question-mark icon opens shortcut help. Toolbar commands use icons with bilingual tooltips and accessible names. Disabled tools explicitly say they are unavailable. Model/output language reflect the translation preferences; input language is automatic.

The workspace UI pass follows the original Python toolbar/inspector/nav code. Translation settings, selected-region OCR review and project Search and Story context are implemented; broader application settings remain open work. See the [UI coverage, closeout fixes and commit boundary](docs/verification/ui-workspace-polish.md) for the preceding UI checkpoint.

## Run

Install the .NET 10 SDK matching `global.json`, then run from this directory:

```powershell
dotnet restore Moxzk.slnx --locked-mode
dotnet build Moxzk.slnx -c Release --no-restore
dotnet run --project src/Moxzk.Desktop -c Release --no-build
```

The SDK prepared on this machine is `C:\Users\ZAYHIII\.dotnet\dotnet.exe`. If `dotnet` is absent from PATH, invoke that executable with PowerShell's `&` operator.

## Check

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release
```

The smoke executable checks project round-trips, v1→v2 preservation, source-region links/export exclusion, failed/cancelled writes, dirty snapshots, malformed archives and pixel-identical canvas/export layouts, then drives the actual editor through Avalonia Headless. It also covers real local OCR on generated English dialogue, review/accept/cancel and stale-result ownership, page switching during typing, Thai/English text, history, zoom/pan, move/resize, popovers, close protection, translation response contracts, cancellation/conflicts, settings and isolated Windows credential roundtrips. Cloud responses are controlled test data and do not consume inference quota. Pass a PNG path to save frames and generated sample project/exports:

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release -- artifacts/smoke/projects-and-export.png
```

Clean patch/history/persistence/export checks run normally. To include actual LaMa inference and Clean-window interaction, provision the pinned model at `%LOCALAPPDATA%/Moxzk/Avalonia/models/lama-manga-dynamic.onnx`, set `$env:MOXZK_CLEAN_TEST_MODEL='1'`, then run smoke. Missing models are never downloaded automatically by the tests. The optional `MOXZK_TRANSLATION_TEST_IMAGE` owner-image fixture also exercises Clean when that model flag is set. See `docs/verification/manual-clean.md` for recorded evidence and the isolated build path.

This does not measure native input latency, mixed-DPI behavior, Windows file-picker interaction, Narrator or Thai IME composition. Current checks are documented in [projects and export verification](docs/verification/projects-and-export.md); earlier [editing](docs/verification/editor-first-slice.md) and [UI](docs/verification/ui-workspace-polish.md) records describe the preceding checkpoint.

See [source-region verification](docs/verification/source-regions.md) for this checkpoint and the separate build path used while the previous executable was open.

## Working references

- [Current UI and interaction baseline](docs/UI_BASELINE.md)
- [New application flows and implementation order](docs/APP_FLOW.md)
- [Domain terms](CONTEXT.md)
- [Branch setup and cleanup record](docs/BRANCH_SETUP.md)
- [Installed skill sources](.agents/SOURCES.md)
- [Release boundary](docs/VERSIONING.md)

Python source, model downloads, generated graphs, old reports, installers and unrelated agent bundles are excluded from this branch. The original implementation remains in Git history and the original worktree; see the setup record.
