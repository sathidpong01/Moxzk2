# Moxzk

Moxzk is a Windows desktop editor for comic translation and lettering, built in C#/.NET and Avalonia. Active development and Windows preview builds use `main`.

The previous Python/PySide application is archived on [legacy/python](https://github.com/sathidpong01/Moxzk2/tree/legacy/python). Use that version to open existing `.mxpr` projects. Avalonia opens `.moxzk` projects.

## Start in the workspace

Add images, keep **ทั้งเรื่อง** for the whole chapter or choose a smaller scope, then use the labeled action in the processing bar. **ปรับขั้นตอน** configures the recipe and returns to the workspace before Start. Enable **หยุดตรวจกรอบก่อนแปล** for an explicit review on the Canvas. For corrections, use the Inspector and **เครื่องมือเพิ่มเติม**. See [App flow](docs/APP_FLOW.md) for the current command paths, state transitions and open product decisions.

The gear or Ctrl+, opens Settings for Google AI, workflow defaults, image use with Google, local models and files. Local Auto chooses the OCR model from the crop's script. To give Gemini visual context during translation, opt in to attaching the full original page. A run that needs a Google key or model offers **ตั้งค่า Google** from the workspace and waits for an explicit Start after setup. See [Settings and the current workflow](docs/APP_FLOW.md#พฤติกรรมในซอร์สปัจจุบัน).

Under **ตัวเลือกงาน → วิธีอ่านต้นฉบับ**, choose **Auto**, **ญี่ปุ่น**, **จีน**, **อังกฤษ** or **Windows OneOCR**. Auto uses the existing readers for the three main scripts and tries OneOCR for other detected scripts before the matching local model. OneOCR uses the installed Windows Snipping Tool runtime. The existing **Google · อ่านภาพ** entry is also available. App-wide defaults are under **Settings → ภาพสำหรับ Google → วิธีอ่านต้นฉบับ**.

**Optional GPU — 23 November 2026:** Settings → Local offers NVIDIA GPU acceleration for Clean and mask only. Download the separate verified support pack (~842 MiB), enable GPU and Save. No CUDA Toolkit installation is needed; compatible NVIDIA hardware/driver and available VRAM are required. The app budgets VRAM automatically, retains image resolution and uses CPU when a crop cannot fit or GPU processing fails. Unsupported machines cannot enable it. The base installer remains CPU-only. See [setup, safety and verification](docs/verification/optional-gpu.md).

Editable projects use [the Avalonia project format](docs/PROJECT_FORMAT.md). [App flow](docs/APP_FLOW.md) explains what comes back from the project file and what needs the saved computer's workflow cache.

## Feature notes and earlier walkthroughs

References below to ▶, clipboard-first reports, Latin-only OCR and the separate Detect → OCR → Translate continuation describe earlier checkpoints. Use the workspace steps above for the current entry points and the linked verification records for the original test scope.

**Workspace commands — 14 November 2026:** The processing toolbar contains Detect, OCR, Translate and Clean, the Google model/settings controls, and page-queue start/stop/retry/review. The clipboard icon is **ตรวจผลคิวล่าสุด / Review latest queue**: reopen the latest Detect/OCR/Clean review or translation report there. There is one review entry; the unused inspector Review tab and ten other inactive placeholder buttons have been removed. Brush/erase remain in the Clean editor, typography/Fit in Properties, and selected-frame retranslation uses Translate again. F1 explains these entry points and shortcuts in a scrollable Help panel. Existing processing, drafts, Undo and saved projects retain their behavior. See [verification](docs/verification/workspace-commands.md).

**Translation — 13 November 2026:** Google Gemini Developer API replaces Ollama Cloud as the only translation service. The C# client uses stateless Interactions with structured JSON, preserving page-sized requests, optional automatic context and one-page Undo; local OCR/detection/Clean stay local. See [migration scope and current model documentation](docs/GOOGLE_API_MIGRATION.md). Controlled protocol checks are separate from owner Google-key acceptance; earlier Ollama verification remains historical.

This is a fresh application. It saves editable `.moxzk` projects containing page artwork and text. Old `.mxpr` files and Python settings do not need importing or migration.

The first working editor flow imports PNG/JPEG/WebP/BMP pages, shows thumbnails, switches pages, zooms at the pointer and pans with Space+drag. Place text, edit source/page text, move or resize its frame, and change font, size, black/white color, alignment, bold and line spacing. Canvas, inspector and floating toolbar share document history with Undo/Redo. Text and viewport survive page switches.

Editing, detection, local OCR and Clean run in C# with document data independent of Avalonia controls. Google reads original crops and translates accepted source through direct API requests; there is no Python bridge or localhost server. The configurable workflow adds optional review boundaries and automatic continuation.

Source regions have their own image coordinates, separate from lettering. Draw a crop, read and review its source or enter it manually, then translate to create linked lettering. Moving or resizing either frame leaves the other intact.

**Thai lettering:** on Windows 10 1903+ the shared renderer uses the system ICU Thai dictionary and actual font measurements to wrap at word opportunities. Canvas, Fit/overflow and PNG/ZIP use the same policy. Manual newlines remain, and automatic wraps do not alter the stored/edited text or project history. An overlong word can still wrap at native grapheme boundaries. Existing frames may need Fit/resizing because whole-word packing can use more lines. Systems without available ICU retain native wrapping; dictionary choices and fonts can vary across machines. No download, cloud call, balanced-balloon layout or inspector-caret change is added. See [Thai layout verification](docs/verification/thai-layout.md).

Project save/reopen and source-resolution PNG/ordered ZIP export are implemented. The document header shows unsaved changes; New, Open and Close offer Save / Discard / Cancel. A failed write keeps the existing file and unsaved work. Image import accepts files up to 64 MB and decoded pages up to 32 million pixels.

**บันทึกก่อนมี Guided workspace:** นำเข้าภาพ อ่าน OCR English/Latin จากกรอบที่เลือก ตรวจแก้และยืนยันต้นฉบับ สั่งแปลผ่าน Google Gemini API ระบาย mask เพื่อ Clean แบบดูตัวอย่างก่อนใช้ผล แก้ข้อความ บันทึก/เปิด `.moxzk` และส่งออก PNG/ZIP ได้แล้ว มีคิวเลือกหลายหน้าเพื่อแปลกรอบที่มีต้นฉบับแต่ยังไม่มีคำแปล พร้อมหยุด รายงาน และลองงานที่เหลือ เจ้าของรายงานว่าแปลสองหน้าจริง เปลี่ยนหน้าระหว่างแปล และ export ได้แล้ว กรอบคำแปลที่สร้างใหม่จะย่ออักษรให้พอดีพื้นที่เดิม มีปุ่มย่ออักษรสำหรับงานเดิม และตรวจข้อความล้นก่อนส่งออก ตรวจจับกรอบหน้านี้หรือเลือกหลายหน้าเป็นคิวได้โดยตรวจผลทีละหน้าก่อนเพิ่ม แต่ยังไม่มีการสั่ง OCR/แปล/Clean ต่อเนื่องอัตโนมัติ

เพิ่มคิว OCR หลายกรอบแล้ว: กด ▶ เลือก **อ่าน OCR กรอบที่ต้นฉบับว่าง** เลือกหน้า แล้วเริ่มอ่านในเครื่อง ตรวจแก้ผลและยืนยันทีละกรอบหรือใช้ผลที่พร้อมทั้งหมดได้ ปิดหน้าตรวจแล้วเปิดรายงานกลับมาต่อได้โดยฉบับแก้ยังอยู่ อ่านได้สูงสุด 256 กรอบต่อคิว รองรับ English/Latin ใช้กรอบที่ลากเองหรือยืนยันจากการตรวจจับหน้านี้ได้ การแปลยังเป็นคำสั่งแยกหลังยืนยัน OCR

## Avalonia manga test images

ใช้ [Image English](tests/fixtures/Image%20English/README.md) เป็นชุดทดสอบหลักของ Avalonia ภาพทั้ง 31 หน้าเรียงตามเลขชื่อไฟล์ ใช้ตรวจตั้งแต่นำเข้าไปจนถึงส่งออก รวมถึงบอลลูน ข้อความนอกบอลลูน และเสียงเอฟเฟกต์ที่ทับลายเส้น

ชุดเสริมสำหรับตรวจ OCR และ Clean จากภาพจริงอยู่ใน [Image Chinese](tests/fixtures/Image%20Chinese) และ [Image Japan](tests/fixtures/Image%20Japan/README.md)

## Guided Detect → OCR → Translate

This is the 15 November checkpoint walkthrough. For the current path, use [Start in the workspace](#start-in-the-workspace).

For the connected flow, open ▶ and choose **ตรวจกรอบ → อ่านต้นฉบับ → แปล · ตรวจผลก่อนต่อขั้น**. It uses the existing local detection/OCR reviews and ordinary Google translation:

1. Select the pages and start. A new flow replaces the previous Detect/OCR drafts. First use explicitly offers the pinned detector download. Inserted pages do not join the captured selection; reordering keeps the original page IDs.
2. Review every detected page. Accept the chosen regions, or choose **ไม่เลือก** to decline all new candidates on a page. Pages with failed/stale detection are excluded when continuing; stopped unfinished pages must be retried first. Click **อ่านต้นฉบับต่อ**, or **แปลต่อ** when the selected pages already have accepted source.
3. OCR reads only blank accepted source regions. Correct and accept the suggestions you want, individually or through **ใช้ผลที่พร้อมทั้งหมด**. Clear an unwanted draft to skip it; failed/stale items can be retried or skipped. Pending nonempty drafts prevent moving forward. **อ่านต้นฉบับชุดถัดไป** reads remaining regions beyond the 256-target batch limit without repeating earlier batches.
4. **แปลต่อ** translates accepted source with empty output on the retained pages. Existing translations, including manual edits, stay intact. Google model/language/key and owner context are captured when this translation queue starts. Missing credentials open the existing settings dialog and retain the continuation; configure the key and use the top arrow to resume.
5. Closing a review retains the flow and drafts. The top **→** continues when ready; the clipboard reopens the latest review/report. Stop/retry keep their existing current-step behavior. **×** ends the flow after processing stops and retains accepted work. Starting another page operation ends the old continuation. Removing a selected page or replacing the document ends it, even after Undo restores the page.

Detection acceptance, OCR acceptance and per-page translation retain their existing independent Undo edits. The final page/context translation is atomic; the whole flow is not one Undo. Only accepted content is saved; the flow/drafts are session state. Clean remains a separate command. See [flow verification](docs/verification/guided-workflow.md).

## Detect source regions across selected pages

1. Click ▶, choose **ตรวจจับกรอบหลายหน้า**, select current/all/individual pages, then start. First use explicitly offers the same pinned 11 MB local model download as single-page detection. To install a local model instead, use the existing single-page Detect dialog first.
2. Detection runs sequentially in captured page order. Navigation, insertion/reordering and Stop remain available. Newly inserted pages do not join that run. Completed drafts survive Stop; the report/retry icons reopen review or retry compatible unfinished/failed pages.
3. In review, choose a page from the status selector, include/exclude candidates and arrange reading order using the existing controls. **เพิ่มกรอบที่เลือก** accepts only that page as one Undo step. Choose another page to continue. There is no mandatory accept-all or automatic OCR/translation/Clean.
4. **กลับไปแก้งาน** or Escape retains drafts, inclusion and order. A new detection queue replaces the previous queue as stated before Start; New/Open/Close clears session drafts. Only accepted regions enter `.moxzk`; gold/blue preview frames never enter PNG/ZIP.
5. Captured page IDs keep results attached when pages move or share filenames. Removing a page or changing its region geometry invalidates unfinished results even across Undo. Source/lettering corrections remain intact. Applied results cannot be accepted twice; Undo does not requeue them. Empty and failed pages remain inspectable without blocking other pages.

**หลายหน้า:** ▶ → ตรวจจับกรอบหลายหน้า → เลือกหน้า → เริ่ม → เลือกหน้าที่จะตรวจจากรายการสถานะ → จัดลำดับ/เลือกกรอบ → เพิ่มกรอบที่เลือก แล้วเลือกหน้าถัดไป ปิดหน้าตรวจแล้วเปิดรายงานกลับมาต่อได้ Undo ย้อนการรับกรอบทีละหน้า ดู [หลักฐานและขอบเขต](docs/verification/batch-detection.md)

## Detect source regions on the current page

1. Select a page and choose **ตรวจกรอบหน้านี้** under **เครื่องมือเพิ่มเติม** in the Inspector. First use offers a detector download or **ติดตั้งโมเดลจากไฟล์** using the supported [publisher model](https://huggingface.co/ogkalu/comic-text-and-bubble-detector/blob/16e8a622f91fabc6b5b65c96d32d1183f8843546/detector-v4-s_int8.onnx). Size and SHA-256 must match the pinned version. Models are cached outside projects and this detection runs locally.
2. Detection reads original artwork locally. Navigate and edit while it runs; the toolbar Stop cancels without changing content. This checkpoint supports page aspect ratios up to **3.5:1**, at most 32 million pixels, and **256** new candidates. Long strips need manual regions or prior image splitting.
3. Review the numbered boxes. Blue boxes are included, gray boxes excluded, and gold boxes are existing source regions. Substantial overlaps with existing regions are excluded automatically. Use checkboxes or click a box to change inclusion. Mouse wheel or +/- zooms the preview; right/middle drag or arrow keys pans, and Ctrl+0 fits the page while the image has focus.
4. The initial list sorts by top edge then left edge; it does not infer story reading order. Select a row and use the up/down icons to arrange the desired OCR/translation order. Existing source-region order stays unchanged; new regions append in this chosen order.
5. Choose **เพิ่มกรอบที่เลือก**. All included crops are added to their original page as one Undo edit, without source/output placeholders. Cancel/Escape adds nothing. Existing source, lettering and Clean patches remain intact. Region geometry changes, page removal (even followed by Undo) or project replacement invalidate pending results.
6. Run selected/batch OCR separately, review/accept its source, then translate as before. Detection does not accept OCR, translate or create Clean masks. Accepted regions save/reopen in the existing `.moxzk` format; detection overlays never export. See [scope](docs/DETECTION.md) and [checks](docs/verification/detection.md).

## Clean a selected area

1. Select a gold source region or its linked lettering. Choose **ลบข้อความบนภาพในกรอบที่เลือก** under **เครื่องมือเพิ่มเติม**. A separate editor shows the current artwork in that crop with 96 px of context on each side. The area including context must fit within 1024 × 1024 source pixels. Split larger jobs into smaller regions.
2. Click the text-in-corners icon **เตรียม mask ข้อความ / Suggest text mask**, or paint the parts to remove yourself. The helper uses the already bundled text detector on the current composed crop, then adds proposed line areas only inside the selected source frame. It keeps existing manual strokes and needs no new model download or cloud request. Inspect the red areas before creating a preview: the proposal can include artwork or miss text. Adjust brush diameter in image pixels; right-drag or the eraser toggle removes mask, and the trash icon clears it. The mask stays temporary. Keyboard on the left image: arrows move the brush, Shift+arrows move 10 px, Space paints, Delete erases.
3. Choose **สร้างตัวอย่าง**. First use offers **ดาวน์โหลดโมเดล 206 MB และสร้างตัวอย่าง** from the model publisher with progress and Stop. If the download host is unavailable, use **ติดตั้งโมเดลจากไฟล์…** with the supported [publisher's LaMa ONNX model](https://huggingface.co/ogkalu/lama-manga-onnx-dynamic). Both paths check the supported SHA-256 and cache the model outside projects. Clean inference stays on the machine with the [optional GPU path](docs/verification/optional-gpu.md) and CPU fallback.
4. Compare the right image with the original using **ดูภาพก่อนลบข้อความ**. Editing the mask invalidates the preview and requires regeneration. Stop retains the mask for retry. Cancel/Escape discards the temporary session.
5. Choose **ใช้ผลการลบข้อความ** to add one undoable raster patch. Original artwork, source dialogue and lettering remain independent. Only painted pixels change. OCR continues reading original artwork. New Clean previews include previously accepted patches. Save/reopen and PNG/ZIP export include accepted patches, with lettering above them.

Projects allow at most 128 patches per page. Mask assistance is an explicit action for one selected region; it does not fill on opening, generate or accept Clean automatically. Stop/error/no new detected pixels retains the draft and any compatible prior preview. Editing the mask while preparation runs cancels the old result. Adding new pixels invalidates the old preview. Clean remains preview-first; output quality on complex texture requires inspection. The multi-region queue from the earlier walkthrough below reuses these tools. See [manual Clean checks](docs/verification/manual-clean.md) and [mask-assistance checks](docs/verification/clean-mask-assist.md).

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

1. Draw/select a gold source frame with **R**. In the Inspector, open **เครื่องมือเพิ่มเติม** and choose **อ่านกรอบที่เลือก**. Linked lettering can also be selected to read its associated source crop. Standalone lettering needs a source region first.
2. **Local Auto** detects the script in each crop and selects its PP-OCRv5 recognizer automatically: Latin/European, Chinese/Japanese, Korean, Thai, Cyrillic, Greek, Arabic, Devanagari, Tamil and Telugu families. No source-language selection, API key, image upload or Python is required. Models download on demand when reading is explicitly started; Settings → Local → Install auto OCR prepares all optional models (~85 MiB) once. Opening the app/project does not download OCR models or send images. Existing explicit Google reader choices remain available.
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

Manual edits share project Undo/Redo and need **Ctrl+S** to persist, including before importing images. New clears project context; Open restores the loaded project’s own data. A run captures owner guidance/model/language at Start, while accepted automatic memory advances per page; owner edits during work remain intact and affect new runs. Context is sent to Google only with explicit translation requests, and never appears in image export. See [scope](docs/STORY_CONTEXT.md) and [page/context verification](docs/verification/page-translation-context.md).

## Translate selected text

Google is the only translation destination; there is no provider selector or Ollama/local fallback. Migrating settings retains the previous output language, clears the old model choice and leaves the old Ollama credential untouched and unused.

**Thinking level:** the settings dialog saves the selected reasoning level beside the output language. The app starts at **Low**; **Default** omits the explicit level and uses the model's own setting. Hydrogen offers Low/Medium/High/XHigh; other documented models expose their supported choices, including Minimal where available. Undocumented model families expose Default only. Changing models keeps a supported choice, otherwise selects Low (or Default if required). This setting is outside `.moxzk`/document Undo. Each selected-frame request or page run captures its level; retrying unfinished work keeps the original choice. Existing Google settings without a level adopt Low when supported, otherwise Default. No latency or quality difference is claimed without a real-model comparison. See [Google's support table](https://aistudio.google.com/docs/thinking#thinking-levels) and [checks](docs/verification/google-api.md).

1. Open **Settings → Google AI** from the main gear. Create a key in [Google AI Studio](https://aistudio.google.com/apikey), enter it and refresh the model list. Choose a supported Gemini text model and output language, then save. `gemini-4-hydrogen` is the first recommended candidate to test; selection is explicit. Thai is the initial output language. Settings links open key creation, project quota and data terms. Listing a model does not prove inference entitlement, translation quality or free access; check the project's actual [limits](https://aistudio.google.com/rate-limit) and [billing/pricing](https://aistudio.google.com/docs/pricing).
2. Draw/select a source region (**R**, then drag), or add/select a standalone text object. Enter its source dialogue in the Inspector and choose **แปลกรอบที่เลือก** under **เครื่องมือเพิ่มเติม**. A region's first successful translation creates linked lettering. Later translations update its wording and keep its layout and style. The command applies to the captured selection, including when output is nonempty.
3. Edit the result normally. Only the selected frame is writable. This correction action reads applicable context but does not replace the page summary with a one-frame summary. Undo/Redo restores the previous/resulting text without another request, and cancels active translation before restoring history. Source edits do not automatically launch translation.

The selected source, accepted dialogue used for reference, instructions and applicable project context are sent to the Google Interactions API. Under **ภาพสำหรับ Google**, **แนบภาพเต็มหน้า** adds the original page and text positions to help Gemini interpret the scene and clear OCR mistakes in the translation. Image attachment is off by default. The app applies the translation and retains the accepted source. The client uses `store=false` and sends the context for each request. A 503 may be retried once within the same deadline and cancellation scope. Use Stop to cancel. Empty, failed, truncated, cancelled or stale replies retain existing work. A reply targets its original document/page/object and source-to-lettering link. Changes to source/output or removal of that link prevent replacement, while navigation and unrelated geometry/style edits remain usable. A reply arriving during a lettering/region gesture waits for release and becomes a separate history edit.

In Settings → Google AI, add and name API profiles for different Google keys. Selecting a profile in Settings lets you test with it. Save Settings to use it for new work. The title bar shows the active profile, and an automation run keeps the profile it started with. Model and workflow settings are shared across profiles.

Keys are kept in the current Windows user's Credential Manager. The default profile uses the existing `Moxzk.Avalonia.GoogleApi` entry, and each additional profile has its own entry. The field shows one dot for each character of a saved key. Type a replacement to change the key. To remove it, use the trash button and confirm deletion for the named profile. Profile names, the active profile and model preferences are saved in `%LOCALAPPDATA%/Moxzk/Avalonia/settings.json`. A launch through `dev.ps1` also offers the session-only `ทดสอบ (.env)` profile.

Google protocol fixtures and Windows credential checks are recorded separately from real-account acceptance. The owner's 5 November live translation report concerned Ollama; it does not verify Google access, safety handling or translation quality. See [Google verification](docs/verification/google-api.md) and the [historical selected-translation evidence](docs/verification/selected-translation.md).

## Translate untranslated frames across pages

To replace existing translations instead, open ▶ and choose **แปลใหม่ทุกกรอบ · ทับคำแปลเดิม · Google Gemini API**. Select the pages and review the replacement count before clicking **แปลใหม่และทับคำแปลเดิม**. This replaces every source-bearing frame's output on those pages, including manual wording; it retains existing text identity, position, style and layer order. Frames without source stay intact. Output remains visible until each complete page is accepted from the response; each completed page/context update has one Undo. Stop keeps completed pages and retry keeps the captured retranslation scope. Existing lettering is not automatically refitted; longer wording may need Fit before export. The ordinary translation option still preserves existing output. See [scope and checks](docs/verification/page-retranslation.md).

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
- **Ctrl+S** saves; **Ctrl+Shift+S** saves a separate copy. The first save asks for a location. While work is unsaved, the desktop app also keeps a separate automatic recovery copy every 30 seconds under `%LOCALAPPDATA%/Moxzk/Avalonia/recovery`. This does not overwrite the project file or clear its unsaved marker. Unchanged content is not rewritten, and file/import operations defer a checkpoint.
- After an abnormal exit, startup offers available recovery copies. The recovery icon below Open can reopen this list; **Later/Escape** retains the copies, **Delete copy** removes only the selected copy, and **Recover** opens it as a new unsaved project. Save it to the location you choose. Another running window's copy is excluded. Clean Save, explicit Discard/New/Open and normal close remove only the current document's obsolete copy after its writer finishes. Failed/cancelled restores keep current work and the copy intact.
- Recovery includes accepted pages, lettering, source, Clean patches and Story data. It does not save undo history, view state, flow/queue state or unaccepted drafts. A crash can lose edits since the last completed checkpoint. Manual Save remains the way to commit the project. See [recovery verification](docs/verification/recovery.md).
- Each `.moxzk` is a ZIP containing a versioned JSON manifest and embedded original image bytes. Text identities, source/page text, positions, frame sizes, typography and page order survive reopening. Source image files are not needed after saving the project.
- Saves use format **version 9**, adding an optional workflow recipe and preserving outline width/color while retaining italic/underline flags, source regions, links, Clean patches, owner Story context, the accumulation switch and per-page automatic memory. Versions 1–8 open with their actual content intact: version 6 retains automatic context/switch values, version 5 retains owner notes, and earlier formats supply their missing context defaults. Older files without italic/underline open with both off. Obsolete prototype display numbering is ignored. Their next save writes version 9, which previous builds cannot reopen. Use Save As to retain an older-format copy when needed.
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
- **F1** or the question-mark icon opens shortcut help. Toolbar commands use icons with Thai tooltips and accessible names. Disabled tools explicitly say they are unavailable. Model/output language reflect the translation preferences; input language is automatic.

The workspace UI pass follows the original Python toolbar/inspector/nav code. Translation settings, selected-region OCR review and project Search and Story context are implemented; broader application settings remain open work. See the [UI coverage, closeout fixes and commit boundary](docs/verification/ui-workspace-polish.md) for the preceding UI checkpoint.

## Run

Install the .NET 10 SDK matching `global.json` and PowerShell 7, then run from this directory:

```powershell
./scripts/build.ps1
./artifacts/build/latest/Moxzk.Desktop.exe
```

To open a project directly, pass a single quoted path such as `./artifacts/build/latest/Moxzk.Desktop.exe "D:\Work\chapter 1.moxzk"`. The startup window identifies the requested file while the editor initializes. If project validation takes more than 300 ms in the workspace, use **ยกเลิก** or **Esc** to cancel. Opening a file this way prioritizes that project. Recovery copies remain available from the recovery icon. See [Windows startup measurements](docs/verification/startup.md).

The build command uses the pinned SDK, checks the solution, and publishes a self-contained Windows app to the stable `artifacts/build/latest` folder. Use this output for local runnable builds and keep ad-hoc publish directories out of the workflow. The script replaces the previous copy only after validation, then removes old recognized application/test bin/obj/publish outputs. Project files, evidence, the HTML prototype, local keys, model caches and installed runtimes are retained. Temporary compilation output is removed after the run. The manifest, log and check evidence stay under `artifacts/build/`. A failed build retains the last working app, and an interrupted replacement can recover its verified backup.

```powershell
./scripts/build.ps1 -SkipTests          # Fast development build; tests explicitly skipped
./scripts/build.ps1 -CleanOnly -WhatIf  # Preview old build directories
./scripts/build.ps1 -CleanOnly          # Remove them after verifying latest
```

The SDK is resolved from `%USERPROFILE%/.dotnet` or PATH. Formal ZIP/installer builds keep the separate `packaging/build.ps1` workflow. Focused diagnostic commands below may recreate bin/obj; the next normal local build cleans them again.

## Check

- For documentation-only changes, check the edited claims against their owning sources, verify local links, and review the diff against the starting worktree. Build and run smoke when behavior or UI changes, and add focused coverage at the affected boundaries. Interpret failures against the agreed behavior before changing test expectations.
- Use the [chapter fixture](tests/fixtures/Image%20English/README.md) for import, Detect, OCR, translation, Clean, lettering, export and performance checks. Use a representative subset for focused checks and run all 31 pages for an end-to-end comparison. Record the time, configuration, failures and outputs.
- For affected workflows, cover first use, manual correction, review, pause/retry, page changes, save/reopen, recovery and export as applicable. For layout or interaction changes, inspect real Windows rendering and input at relevant window sizes and DPI. Check Thai text, focus, clipping, popup placement, pointer and keyboard handling on the affected surfaces. Computer Use remains disabled by the owner.
- Record the build identity, fixture, environment, result and blocked checks. Report Headless, Windows rendering, native interaction, hardware/IME/accessibility and owner-authorized live checks at the level actually verified. Use controlled responses for ordinary cloud tests, and follow the [live Google authorization rule](AGENTS.md#verification-and-release).

### Local Google key for development

Copy `.env.example` to `.env` at the repository root and fill in the one literal value:

```dotenv
GOOGLE_API_KEY=your_google_ai_studio_key
```

`.env` and `.env.*` are ignored by Git; `.env.example` is a blank template. Keep the real key only in your local file. Blank lines, `#` comment lines and optional matching quotes are supported; variable expansion and executable PowerShell are not.

```powershell
./scripts/dev.ps1 -Check  # Validate the file without opening the app or contacting Google.
./scripts/dev.ps1         # Open the app with the local test key.
```

The launcher uses the same latest-only build path, passes the key only to its child app process and restores its previous process environment afterward. That process defaults to the **ทดสอบ (.env)** profile. Its key stays in the process, with key editing and deletion disabled for that profile. Edit `.env` and restart through the launcher to change it. To use a saved profile for work in that session, select it in Settings and save the choice. Refresh and select a model in Settings before translating. Model discovery and translation happen only when requested in the app. Normal `dotnet run` and installed-app startup use the saved profile and do not read `.env`. Isolated automated test stores ignore the development environment key. See [development-key checks](docs/verification/development-key.md).

### Smoke checks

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

## Windows preview package

PowerShell 7 and Inno Setup are required on the build machine. The package includes the .NET runtime; users do not need the SDK. From this repository root:

```powershell
$result = & ./packaging/build.ps1
& ./packaging/verify-package.ps1 -Manifest $result.Manifest -DriverDirectory $result.DriverDirectory
```

The build always runs locked restore, Release/warnings-as-errors and the full smoke suite first. It explicitly provisions the pinned detector and creates a public dialogue fixture for Detect/workflow checks (`MOXZK_PROCESSING_TEST_IMAGE`), without using private owner samples. Inno can be selected with `-IsccPath`; CI uses the pinned publisher bootstrap in `packaging/install-inno.ps1`.

Find the portable ZIP, per-user installer, manifest and SHA-256 checksums in `artifacts/packages/Moxzk-<version>-win-x64[-dirty]/`. The first preview is **2.5.0-preview.1**, unsigned, with a Git-derived build number. Keep all portable files together and run `Moxzk.Desktop.exe`, or install and open **Moxzk** from Start. The installer uses `%LOCALAPPDATA%/Programs/Moxzk Avalonia` by default so it can update the existing Windows preview in place. Uninstall preserves saved projects and `%LOCALAPPDATA%/Moxzk/Avalonia` settings, models and recovery files.

The installer verifier uses a temporary install directory and refuses to replace an existing Avalonia installation/shortcut. Build/test drivers and verification screenshots are not distributed. Windows x64 is the package target; a clean Windows VM, Thai IME, hardware rendering and live Google quality still require acceptance. See [release identity and gates](docs/VERSIONING.md) and [package evidence](docs/verification/windows-package.md). The GitHub workflow builds repository artifacts; it does not publish a public release.

## Working references

- [Local Graphify workflow and verification](docs/verification/graphify.md)
- [Current UI and interaction baseline](docs/UI_BASELINE.md)
- [Project rules for development agents](AGENTS.md)
- [Product context and audience](.agents/context/PRODUCT.md)
- [Current workflow and pending product decisions](docs/APP_FLOW.md)
- [Domain terms](CONTEXT.md)
- [Branch setup and cleanup record](docs/BRANCH_SETUP.md)
- [Installed skill sources](.agents/SOURCES.md)
- [Release boundary](docs/VERSIONING.md)

Python source, model downloads, generated graphs, old reports, installers and unrelated agent bundles are excluded from this branch. The original implementation remains in Git history and the original worktree; see the setup record.
