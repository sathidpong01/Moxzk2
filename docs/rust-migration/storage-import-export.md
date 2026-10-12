#
> Scope ล่าสุดอยู่ใน [USAGE_SCOPE.md](USAGE_SCOPE.md): PDF/PSD/formats อื่นไม่เป็น requirement ของ Rust รุ่นแรก; เก็บภาพ/ZIP, AI translation และ mxpr. รายงานนี้เป็น source catalog ของแอปเดิม ใช้ retained rows ตาม scope ล่าสุด.
 ProjectStorage, import/export และ Windows delivery

สำรวจ source ที่ commit `c1701f1f40d13ac8c3c38929bcdfb01de5e73fc5`, 12 ตุลาคม 2026 งานนี้เป็นแผน ยังไม่ได้โหลดข้อมูลส่วนตัว ทดสอบ GUI หรือสร้าง Rust executable

## 1. พฤติกรรมที่ต้องรักษา

ตัว desktop ใช้ `Moxzk.image_files`, `image_states`, `image_patches`, histories และ controller เป็น live state (`controller.py`, `app/controllers/projects.py`) ส่วน `ProjectSession` เป็น headless model มี shim เชื่อม serializer เดิม (`app/projects/session.py:299`, `storage.py:95`) ตาม `GLOSSARY.md` จึงไม่ควรทำ Rust model ที่คัดลอก state สองชุดแล้วพยายาม sync กัน

Rust ควรมี ProjectSession เป็นเจ้าของ PageState, PageId, TextBlock, text objects, InpaintPatch, StrokeData และ revision เพียงแห่งเดียว UI เก็บ selection/viewport/widget state ที่ไม่เป็นเอกสาร อ้างอิงด้วย IDs; การเปลี่ยนหน้าไม่ทำให้เนื้อหาสูญหาย

ทะเบียนทุก callable พร้อมเลขบรรทัดอยู่ใน [function-inventory.csv](function-inventory.csv) และ [JSON](function-inventory.json) ตารางข้างล่างรวม callable ที่ทำงานเดียวกันเป็นพฤติกรรมและ test surface ไม่ใช่เสนอ rewrite ตามจำนวน function

