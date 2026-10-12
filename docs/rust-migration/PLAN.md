# แผนย้าย Moxzk จาก Python/Qt ไป Rust

วันที่สำรวจ: **12 ตุลาคม 2026** • Baseline: **2.8.14 / `c1701f1f40d13ac8c3c38929bcdfb01de5e73fc5`** • Branch: **`codex/rust-migration-plan`**

## 1. ข้อสรุปและขอบเขตที่เจ้าของกำหนด

เป้าหมายคือ **แอปปลายทางไม่มี Python runtime** โดยรักษา workflow ที่เจ้าของใช้จริง: import ภาพ → detect/OCR หลายภาษา → clean → แปล AI/local/online → แก้ข้อความและตำแหน่ง → save/reopen `.mxpr` → export ภาพที่แก้แล้วเป็น ZIP หรือเฉพาะบางภาพ. เจ้าของยืนยัน ZIP มีเฉพาะภาพที่แก้แล้ว ไม่ต้องแนบ originals. **Webtoon mode ถูกยกเลิก** และ **PDF/PSD/comic/archive formats อื่นอยู่นอกขอบเขต Rust รุ่นแรก**. ดู [ขอบเขตจากการใช้งานจริง](USAGE_SCOPE.md) ซึ่งแทน requirement ทุก format ในรายงานสำรวจเดิม

แนะนำ Rust desktop แยก executable จากแอป Python เดิม ใช้ `egui/eframe` เป็นตัวเลือกแรกสำหรับ shell, ใช้แนวทาง canvas/text/command จาก Photocraft และ `Parley` เป็น candidate สำหรับ text layout. ยังไม่ล็อก toolkit จนผ่าน Thai/IME/text placement และ `.mxpr` style preservation gates. ไม่ต้องพิสูจน์ editable PSD ก่อนเริ่มแล้ว และไม่ต้องรวม PDFium/Photoshop format adapters ใน runtime รุ่นแรก. Rust ไม่ทำให้โมเดล OCR/cleaning, native ORT/CUDA หรือ decoded pixels เล็กลงโดยอัตโนมัติ; เป้าหมาย no-Python กับเป้าหมายลด RAM/latency ต้องมี acceptance คนละรายการ

**ไม่แนะนำ rewrite ทุกไฟล์หรือ fork Photocraft ทั้งแอป.** ใช้ document model, command execution, CPU reference compositor, selective GPU acceleration และ text engine เป็นแบบอย่าง แล้วสร้างเฉพาะ module ที่ Moxzk ต้องใช้. Photoshop tools/ICC/adjustment layers/24-crate architecture ไม่ใช่ requirements ของ Moxzk

งานรอบนี้สร้างเอกสารและทะเบียน source พร้อมอัปเดต Matt skills และติดตั้ง Rust skills ตามคำสั่งเพิ่มเติมของเจ้าของ ยังไม่เปลี่ยน implementation, ลบ Webtoon จากแอปปัจจุบัน, ย้ายข้อมูลส่วนตัว, build installer, commit หรือ push

ตรวจ toolchain ที่ติดตั้งแล้ว: `rustc 1.97.1`, `cargo 1.97.1` สูงกว่า MSRV 1.95 ของ Photocraft revision ที่อ่าน. ยังไม่ได้ build จึงไม่ยืนยัน linker, native SDK/DLL หรือ Cargo dependency compatibility ของ workspace ใหม่

### 1.1 แนวทางที่ยืนยันหลังทบทวน OCR → clean

**Rust ทั้งแอป + โมเดลเดิมผ่าน native runtime + ไม่มี Python ในเครื่องผู้ใช้** เป็นแนวทางหลัก. Rust รับผิดชอบ UI/document/storage/translation/export และโค้ดเตรียมภาพ/อ่านผลโมเดล; ใช้ ONNX Runtime หรือ native DLL ที่จำเป็นต่อ engine เดิม. No-Python ไม่ได้หมายถึงทุก dependency ต้องเขียนด้วย Rust ล้วน และไม่ใช่โครงการเขียน neural-network runtime หรือระบบฝึกโมเดลใหม่.

- เริ่มจาก detector/OCR และ LaMa/AOT ที่ workflow ต้องใช้ โดยรักษา model artifacts, language dictionaries, preprocessing/postprocessing, geometry และ mask/composition ของเดิม. Source มีเส้นทาง ONNX แล้ว แต่ยังต้องพิสูจน์ native inference; ไม่เปลี่ยนโมเดลหรือ clean algorithm เพื่อให้ port ง่ายโดยไม่มีผลเทียบและการตัดสินใจของเจ้าของ.
- Windows OneOCR ใช้ native binding/helper เมื่อเป็น engine ที่ต้องรักษา. Wrapper ที่เป็น open source ไม่ได้ให้สิทธิ์แจก DLL/model ของ Microsoft โดยอัตโนมัติ; ตรวจแหล่งที่มา รุ่น ABI และเงื่อนไขของ artifact จริงก่อน package.
- Python release เดิมใช้เป็น development oracle. Python สำหรับ export/เตรียมโมเดลอยู่เฉพาะเครื่องพัฒนา ไม่เป็น runtime dependency. Python worker/embedded interpreter ไม่เป็น architecture หลักหรือ fallback ที่ทำให้ final gate ผ่าน; หากต้องใช้ระหว่างทดลอง ให้ระบุงานและเงื่อนไขถอดออกก่อน release.
- Photocraft ใช้ศึกษา document/commands/canvas/masks/manual repair/text. Patch-based inpainting/remove ของ Photocraft เป็น candidate เพิ่มเติม ไม่แทน OCR หรือ LaMa/AOT เดิมโดยอัตโนมัติ. ตรวจ code license และ model weights แยกตาม artifact/revision ก่อนนำมาใช้; การ port ไม่ยกเลิก notice/license obligations.
- วัดความเร็ว RAM/VRAM และขนาด package จริง. รักษาโมเดล/runtime เดิมอาจไม่ได้ลด inference cost แม้ตัด Python ได้แล้ว.

