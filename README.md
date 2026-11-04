# Moxzk

Moxzk is a personal Windows application for translating and editing comics and manga as separate pages. It is based on [Comic Translate](https://github.com/ogkalu2/comic-translate), but its features and interface follow the owner's own workflow. The interface targets English and Thai. This repository is not a cross-platform public distribution of the upstream project.

## Direction

Python/PySide is the application. The Rust migration has ended. See [the cleanup record](docs/research/RUST_CLEANUP_2026-10-25.md) for local artifact status and [the Python return checkpoint](docs/PYTHON_RETURN.md) for reused fixes and save/performance evidence.

There is no fixed feature roadmap. Features can be added, changed, or removed when the owner's workflow calls for it. [AGENTS.md](AGENTS.md) records the principles for making those changes; [CONTEXT.md](CONTEXT.md) records the core domain terminology used in the code.

## What it does

- Import images, PDFs, EPUBs, and comic book archives.
- Detect text, run OCR, remove original lettering, translate, and render translated text on the page.
- Use automatic processing or make corrections manually in the editor.
- Adjust line spacing as a percentage: 100% is normal and 50% is half spacing. Compressed text keeps a complete drawing/selection boundary, including the last line.
- Read image zoom in the themed floating control at the bottom center of the canvas. Use its −/+ buttons, **Ctrl+− / Ctrl++** (also Ctrl+=), or Ctrl+mouse wheel. 100% means the original image scale; the readout follows fit-to-view and page changes. Zoom shortcuts can be customized in Settings > Keyboard Shortcuts.
- Save editable projects as `.mxpr` files. Export ZIP archives or the currently open page as an image.
- Use local translation with Ollama or configured online services. Some OCR and translation options require separate models, credentials, or downloads.

The editor keeps selection, pan, add-text and retouch tools together at the top of the right inspector. Only the open panel shows its vertical name; other panels stay as icons with tooltips. Select text to show its floating formatting bar. Both that bar and the inspector edit the same selection and page Undo stack, including highlighted characters and multiple text objects. Mixed values display a dash while keeping concrete rendering defaults. Outline and spacing/rotation popovers apply changes immediately. Closing or Escape keeps changes; page Undo reverses each edit. Untouched mixed fields are preserved. Font presets, fit/expand and automatic font roles are available from the typography row and its menu.

**OCR review** shows compact result previews and a full comparison for the selected row. Expanding a comparison only reads it; accepting corrections and translating pending text remain separate actions scoped to the current page. **Story context** keeps rules, glossary and notes directly editable, with larger draft editors for long content. AI memory has a read-only viewer and a separate clear confirmation that preserves manual context and translations. Hover help is shared across the application, including disabled controls and keyboard focus; shortcut help follows customized bindings.

**ภาษาไทย:** เครื่องมือเลือกกรอบ เลื่อนภาพ เพิ่มข้อความ และแต่งภาพรวมอยู่ด้านขวา ชื่อแท็บแนวตั้งแสดงเฉพาะหน้าที่เปิด เลือกข้อความเพื่อเปิดแถบจัดรูปแบบลอย ซึ่งใช้การเลือกและ Undo ชุดเดียวกับแถบขวา ปรับได้ทั้งบางตัวอักษรและหลายกล่อง ค่าที่ต่างกันแสดงขีดโดยไม่ทับค่าเริ่มต้น Popup เส้นขอบ ระยะบรรทัด และมุมหมุนปรับแล้วมีผลทันที ปิดแล้วเก็บค่าไว้ ใช้ Undo เพื่อย้อนแต่ละการแก้ไข และเก็บค่าที่ไม่ได้แก้ไว้ หน้า **ตรวจ OCR** แยกการดูผล ยอมรับ และแปลข้อความที่รออยู่ของหน้าปัจจุบัน ส่วน **บริบทของเรื่อง** แก้กฎ อภิธานศัพท์ และโน้ตได้โดยตรงหรือเปิดช่องแก้ไขขนาดใหญ่ ความจำ AI เปิดอ่านได้และต้องยืนยันก่อนล้าง โดยคงบริบทที่คุณเขียนและคำแปลเดิมไว้

Native implementation checks and screenshots are recorded in [the compact-tools verification notes](docs/performance/compact-tools-2026-11-02/RESULTS.md).

Light and dark themes share the same scaled corner radii. The inspector uses one outer surface with borderless sections; inputs and formatting buttons retain visible boundaries. Outline and line-spacing icons sit beside alignment and B/I/U, with current details in their tooltips and editable numeric fields in their popovers. Outline width accepts 0.1–100 with 0.05 steps. Popup and floating numeric fields use the same themed step controls as the inspector. All decimal fields omit insignificant trailing zeros (33, 33.5, 1.05), preserving their configured precision and step size. See the [formatting controls refinement](docs/performance/format-icons-2026-11-03/RESULTS.md) for screenshots and checks.

Manual Save and autosave capture project metadata before their background worker runs. Manual Save shows **Saving project…** until its worker finishes and **Project saved.** only after a successful write. If you close while a save is queued or writing, the window waits before cleaning up temporary image and Clean assets. Edits made after the save started remain unsaved; closing still asks what to do with them, and their recovery checkpoint is kept. Failed autosaves retain the unsaved state and recovery checkpoint. The save format remains v2. See the [Python save investigation](docs/performance/PYTHON_SAVE_2026-10-21.md) for validation and timing limits.

Background saves preserve capture order: an older queued snapshot cannot overwrite a newer successful save. Opening another project invalidates callbacks from the previous document. Completed batch pages publish their text blocks and layout together.

Ollama discovers the selected model's image and thinking capabilities. Cloud models such as `gemma4:31b-cloud` use explicit JSON instructions plus local response validation; cloud schema enforcement is not assumed. The context setting controls Moxzk's request budget, while the cloud service manages the model's context window. **Cancel** disconnects an active Ollama request and keeps completed work; it does not promise an immediate stop to hosted billing. No partial response is applied as a translation.

The Python app reuses the active models between adjacent batches and releases them on project change, application close or after two minutes idle. Source-Python OneOCR also reuses an isolated worker; packaged builds retain the one-shot fallback until that worker mode is validated there. [Implementation and verification notes](docs/plans/PYTHON_OPTIMIZATION_PLAN_2026-10-22.md) record the measured scope and remaining checks.

**Xiaomi-OCR-0 (Local)** is an optional OCR choice in **Settings > Tools > Text Recognition**. Select it and click **Download and install** once. The first installation downloads about 4.6 GB (the official 1.75 GB model plus a pinned Python/PyTorch runtime) and requires 12 GiB of free disk space. It supports 64-bit Windows and an NVIDIA GPU with BF16 support; installation loads the checkpoint on the GPU before marking it ready. Xiaomi always uses that GPU independently of the ONNX **Use GPU** switch. Files stay under `%LOCALAPPDATA%\Moxzk`; later use works offline. Cancelled downloads resume on retry, verified cached files are reused, and the app never silently switches to another OCR engine. Xiaomi reads existing text regions and retains their positions. Check short vertical phrases and stylized effects before translating; recognition is not guaranteed to be correct. The worker stays loaded between pages and follows the application's model-release lifecycle.

**ภาษาไทย:** เลือก **Xiaomi-OCR-0 (Local)** ใน **ตั้งค่า > เครื่องมือ > การรู้จำข้อความ** แล้วกด **ดาวน์โหลดและติดตั้ง** ครั้งแรกใช้เน็ตประมาณ 4.6 GB และพื้นที่ว่าง 12 GiB รองรับ Windows 64 บิตและการ์ด NVIDIA ที่รองรับ BF16 โดยตรวจโหลดโมเดลบน GPU ก่อนขึ้นสถานะพร้อมใช้ Xiaomi ใช้ GPU เสมอ แยกจากตัวเลือก Use GPU ของโมเดล ONNX เมื่อติดตั้งแล้วใช้แบบออฟไลน์ได้ หากดาวน์โหลดขาดให้กดติดตั้งอีกครั้งเพื่อดาวน์โหลดต่อ แอปใช้กรอบข้อความเดิมและไม่เปลี่ยนไปใช้ OCR ตัวอื่นเอง ควรตรวจลำดับคำสั้นแนวตั้งและเอฟเฟกต์ก่อนแปล

Manual **Recognize text (OCR)** fills only boxes with empty source text and reads
the original image before text removal. Adding a missed box on a translated page
keeps existing source text, manual corrections, and translations. This also applies
to selected pages. To recognize an existing box again, clear its
source text first.

**ภาษาไทย:** เมื่อเพิ่มกรอบข้อความที่ตกหล่นในหน้าที่แปลแล้ว คำสั่ง **ตรวจข้อความ (OCR)**
จะเติมเฉพาะกรอบที่ยังไม่มีต้นฉบับ โดยอ่านภาพก่อนลบตัวอักษรและเก็บต้นฉบับที่เคยตรวจ
หรือแก้ด้วยมือ รวมถึงคำแปลเดิมไว้ ใช้ได้ทั้งหน้าปัจจุบันและการเลือกหลายหน้า
หากต้องการตรวจกรอบเดิมใหม่ ให้ล้างข้อความต้นฉบับของกรอบนั้นก่อน

Manual **Translate** processes source that is missing a translation or has changed
since its last translation. It preserves existing translations and text styles,
and creates missing text objects. When a saved translation has no text object,
Translate or **Render** restores it without an AI request. Use **Retranslate
current page** to explicitly replace that page's translations; this also works
on pages that only have source text. The toolbar status and disabled-action
tooltips describe the current scope and remaining work.
Translate, including the rectangle's right-click command, retries cached empty
or punctuation-only results. If the provider still returns no usable text for
dialogue, the app reports an error and leaves the region pending for retry.
Manual translation and its readiness checks use the loading widget's explicit
hidden state, so a toolbar visibility report cannot silently block an idle page.

Projects also save Manual/Automatic mode, **Use existing text regions**, and the
source associated with a completed translation. Accepted OCR changes stay pending
through another review, page changes and Save/reopen. Matching OCR needs no second
acceptance. Unaccepted suggestions remain temporary; reopening never starts AI work.

**ภาษาไทย:** ปุ่ม **แปล** ในโหมดปรับเองจะทำเฉพาะข้อความที่ยังไม่มีคำแปลหรือเปลี่ยนต้นฉบับ
และเติมข้อความบนภาพที่ขาด ถ้ามีคำแปลเซฟอยู่แล้วจะคืนข้อความโดยไม่เรียก AI ซ้ำ
ใช้ **แปลใหม่หน้าปัจจุบัน** เมื่อต้องการแปลแทนของเดิมเฉพาะหน้านั้น รวมถึงหน้าที่ยังมีแต่ต้นฉบับ
แถบสถานะและคำอธิบายปุ่มบอกขอบเขตและงานที่เหลือ โปรเจ็กต์จำโหมดและตัวเลือกใช้กรอบเดิม
ข้อความ OCR ที่ยอมรับแล้วทำต่อได้หลังเซฟและเปิดใหม่ โดยไม่ต้องเริ่มทั้งเรื่องใหม่
ผลแปลว่างหรือมีแค่เครื่องหมาย เช่น `...` จะไม่ถือว่าแปลสำเร็จ ปุ่มแปลและเมนูคลิกขวา
จะไม่ใช้แคชนั้นซ้ำ ถ้าโมเดลยังไม่ส่งคำแปลที่ใช้ได้ โปรแกรมจะแจ้งข้อผิดพลาดให้ลองใหม่หรือเปลี่ยนโมเดล

The main window uses Windows' native shadow and rounded corners on Windows 11. Maximized and snapped windows follow the system's square-edge behavior. Windows 10 keeps its native square corners. หน้าต่างหลักใช้เงาและมุมโค้งของ Windows 11 เมื่อขยายเต็มจอหรือจัดชิดขอบจอจะใช้ขอบตามระบบ ส่วน Windows 10 ใช้มุมเหลี่ยมตามปกติ

Starting the app and opening a saved project restore a clean baseline; loading
preferences is not an edit. If you have unsaved work when opening another
project or starting a new one, an app-styled confirmation offers **Cancel**
(the default) or **Discard and continue**. Cancel and save first to keep that work.

**ภาษาไทย:** การเปิดโปรแกรมหรือโหลดโปรเจกต์ที่บันทึกไว้ไม่ถือเป็นการแก้ไข หากมีงาน
ที่ยังไม่ได้บันทึกตอนเปิดโปรเจกต์อื่นหรือเริ่มใหม่ จะใช้หน้าต่างยืนยันตามธีมแอป
พร้อมปุ่ม **ยกเลิก** เป็นค่าเริ่มต้น และ **ละทิ้งแล้วทำต่อ** หากต้องการเก็บงาน
ให้ยกเลิกแล้วบันทึกก่อน

## Install on Windows

### Installer

Run an appropriate `release/Moxzk-Setup-<version>.exe` from this checkout. The installer includes the application and its Python runtime. OCR and inpainting models may download on first use. Ollama is installed separately if you choose local model translation. NVIDIA CUDA and cuDNN libraries are downloaded when you enable GPU in Settings > Image Processing on a compatible system.

To build an installer, install PyInstaller in `.venv` and Inno Setup 6, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\packaging\build.ps1
```

The build script reads the version from `app/version.py`, runs a bundle smoke check and places the installer in `release/`. See [Moxzk version history](docs/VERSIONING.md) for the independent release numbers and reproducible build count since the Moxzk rename. Rebuilding or pushing the same commit keeps its build number.

GitHub Actions checks version policy and runs the tests on pushes to `main` and pull requests. Successful main/manual runs also build an installer, available as an artifact under **Actions → Windows checks and installer**. Release numbers remain deliberate changes in `app/version.py`.

Font presets start collapsed behind **ชุดรูปแบบข้อความ / Font presets** in the text panel. Expand it to select, save, delete or apply a preset. Fit and expand-area actions remain visible. ชุดฟอนต์ที่บันทึกไว้ซ่อนอยู่หลังปุ่มกาง เพื่อลดความรก โดยยังใช้ปุ่มจัดข้อความให้พอดีได้ทันที

### From source

Install Python 3.12, Git, and [uv](https://docs.astral.sh/uv/getting-started/installation/). Then:

```powershell
git clone https://github.com/sathidpong01/Moxzk2 Moxzk
cd Moxzk
uv venv --python 3.12
```

Install one runtime profile:

```powershell
# NVIDIA GPU
uv pip install -r requirements-gpu.txt

# AMD GPU / DirectML
uv pip install -r requirements-amd.txt

# CPU only
uv pip install -r requirements.txt
```

Run only the command for your chosen profile. If you switch profiles later, remove the other `onnxruntime` packages first. Run the selected install command again after updating the checkout.

Launch the app with:

```powershell
.venv\Scripts\python.exe moxzk.py
```

## Everyday use

Save and export commit the current typing group before capturing the page. Text and image-history Undo stay with their originating page. Importing the same existing source path again keeps the page's edits instead of adding a duplicate; equal filenames in different folders remain separate pages. Removing a page from the project keeps its original image file. Background OCR, translation and Clean results are checked against their originating page before application. Project saves remain complete SQLite/MessagePack `.mxpr` snapshots.

**ภาษาไทย:** Save และ Export ปิดกลุ่มการพิมพ์ที่ค้างก่อนเก็บหน้าล่าสุด Undo ของข้อความและประวัติภาพผูกกับหน้าต้นทาง การนำเข้า path เดิมซ้ำไม่ล้างงานเดิม ส่วนชื่อไฟล์เหมือนกันคนละโฟลเดอร์ยังแยกกัน การเอาหน้าออกจากโปรเจกต์ไม่ลบภาพต้นฉบับ และตรวจหน้าต้นทางก่อนใช้ผล OCR/แปล/Clean ที่กลับมาจากงานเบื้องหลัง การ Save โปรเจกต์ยังเก็บ snapshot ครบชุดใน `.mxpr`

Import pages or an existing `.mxpr` project, select the processing options, and use Automatic mode to process pages. Use Manual mode to correct detection, OCR, cleaning, translation, or lettering on the current page. Manual Translate continues pending source without restarting the chapter. Choose **Retranslate current page** to replace only that page's translations. **Translate All** and **Retranslate entire story** are explicit chapter-wide operations. Save the project to keep editable work and its workflow preferences; export images or chapters when ready.

Use **Export ZIP** to export the chapter's rendered pages in project order. Existing chapter grouping remains available when the inputs contain separate groups. Use **Save Currently Loaded Image** and select PNG, JPG, or WebP under **Save as type**. ZIP export offers the same three image formats in its type selector; the archive stays `.zip`, and every page inside uses the chosen format. When partitioning chapters, choose **Image format inside ZIP** in the partition dialog. PNG is the default. Both outputs include current text, Clean patches, and Repair artwork, with editor masks and selection markers excluded. ZIP is published only after writing succeeds; cancelling leaves the previous destination intact. CBZ, CB7, PDF, PSD, raw-text, translated-text, and separate cleaned-image exports have been removed. Supported import formats and editable `.mxpr` saves remain available.

**ภาษาไทย:** ใช้ **Export ZIP** เพื่อส่งออกภาพตามลำดับหน้าในโปรเจกต์ หรือ **Save Currently Loaded Image** เพื่อบันทึกภาพเต็มหน้าที่เปิดอยู่ เลือกชนิดภาพได้ PNG, JPG หรือ WebP จากช่อง Save as type โดย ZIP จะใช้ชนิดที่เลือกกับทุกหน้าภายใน หากแบ่งหลายบทจะเลือกชนิดภาพในหน้าจอแบ่งบท ค่าเริ่มต้นคือ PNG ทั้งสองแบบรวมข้อความและการแก้ภาพล่าสุด แต่ไม่รวม mask หรือกรอบเลือก ส่วน Save/Autosave ยังคงเก็บโปรเจกต์แก้ไขต่อได้ตามเดิม แอปใช้หน้ารายหน้าและ Batch โดยไม่มีโหมดต่อภาพหลายหน้า

Drag supported page files from Windows Explorer into the page list to insert them between existing pages. A blue line shows the insertion point while dragging; drop above or below a page to choose its order. Dragging pages already in the list changes their order. Select pages in the list and press Delete to remove them from the project. When Windows OneOCR is selected, the recognized lines within a text region follow their positions on the image.

To add missed text to an already translated page, draw its region in Manual mode and use Recognize. If original lettering needs removal, use Segment and Clean before Translate, or preview Clean for the selected region. Translate fills pending source and creates its text object. Render is available when a usable translation has no text object. Segment keeps existing text objects; Clean applies the current mask.

Use the right-side **Search** panel (or Ctrl+F) to find translated text across all images and replace one or all matches. The **Text layers** panel lists text objects under each image. Drag objects within an image to change their front-to-back order; click one to jump to it. Use **Add text** at the top of the **Tools** tab to place text manually near the center of the visible area of the current image. The new text can be moved and edited like other text objects. Layer order and manual text are saved in `.mxpr` projects. Layer dragging and manual text creation are available in regular page mode.

With the selection tool active, drag across empty canvas to select several text objects. Ctrl-click toggles an object; Ctrl or Shift adds a marquee selection. Drag a selected group to move it together. Typography controls apply to the selected group, and each action can be undone together. Save named typography presets in Tools, then apply the saved size or apply and fit. Presets belong to application preferences.

The overflow badge follows the current text layout, including Thai vowels and tone marks. Use **Fit selected** to find a font size within the configured limits, or **Expand text area** to keep the current font size and enlarge its layout target. Review expanded areas against the artwork. Text and layout targets survive project saves; warning badges are editor aids and are excluded from exports.

Use **Preview text clean…** in Tools to choose source regions before cleaning. Existing text selection preselects its matching regions. The default **Automatic mask** keeps the existing balloon protection and uses CTD with wider outline coverage for large free text. The same mask policy is used by automatic translation cleanup and generated canvas masks. CTD downloads about 95 MB on first use when needed. You can also choose the narrower **Detailed mask (CTD)**, add or erase red mask areas, and run **Preview Clean** before **Apply Clean**. Changing the mask invalidates the preview. Cancel leaves the project unchanged; Apply uses the existing patch Undo/Redo.

LaMa is the default inpainter; existing model choices are preserved. For large free text, LaMa processes a local context crop at its original resolution up to a 1536-pixel longer side, independently of the ordinary Resize limit. This avoids reducing the entire page before reconstructing fine texture. Uniform balloons still use flat filling. The outline mask uses the reviewed k49 setting, calibrated on 2880-pixel pages; different scan scales and decorative lettering can still need mask adjustment. Inspect the preview before applying it.

**ภาษาไทย:** ลากจากพื้นที่ว่างเพื่อเลือกหลายข้อความ ใช้ Ctrl-click เลือกเพิ่มหรือตัดออก แล้วลากย้ายหรือปรับรูปแบบพร้อมกันได้ บันทึกรูปแบบไว้ใช้ซ้ำใน Tools ได้ด้วย หากภาษาไทยล้นกรอบ ให้ใช้คำสั่งปรับฟอนต์ให้พอดีหรือขยายพื้นที่ข้อความ ส่วน **Preview text clean…** ใช้เลือกกรอบ แก้ mask สีแดง และดูผลลบก่อนกด Apply ยกเลิกได้โดยไม่แก้ภาพ และ Undo หลัง Apply ได้

การ clean ใช้ LaMa เป็นค่าเริ่มต้น โดยข้อความลอยขนาดใหญ่จะใช้ mask ที่ครอบคลุมขอบตัวอักษรแบบ k49 และเติมภาพเฉพาะบริเวณด้วยความละเอียดเดิมสูงสุดด้านยาว 1536 พิกเซล ส่วนบอลลูนพื้นเรียบยังใช้การเติมสีเดิม ค่าที่ทดสอบเหมาะกับภาพด้านยาว 2880 พิกเซล ควรตรวจผลก่อน Apply เมื่อใช้ภาพคนละขนาดหรือข้อความตกแต่ง

CBR/RAR extraction may require WinRAR or 7-Zip on `PATH`. For translated text, choose a font that includes the target language's glyphs. Use Ctrl + mouse wheel to zoom and the left and right arrow keys to move between pages. Hold Space while dragging the canvas to pan temporarily; releasing it returns to the previous tool. Space still inserts a space while editing a text object.

Click the existing text or outline color swatch to open a compact picker beside it. Mix a color, enter HEX/RGB, or choose a basic or recently applied color, then click **Apply**. **Pick color from page** hides the picker temporarily: click artwork or a cleaned image patch to sample its color and return to the picker. Sampling excludes text, selection borders, and mask overlays. Press Esc during sampling to return without picking; press Esc in the picker, click outside it, or choose **Cancel** to leave the text unchanged. Colors are applied only after confirmation, and sampling preserves the active tool and selection.

Brush, Repair, and Eraser sizes are diameters in image pixels. Their cursor circles follow the actual canvas zoom, including fit-to-page and restored views. A 14 px brush therefore covers 14 image pixels and shows a 7 px circle at 50% zoom. Changing the brush size affects new strokes; existing strokes retain their widths when used for cleaning.

In **Search**, activate a result and use **Replace** to change only that occurrence.
After replacement, selection advances from the end of the replaced text to the
next result in the same block, a later block, or the next page. Earlier results
you skipped are retained. Selection wraps to the first remaining result only
after reaching the end; **Replace All** still replaces all results in the chosen scope.
Result previews highlight the exact matched text in yellow. The image highlights
all matching words in every displayed text object, including repeated matches
and text loaded when changing pages. Selecting a
result shows its position in the list and selects that occurrence in the text
editor. Original text matches are highlighted in the source editor.
These temporary highlights are excluded from saved text and exported images.

**ภาษาไทย:** ในเครื่องมือค้นหา เลือกผลลัพธ์แล้วกด **แทนที่** เพื่อแก้เฉพาะคำนั้น
หลังแทนที่ ระบบจะเลือกผลลัพธ์ถัดจากคำที่เพิ่งแก้ ทั้งในกล่องเดียวกัน กล่องถัดไป
หรือหน้าถัดไป โดยเก็บคำที่ข้ามไว้ วนกลับไปผลลัพธ์แรกเมื่อถึงท้ายรายการเท่านั้น
ส่วน **แทนที่ทั้งหมด** ยังแก้ทุกผลลัพธ์ตามขอบเขตที่เลือก
รายการผลลัพธ์ไฮไลต์เฉพาะคำที่พบเป็นสีเหลือง บนภาพจะไฮไลต์ทุกคำที่ตรงกับคำค้น
ในทุกกล่องที่แสดงอยู่ รวมคำซ้ำในกล่องเดียวกัน และกล่องที่โหลดเมื่อเปลี่ยนหน้า
เมื่อเลือกผลลัพธ์จะแสดงลำดับและเลือกคำนั้นในช่องแก้ไขข้อความ ส่วนการค้นหาต้นฉบับ
ไฮไลต์ในช่องแก้ไขต้นฉบับ ไฮไลต์ชั่วคราวนี้ไม่ติดไปกับข้อความที่บันทึกหรือภาพส่งออก

## Project terminology and story memory

In the workspace **Story context** panel, project translation context keeps terminology and story notes
inside the `.mxpr` project. Add one glossary entry per line, for example
`Sakura -> ซากุระ # character name`. Only terms found in the current page's source
text are sent to the LLM. Duplicate or incomplete entries are flagged before
translation. The nearby-page context applies to manual translation, selected pages, and regular Batch processing.

**General translation preferences (all stories)** in Settings > Translation are saved
with the application, for example “use concise, natural Thai.” Leave this blank
to use the existing default translation instructions. Character names, voices
and relationships belong in the project instead: **Rules for this story**
(previously Extra context), **Story notes**, and **Glossary** are saved in `.mxpr`
and cleared when starting another project. Existing project context still loads;
an old application-level Extra context is retained as a legacy project draft.
Story-specific rules take precedence over general preferences.

In the **Story context** sidebar, write notes with their scope: who speaks to
whom, the situation, and the chapter or relationship period. For example,
“A uses ฉัน–นาย with B in private, but polite speech with the boss; A and B are
only friends in chapter 1.” Label uncertain observations explicitly. The prompt
asks the model to use each note only within that scope and keep uncertainty.

After manually correcting a translation, select its text object and click
**Remember this correction for this story**. The selected AI translator uses the
source, previous AI draft, corrected text and current context to suggest one
conditional story note or recurring glossary term. Review and edit the suggestion,
choose **Story notes** or **Glossary**, and click **Save**. Cancel saves nothing.
The saved guideline is used on subsequent translations; the current text stays
as you edited it. The added note can be undone in its editor. This makes an AI
request only when clicked, using API quota for online models. It does not learn
from every edit automatically. For legacy text without a saved AI draft, only
corrections made during the current session have a comparison baseline.

**ภาษาไทย:** ช่อง **แนวทางการแปลทั่วไป (ทุกเรื่อง)** ใน Settings > Translation เก็บ
ความชอบที่ใช้ร่วมกัน เช่น ภาษาไทยกระชับเป็นธรรมชาติ เว้นว่างได้เพื่อใช้คำสั่งเริ่มต้น
ส่วน **กฎสำหรับเรื่องนี้**, **โน้ตเนื้อเรื่อง** และ **อภิธานศัพท์** เก็บในไฟล์ `.mxpr`
และล้างเมื่อเริ่มโปรเจกต์ใหม่ Extra context ในโปรเจกต์เดิมยังเปิดได้ และค่าจาก
การตั้งค่าแอปรุ่นเก่าจะเก็บเป็นร่างกฎเฉพาะเรื่อง กฎเฉพาะเรื่องมีลำดับสูงกว่าแนวทางทั่วไป
เขียนโน้ตให้ระบุผู้พูด ผู้ฟัง สถานการณ์และช่วงเรื่อง พร้อมแยกข้อเท็จจริงกับข้อสันนิษฐาน
เพื่อให้โมเดลใช้เฉพาะบริบทที่ตรงกัน

เมื่อแก้คำแปลด้วยมือแล้ว เลือกกล่องข้อความและกด **จำข้อแก้นี้สำหรับเรื่องนี้**
ระบบจะเสนอโน้ตหรือคำศัพท์ให้ตรวจ แก้ไข และเลือกปลายทางก่อนกดบันทึก กดยกเลิก
แล้วไม่เพิ่มข้อมูล แนวทางที่บันทึกใช้ในการแปลครั้งถัดไป และ Undo ข้อความที่เพิ่ม
ได้ในช่องโน้ตหรืออภิธานศัพท์ เรียก AI เฉพาะเมื่อกดปุ่มนี้ โมเดลออนไลน์ใช้โควต้า API
สำหรับโปรเจกต์เก่าที่ไม่มีร่างคำแปล AI เก็บไว้ ปุ่มนี้ใช้เปรียบเทียบได้กับข้อความที่
แก้ในรอบการใช้งานปัจจุบัน

**Provide Image as Input to AI** in Settings > Translation adds the page image to a supported AI translation request after Moxzk has detected and recognized the text. It gives the translator visual context, but does not rerun OCR or automatically correct recognized text. The setting is off by default, and a model without image support receives text only.

When translating with an Ollama vision model, this option also supplies the text
box positions and a labelled image of enlarged text crops in the same translation
request. The model can use the visible lettering to resolve OCR typos and the
full page to distinguish dialogue from thoughts and narration. This does not
change the saved OCR. Thai translation instructions preserve speaker perspective,
avoid unsupported gender or relationship assumptions, and favor natural phrasing
over literal idioms. Single-box translation also uses the other source dialogue
on that page as context without changing the other translations. These aids do
not guarantee that the model reads or interprets every line correctly.

For pages where OCR looks wrong, open the **OCR review** panel and choose **Read this page with Ollama**. Moxzk sends the original page and its current text boxes to the configured Ollama vision model. **Check selected text** sends a closer crop of one selected box. Compare the suggested readings with the current OCR, then accept individual corrections or all differences; accepting changes the source text and supports Undo. Use **Translate corrected text** to update only the accepted blocks. Possible missing text appears in the list; select an entry and choose **Add missing text** to create a movable text object, then translate it. The **Current OCR** column follows accepted corrections, manual source edits, and Undo/Redo; hover over it to see the OCR captured when the review began. Yellow markers indicate remaining differences. OCR comparison ignores layout whitespace between Chinese/Japanese characters and repeated whitespace between words. It preserves letters, punctuation, and word boundaries, so `嗯哈` and `嗯\n哈` match, while `ice cream` and `icecream` differ. Layout-only edits do not block acceptance of a real correction; Undo restores the exact text and line breaks that existed before acceptance. Blue labels identify missing-text candidates with known positions; gray **Unlocated suggestion** entries have no position and cannot be highlighted. Such suggestions may repeat existing text, so verify before adding them manually. The panel shows the Ollama model requested for OCR and the selected translation provider; choosing Gemini for translation does not change the OCR reader. If both the original OCR and the page reading are empty, Moxzk retries the original box as a close crop once. An empty result is shown as **No reading returned**, rather than a blank cell. Select its row and use **Check selected text** to retry even when there is no canvas rectangle. Accept a readable suggestion, then use **Translate and create box** to place the translation at the original block. OCR review is available in page view and runs only when requested, independently of **Provide Image as Input to AI**.

While this tab is open, yellow numbered markers show differing OCR readings and
blue M1, M2… markers show possible missing text in regions found by the local text detector. Click a row
to bring its position into view and highlight it in pink, even without an existing
editor rectangle. The toolbar legend shows small outline samples beside short
labels. Ollama reads labelled crops of these detector regions; its proposed coordinates are not used.
An entry without a detected location stays
in the list and shows a message instead of marking an arbitrary area. These markers
are hidden outside the review tab and are not saved in projects or exported images.

Completed OCR readings survive incomplete or malformed entries and retries. Rows
without a returned reading are labelled **No reading returned**. An output-token
warning appears only when Ollama reports that generation reached its limit.
If local location detection fails, review still runs with unlocated missing text.

Numbered rows identify saved OCR blocks; they do not confirm that a translation
box exists. If an old save has a block without its text object, select that row
and use **Create missing translation box** to restore its saved translation at
the OCR position. If it has no translation, the action becomes **Translate and
create box** and translates only that block's current source. Accept any OCR
correction you want first. Both actions support Undo and preserve the existing
OCR block. Blocks that already have a text object cannot be added again.

**ภาษาไทย:** ในแท็บ **ตรวจ OCR** กรอบสีเหลืองพร้อมเลขกล่องชี้จุดที่ OCR เดิมกับ AI
อ่านต่างกัน ส่วนกรอบสีฟ้า M1, M2… ชี้ข้อความที่อาจตกหล่น คลิกแถวเพื่อเลื่อนภาพไปยัง
ตำแหน่งนั้นและเน้นด้วยสีชมพูได้ แม้ไม่มีกรอบตรวจข้อความเดิม ตำแหน่งกรอบ M มาจาก
ตัวตรวจข้อความบนภาพต้นฉบับ และให้ Ollama อ่านภาพครอปที่มีรหัสกำกับ ไม่ใช้พิกัดที่ AI เดา
คำอธิบายสีในแถบเครื่องมือใช้ตัวอย่างกรอบเล็ก ๆ พร้อมข้อความสั้น
หากยังหาตำแหน่งไม่ได้ จะแจ้งในรายการแทนการไฮไลต์จุดที่เดาไว้ เครื่องหมายเหล่านี้ซ่อนเมื่อ
ออกจากแท็บ และไม่ติดไปกับโปรเจกต์หรือภาพส่งออก

ผล OCR ที่อ่านสำเร็จยังอยู่แม้บางรายการตอบไม่ครบหรือผิดรูปแบบ รายการที่ยังไม่ได้รับ
คำตอบจะแสดงว่า **ยังไม่ได้รับข้อความ** และแจ้งให้เพิ่มโทเคนเฉพาะเมื่อ Ollama รายงาน
ว่าคำตอบถึงเพดานโทเคนจริง หากตัวตรวจตำแหน่งทำงานไม่ได้ ยังตรวจข้อความต่อได้
โดยไม่แสดงกรอบ M ที่ไม่มีตำแหน่ง

เลขรายการหมายถึงข้อมูล OCR ในเซฟ ไม่ได้ยืนยันว่ามีกรอบคำแปล ถ้าเซฟเก่ามีข้อมูลแต่
กรอบคำแปลหาย ให้เลือกแถวนั้นแล้วกด **สร้างกรอบคำแปลที่หายไป** เพื่อใช้คำแปลเดิม
ที่ตำแหน่ง OCR หากไม่มีคำแปล ปุ่มจะเป็น **แปลและสร้างกรอบคำแปล** ซึ่งแปลเฉพาะ
ต้นฉบับปัจจุบันของรายการนั้น หากต้องการใช้ OCR ที่ AI เสนอ ให้ยอมรับก่อน ทั้งสอง
กรณี Undo ได้และไม่เพิ่มข้อมูล OCR ซ้ำ

**Keep source-backed memory and review batch translations automatically** is
enabled for new projects. Existing projects retain their saved choice. Memory
is extracted from source text, without sending images or treating a translated
particle as evidence of gender. It records short observations with source quotes
and page references after every four pages with text, and flushes the remaining
pages at the end of a batch. Each checkpoint preserves earlier observations;
new scene summaries do not replace character or relationship history. Complete
evidence stays in the project; requests select relevant original source quotes when needed
to fit the context budget. Non-LLM translators ignore this feature.

At the end of a batch, an additional text-only review uses the available evidence
to correct earlier AI translations, including gender particles, pronouns and
speaker roles, and updates their text layout. It keeps manually edited text and
formatting. Text with custom inline formatting is left for manual review. This
adds translation requests and takes extra time. The previous
AI translation is retained on the block. A failed review keeps completed work
and can be retried with **Review earlier translations** in **Story context**.

Use **Story notes** for confirmed corrections and voice preferences; generated
memory is shown read-only. **Rebuild memory** extracts evidence again from saved
source text in groups of four pages without changing translations; failed or
cancelled rebuilds leave previous memory intact. Editing OCR invalidates the
observations based on that source. For old projects without AI draft ownership
records, use **Retranslate selected pages** explicitly before retrospective
review; unknown or manually edited text is not overwritten automatically.

Use **Retranslate ▾ > Retranslate current page** or **Retranslate entire story** to replace translations with the currently selected model. The story option processes all project pages in order, regardless of the page-list selection, and skips pages without saved source text. It reuses OCR, text regions, artwork and existing story context; it does not rerun detection, OCR or cleaning. Completed pages are retained if a later request fails or you cancel. Explicit retranslation replaces manual translations too and uses API quota when an online provider is selected.

Right-click **Retranslate** on a text object or OCR region asks the selected AI model for three alternative phrasings in one request. A popup shows the source, current translation and three suggestions; select one and choose **Use translation**, or **Cancel** to keep the current text. Click anywhere on a suggestion card to select it; the selected card is highlighted. Source and current translation appear in separate compact rows. **Translate again** requests a new set in the same popup, with the previous suggestions supplied to discourage repetition. While waiting, selection and confirmation are disabled; Cancel remains available. A failed request keeps the existing choices. Keys 1–3 select, Enter applies, and Esc cancels. The dialog follows the app theme and scrolls for long text. Selection supports Undo/Redo and preserves the existing layout. Suggestions use the page's saved OCR dialogue, configured nearby-page context, story notes, glossary and available story memory; the page image is included when image input is enabled for that model. Traditional translators require switching to an AI model for suggestions. Empty or duplicate suggestions produce an error without replacing text; retry manually. Generating suggestions uses API quota even when the popup is cancelled.

**ภาษาไทย:** คลิกขวา **แปลใหม่** บนข้อความหรือกรอบ OCR เพื่อให้โมเดล AI ที่เลือกเสนอคำแปล 3 สำนวนในคำขอเดียว popup แสดงต้นฉบับ คำแปลปัจจุบัน และตัวเลือก เลือกหนึ่งรายการแล้วกด **ใช้คำแปลนี้** หรือ **ยกเลิก** เพื่อเก็บข้อความเดิม กดเลือกได้ทั้งการ์ด โดยการ์ดที่เลือกมีกรอบเน้น ต้นฉบับและคำแปลเดิมแยกเป็นคนละกรอบ ปุ่ม **แปลอีกครั้ง** ขอตัวเลือกชุดใหม่ใน popup เดิมและส่งตัวเลือกชุดก่อนให้โมเดลเลี่ยงสำนวนซ้ำ ระหว่างรอจะปิดการเลือกและยืนยัน แต่ยกเลิกได้ หากขอใหม่ไม่สำเร็จจะเก็บตัวเลือกเดิมไว้ ใช้ปุ่ม 1–3 เพื่อเลือก Enter เพื่อใช้คำแปล และ Esc เพื่อยกเลิก หน้าต่างใช้ธีมของแอปและเลื่อนได้เมื่อข้อความยาว เลือกแล้ว Undo/Redo ได้และคงการจัดวางเดิม ใช้ข้อความ OCR ทั้งหน้า บริบทหน้าข้างเคียงตามที่ตั้งค่า โน้ตเรื่อง อภิธานศัพท์ และ memory ที่มีอยู่ พร้อมภาพหน้าเมื่อเปิดใช้ภาพกับโมเดลนั้น บริการแปลที่ไม่ใช่ AI ต้องเปลี่ยนเป็นโมเดล AI เพื่อใช้ตัวเลือกนี้ หากคำตอบว่างหรือซ้ำกันจะแจ้งข้อผิดพลาดโดยไม่แทนข้อความ กดแปลใหม่เพื่อลองอีกครั้ง การขอคำแนะนำใช้โควต้า API แม้กดยกเลิก popup

Retranslating a text object, the current page, or the entire story preserves existing font sizes, fonts, positions, widths, rotations and scales. New dialogue wraps at the existing size instead of fitting again from the OCR region or rendering defaults. A longer translation may need manual adjustment; an orange **!** marks text that exceeds the previous area. Pages without text objects still receive their first layout using the current rendering settings.

**ภาษาไทย:** ปุ่ม **แปลใหม่ ▾** เลือกได้ระหว่าง **แปลใหม่หน้าปัจจุบัน** และ **แปลใหม่ทั้งเรื่อง** ตัวเลือกทั้งเรื่องแปลทุกหน้าในโปรเจกต์ตามลำดับโดยไม่ขึ้นกับหน้าที่เลือก และข้ามหน้าที่ไม่มีข้อความต้นฉบับ ใช้ OCR กรอบข้อความ ภาพ และบริบทเรื่องที่มีอยู่ ไม่ตรวจข้อความหรือทำความสะอาดภาพใหม่ หน้าที่แปลสำเร็จเก็บไว้แม้หน้าถัดไปล้มเหลวหรือกดยกเลิก การสั่งแปลใหม่จะแทนคำแปลที่แก้เองด้วย และใช้โควต้า API เมื่อเลือกบริการออนไลน์

การแปลใหม่เฉพาะข้อความ ทั้งหน้า หรือทั้งเรื่องจะคงขนาดตัวอักษร ฟอนต์ ตำแหน่ง ความกว้าง การหมุน และสเกลที่จัดไว้ ข้อความใหม่จะตัดบรรทัดตามขนาดเดิม หากยาวเกินพื้นที่จะแสดงเครื่องหมาย **!** สีส้มให้ปรับเอง หน้าที่ยังไม่มีข้อความจะจัดวางครั้งแรกตาม Settings

Undo/Redo uses the current page's history. Retranslating several pages or the entire story adds one entry for each completed page, including pages completed before cancellation or an error. Open a page to undo or redo its retranslation. Undo restores its translations and text layouts; it does not roll back story memory or API usage. Text edits and dragging, resizing or rotating text can also be undone after switching away from a page and returning. Undo history lasts for the current project session.

Undo/Redo ใช้ประวัติของหน้าปัจจุบัน การแปลใหม่หลายหน้าหรือทั้งเรื่องจะเพิ่มประวัติแยกให้แต่ละหน้าที่สำเร็จ รวมหน้าที่เสร็จก่อนยกเลิกหรือเกิดข้อผิดพลาด เปิดหน้านั้นเพื่อย้อนกลับหรือทำซ้ำคำแปลและการจัดวางข้อความ โดยไม่ย้อน memory ของเรื่องหรือการใช้ API การแก้ข้อความและการลาก ย่อขยาย หรือหมุนข้อความยังย้อนกลับได้หลังสลับหน้าไปแล้วกลับมา ประวัติ Undo อยู่เฉพาะรอบที่เปิดโปรเจกต์นี้

Retranslating multiple pages shows the current page filename, completed page count and a progress bar. Its final status distinguishes completion, cancellation and errors. Saved text objects are updated along with translations, including pages outside the current view. With automatic memory enabled, cleared or invalidated memory is rebuilt in groups of four source pages up to the page being translated; each completed checkpoint appears immediately, and the final smaller group is saved at the end. The memory panel shows waiting, updating, disabled or failed status separately from translation progress. A memory failure keeps successful translations and checkpoints.

**ภาษาไทย:** แปลใหม่หลายหน้าแสดงชื่อหน้าที่กำลังแปล จำนวนหน้าที่เสร็จ และแถบความคืบหน้า พร้อมผลว่าเสร็จ ยกเลิก หรือหยุดเพราะข้อผิดพลาด ข้อความที่ใช้แสดงบนหน้าถูกอัปเดตด้วย รวมหน้าที่ไม่ได้เปิดอยู่ เมื่อเปิด memory อัตโนมัติ ระบบสร้างข้อมูลที่ถูกล้างหรือหมดอายุจากข้อความต้นฉบับเป็นกลุ่มละ 4 หน้าจนถึงหน้าที่กำลังแปล แสดง memory ทันทีที่แต่ละกลุ่มสำเร็จ และเก็บกลุ่มสุดท้ายที่ไม่ครบ 4 หน้าเมื่อจบงาน แผง memory แยกสถานะรอครบกลุ่ม กำลังอัปเดต ปิดการใช้งาน และล้มเหลวออกจากความคืบหน้าการแปล หาก memory ล้มเหลวจะเก็บคำแปลและกลุ่ม memory ที่สำเร็จไว้

An inserted page with detected regions and saved OCR participates in whole-story retranslation even if it has never been translated. Pages with no saved text objects receive their first text layout using the current rendering settings; existing pages retain their layouts. Inserting a page preserves existing memory. One new source page can wait until the final memory flush if other pages already have valid checkpoints. Rebuild memory before retranslation when inserted early dialogue changes the interpretation of the story. Retranslation still leaves the artwork untouched; cleaning a newly added page is a separate operation.

**ภาษาไทย:** หน้าที่แทรกใหม่และมีกรอบพร้อม OCR จะรวมในการแปลใหม่ทั้งเรื่องแม้ยังไม่เคยแปล หน้าที่ยังไม่มีข้อความวางบนภาพจะสร้างข้อความครั้งแรกตามค่าจัดหน้าปัจจุบัน ส่วนหน้าเดิมใช้รูปแบบที่มีอยู่ การแทรกหน้าเก็บ memory เดิมไว้ ถ้ามีข้อความต้นฉบับใหม่เพียงหน้าเดียวและหน้าอื่นมี memory ที่ยังใช้ได้ หน้านี้อาจรอสร้าง memory ตอนจบงาน หากข้อความที่แทรกช่วงต้นเปลี่ยนความเข้าใจเรื่อง ให้สร้าง memory ใหม่ก่อนแปลทั้งเรื่อง การแปลใหม่คงภาพไว้ตามเดิม การล้างตัวอักษรบนหน้าใหม่เป็นอีกขั้นตอนหนึ่ง

## Text rendering

Translated text is rendered inside the detected text areas.

Text outlines follow the glyph contours with rounded joins in both the editor
and exported images, including Thai vowels and tone marks. Existing projects keep
their saved outline colors and widths; thick borders now appear smoother.

When automatic text fitting reaches the minimum font size and still cannot fit
the text inside the detected area, the editor shows an orange exclamation mark
on that text item. This review marker is excluded from saved images.

The font size field updates while dragging a horizontal text frame to resize it.
Type a size or use its arrows or mouse wheel to change it by 1 point.

Select text and use **Rotation** in Typography to type an angle in degrees,
or use its arrows or mouse wheel to change it by 1 degree. Positive angles rotate
clockwise; set 0 to straighten the text. With several text objects selected, the
angle applies to all of them. The field also follows dragging the rotation handle
and Undo/Redo. Rotation is preserved when saving and reopening a project.

The line spacing control beside the font size has arrow buttons, accepts typed values
below 1.0, and responds to the mouse wheel. A value of 1.0 is the standard spacing.

In Settings > Text Rendering, enable **เลือกฟอนต์ตามรูปแบบคำพูดอัตโนมัติ** to let an LLM
return a lettering role with each translation in the same request. The four presets
are normal dialogue, soft voice, thought/narration, and shout. Shouting is selected
only for clearly loud speech, regardless of whether the character is angry or excited.
The adjacent button edits each role's font. A manually selected font on a text box takes
priority and is saved with the project; **ใช้ฟอนต์อัตโนมัติ** restores the preset for
that box. Non-LLM translators and uncertain delivery use the normal preset, which
starts with the existing default font. A preset font without Thai glyphs falls back
to the selected base font.

## Gemini translation

1. Create a Gemini API key in [Google AI Studio](https://aistudio.google.com/apikey).
2. In **Settings > Translation > Google Gemini**, paste the key. Enable **Remember API keys on this computer** only if you want it retained in the application's local settings; otherwise enter it again after restarting.
3. Choose **Gemini-3.8-Flash**, **Gemini-3.5-Flash-Lite**, or **Gemini-3.1-Flash-Lite** in **Settings > Translation**. Then click **Test Connection** below the key to verify that the selected model can respond. This sends a short text request using API quota; the result appears below the button. Ollama remains the default for new installations.
4. For text-only translation, leave **Settings > Translation > Provide Image as Input to AI** off. Turn it on when you want the page image to help interpret speakers or artwork; images add input tokens and do not replace OCR.
5. Try a few pages first, check the translation and story memory, then translate the rest. Previously completed pages remain in the project when a request fails.

The top model selector follows the selected translator: Gemini shows the selected Gemini model, while Ollama restores its selectable models. Translation and automatic story memory both use the selected model. Flash-Lite models use minimal thinking; 3.8 Flash uses low thinking. Try a few pages to compare translation quality before translating a full story. Switching models does not guarantee that a blocked prompt will succeed.

Browsing pages during multi-page detection, OCR, or translation keeps each result attached to its own page. If an older project already contains another page's OCR, run detection and OCR again on the affected page, check its source text, then clear automatic memory and retranslate. Removing an image or clearing memory does not repair incorrect OCR stored on a remaining page.

**ภาษาไทย:** เมื่อสลับหน้าระหว่างตรวจจับ, OCR หรือแปลหลายหน้า ผลยังอยู่กับหน้าของมัน หากโปรเจกต์เดิมมี OCR ของหน้าอื่นปะปนอยู่ ให้ตรวจจับและรู้จำข้อความใหม่ในหน้าที่ผิด ตรวจข้อความต้นฉบับ แล้วล้าง memory อัตโนมัติและแปลใหม่ การลบภาพหรือล้าง memory ไม่ได้แก้ OCR ที่บันทึกผิดในหน้าที่ยังเหลือ

Gemini's last connection test is remembered separately for each model and key across restarts: green means passed, red means failed, yellow means testing or an HTTP 429 quota limit, and grey means untested. Switching the model or key displays the result for that combination, or grey until it is tested. Existing saved 3.8 Flash test results are preserved. This is a saved test result; it does not estimate remaining quota. Check your project's actual Tier 1 limits in AI Studio.

If Gemini returns no answer, the error reports its `promptFeedback.blockReason` or candidate `finishReason` when supplied, plus blocked safety categories when available. An empty response without feedback is reported as unspecified rather than assumed blocked. Whole-story retranslation identifies the failing page and preserves earlier completed pages and the failed page's existing translations. Blocked or empty HTTP 200 responses are not retried automatically. Google's built-in protections can still block requests despite the adjustable filter settings; changing billing tier does not remove those protections.

**ภาษาไทย:** หาก Gemini ไม่ส่งคำตอบ แอปแสดง `blockReason` หรือ `finishReason` และหมวดที่ถูกบล็อกเมื่อ API ระบุมา หากไม่ระบุเหตุผลจะแจ้งว่าคำตอบว่าง ไม่เดาว่าถูกบล็อก การแปลใหม่ทั้งเรื่องระบุหน้าที่ล้มเหลว เก็บหน้าที่เสร็จแล้วและคำแปลเดิมของหน้าที่ล้มเหลวไว้ โดยไม่ส่ง HTTP 200 ที่ถูกบล็อกหรือว่างซ้ำอัตโนมัติ การป้องกันบางประเภทของ Google ยังบล็อกได้แม้ปรับตัวกรองแล้ว และการเปลี่ยน tier ไม่ได้ปิดการป้องกันเหล่านั้น

**ภาษาไทย:** แถบโมเดลด้านบนแสดงรุ่น Gemini ที่เลือก และเมื่อกลับไป Ollama จะเลือกโมเดล Ollama ได้ตามเดิม ทั้งการแปลและ story memory อัตโนมัติใช้รุ่นที่เลือก รุ่น Flash-Lite ใช้ thinking ระดับ minimal ส่วน 3.8 Flash ใช้ low ควรลองไม่กี่หน้าเพื่อเทียบคุณภาพก่อนแปลทั้งเรื่อง การเปลี่ยนรุ่นไม่ได้รับประกันว่าคำขอที่ถูกบล็อกจะผ่าน

**ภาษาไทย:** ผลทดสอบล่าสุดจำแยกตามรุ่นและ API key แม้เปิดแอปใหม่: เขียวคือผ่าน แดงคือไม่ผ่าน เหลืองคือกำลังทดสอบหรือพบโควต้าเต็ม (HTTP 429) เทาคือยังไม่ได้ทดสอบ เมื่อเปลี่ยนรุ่นหรือคีย์จะแสดงผลของชุดนั้น หากยังไม่เคยทดสอบจะแสดงสีเทา ผลทดสอบ 3.8 Flash ที่บันทึกไว้เดิมยังใช้ได้ สถานะนี้ไม่ได้ประมาณโควต้าคงเหลือ ตรวจขีดจำกัด Tier 1 ของโปรเจกต์จริงได้ใน AI Studio

**ภาษาไทย:** สร้าง API key จาก Google AI Studio แล้ววางใน **การตั้งค่า > ขั้นสูง > Google Gemini** เลือก **Gemini-3.8-Flash**, **Gemini-3.5-Flash-Lite** หรือ **Gemini-3.1-Flash-Lite** ที่ **การตั้งค่า > เครื่องมือ > ตัวแปล** แล้วกด **ทดสอบการเชื่อมต่อ** ใต้ช่องคีย์เพื่อทดสอบรุ่นที่เลือก (ใช้โควต้า API) และดูผลใต้ปุ่ม หากแปลเฉพาะข้อความ ให้ปิด **จัดเตรียมภาพเป็นอินพุตให้ AI** ในหน้า LLMs ไว้ เปิดเมื่อต้องการให้ภาพช่วยตีความผู้พูดหรืองานภาพ เริ่มจากไม่กี่หน้าเพื่อตรวจคุณภาพก่อนแปลทั้งเรื่อง หากเลือก **บันทึกคีย์** คีย์จะถูกเก็บในค่าตั้งค่าของแอปบนเครื่องนี้

Gemini API billing and quotas are separate from Gemini chat subscriptions. Check your project's [API quotas](https://aistudio.google.com/usage?tab=rate-limit) and [API billing](https://ai.google.dev/gemini-api/docs/billing) before a full story. All text regions on a regular page share one translation request. Automatic story memory adds a request per group of four meaningful pages. At the end of a regular batch, retrospective review checks eligible AI translations across the project, including pages outside the selected batch. These requests and repeated context count toward API usage. Moxzk's automatic processing is not Google's discounted Batch API. Turning off **Keep source-backed memory and review batch translations automatically** stops memory updates and automatic review; already saved memory can still be sent as context. Use **Clear automatic memory** to remove it, or **Review earlier translations** to request review explicitly.

**ภาษาไทย:** ค่าใช้จ่ายและโควต้า Gemini API แยกจากสิทธิ์แชต Gemini ตรวจโควต้าและ billing ของโปรเจกต์ก่อนแปลทั้งเรื่อง ข้อความทุกกรอบในหน้าปกติรวมเป็นรีเควสแปลเดียว ส่วน story memory ใช้รีเควสเพิ่มทุกกลุ่ม 4 หน้าที่มีข้อความ เมื่อจบ batch ปกติ ระบบตรวจคำแปล AI ที่เข้าเงื่อนไขทั่วทั้งโปรเจกต์ รวมหน้าที่อยู่นอกชุดที่เลือก บริบทที่ส่งซ้ำก็นับเป็นการใช้งาน API การประมวลผลอัตโนมัติของ Moxzk ไม่ใช่ Google Batch API ที่ลดราคา การปิดตัวเลือก memory และตรวจคำแปลอัตโนมัติหยุดการอัปเดตและตรวจย้อนหลัง แต่ยังส่ง memory ที่บันทึกไว้เป็นบริบทได้ ใช้ปุ่มล้าง memory อัตโนมัติเมื่อต้องการลบ หรือปุ่มตรวจคำแปลย้อนหลังเมื่อต้องการสั่งตรวจเอง

When Gemini blocks a prompt, Moxzk keeps the latest blocked request in
`%TEMP%/Moxzk/diagnostics/gemini-last-blocked-request.json` and shows its location
in the error. It contains the actual submitted text, context, generation settings,
model and request hash, with API headers excluded and image bytes omitted.
Terminal logs identify translation and story-memory requests and include the same
hash for comparison with a later attempt. Only the latest blocked request is kept;
this diagnostic does not send another API request.

**ภาษาไทย:** เมื่อ Gemini บล็อกคำขอ แอปเก็บคำขอที่ถูกบล็อกล่าสุดไว้ใน
`%TEMP%/Moxzk/diagnostics/gemini-last-blocked-request.json` และแสดงตำแหน่งใน error
ไฟล์มีข้อความและบริบทที่ส่งจริง ค่าการสร้างคำตอบ โมเดล และรหัสเทียบคำขอ
ไม่เก็บ API key หรือข้อมูลภาพ ส่วน terminal แยกคำขอแปลกับคำขอสร้าง memory
พร้อมรหัสเดียวกันไว้เทียบกับรอบถัดไป เก็บเฉพาะคำขอที่ถูกบล็อกล่าสุด และไม่เรียก API เพิ่ม

## Ollama connections

Open **Settings > Translation** (or **Configure translation** beside the toolbar model
selector). Choose **Ollama**, then **Ollama Cloud (API key, no installation)**, enter
an API key and refresh/select a model. No Ollama installation is required for this
connection. **Test connection** sends a short inference request and uses API quota;
refreshing the model list does not prove that inference is available. Changing the
key, connection, host or model invalidates the displayed test result. Enable
**Remember API keys on this computer** to retain credentials across restarts.

Fresh configuration leads with Cloud; saved local/remote choices are retained.
Model suggestions are examples, not a promise of free access. Refresh the list
from the connected service. Generation controls are under **Show advanced options**.
Use the workspace **Story context** panel for story rules, glossary, notes and automatic
memory. Global translation preferences stay in Settings. Saving/recovery, image
processing and font defaults have their own settings categories.
When using Ollama on this computer, Moxzk starts the local Ollama service automatically
if it is stopped, then retries the model request. Cloud and remote connections are
never started as local processes.

## Origin and credits

Moxzk is derived from [Comic Translate](https://github.com/ogkalu2/comic-translate). The `upstream` Git remote points to that project; review upstream changes before applying them because Moxzk's behavior and priorities differ.

The application also uses work from [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR), [RapidOCR](https://github.com/RapidAI/RapidOCR), [manga-ocr](https://github.com/kha-white/manga-ocr), [Pororo OCR](https://github.com/yunwoong7/korean_ocr_using_pororo), [Xiaomi-OCR-0](https://huggingface.co/xiaomi-research/Xiaomi-OCR-0) (Apache-2.0), [lama-cleaner](https://github.com/Sanster/lama-cleaner), and [dayu_widgets](https://github.com/phenom-films/dayu_widgets), among other dependencies. The optional Xiaomi runtime includes [Python Build Standalone](https://github.com/astral-sh/python-build-standalone), PyTorch and Transformers; their license metadata remains in the installed runtime. See [LICENSE](LICENSE) and dependency files for repository and package details.


## Desktop layout

The right inspector uses vertical tabs with icons along its right edge for Tools, Text layers, Search,
OCR review and Story context. Ctrl+F opens Search directly. Translation/batch
commands and manual page stages share a compact single toolbar row, with the
standard overflow menu on narrower windows. Panels remain
resizable so the page canvas can keep most of the workspace. Settings and
confirmation windows use normal dialog frames and standard action buttons;
closing Settings retains its existing save behavior. The dark/light color themes
remain, with shared readable UI typography independent of comic text formatting.