| ID | ความสามารถ / callable ที่พบ | งานย้ายและ invariant | Acceptance ที่ต้องทำ |
|---|---|---|---|
| IO01 | `FileHandler.prepare_files` (`modules/utils/file_handler.py:62`) | import/append ภาพและ containers ตามลำดับเดิม รักษา source/chapter label แยกจาก temporary path | import ภาพหลายโฟลเดอร์, append, ชื่อไทย, Unicode, ชื่อซ้ำ |
| IO02 | `list_archive_image_entries` (`archives.py:144`) | CBZ/ZIP/EPUB, CBR/RAR, CBT/TAR, CB7/7Z, PDF; index แล้ว materialize lazily | corpus ทุก container, natural sort หน้า 2/10, nested names |
| IO03 | EPUB ใน `list_archive_image_entries` | ปัจจุบันอ่านภาพใน ZIP แล้ว natural sort ไม่อ่าน EPUB spine; ต้องรักษาพฤติกรรม baseline ก่อน ปรับ spine เป็น improvement แยก | EPUB ที่ spine ต่างจาก filename ยืนยันผลปัจจุบันและผลที่เลือกไว้ |
| IO04 | `_get_cached_pdf`, `_get_pdf_page_image_bytes`, `_materialize_pdf_page*` (`archives.py:78,124,372,390`) | PDF ใช้ embedded image ถ้าเข้าเงื่อนไข มิฉะนั้น render หน้า; cache/lock/close อายุเอกสาร | image-only PDF, vector/text page, rotation, RGB/gray, PDF เกิน 100 หน้า |
| IO05 | `_register_lazy_source`, `ensure_prepared_path_materialized`, `pre_materialize` (`file_handler.py:16,34,140`) | หน้าแรกพร้อมเร็ว, lazy entries, pre-materialize ทั้งชุดเมื่อเหมาะสม; ไม่มี dependency กับ Qt | เปิด archive ใหญ่ไม่แตกทุกหน้า; สลับหน้า/ประมวลผล/บันทึกผ่าน path เดียวกัน |
| IO06 | `ImageStateController` (`app/controllers/image.py`) | page insert/reorder/remove, thumbnail and loaded state, skip/languages ต่อหน้า | drag หน้าโหลดเก่า, insert ระหว่างรายการ, undo/reorder, ไม่มีสลับ state ระหว่างหน้า |
| IO07 | `PageState.from_dict/to_dict` (`app/projects/page.py:116,99`) | PageId ไม่ผูกชื่อหรือ index, extra_fields เก็บข้อมูลที่ยังไม่รู้จัก | rename/reorder/save/load IDs และ unknown fields คงเดิม |
| IO08 | `ProjectSession.add_page/remove_page/reorder_pages/get_page` (`session.py:125,167,183,200`) | ใช้แนวคิดและ invariants เดิม แต่ไม่พอร์ต dictionary shim เป็น Rust live model | duplicate paths, IDs, selection หลังลบหน้า, dirty revision |
| IO09 | `save_state_to_proj_file`, `load_state_from_proj_file` (`project_state.py:43,62`) | header sniff SQLite vs ZIP legacy, `.mxpr` ไม่จำแนกตามนามสกุลอย่างเดียว | legacy ZIP/state.msgpack, SQLite รุ่นปัจจุบันและ interim |
| IO10 | `is_sqlite_project_file`, `_init_schema` (`project_state_v2.py:26,45`) | meta/project_manifest/page_state/project_state/blobs/source_fingerprints/batch_report | reader Rust รับ tables เก่า/ใหม่ตาม fixture, malformed/missing tables แจ้งชัด |
| IO11 | `save_state_to_proj_file_v2` (`project_state_v2.py:230`) | transaction, SHA256 dedupe blobs, page rows, no payload pileup in RAM | save ซ้ำไม่สร้าง blobs ซ้ำ; edit หน้าเดียว, failure rollback, Cancel |
| IO12 | `register_lazy_blob_path`, `ensure_lazy_blob_materialized` (`project_state_v2.py:172,187`) | blobs lazy, atomic temporary output, source mapping ผูก project file lifecycle | เปิดสองโปรเจกต์ชื่อภาพเหมือนกัน, rename .mxpr, remove external originals |
| IO13 | `_materialize_from_manifest_and_pages` (`project_state_v2.py:492`) | original page order, history references, patches, story context, current page, paths remap | self-contained .mxpr ใช้ได้แม้ source archive ถูกย้าย |
| IO14 | `_load_from_legacy_state_blob`, `_remap_batch_report_paths_for_loaded_project` (`project_state_v2.py:691,655`) | อ่าน interim state_blob และ remap report paths เป็น IDs/source labels | old report เปิดหน้าเสียได้ถูกหน้าหลังโหลด |
| IO15 | `ProjectEncoder/Decoder` (`parsers.py:9,129`) | neutral decoder ของ typed MsgPack, ไม่โหลด Qt/Python class | ครบ tags ตามหัวข้อ 2; unknown tag คงข้อมูล |
| IO16 | `initialize_autosave`, `notify_project_dirty_revision_changed`, `autosave_project` (`projects.py:164,364,376`) | autosave toggle/interval, typing debounce 800ms, flush pending edit, no parallel writers | edit ระหว่าง save ไม่ mark clean ผิด revision; continuous typing |
| IO17 | `_on_batch_page_done` (`projects.py`) | checkpoint หลังผลแต่ละหน้า, coalesce retrigger while save pending | batch หลายหน้า, cancel, process crash, restart เห็นผลที่ commit แล้ว |
| IO18 | recovery functions (`projects.py:_recovery_project_path`, `prompt_restore_recovery_if_available/restore_recovery_project`, `clear_recovery_checkpoint`) | recover/discard พฤติกรรมชัดเจน; failure ไม่ลบ checkpoint เดียวที่เหลือ | kill หลัง edit, restart, choose recover/decline, corrupt snapshot |
| IO19 | `run_save_proj`, `thread_save_project`, `thread_save_as_project` (`projects.py:1173,1346,1359`) | Save / Save As, callbacks, dirty guard; snapshot immutable ก่อนเขียน | Save As เปลี่ยน destination ไม่เสีย old file; dialog cancel ไม่ clean |
| IO20 | `thread_change_project_file`, `_move_project_file`, `_same_volume` (`projects.py:1206,1289,1328`) | เปลี่ยนที่อยู่ file พร้อม remap lazy blobs/locks; Windows same/cross volume | relocate ต่าง drive, access denied, repeated same path |
| IO21 | recent/pin functions (`projects.py:76–155`) | recent entries, pinned state, missing-file UX; reading ไม่เปิดทุก document | migrate recents, missing drive, Unicode paths |
| IO22 | `_build_export_plan`, `_group_page_indices`, chapter dialog (`projects.py:888,927`, `export_chapters_dialog.py`) | export group names, owner page order, unique filenames, override chapter labels | chapters ชื่อซ้ำ/อักขระ Windows ห้ามใช้, page reorder |
| IO23 | `save_and_make_worker` (`projects.py:934`) | frozen page state → patches + text + repair → images → container, progress/error summary | output จำนวนหน้าเท่าที่สำเร็จและแจ้ง skipped pages, cancellation ไม่ขายไฟล์ partial เป็น complete |
| IO24 | `ImageSaveRenderer` (`app/ui/canvas/save_renderer.py`) | composition ตรง editor, ไม่ save selection/search highlights/masks | compare rendered artifacts, no transient overlays, invisible text |
| IO25 | `make_cbz/make_cb7/make_pdf/make` (`archives.py:431,442,454,496`) | ZIP/CBZ, CB7, PDF output จริง; ไม่สัญญา RAR/TAR/EPUB writer ที่เดิมไม่มี | reopen ทุก output, page dimensions/order, PDF JPEG passthrough |
| IO26 | `export_psd_pages`, `_build_patch_layer`, `_build_text_layer` (`psd_exporter.py:62,160,194`) | editable PSD: base/patch/text, style runs/paragraphs, outlines, rotation/direction, UTF-16 offsets | reopen own PSD + Photoshop/independent parser + re-edit/save |
| IO27 | `_extract_text_runs`, `_apply_style_runs`, `_extract_outline_spans` (`psd_exporter.py:256,465,534`) | per-range rich text, outline coverage, default/faux styles, paragraph controls | Thai+emoji mixed bold/color/outline, multiline, overlapping spans |
| IO28 | font/PostScript mapping (`psd_exporter.py:853–955`, `psd_importer.py:880–981`) | registered/system font names + imported files preserve requested vs resolved faces | missing font fallback แสดงเหตุผล, export ไม่ rename family silently |
| IO29 | `import_psd_files`, `_read_single_psd`, `_classify_psd_document` (`psd_importer.py:39,78,112`) | reconstruct known Moxzk layers; flatten unsupported image content พร้อมแจ้งข้อจำกัด | own PSD editable, external PSD smart objects/masks/blending cases |
| IO30 | `_collect_unsupported_import_features` (`psd_importer.py:139`) | unsupported remains user-visible; ไม่อ้าง PSD fidelity เทียบ Photoshop ทั้งหมด | warnings ถูกชนิด, source untouched |
| IO31 | `SettingsPage.save_settings/load_settings` (`settings_page.py:380,455`) | preferences ใน `QSettings("Moxzk","Moxzk")`, migrate native registry/data files | profiles languages/theme/tool/model/threshold/font defaults preserved |
| IO32 | credentials (`settings_page.py:268,410–450`) | Ollama OS keyring เดิม; Custom/Gemini บางค่าปัจจุบัน persist ใน QSettings, อ่านและย้าย secrets โดยไม่ log | save_keys false ลบ/ไม่ persist, access failure usable, no plaintext new storage |
| IO33 | `get_user_data_dir`, `get_default_project_autosave_dir` (`paths.py:5,35`) | current app data and Documents paths, imported fonts/models/recovery remain discoverable | Windows account ชื่อไทย, denied folder, Documents redirected |
| IO34 | `_extract_project_file`, `_try_forward_to_existing_instance`, `FileOpenEventFilter` (`moxzk.py:17,49,75`) | .mxpr shell open, single-instance activate/open forwarding; use Windows IPC | double-click when closed/open, simultaneous open, Unicode spaces |
| IO35 | LoadingWorker + runtime configure (`moxzk.py`, `runtime.py`) | responsive startup, lazy dependencies, explicit errors | no Python installed/no internet first start; models absent UI still opens |
| IO36 | `packaging/build.ps1`, `moxzk.spec`, `Moxzk.iss`, `smoke_bundle.ps1` | replace PyInstaller with Cargo release staging + existing Inno concept; correct icons/.mxpr association | fresh Windows user standard privileges, upgrade, uninstall preserves user data |
| IO37 | `ClientCatalog.fallback/load` (`app/catalog.py:19`) | available engines/languages/default rendering local catalog ไม่เปลี่ยนเป็น remote account requirement | offline startup and selected model capabilities consistent |
| IO38 | trash/temporary/cache cleanup (`image.py`, `file_handler.py`, `archives.py`) | delete project page ≠ destroy source file; safe disposable temp lifecycle | remove page/source อยู่ครบ, close project releases DLL/file locks |