**ลำดับตัดสินใจก่อนสร้างแอปเต็ม:** (1) Rust detector/OCR/clean บน CPU และ corpus เดียวกับ Python → (2) Thai/IME/vertical text/canvas prototype → (3) `.mxpr` read/save-copy/reopen พร้อมข้อมูลเดิม → (4) รวม workflow import/detect/OCR/translate/clean/edit/undo → (5) selected-image/ZIP export → (6) required GPU profiles, bounded batch, recovery และ clean-machine installer. ทั้งสามข้อแรกเป็น feasibility gates; ส่งมอบ editor/export ของไฟล์เก่าได้ก่อน vision integration แต่ไม่ข้ามการพิสูจน์โมเดลก่อนลงทุน UI เต็ม. อ่านลำดับนี้ร่วมกับ work packages P0–P7 ใน §8.

## 2. วิธีอ่านเอกสารและระดับหลักฐาน

| เอกสาร | ใช้ทำอะไร |
|---|---|
| [PLAN.md](PLAN.md) | ขอบเขต, architecture direction, phases, dependencies, gates และจุดตัดสินใจ |
| [USAGE_SCOPE.md](USAGE_SCOPE.md) | ขอบเขตล่าสุดจากการใช้งานจริง 2 สัปดาห์, formats ที่ไม่ย้าย และผลตรวจ save จริง |
| [passing-love-structure.json](fixtures/passing-love-structure.json) | Read-only audit ของ Passing love.mxpr: counts/schema/blob integrity โดยไม่เผยข้อความหรือ embedded paths |
| [SKILLS_AND_ARCHITECTURE.md](SKILLS_AND_ARCHITECTURE.md) | ผลอัปเดต skills, วิธีใช้แต่ละ skill และแผน ownership/async/verification ที่ปรับใหม่ |
| [skill-installation.json](skill-installation.json) | pinned source revisions และผลตรวจเนื้อหา skills ทั้งสามสำเนา |
| [ui-canvas.md](ui-canvas.md) | รายฟังก์ชัน UI/tools/text/search/undo/settings และ Webtoon removal |
| [processing-translation.md](processing-translation.md) | detection, OCR, cleaning, providers, story memory, CPU/CUDA/DML และ model blockers |
| [storage-import-export.md](storage-import-export.md) | `.mxpr`, import/archive/PDF/PSD/export, autosave/recovery/settings/Windows install |
| [photocraft-and-stack.md](photocraft-and-stack.md) | source Photocraft ที่ควรศึกษา, pinned commit, crate choices, licenses/current skill comparison |
| [FUNCTION_INDEX.md](FUNCTION_INDEX.md) | ดัชนีครบทุก tracked Python file และจำนวน named functions |
| [function-inventory.csv](function-inventory.csv) | ทะเบียนทีละ function/method เปิดใน Excel/filter ตามกลุ่ม/phase ได้ |
| [function-inventory.json](function-inventory.json) | source hash, line ranges, exact signature, docstring และ lexical call hints |
| [tools/build_inventory.py](tools/build_inventory.py) | สร้างทะเบียนซ้ำโดยไม่ import/launch แอป; analysis tool ไม่ใช่ Rust runtime |

ใช้ `graphify` เดิมเพื่อหา module ที่เกี่ยวข้อง (7,263 nodes / 14,099 links) แล้วตรวจ source ปัจจุบัน; กราฟไม่ใช่เครื่องยืนยัน behavior. แบ่ง subagent 3 งาน: UI/canvas, processing/translation และ Photocraft/stack/skills; root ตรวจ storage/import/export และรวมแผน

ทะเบียน AST parse สำเร็จ **373/373 tracked Python files, 3,992 named definitions**: **3,551 production definitions** รวม vendor widget/model helpers, **419 test definitions**, **22 audit definitions**. ใน production มี **251 definitions ใน Webtoon-specific files** และ **20 symbols ที่ชื่อเกี่ยวกับ Webtoon/spanning ในไฟล์ผสม**. จำนวนนี้ไม่ใช่จำนวน user features หรือจำนวน functions ที่ต้องเขียน Rust เท่ากัน: 817 definitions เป็น Qt/Dayu widgets และหลายรายการเป็น nested callbacks/third-party helpers

ทุก row มี source location, grouping และ disposition เบื้องต้น. รายงานประกอบวิเคราะห์ flow และ invariants ที่ใช้จริง; **ไม่ได้อ้างว่าทดสอบทุก callable แบบ runtime แล้ว**. ไม่มี parse errors; ไม่รวม lambdas, methods generated โดย runtime, `.spec`, PowerShell/Inno scripts หรือ resource files ในจำนวน Python. Packaging/resources ตรวจแยกในรายงาน IO

คำจำกัดความหลักฐาน:

