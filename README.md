# Moxzk

> Rust migration is paused by the owner as of 21 October 2026. Work is preserved on `codex/rust-migration-paused-2026-10-21`; see [the checkpoint status](docs/rust-migration/STATUS.md) for completed checks, known failures and unfinished source. The native checkpoint is not a release.

Moxzk is a personal Windows application for translating and editing comics, manga, and webtoons. It is based on [Comic Translate](https://github.com/ogkalu2/comic-translate), but its features and interface follow the owner's own workflow. The interface targets English and Thai. This repository is not a cross-platform public distribution of the upstream project.

## Direction

There is no fixed feature roadmap. Features can be added, changed, or removed when the owner's workflow calls for it. [AGENTS.md](AGENTS.md) records the principles for making those changes; [GLOSSARY.md](GLOSSARY.md) records the core domain terminology used in the code.

Rust migration development follows [PLAN.md](docs/rust-migration/PLAN.md) and the
latest [USAGE_SCOPE.md](docs/rust-migration/USAGE_SCOPE.md). The first
[native CPU vision spike](rust/spikes/vision/README.md) is a separate development
executable. The legacy installer uses Python/Qt; an internal native Candidate
installer now exists, with clean Windows 10/11 and release acceptance still open.
See [native packaging and verification](packaging/native/README.md).
Native **Settings → Tools → Text recognition / OCR → Windows OneOCR** uses an isolated native
worker. It reads an existing validated Moxzk OneOCR cache or installed x64 Windows
Snipping Tool runtime. Missing or damaged runtimes produce an error; the Candidate
does not bundle or download Microsoft OneOCR DLLs/models. Source OCR preserves
manual translation/lettering and supports cancellation, undo/redo and v3 saving.
Synthetic GUI and legacy-engine comparisons pass; whole-chapter quality and
physical Windows input still require acceptance.
Native LLMs settings also restores **Provide Image as Input to AI** for
current-page translation, with Ollama vision capability checks and native image
preparation. See the [image contract and proofs](docs/rust-migration/TRANSLATION_IMAGES.md)
for behavior, limits and remaining acceptance work.
Native **Search** now searches source/translation occurrences on the current
page or throughout the story. Results navigate to the matching page and region;
Replace/Replace All preserve rich styles and support one undo across pages.
See [native search behavior and proofs](docs/rust-migration/SEARCH_REPLACE.md).
Native **Story context** now loads and edits project rules, glossary and notes.
Use **Apply story context** to keep them in the document, then save a project copy
to retain them across launches. Undo/redo includes these edits; the next translation
uses changes before saving, and results started with an older context are rejected.
Invalid glossary input retains the draft and shows an error. See the
[manual Story contract and proofs](docs/rust-migration/STORY_CONTEXT.md).
**Rebuild story memory** now extracts source-backed observations for the whole
project. It preserves old memory until the complete job succeeds, supports Cancel
and one undo, and saves page evidence alongside the project. **Clear story memory**
also supports undo. The generated memory viewer is read-only. See the
[rebuild contract and proofs](docs/rust-migration/STORY_MEMORY.md); incremental
automatic memory and retrospective/OCR review flows are still being migrated.
After applying a manual text correction, native **Remember this correction for
this story** proposes one note or glossary entry. Review and edit its wording,
then Save or Cancel; only Save changes Story context and supports undo. Older
projects use a session baseline, while existing AI provenance stays intact.
See [reviewed correction behavior and proofs](docs/rust-migration/CORRECTION_GUIDELINES.md).
The [native manual editor slice](rust/app/README.md) now supports editable project
copies, page navigation, text/geometry corrections, undo and selected image/ZIP
export. Native ZIP export includes only checked pages whose final rendered image
differs from the original artwork; OCR/detection metadata alone does not qualify.
Single-image export remains available for the current page. The native editor also
supports PNG/JPEG/WebP project creation from empty startup, sidebar
font/style controls, manual text creation/deletion and linked TextBlock
content/undo for legacy projects. A background **Detect regions** action adds
regions with undo, exact-box deduplication, cancellation and stale-result checks;
region overlays stay out of exported images.
**OCR page** now uses the same worker with an explicit Manga/Paddle selector,
fills empty source regions only, preserves existing source/manual translations,
and applies one undo batch. Actual GUI/source/save/export checks pass for Manga
and Paddle; model quality and automatic script routing remain separate gates.
**Clean translated** uses LaMa/AOT on regions with source text and a renderable
translation. It preserves manual lettering and prior image patches, supports one
undo batch, cancellation and stale-result checks, and saves editable patch assets.
Both retained CPU routes pass GUI/source/save/export comparisons.
Tools now provides source and translation side by side. Apply edits the linked
canonical region and rendered text in one undo command; source-only changes
preserve the existing translation and lettering. Clicking an OCR-only region
edits its text without creating rendered lettering. AI baselines and prior
manual styles remain preserved through save/reopen.
The Text & Translation card now stores source/target language choices per page.
**Set for all** copies those defaults to every page while preserving existing
source text, translations, lettering and text undo/redo. Pending edits commit
before a language change, and older processing results cannot overwrite it.
Native **Settings → Tools** now selects the translator. **LLMs** holds global
translation rules, continuity and Ollama connection/model/generation preferences;
**Credentials** holds Gemini/Custom details and **Save Keys**. Click **Save** to
retain these across app launches. As in the original app, Custom URL/model are
saved only with Save Keys enabled. Ollama keys use Windows Credential Manager;
Gemini/Custom keys follow the existing QSettings storage. Translate reads these
settings and the current page languages. The workspace **AI Model** selector
syncs with Settings; choosing an Ollama model there saves that choice immediately.
**Refresh Models**, **Pull Model** and **Cancel** now work through an owned
background job, preserving typed choices and rejecting old responses after edits.
Isolated model/settings/language and88-page owner-copy regressions pass. One
synthetic real gemma4:31b-cloud translation also passes native exit/save/reopen/
image/ZIP checks. Incremental memory/correction/review, other settings categories, real model
management acceptance and full migration acceptance are still in progress.
**Translate** now connects the retained provider adapters to that worker and updates
canonical translations plus existing lettering in one undo command. Thai wrapping
uses native nlpo3/NewMM with the original dictionary. Synthetic GUI/source/export
checks and one real Ollama `gemma4:31b-cloud` translation pass. Windows auto-start
capture handling is corrected with an offline daemon regression; the original
test-run caveat is preserved in the migration ledger.
It remains a development build; remaining translation/story integration, original layout restoration, manual tools/settings and Windows
interactive acceptance are still in progress.

## What it does

- Import images, PDFs, EPUBs, and comic book archives.
- Detect text, run OCR, remove original lettering, translate, and render translated text on the page.
- Use automatic processing or make corrections manually in the editor.
- Save editable projects as `.mxpr` files and export finished pages or chapters.
- Use local translation with Ollama or configured online services. Some OCR and translation options require separate models, credentials, or downloads.

Manual **Recognize text (OCR)** fills only boxes with empty source text and reads
the original image before text removal. Adding a missed box on a translated page
keeps existing source text, manual corrections, and translations. This also applies
to Webtoon mode and selected pages. To recognize an existing box again, clear its
source text first.

**ภาษาไทย:** เมื่อเพิ่มกรอบข้อความที่ตกหล่นในหน้าที่แปลแล้ว คำสั่ง **ตรวจข้อความ (OCR)**
จะเติมเฉพาะกรอบที่ยังไม่มีต้นฉบับ โดยอ่านภาพก่อนลบตัวอักษรและเก็บต้นฉบับที่เคยตรวจ
หรือแก้ด้วยมือ รวมถึงคำแปลเดิมไว้ ใช้ได้ทั้งหน้าปกติ Webtoon และการเลือกหลายหน้า
หากต้องการตรวจกรอบเดิมใหม่ ให้ล้างข้อความต้นฉบับของกรอบนั้นก่อน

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

Run an appropriate `release/Moxzk-Setup-<version>.exe` from this checkout. The installer includes the application and its Python runtime. OCR and inpainting models may download on first use. Ollama is installed separately if you choose local model translation. NVIDIA CUDA and cuDNN libraries are downloaded when you enable GPU in Settings > Tools on a compatible system.

To build an installer, install PyInstaller in `.venv` and Inno Setup 6, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\packaging\build.ps1 -Version 2.8.14
```

The build script runs a bundle smoke check and places the installer in `release/`. Set `-Version` to the version being packaged.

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

Import pages or an existing `.mxpr` project, select the processing options, and use Automatic mode to process pages. Use Manual mode to correct detection, OCR, cleaning, translation, or lettering. After correcting text regions, switch to Automatic and select **Use existing text regions** before **Translate All** to continue from those regions; pages without regions are detected automatically. Save the project to keep editable work; export images or chapters when ready.

Drag supported page files from Windows Explorer into the page list to insert them between existing pages. A blue line shows the insertion point while dragging; drop above or below a page to choose its order. Dragging pages already in the list changes their order. Select pages in the list and press Delete to remove them from the project. When Windows OneOCR is selected, the recognized lines within a text region follow their positions on the image.

To add missed text to an already translated page, draw its region in Manual mode, then use Recognize, Translate, Segment, Clean, and Render. Segment keeps existing text objects and prepares the newly added regions for cleaning.

Use the right-side **Search** tab (or Ctrl+F) to find translated text across all images and replace one or all matches. The **Text layers** tab lists text objects under each image. Drag objects within an image to change their front-to-back order; click one to jump to it. Use **Add text** at the top of the **Tools** tab to place text manually near the center of the visible area of the current image. The new text can be moved and edited like other text objects. Layer order and manual text are saved in `.mxpr` projects. Layer dragging and manual text creation are available in regular page mode.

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
and text loaded when changing pages or scrolling in Webtoon mode. Selecting a
result shows its position in the list and selects that occurrence in the text
editor. Original text matches are highlighted in the source editor.
These temporary highlights are excluded from saved text and exported images.

**ภาษาไทย:** ในเครื่องมือค้นหา เลือกผลลัพธ์แล้วกด **แทนที่** เพื่อแก้เฉพาะคำนั้น
หลังแทนที่ ระบบจะเลือกผลลัพธ์ถัดจากคำที่เพิ่งแก้ ทั้งในกล่องเดียวกัน กล่องถัดไป
หรือหน้าถัดไป โดยเก็บคำที่ข้ามไว้ วนกลับไปผลลัพธ์แรกเมื่อถึงท้ายรายการเท่านั้น
ส่วน **แทนที่ทั้งหมด** ยังแก้ทุกผลลัพธ์ตามขอบเขตที่เลือก
รายการผลลัพธ์ไฮไลต์เฉพาะคำที่พบเป็นสีเหลือง บนภาพจะไฮไลต์ทุกคำที่ตรงกับคำค้น
ในทุกกล่องที่แสดงอยู่ รวมคำซ้ำในกล่องเดียวกัน และกล่องที่โหลดเมื่อเปลี่ยนหน้าหรือเลื่อน Webtoon
เมื่อเลือกผลลัพธ์จะแสดงลำดับและเลือกคำนั้นในช่องแก้ไขข้อความ ส่วนการค้นหาต้นฉบับ
ไฮไลต์ในช่องแก้ไขต้นฉบับ ไฮไลต์ชั่วคราวนี้ไม่ติดไปกับข้อความที่บันทึกหรือภาพส่งออก

## Project terminology and story memory

In Settings > LLMs, **Project translation context** keeps terminology and story notes
inside the `.mxpr` project. Add one glossary entry per line, for example
`Sakura -> ซากุระ # character name`. Only terms found in the current page's source
text are sent to the LLM. Duplicate or incomplete entries are flagged before
translation. The nearby-page context also applies to manual translation and
webtoon processing.

**General translation preferences (all stories)** in Settings > LLMs are saved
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

**ภาษาไทย:** ช่อง **แนวทางการแปลทั่วไป (ทุกเรื่อง)** ใน Settings > LLMs เก็บ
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

**Provide Image as Input to AI** in Settings > LLMs adds the page image to a supported AI translation request after Moxzk has detected and recognized the text. It gives the translator visual context, but does not rerun OCR or automatically correct recognized text. The setting is off by default, and a model without image support receives text only.

When translating with an Ollama vision model, this option also supplies the text
box positions and a labelled image of enlarged text crops in the same translation
request. The model can use the visible lettering to resolve OCR typos and the
full page to distinguish dialogue from thoughts and narration. This does not
change the saved OCR. Thai translation instructions preserve speaker perspective,
avoid unsupported gender or relationship assumptions, and favor natural phrasing
over literal idioms. Single-box translation also uses the other source dialogue
on that page as context without changing the other translations. These aids do
not guarantee that the model reads or interprets every line correctly.

For pages where OCR looks wrong, open the **OCR review** tab and choose **Read this page with Ollama**. Moxzk sends the original page and its current text boxes to the configured Ollama vision model. **Check selected text** sends a closer crop of one selected box. Compare the suggested readings with the current OCR, then accept individual corrections or all differences; accepting changes the source text and supports Undo. Use **Translate corrected text** to update only the accepted blocks. Possible missing text appears in the list; select an entry and choose **Add missing text** to create a movable text object, then translate it. OCR review is available in page view and runs only when requested, independently of **Provide Image as Input to AI**.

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
2. In **Settings > Advanced > Google Gemini**, paste the key. Enable **Save Keys** only if you want it retained in the application's local settings; otherwise enter it again after restarting.
3. Choose **Gemini-3.8-Flash**, **Gemini-3.5-Flash-Lite**, or **Gemini-3.1-Flash-Lite** in **Settings > Tools > Translator**. Then click **Test Connection** below the key to verify that the selected model can respond. This sends a short text request using API quota; the result appears below the button. Ollama remains the default for new installations.
4. For text-only translation, leave **Settings > LLMs > Provide Image as Input to AI** off. Turn it on when you want the page image to help interpret speakers or artwork; images add input tokens and do not replace OCR.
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

Gemini API billing and quotas are separate from Gemini chat subscriptions. Check your project's [API quotas](https://aistudio.google.com/usage?tab=rate-limit) and [API billing](https://ai.google.dev/gemini-api/docs/billing) before a full story. All text regions on a regular page share one translation request. Automatic story memory adds a request per group of four meaningful pages. At the end of a regular batch, retrospective review checks eligible AI translations across the project, including pages outside the selected batch. These requests and repeated context count toward API usage. Moxzk's automatic processing is not Google's discounted Batch API. Webtoon chunks currently use saved memory without creating new automatic memory. Turning off **Keep source-backed memory and review batch translations automatically** stops memory updates and automatic review; already saved memory can still be sent as context. Use **Clear automatic memory** to remove it, or **Review earlier translations** to request review explicitly.

**ภาษาไทย:** ค่าใช้จ่ายและโควต้า Gemini API แยกจากสิทธิ์แชต Gemini ตรวจโควต้าและ billing ของโปรเจกต์ก่อนแปลทั้งเรื่อง ข้อความทุกกรอบในหน้าปกติรวมเป็นรีเควสแปลเดียว ส่วน story memory ใช้รีเควสเพิ่มทุกกลุ่ม 4 หน้าที่มีข้อความ เมื่อจบ batch ปกติ ระบบตรวจคำแปล AI ที่เข้าเงื่อนไขทั่วทั้งโปรเจกต์ รวมหน้าที่อยู่นอกชุดที่เลือก บริบทที่ส่งซ้ำก็นับเป็นการใช้งาน API การประมวลผลอัตโนมัติของ Moxzk ไม่ใช่ Google Batch API ที่ลดราคา โหมด webtoon ใช้ memory เดิมแต่ยังไม่สร้าง memory อัตโนมัติใหม่ การปิดตัวเลือก memory และตรวจคำแปลอัตโนมัติหยุดการอัปเดตและตรวจย้อนหลัง แต่ยังส่ง memory ที่บันทึกไว้เป็นบริบทได้ ใช้ปุ่มล้าง memory อัตโนมัติเมื่อต้องการลบ หรือปุ่มตรวจคำแปลย้อนหลังเมื่อต้องการสั่งตรวจเอง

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

Direct Ollama Cloud offers the six model names shown in the account's Free usage
credits list as suggestions. The list is still refreshed from the connected account.
When using Ollama on this computer, Moxzk starts the local Ollama service automatically
if it is stopped, then retries the model request. Cloud and remote connections are
never started as local processes.

## Origin and credits

Moxzk is derived from [Comic Translate](https://github.com/ogkalu2/comic-translate). The `upstream` Git remote points to that project; review upstream changes before applying them because Moxzk's behavior and priorities differ.

The application also uses work from [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR), [RapidOCR](https://github.com/RapidAI/RapidOCR), [manga-ocr](https://github.com/kha-white/manga-ocr), [Pororo OCR](https://github.com/yunwoong7/korean_ocr_using_pororo), [lama-cleaner](https://github.com/Sanster/lama-cleaner), and [dayu_widgets](https://github.com/phenom-films/dayu_widgets), among other dependencies. See [LICENSE](LICENSE) and dependency files for repository and package details.