คำว่า “port” ในตารางรวมการแทนด้วย native Rust/library; ไม่แปลว่าต้องคง Python implementation หรือชื่อ helper ทั้งหมด

## 2. รูปแบบ `.mxpr` และลำดับ compatibility

### Read contract

1. **ZIP legacy:** `state.msgpack` และ images/patches ใน archive ตาม `project_state.py` อ่านได้ใน Rust โดย ZIP + MsgPack parser, ไม่ใช้ Python deserialization
2. **SQLite interim:** `project_state.state_blob` ใช้ fallback ตาม `_load_from_legacy_state_blob`
3. **SQLite ปัจจุบัน:** `project_manifest.manifest_blob`, `page_state.row_blob`, SHA256 `blobs`, `source_fingerprints`, `batch_report`
4. Meta version เป็นข้อมูล format; ต้องยืนยันจาก fixtures/table/manifest จริง ไม่ตีความเลข release 2.8.14 เป็น schema version

MsgPack tags เดิมจาก `parsers.py`: `numpy.ndarray` (raw bytes/shape/dtype รวม endianness), `numpy.scalar`, `textblock`, `qcolor` (`#AARRGGBB`), `qpainterpath` (M/L/C string), `alignmentflag` (Qt bits), `layoutflag` (Qt enum), `tuple`, `selection_outline_info`, `datetime` ISO8601. ต้อง map ตัวเลข Qt เป็น neutral enum อย่าง explicit ไม่ cast ไป enum Rust โดยบังเอิญ