- **Source-confirmed:** อ่าน implementation/registration/call site แล้ว; ไม่เท่ากับพิสูจน์ runtime สำเร็จ
- **Candidate:** library/pattern รองรับแนวทาง แต่ต้องมี reproduction/corpus ของ Moxzk
- **Gate/blocker:** ยังทำให้ final no-Python parity ผ่านไม่ได้จนพิสูจน์หรือแก้
- **Removed:** Webtoon ตามคำสั่งเจ้าของ; legacy reader ไม่ใช่การ support mode กลับมา

## 3. “เหมือนเดิม” วัดที่ไหน

1. **Task behavior:** import → detect/OCR/clean/translate → correct → save/reopen → export ได้เหมือน flow เดิม, defaults/shortcuts/error/cancel มีเหตุผลเดียวกัน
2. **Document semantics:** page order/IDs, source and translation, manual edits vs AI draft ownership, rich-text styles, patches/strokes, glossary/notes/facts, settings และ group names ไม่ตกหล่น
3. **Appearance:** หน้า export และข้อความบน canvas ต้องผ่าน corpus; pixels ของ background/patches ควร exact ถ้า algorithm เดิม, glyph rasterization ใช้ tolerance ที่กำหนดและ visual review ไม่สัญญา pixel-identical ข้าม Qt/renderer โดยไม่มีการพิสูจน์
4. **Editable project:** เปิด `.mxpr` เดิมแล้วแก้/save ต่อได้; ZIP/raster เป็นภาพที่ render แล้ว ส่วนข้อความ/ตำแหน่ง/styles ที่แก้ต่อได้อยู่ใน `.mxpr`. ไม่ต้องรองรับ editable PSD
5. **Operational behavior:** offline startup, local Ollama, model downloads/retries, CPU/NVIDIA/AMD fallback, autosave/recovery และ Windows association
6. **No Python:** เครื่องทดสอบสะอาดไม่มี Python ยังผ่านทุก required flow; package/process/dependency audit ไม่พบ CPython/PySide/Python worker. Ollama และ native runtime DLL ที่ไม่ใช้ Python ยังใช้ได้

การรักษา behavior ไม่หมายถึงคัดลอก defect ของ headless engine หรือทำฟังก์ชัน stub ให้เป็น requirement. ถ้าจะเปลี่ยนผลที่เจ้าของเห็น เช่น text wrapping, clean quality หรือ fallback engine ต้องแยกเป็น improvement และบันทึกผลก่อน/หลัง ไม่ซ่อนการเปลี่ยนไว้ใน migration

Catalog ปัจจุบันเปิดให้ใช้ Ollama, Custom และ Gemini; OCR เลือก Default/Windows OneOCR; inpainter UI มี LaMa/AOT. Source ของ GPT/Claude/DeepL/Yandex/Pororo/MI-GAN/Torch และ helpers อื่นยังมีใน repo แต่ต้องแยก active path, optional backend และ legacy/unwired capability ในทะเบียนก่อนกำหนด release matrix. ไม่ใช้จำนวน factory entries เป็นหลักฐานว่าทุก engine ใช้ได้แล้ว และไม่ลบ legacy capability โดยสันนิษฐานแทนเจ้าของ

## 4. Architecture direction ที่เสนอ

```mermaid
flowchart TD
    UI[Windows desktop shell: egui candidate] --> CMD[Document commands and job coordinator]
    CMD --> DOC[ProjectSession: authoritative PageState and stable IDs]
    CMD --> TRANS[TranslationService: providers, context, ownership]
    CMD --> VISION[PipelineEngine: regular-page vision stages]
    DOC --> STORE[ProjectStorage: legacy and current mxpr]
    DOC --> TEXT[Text layout and render module]
    TEXT --> CPU[CPU reference compositor]
    TEXT --> GPU[Selective wgpu canvas acceleration]
    STORE --> IO[Raster and ZIP codecs]
    TRANS --> HTTP[Local Ollama and online provider adapters]
    VISION --> ORT[Native ONNX Runtime adapters]
    VISION --> OCR[Native Windows OCR helper]
```

นี่คือ responsibility map ไม่ใช่ final Rust type signatures. เริ่มด้วย workspace เล็ก เช่น document/core, desktop, io, vision; translation/text แยก crate เมื่อ build dependencies/testing ให้ประโยชน์จริง ไม่แยกหนึ่ง crate ต่อ Python module และไม่เพิ่ม interfaces ที่มี adapter สมมุติตัวเดียว

### Document module

ProjectSession/Dirty Revision เป็นเจ้าของ state เดียว. PageId และ text `object_id` คงที่ผ่าน reorder/temporary extraction/save/load. คำสั่งแก้เอกสารสร้าง change + inverse/delta ให้ undo; UI ไม่เป็นเจ้าของ copy ของ text styles/masks. Immutable job snapshot มี PageId+revision ป้องกัน AI result จากหน้า/งานเก่ามาทับมือแก้ปัจจุบัน

### Text/layout module

Shared canonical text+style runs+paragraphs+outlines+geometry. Editor และ raster export ใช้ layout contract เดียวกัน พร้อม transient selection/search overlays แยก. ต้อง map text/style records ที่อยู่ใน `.mxpr`, Qt rich HTML เมื่อพบ, UTF-16 cursor offsets, grapheme clusters, Thai marks, wrapping/font fallback และ vertical CJK. ไม่ต้องทำ PSD-specific layer/style records. **Vertical text บนหน้าปกติยังต้องรักษา**, ไม่เกี่ยวกับการยกเลิก Webtoon

### Processing module

ใช้ actual desktop regular-page flow เป็น baseline; `PipelineEngine` ปัจจุบันยังมี constructor/method/argument mismatch และ unsupported INPAINT (ดู report). รวม batch/manual translation policy ให้มี locality แทนคงสอง orchestration paths. provider/model adapters รับ plain data/config, ไม่ต้องสร้าง SettingsPage shim

### IO module

ProjectStorage ซ่อน schema/tags/blobs/paths/transactions. Decode legacy โดย native libraries ไม่ใช้ Python. Save snapshot และ export pipeline reuse render module; source labels/chapter identity แยก temporary paths. bounded image/session caches และ lazy loading สำคัญกว่าการโหลดทุกภาพเข้าหน่วยความจำเร็วขึ้น

### Windows runtime module

Native settings/credential migration, file dialogs/clipboard/Explorer drop/IPC/window behavior, model download/catalog, DLL loading และ installer. Native C/C++ libraries บางตัว เช่น ORT/OneOCR helper ยังอาจจำเป็น; **no-Python ไม่ได้แปลว่าทุก dependency เป็น Rust ล้วน**. PDF/PSD libraries ไม่เป็น runtime requirement ของ scope ล่าสุด

### Ownership และงานเบื้องหลัง — ปรับหลังอัปเดต skills

Document มีเจ้าของการแก้ไขเพียงรายเดียวบน app thread; worker รับ immutable snapshot ที่เป็น owned data หรือ `Arc` ของ immutable buffers และคืนผลสำหรับ command module ตรวจแล้ว apply. หลีกเลี่ยง global `Arc<Mutex<ProjectSession>>` ที่ให้ทุก worker เขียนเอกสาร. จัด project epoch, `PageId`, object identity, relevant revision/context revision, source digest, provider/model config digest และ job generation ไปกับงาน เพื่อปฏิเสธผลที่ล้าสมัยหลังแก้มือ/reorder/delete/retry/reload. ตรวจและ apply เป็น command เดียวโดยไม่มี await คั่น; undo ไม่ย้อน revision counter

Tokio เป็น candidate สำหรับ HTTP/Ollama/download/timers; CPU image processing, synchronous ORT/SQLite และ DLL calls ต้องอยู่ใน bounded blocking work หรือ dedicated worker. OneOCR helper ต้องเป็น native process หาก G3 ยืนยันว่าต้องแยก crash/timeout. จำกัดทั้งจำนวนงาน, buffers ที่รอ และ model/session memory ไม่ใช้ async เป็นเหตุให้ spawn ทุกหน้าพร้อมกัน