`TextBlock` serialize `__dict__` ทั้งหมด จึงต้องเก็บ extra fields เช่น story facts/AI ownership ใน compatibility representation ถึงยังไม่เข้าใจ ไม่ตัดด้วย struct whitelist ที่แคบเกินไป. Qt rich HTML ไม่ใช่ web DOM ทั่วไป: ทำ parser สำหรับ subset ที่ source exporter/editor สร้างจริง เก็บ original bytes alongside canonical text/style runs เพื่ออธิบาย conversion และ rollback

### Write contract / old app still works

**ระยะแรก:** เขียนสำเนา `.mxpr` ที่ Python 2.8.14 เปิดกลับได้ก่อน โดยคง current schema/tags เท่าที่รองรับ UI Rust ไม่มี Webtoon แต่ legacy fields ไม่ถูกทำลาย ทำ bidirectional corpus test Python→Rust→Python และ Rust→Python→Rust; bitmap equality และ semantic structure ต่างจาก bytes equality

**ถ้า rich text/IDs ต้องเปลี่ยน format:** แยก deliberate schema decision หลัง spikes เท่านั้น ห้าม overwrite old document เป็น format ใหม่เงียบ ๆ. เปิดแบบ import/copy-to-new ชื่อไฟล์แยก, backup และ migration report. Native Rust reader ยังคงอ่าน legacy; reverse compatibility ต้องบอกว่า field ไหน represent ไม่ได้ก่อน Save. ถ้าทำย้อนกลับไม่ได้ให้ Save new project พร้อมเก็บ old source แทนสัญญา compatibility ที่ทำไม่ได้

### Atomicity and ownership

- Saving จาก immutable snapshot tagged Dirty Revision; writer commit revision N แล้ว UI revision N+1 ต้องยัง dirty
- SQLite writer เดียวต่อ project, bounded blob buffers, cancel ก่อน publish, transaction rollback; new file/temp replacement + Windows file-lock handling
- Content fingerprint ต้องระวัง identical size/mtime ที่เนื้อหาเปลี่ยน; invalidate cache เมื่อ source ownership/revision เปลี่ยน ไม่อ้าง hash cache เป็น content proof ทุกครั้ง
- PageId และ text `object_id` ไม่เปลี่ยนเมื่อ temp path/chapter order เปลี่ยน เก็บ deterministic mapping ของ legacy file path → ID ครั้งเดียว
- Undo history ที่ `.mxpr` มีคือ raster/history state; ต้องสำรวจ command-stack persistence จริงแยก ไม่สัญญา Qt QUndoStack ข้าม restart ถ้าเดิมไม่ได้บันทึก