แยก progress ที่เก็บเฉพาะค่าล่าสุดจาก terminal result/error ที่ต้องบันทึกครบ. Cancel หยุดรับงานใหม่และหยุด apply ผลของ generation เดิม; ไม่อ้างว่ากด cancel แล้ว native call ที่กำลังรันหยุดทันที. `spawn_blocking` ที่เริ่มแล้ว abort ไม่หยุดงาน จึงต้องรักษา resource permit จนงานจริงจบ และใช้ cooperative checkpoints/native cancellation ที่ adapter พิสูจน์ได้ ([Tokio spawn_blocking](https://docs.rs/tokio/latest/tokio/task/fn.spawn_blocking.html))

Save writer รับ ordered snapshots และคืน durable acknowledgement; บันทึก revision ที่ save จริงโดยไม่ล้าง dirty state ของการแก้ไขภายหลัง. ตอนปิดแอปใช้ stop-admission → cancel/drain → join workers → settle persistence → release native resources. รายละเอียด contract, ตัวอย่างที่ไม่ควรคัดลอก และเกณฑ์ทดสอบอยู่ใน [รายงาน skills ใหม่](SKILLS_AND_ARCHITECTURE.md)

## 5. Photocraft ใช้เป็นตัวอย่างอะไรได้

อ้างอิง source `storytold/photocraft` ที่ pin commit `20cb95bc272feb9691537bccb46e84e583f5a04a` ใน temporary clone. อ่าน mapping file:symbol/version/license ใน [รายงาน Photocraft](photocraft-and-stack.md). Repo ระบุสถานะ early alpha และเตือนว่า command wiring ไม่ใช่ behavior parity จึงไม่ใช้ feature list ของ README เป็น acceptance ของ Moxzk ([README](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/README.md))

สิ่งที่นำแนวทางมาใช้:

- pure-data document + command engine, editor/headless tests เรียก behavior เดียว
- sparse copy-on-write tiles/history สำหรับ touched regions เมื่อ benchmark พิสูจน์ว่าดีกว่า full image copies
- CPU compositor เป็น reference, GPU acceleration ตรวจ against oracle
- Parley text layout และ font fallback/Thai handling เป็นจุดเริ่มต้นศึกษาจริง ไม่ยืม screenshot มาเป็นหลักฐาน
- independent format adapters/corpus round trips, release staging ตรวจ native dependencies

สิ่งที่ Moxzk ต้องย้ายเอง: adapters และ pre/postprocessing รอบโมเดล comic text detection/OCR/inpainting เดิม, translation context/prompts/glossary/ownership/story memory, `.mxpr` compatibility, Moxzk search/text layer workflows และ settings. ใช้ artifacts เดิมผ่าน native runtime ก่อน ไม่เขียน AI algorithms หรือฝึกโมเดลใหม่ทั้งหมด. Photocraft ไม่ให้ workflow เหล่านี้โดยอัตโนมัติ

หาก copy source จริงในขั้น implementation ให้ทำ per-file provenance/license/notice inventory จาก pinned revision พร้อม dependency license review; รอบนี้ยังไม่มี source Photocraft ถูกนำเข้าแอป

## 6. Webtoon removal plan (W0)

**ยกเลิก:** toggle/menu/shortcuts ที่เกี่ยวข้อง, controller `webtoons.py`, canvas `webtoons/`, continuous layout/viewport/lazy page managers, Webtoon batch chunk/render/flow, visible-area detect/OCR/translate/clean, scene/global↔page coordinate routines ที่ใช้เฉพาะ mode และ direct Webtoon branches ใน settings/save/export/search/text controls

**คงไว้:** page list, large/tall single images, regular page navigation, vertical text, chapters/batch import/export, lazy image loading และ search across pages. ไม่ลบ function/shared module เพราะมีคำว่า Webtoon ใน branch ย่อย

**Compatibility:** เปิด legacy mode เป็น normal pages, preserve source pixels/patches/text/strokes/IDs, per-page coordinates และ story data. spanning objects ต้อง native conversion ที่มี provenance และ compare render; ไม่มี flatten/drop เงียบ ๆ. เก็บ legacy payload ใน original/copy เพื่อ rollback. กำหนด behavior เมื่อ object อยู่ข้าม 2+ หน้าและ editable text ไม่สามารถ project ได้หลัง spike

Legacy fragment ข้ามหน้าอาจใช้ `object_id` เดียวกัน: ห้าม deduplicate แบบทั้ง project ด้วย ID อย่างเดียว. อ้างอิง page+legacy object identity และสร้าง fragment IDs พร้อม provenance/clip ต่อหน้า โดยยังตรวจลำดับ z และ style runs ครบ

**Cleanup ตรวจ:** `rg webtoon` ใน runtime ที่เหลือ match ได้เฉพาะ legacy reader/migration diagnostics; ไม่มี mode runtime ที่แอบเปิดเองจาก old flag. อัปเดต README/help/translations/settings defaults/tests/resources ใน commit ถอดฟังก์ชันจริงภายหลัง ไม่ใช่รอบวางแผน

## 7. Feasibility gates ที่ต้องทำก่อน rewrite เต็ม

| Gate | การทดลองเฉพาะเรื่อง | Pass condition | ถ้าไม่ผ่าน |
|---|---|---|---|
| G1 Thai/IME/text placement | egui shell + Parley canvas, Thai/English/emoji/CJK/vertical, input composition, font/style/geometry จาก save จริง | insert/delete/select/undo/reopen/render ตรง fixtures; no broken marks, wrong offsets or silent fallback | evaluate Windows DirectWrite/text-input adapter หรือ alternate UI toolkit; ไม่ลด feature โดยปริยาย |
| G2 editable PSD — retired | นอกขอบเขต Rust รุ่นแรกตาม workflow ล่าสุด | ไม่ใช่ release gate หรือ blocker ของ P3/P6 แล้ว | กลับมาศึกษาเมื่อเจ้าของต้องใช้จริงเท่านั้น |
| G3 Windows OneOCR | reproduce native DLL ABI + image layout + helper lifecycle with zero Python | same recognized lines/order, timeout/cancel/crash recovery, DLL distro conditions verified | ถือ no-Python release blocked สำหรับ required OneOCR; เปลี่ยน OCR ต้อง owner decision แยก |
| G4 retained vision models | detector/OCR/inpainter ที่เลือกใช้จริง พร้อม pre/postprocessing corpus on CPU then required CUDA/DML | tensors/masks/bboxes/output tolerance agreed, optional backend availability explicit; ไม่เอา unwired legacy engine ทุกตัวเป็น mandatory | native ORT binding/shim or validated conversion; ไม่ถือ `.onnx` suffix เป็น proof |
| G5 mxpr read/write | legacy ZIP/interim SQLite/current SQLite and Qt tags→Rust→old app→Rust | IDs/manual edits/styles/patches/memory preserved, no source overwrite | fix compatibility codec; new format only with explicit migration/backup plan |
| G6 old Webtoon data — conditional | เมื่อพบในข้อมูลที่เจ้าของต้องย้าย: real saved fixtures, unequal widths, rotated spanning text/strokes/patches | normal-page appearance intact with explainable editable projections; Passing love.mxpr เป็น normal mode | preserve old file/read-only diagnostic; block เฉพาะข้อมูล legacy ที่ต้องใช้จน strategy complete |
| G7 DLL/package baseline | Cargo release sample with retained native vision, SQLite/MsgPack, PNG/JPEG/WebP, ZIP และ text on clean Windows10/11 | no Python/Qt/PDF/PSD runtime needed, correct DLL loading under owner CPU/GPU profiles | packaging/runtime blocker before expansion |
| G8 job lifecycle | slow provider/native worker + edit/reorder/delete/cancel/retry/save/close under bounded queue | no stale apply, every page has terminal outcome, permits released only after work ends, last good save intact, shutdown tracked | revise job/worker ownership before parallel pipeline implementation |

แกะ OneOCR/text/`.mxpr` ก่อนสร้าง UI ทั้งหมด เพราะเป็นสิ่งที่อาจทำให้เลือก toolkit/codec/worker architecture ใหม่. ใช้ Passing love.mxpr เป็น fixture จริงและเพิ่ม small multilingual/IME fixtures; G2 PSD ไม่ต้องทำแล้ว. ตรวจ [stack research](photocraft-and-stack.md) เฉพาะ candidates ที่ยังอยู่ใน scope ไม่ใช้ข้อมูลจำจากเวอร์ชันเก่า

## 8. ลำดับ implementation ภายหลัง

P0–P7 เป็นรหัส work packages สำหรับอ้างอิงทะเบียนเดิม ไม่ใช่ข้อกำหนดให้รอ P4 เสร็จจึงทดลอง native vision ใน P5. เริ่ม P0 ด้วย G4 detector/OCR/LaMa/AOT บน CPU (และ G3 เมื่อ OneOCR เป็น required engine), ตามด้วย G1 text/UI และ G5 storage ก่อนสร้าง editor เต็ม. หลังผ่านสามกลุ่มนี้จึงรวม P1/P2/P3/P5/P4 เป็น workflow หลัก แล้วตรวจ P6 export และ P7 package; basic P6 ใช้ไฟล์เดิมตรวจได้ล่วงหน้า. GPU parity และ batch/recovery checks ทำก่อน release ตาม G4/G7/G8. หาก gate ไม่ผ่าน ให้แก้ adapter/runtime/toolkit หรือบันทึก blocker ไม่เปลี่ยน engine เงียบ ๆ และไม่เพิ่ม Python runtime เพื่อถือว่าผ่าน.

| Phase | Deliverable ที่ตรวจได้ | Depends on | Done / gate | Effort risk |
|---|---|---|---|---|
| **P0 Characterization + spikes** | Passing love.mxpr + baseline runs, scoped function ledger, G1/G3/G4/G5/G7/G8 และ G6 เมื่อมี legacy Webtoon data | owner runtime/data samples, current Python release | เลือก UI/text/native adapters ด้วยผลจริง และระบุ blockers; ไม่ทดลอง PSD/PDF | L–XL / ยังต้องทดลอง |
| **P1 Document + ProjectStorage** | Rust CLI load/inspect/copy-save `.mxpr`; IDs/neutral types/transactions/lazy blobs; W0 converter เมื่อมีข้อมูลที่ต้องใช้ | G5; G6 เฉพาะเมื่อพบ legacy Webtoon data | Passing love.mxpr + retained legacy corpus + bidirectional Python/Rust roundtrip ผ่าน | L |
| **P2 Shell + regular canvas + command history** | page list/import/select/modes, viewport/region/mask/repair tools, undo/redo, transient overlays, Windows basics | G1, P1 | manual correction workflow no translation already usable | L |
| **P3 Text editing/rendering** | `.mxpr` styles, font import, Thai/vertical layout, fitting/outlines, search+replace/text object order | G1, P1/P2 | golden pages + editable style/selection offsets + save/reopen; ไม่มี PSD codec | L–XL |
| **P4 Translation/story** | local/cloud/remote Ollama and current online providers, prompts/context/cache/ownership, full/page/block retranslation, review | P1/P3, provider fixtures | deterministic fake-provider tests + selected real local smoke; manual edits never lost | L |
| **P5 Native vision/inpainting** | detection/OCR/segment/fast clean/retained model cleaning, CPU→required CUDA/DML, download/cancel/fallback, automatic batch | G3/G4/G8, P1/P2; P3/P4 สำหรับ full automatic translation flow | per-retained-model corpus + cancel/resume + per-page checkpoints | XL |
| **P6 Image/ZIP export** | raster import/export, ZIP เฉพาะภาพที่แก้แล้ว, export selected pages, pixel-safe composition | G7, P1/P2/P3; ทดสอบ existing mxpr ได้ก่อน vision port | reopen images/ZIP, names/order/dimensions/pixels, honest partial failures | M |
| **P7 Settings/install/release** | migrate preferences/credentials/fonts/catalog/recents, IPC/Explorer/window UX, Inno package, no-Python release | all previous | clean-machine Windows profiles + owner acceptance + final ledger | L |

S/M/L/XL เป็น relative scope ไม่ใช่เวลาเสร็จแน่นอน. การตัด formats ลดงาน codec/native DLL/acceptance ลงจริง แต่ยังไม่มี runtime baseline หรือ proof ของ core blockers พอจะให้กำหนดวันส่งมอบหรือเปอร์เซ็นต์เวลาที่ประหยัด. P4 และ local vision spike ทำขนานได้หลัง immutable data contract นิ่ง; P3/P6 ใช้ fixtures/text contract เดียวกันและไม่มี G2 dependency แล้ว

### วิธีแบ่ง subagents ตอนลงมือ

- Document/IO owner คุม canonical schema, IDs, snapshots, fixtures และ actual data writes
- Text/UI owner คุม layout/style indices/canvas command behavior ให้ editor/export ใช้ข้อมูลเดียว
- Vision owner คุม model manifests/tensors/geometry/device matrix และ native helper
- Translation owner คุม provider validation/context/cache/manual ownership/job apply
- Parent ทำ integration/acceptance; ไม่ให้หลาย agent แก้ command/document contract โดยไม่ตกลง fixture/schema revision

จัด vertical slice ทีละ end-to-end task ไม่แบ่งให้ทุกคน rewrite directory แยกแล้วเชื่อมตอนท้าย. Old Python release เป็น oracle/development reference เท่านั้น. ไม่ต้อง ship Python worker เป็นเส้นทางหลัก; ถ้าใช้ชั่วคราวต้องมีชื่อ phase/exit criteria และไม่รวมใน final installer

## 9. Acceptance corpus และ test strategy

ไม่มีการเพิ่ม test ที่ mirror implementation รอบนี้. เมื่อเริ่ม implementation ใช้ tests ผ่าน public document/command/job interface + real small adapters และ fixtures ไม่ใช่ mock ของ methods ที่ interface ผิด

| Test family | Fixtures/scenarios ขั้นต่ำ | สิ่งที่เทียบ |
|---|---|---|
| A1 Document | empty project, 1/100+ pages, reorder/rename/remove/skip, duplicate names, Unicode paths | IDs/order/dirty changes/source linkage |
| A2 Persistence | ZIP legacy, interim SQLite, current SQLite, missing originals, unknown fields, canceled save | canonical semantic snapshot, blob hashes, editable reopen, failure leaves last good save |
| A3 Text | Thai marks/mixed English/emoji, long bubbles, font/style/outline จาก save จริง, rotation, vertical CJK, missing fonts | grapheme/UTF-16 mapping, line breaks/geometry, editor & exported raster, save/reopen |
| A4 Manual tools | detection rectangles, move/resize/rotate, mask/repair/eraser, segment, eyedropper, Add text/layer reorder | domain changes + undo/redo, tool semantics not screenshot alone |
| A5 Search | repeated occurrences, source vs translation, replace one/all, navigation across pages, save/reload | occurrence positions, ownership/style retention, transient highlight absent from output |
| A6 Translation | fake provider invalid/truncated/reordered IDs, local Ollama, retries/rate limits, retranslate story/page/block | source references/context/accepted rules/cache invalidation/manual protection |
| A7 Story memory | notes vs automatic facts, scoped rules, source edited after checkpoint, retrospective correction | quotes/digest/scope/ownership, no hallucinated authoritative overwrite |
| A8 Vision | multilingual/skew/empty/overlap, existing regions, each OCR/inpainter, fast bubble clean, model absent | boxes/reading order/source/masks/pixels with algorithm tolerances |
| A9 Job state | cancel stage/page, edit while job running, retry failed page, restart after checkpoint | stale-result rejection, per-page completion/errors, no silent mutation after cancel |
| A10 IO outputs | PNG/JPEG/WebP ตามภาพจริง, ZIP เฉพาะ edited pages, selected-page export, filenames/order | decoded dimensions/appearance, exactly selected pages, no originals included, warnings/partial output; ไม่มี PDF/PSD/comic formats |
| A11 Legacy Webtoon | 2+ unequal-width pages, spanning rotated text/strokes/patches, already-normalized state | source preserved and per-page appearance/project editability per G6 |
| A12 Windows | 10/11 standard-user, Explorer drop, .mxpr double-click, second instance, IME/DPI, keys migration | no Python install, preferences/data preserved, clean un/upgrade |
| A13 Runtime | CPU/NVIDIA/AMD matrices, absent GPUs/DLLs/models/network, download cancel/retry | accurate status/fallback/capabilities, clean native dependencies |

เดิมมี 52 tracked test files/419 named test/helper definitions. เลือก tests ตาม retained พฤติกรรมจาก reports เช่น project_session/pipeline_engine/translation_service/retranslation/story_facts/search_replace/repair_brush/GPU/runtime/ZIP. PSD/PDF tests อยู่นอก release scope. Tests ที่ผูก Qt internals ไม่ควร port mechanics ทุก assertion; เก็บ expected semantics/fixtures และย้าย test surface ขึ้น module interface. Webtoon tests ใช้สร้าง converter characterization เมื่อมี legacy data แล้วถอด runtime tests เมื่อ support หาย

ต้องคง output raster regression separate จาก text editing semantic regression: ภาพอาจเหมือนแต่ text flatten/editability หายได้ และ struct เหมือนแต่ glyph/wrapping ผิดได้. GPU correctness เทียบ CPU reference ก่อนเอา speed เป็นเกณฑ์

## 10. Benchmark และ no-Python release gate

**Baseline เดียวกัน:** Python release 2.8.14 กับ Rust release build, เครื่อง/driver/model artifacts/fonts/project เดียวกัน, record cold/warm runs อย่างน้อย 5 ครั้งแยก first model download. ไม่มี benchmark numbers จากรอบสำรวจนี้

บันทึก installer/base native DLL/model/CUDA sizes แยก, startup until first interactive canvas, idle/one-page/100-page/after batch RSS+private bytes+peak+VRAM, pan/zoom frame timing, glyph layout/export latency, OCR/clean/translate stage time และ queue size. External Ollama memory แยกจาก Moxzk process. อย่าใช้ debug Rust เทียบ packaged Python หรือรวม network inference latency เป็น proof ภาษาเร็วกว่า

Release checklist:

1. ทุก retained feature group ตาม USAGE_SCOPE.md มี source mapping → Rust implementation → acceptance case → observed result; inventory ของ formats ที่ตัดออกไม่เป็น mandatory; no unowned blockers
2. Webtoon mode removed; native legacy conversion passes chosen corpus; original copies retained
3. `.mxpr` old/current policy tested and documented, manual edits/text styles/story data preserved
4. clean Windows no Python/PySide/Torch-Python/Python worker; inspect installed files, imported DLLs และ child processes; no hidden spawn/download of Python
5. required CPU/NVIDIA/AMD OCR/inpainting paths ผ่าน หรือข้อยกเว้นถูกเจ้าของเลือกอย่างชัดเจนก่อน release
6. installer upgrade/file associations/settings/fonts/credentials/recovery ผ่าน, rollback old Python app still launch ได้โดยไม่แก้ source projects
7. README/help/translations/runtime requirements updated ให้ตรงสิ่งที่ส่งมอบ; version bump ตาม release จริง, licenses/third-party notices พร้อม
8. owner executes real chapter flow และยอมรับ appearance/interaction ก่อน retire แอปเก่า

## 11. Architecture improvements ที่แนะนำ

| Strength | Candidate | หลักฐานและผล |
|---|---|---|
| **Strong** | Deepen ProjectSession/ProjectStorage | live dicts+shim+Qt tags กระจาย; document invariants และ compat decode มี locality ใน module เดียว |
| **Strong** | Deepen text layout/render | live canvas/save/PSD ต่าง path; shared layout implementation ให้ leverage กับ editor/export และ CPU/GPU tests |
| **Strong** | Unify actual batch/manual translation | Translator/TranslationService สอง path + mutabledraftownership; one command/job seam ลด policy drift |
| **Strong** | Remove Webtoon runtime, keep legacy adapter | เจ้าของยกเลิก mode; mixedbranches เพิ่ม coordinate assumptions, adapter เฉพาะ migration กัน data loss |
| **Worth exploring** | Patch/tile COW history | full images/history มี cost; ทดลอง allocation+undo correctness ก่อนนำ Photocrafttiles มาใช้ |
| **Strong** | Native runtime/model availability diagnostics | MI-GANpathimporttorch แม้ ONNX, engineconstructor mismatch, legacy choices บางตัวไม่ได้ defaultwire |

Deletion test: ลบ shim/pass-through ที่ทำให้ caller ยังรู้ทุก field แล้วรวม invariant ใน module; ไม่ลบ helper ที่ซ่อน algorithm จริงหรือสร้าง general plugin framework เพราะเผื่ออนาคต. มี real adapters: online/local translation, legacy/current storage, CPU/GPUrender/inference; seam เหล่านี้ได้ประโยชน์จริง

## 12. Skills และสิ่งที่ยังไม่ทราบ

ใช้ installed `improve-codebase-architecture` และ `codebase-design` สำหรับ deep modules/evidence/before-after report, `graphify` สำหรับสำรวจ existing graph. ตรวจ `impeccable` แล้ว:งานนี้เป็น architectural plan ของการเปลี่ยน UI toolkit ยังไม่มีการสร้าง/ปรับหน้าจอแอป. Context loader พบว่าไม่มี PRODUCT.md/DESIGN.md; ก่อนออกแบบหน้าจอ Rust จริงควรทำ product context/shape ตาม skill. ไม่สร้าง PRODUCT.md จาก prompt เพียงอย่างเดียวหรืออ้าง design brief ถูกอนุมัติแล้ว

หลังคำสั่งเพิ่มเติมของเจ้าของ อัปเดต Matt ทั้ง 38 upstream skills เป็น revision `49dd158d1076134a641b33efb035946536778336`, เพิ่ม `rust-best-practices` และ `rust-async-patterns`, sync `.agents/skills`, `.claude/skills` และ `agent/skills`. เก็บ backup ก่อนอัปเดต; ถอน skill เก่าที่ upstream เลิกแจก `resolving-merge-conflicts` จาก active SKILL files แต่สำเนาเดิมยังอยู่ใน backup. คง graphify เดิม. ตามคำขอเจ้าของ ย้าย canonical domain document จาก `CONTEXT.md` ไป root `GLOSSARY.md` โดยรักษาเนื้อหาทุก byte และแก้ AGENTS/README/รายงานให้ใช้ชื่อใหม่; ไม่มี domain model สำเนาที่สอง

ใช้ updated `ask-matt`/`codebase-design` และอ่าน relevant Rust chapters/patterns เพื่อปรับแผน; ให้ subagents ตรวจการใช้ Matt workflow และ async/native jobs. `wayfinder`, `prototype`, `research`, `domain-modeling`, `to-spec`/`to-tickets`, `tdd` และ `code-review` มีบทบาทตาม phase แต่ยังไม่ invoke workflow ที่สร้าง issues/push/prototype/implementation ในงาน planning นี้. ดู [ผลประเมินและลำดับใช้งาน](SKILLS_AND_ARCHITECTURE.md). Skill catalog อาจต้องเริ่ม turn/chat ใหม่เพื่อโหลดรายการใหม่; เนื้อหาที่ติดตั้งถูกอ่านโดยตรงแล้วในรอบนี้

ขอบเขต verification: static source/AST/reference research/doc validation; ไม่มี `.venv`ใน checkout, ยังไม่ได้รัน originalGUI/unit suite, no model downloads/paidprovider calls, no Rust spike/build/packaging. ดังนั้นแผนนี้ให้รายการครบและวิธีพิสูจน์ แต่ยังไม่ใช่คำรับรองว่า Rust ทำทุกอย่างเท่ากันได้แล้ว

ข้อเสนอให้เริ่มงานถัดไปที่ **P0: G1 text + G3 required OCR + G5 project compatibility + G8 job lifecycle** โดยใช้ save จริง และทำ G4 retained models ขนานได้. G6 เป็นเรื่อง old Webtoon data เมื่อพบ; G2 PSD ถูกถอนแล้ว. Vertical slice แรกที่เสนอคือเปิด Passing love.mxpr → render/แก้หนึ่งหน้า → save-copy/reopen → export selected/ZIP ก่อน rewrite ทุก module เพื่อให้ตัดสินจากผลที่เจ้าของใช้งานได้จริง