## 3. ถอด Webtoon แต่เปิดงานเก่าได้

`webtoon_mode`, `webtoon_view_state` ที่อ่านใน `project_state.py:182` / `project_state_v2.py:591` เป็น compatibility data เท่านั้น. ไม่สร้าง continuous canvas / auto-switch / visible-area translation / chunk pipeline ใน Rust

ไฟล์เก่าส่วนใหญ่มี per-page `image_states.viewer_state`; นำมารายหน้า, reset viewer mode, preserve page order/source dimensions. งานข้ามขอบหน้า (`spanning text items`, strokes, patches) ต้องมี fixture จริงก่อนกำหนด conversion: page Y origins + horizontal centering offset + scaling + clipping ต้องแปลงอย่างเดียวกับ `ImageSaveRenderer.add_spanning_text_items` และ managers เดิม

ไม่ควรโยน object ข้ามหน้าไปหน้าเดียวแล้ว clip สูญเสียอีกครึ่ง: สร้าง per-page projections ที่แชร์ provenance/legacy object ID, crop artwork/patch slices ตามหน้าจริง และบันทึกผล conversion โดยเก็บ legacy payload. ถ้า editable text projection รักษารูปเดิมไม่ได้ ต้องแสดงปัญหาและเก็บต้นฉบับ/preview; อย่า flatten เงียบ ๆ หรือใช้ Python converter เป็น requirement ของ Rust app

ต้องพิสูจน์ first/last page, กว้างไม่เท่ากัน, object overlap 2+ pages, rotation, brush curve, already-normalized state, current page remap. ไม่รวม restore continuous viewport เพราะฟังก์ชันนี้ถูกยกเลิกโดยเจ้าของ

## 4. จุดที่ควรปรับปรุงระหว่างย้าย

| Recommendation | Evidence | Depth/locality และ deletion test |
|---|---|---|
| **Strong: one authoritative ProjectSession** | live controller dicts vs `session.to_moxzk_shim`/storage shim | ลบ duplication แล้ว invariant อยู่ใน document module; tests ผ่าน interface เดียวแทน fake controller หลายแบบ |
| **Strong: neutral ProjectStorage codec** | `parsers.py` imports Qt/text UI, writer requires Moxzk shape | เพิ่ม depth โดยซ่อน legacy tags/path/blob ownership; SQLite+legacy ZIP คือ adapter ที่มีการใช้งานจริง ไม่สร้าง hypothetical generic repository framework |
| **Strong: one export render contract** | PSD + save renderer + live canvas แยก font/runs/raster composition | layout/pixel result เดียว ใช้ CPU oracle และ UI overlay แยก; renderer seam ให้ editor/export ได้ leverage ร่วมกัน |
| **Worth exploring: EPUB reading order improvement** | list_archive reads image names only | ไม่รวมกับ parity silently; metadata/spine กำหนด ordering หลัง owner ยอมรับ behavior |
| **Strong: native credential storage for all secrets** | Ollama keyring แต่ Custom/Gemini QSettings | preferences migration และ secrets adapter แยก; ไม่มี secret ใน logs/project artifact |
| **Strong: explicit partial export report** | export catches load error then continues | ทำผลลัพธ์ successes/skips/errors ชัดเจน ตรวจ output pages กับ selected order; ไม่ซ่อน failure ใน stdout |

## 5. สิ่งที่ยังไม่ได้ทดสอบ

- `.venv` ไม่มีใน checkout นี้ จึงยังไม่ได้รัน Python GUI/tests/installer เป็น runtime baseline
- ยังไม่มี corpus `.mxpr` เก่าของเจ้าของที่ตรวจ live; inventory นี้ไม่ใช่ certification ของ historical formats ทั้งหมด
- ยังไม่ได้ทดสอบ Rust readers/writers, native PDFium/7z/RAR behavior หรือ editable PSD round trip
- ไม่มีการบันทึก preferences, credentials, project files หรือเรียก paid/cloud models ในรอบสำรวจนี้

เลือก dependencies/license/MSRV จาก [Photocraft และ stack research](photocraft-and-stack.md) และผ่าน feasibility spike ก่อนล็อก Cargo dependencies
