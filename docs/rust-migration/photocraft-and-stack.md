#
> Scope ล่าสุดอยู่ใน [USAGE_SCOPE.md](USAGE_SCOPE.md): PDF/PSD/formats อื่นไม่เป็น requirement ของ Rust รุ่นแรก; เก็บภาพ/ZIP, AI translation และ mxpr. รายงานนี้เป็น source catalog ของแอปเดิม ใช้ retained rows ตาม scope ล่าสุด.
 PhotoCraft reference audit, Rust stack และการตรวจ Matt skills

วันที่ตรวจ: 12 ตุลาคม 2026 (Asia/Bangkok) งานนี้เป็นการอ่าน source และวางแผน ไม่ได้ build หรือรัน PhotoCraft และไม่ได้เปลี่ยน runtime ของ Moxzk. Section 6 เก็บผลเปรียบเทียบก่อนติดตั้ง; หลังเจ้าของสั่งอัปเดต ได้ติดตั้งจริงแล้วตาม [ผลอัปเดต skills](SKILLS_AND_ARCHITECTURE.md)

เป้าหมายที่เจ้าของยืนยัน: **เลิกพึ่ง Python ทั้งหมดในแอปที่ส่งมอบ** โดยเก็บพฤติกรรมเดิมใน regular page/comic workflow; continuous Webtoon mode ถูกตัดออกตามคำตัดสินของเจ้าของ แต่ต้องรักษาข้อมูลเก่าที่เปิดได้หรือแปลงได้

## ข้อสรุปที่ใช้ตัดสินใจ

เส้นทางที่ควรพิสูจน์ก่อนคือ **Rust desktop + egui/eframe + wgpu + Parley สำหรับตัวหนังสือบนภาพ + ONNX Runtime ผ่าน Rust binding**. PhotoCraft มีตัวอย่างที่เกี่ยวข้องโดยตรงกับ canvas, text editing, history, jobs, CPU/GPU composition และ Windows packaging อยู่จริงใน source. นี่เป็นข้อเสนอสำหรับ prototype ไม่ใช่การยืนยันว่า Moxzk ย้ายครบแล้วหรือ toolkit ผ่านทุกกรณี

ไม่ควรยก PhotoCraft ทั้ง workspace มาเป็นฐาน: domain หลักของมันคือ Photoshop-like document/layer editor ส่วน Moxzk คือ ProjectSession, PageState, TextBlock, text object, InpaintPatch และการแปลเรื่องต่อเนื่อง. เก็บ domain ของ Moxzk แล้วเรียนรู้ module ที่แก้ปัญหาเดียวกัน. AI/OCR, translation providers, StoryMemory, `.mxpr`, EPUB/PDF/comic archives ต้องวางแผนเอง; การมี tools/commands ใน PhotoCraft ไม่ได้พิสูจน์ parity ของ Moxzk

การเลิก Python เป็นไปได้โดยยังใช้ native DLL หรือ executable เช่น ONNX Runtime, OpenCV, Pdfium, OneOCR หรือ 7-Zip: **ไม่มี Python dependency** และ **ทุก dependency เขียนด้วย Rust** เป็นคนละเกณฑ์. เป้าหมายที่ได้รับคือเกณฑ์แรก. อย่าตั้งข้อจำกัด pure Rust เพิ่มเองจนต้องเขียน OCR/PDF/compression ใหม่ทั้งหมด

## 1. Reference ที่ตรึงไว้และข้อจำกัดของหลักฐาน

| เรื่อง | ตรวจพบจาก source ที่อ่าน | ผลต่อแผน |
|---|---|---|
| Repository | `storytold/photocraft` | ใช้เพื่อศึกษา/เลือก reuse เฉพาะส่วน |
| Pinned commit | `20cb95bc272feb9691537bccb46e84e583f5a04a` | ทุก file/line ในส่วน reference หมายถึง commit นี้ |
| Workspace version | `0.7.0` | ไม่ใช้คำว่า latest version เป็นเงื่อนไข build |
| Toolchain | `rust-version = "1.95"`, edition `2024`, resolver `3` | ถ้าเลือก reuse ต้องยืนยัน compatibility กับ toolchain Moxzk ก่อน |
| UI | egui/eframe `0.36` | ไม่ใช้ข้อมูลเก่าว่า egui ยังไม่มี shaping เป็นข้อสรุป |
| GPU | wgpu `30` ใน `crates/gpu/Cargo.toml` | การแชร์ device กับ eframe ต้องรักษา major version เดียวกัน |
| Text | Parley `0.11`, skrifa `0.44`; native เปิด `complex-scripts` | เส้นทาง native มี ICU dictionary สำหรับ Thai line breaking |
| Source size | มี directory crates 25 ตัว; root internal workspace dependencies ระบุ 24 ตัว และ `heif` เป็น optional crate | คำว่า 24 crates ใน README เป็นคำอธิบายโครงสร้าง ไม่ใช่ขนาดที่จะคัดลอกเข้ามา |
| License | `LICENSE-MIT`, `LICENSE-APACHE`, `NOTICE`; assets มี `ATTRIBUTION.md` แยก | ก่อน copy code ระบุ origin/commit/license และรักษา notices; อย่าคัดลอก assets ตาม code โดยอัตโนมัติ |
| External source | `craft-ui` เป็น git dependency ตรึง rev `5c874d51eeb3de70e735c8ce87a59a7dedd47675` | เป็น dependency ที่ต้องตรวจแยก ไม่ได้อ่าน source ทั้ง repo นี้ในรอบนี้ |
| Maturity | README ระบุ early alpha และแยก menu wiring จาก behavior | ไม่ถือ feature list หรือ screenshot เป็น acceptance test |

Sources: [pinned Cargo.toml](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/Cargo.toml), [GPU manifest](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/gpu/Cargo.toml), [text manifest](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/text/Cargo.toml), [attribution](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/ATTRIBUTION.md), [README maturity statement](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/README.md).

### ตรวจสอบความเปลี่ยนแปลง Upstream ล่าสุด (16 ตุลาคม 2026)
เมื่อ 16 ตุลาคม 2026 (05:48:30 UTC) ทาง `storytold/photocraft` มี commit ล่าสุดบน `main` คือ `2a952f164c0b4cf936b1c6497db10dd095341c00` (811 commits นำหน้า baseline `20cb95b` ที่ pin ไว้เมื่อ 12 ตุลาคม):
1. **Single-Instance Loopback File Handoff (`2a952f1`)**: จัดการการเปิดไฟล์ซ้ำเมื่อแอปทำงานอยู่แล้ว โดยส่ง path ไปยัง instance เดิมผ่าน loopback socket พร้อม token auth (`instance.json`) แทนการเปิด process ซ้อนกัน (เป็น reference สถาปัตยกรรมที่ดีสำหรับ P7 Windows Shell Integration ของ Moxzk)
2. **Discrete GPU VRAM Budgeting (`d12be8e`, `6368e6a`, `6d3443c`, `297520b`, `57437ea`)**: ตรวจสอบ dedicated VRAM ผ่าน DXGI บน Windows เพื่อจำกัด texture / compositor memory budget ที่ 3/8 ของการ์ดจอแยก และป้องกัน crash จาก device texture limit (เป็น reference ที่ดีสำหรับ P6 GPU Optimization)
3. **Linux Portal Save As Extension (`58f855a`)**: สำหรับ Linux portal dialog (Moxzk มุ่งเน้น Windows native จึงไม่ได้รับผลกระทบ)

Moxzk ไม่ได้ fork หรือ copy โค้ด Photocraft มาทั้งระบบ แต่ใช้เป็น architectural reference ในการออกแบบ command/state/canvas เท่านั้น โค้ดของ Moxzk พัฒนาบน Qt C ABI Bridge ร่วมกับ Rust core modules อย่างเป็นอิสระ

**ขอบเขตความมั่นใจ:** source inspection ยืนยันว่ามี implementation และ tests ในบริเวณที่ระบุ แต่ยังไม่ได้รันทดสอบเหล่านั้น. ตัวเลข PSD roundtrip, benchmark, จำนวน tools และ performance จาก README เป็นผลที่ upstream รายงาน ยังไม่ได้ reproduce บนเครื่องเจ้าของ และไม่ใช่คุณสมบัติที่ Moxzk ต้องเพิ่ม

## 2. แกะส่วนที่ควรเรียนรู้ทีละ function / invariant

### 2.1 State, commands และ history

| PhotoCraft file:symbol:line | ทำงานอย่างไร | Moxzk ที่เกี่ยวข้อง | สิ่งที่ควรนำมาใช้ / สิ่งที่ต้องต่าง |
|---|---|---|---|
| `crates/engine/src/lib.rs:Session:346` | มี session รวม documents และ active document | `GLOSSARY.md:ProjectSession`, live `image_files/image_states` | ใช้แนวคิดเจ้าของ state เดียว; หลีกเลี่ยง Rust headless model กับ UI live model สองชุดที่ sync คนละทาง |
| `crates/engine/src/lib.rs:Session::execute:528` | command dispatch กลางเรียก registered command | manual action, automatic batch, search replace | actions ที่เปลี่ยน PageState ต้องใช้การ apply mutation ที่สอดคล้องกัน; ยังไม่ต้องสร้าง JSON registry 500+ commands |
| `crates/engine/src/commands.rs:CommandSpec:15`, `find:139` | เก็บ id, enable rule และ execute behavior | ปุ่มที่ต้อง disable ขณะ task รัน/ไม่มี page | UI แสดงเหตุผลจาก domain state เดียว; เริ่มจาก typed Rust actions ได้ |
| `crates/engine/src/lib.rs:Session::edit:609` | clone snapshot, mutate clone, commit เมื่อ closure สำเร็จ; record/coalesce history; increment revision | text edits, text object reorder, StrokeData, InpaintPatch | นำ atomic edit และ Dirty Revision มาใช้; closure error ต้องไม่ทำข้อมูลครึ่งหนึ่ง |
| `crates/engine/src/lib.rs:Session::undo:735`, `redo:761` | คืน document และ layer selection ที่ history เก็บ | Qt undo commands, regression `tests/test_undo_regressions.py` | ต้องรักษา page identity, text object selection, brush stroke และ dirty state; ไม่จำเป็นต้องคืน viewport เป็น content history |
| `crates/ops/src/lib.rs:History::record:76`, `undo:121`, `redo:134` | history ของ `Arc<Document>`; ทำ edit ใหม่ล้าง redo | page-scoped/project structural edits | กำหนดขอบเขต undo ข้าม page/reorder ก่อน implement แล้ว freeze ตัวอย่างเดิม |
| `crates/ops/src/lib.rs:History::trim:216` | จำกัดจำนวน states และประมาณ unique pixel bytes | memory ของ original/cleaned images, undo patches | จำกัดด้วย bytes ด้วย; ห้ามคิดว่า Arc ช่วยให้ history ใช้หน่วยความจำศูนย์ |

Source review เจาะ `Session::edit` ยืนยันว่าบันทึกก่อนหน้าเฉพาะหลัง mutation สำเร็จ และรวม coalescing ของ drag/typing. History clone มีต้นทุน pointer copies ประมาณ O(layers + tiles), ไม่ใช่ O(1); comment บางส่วนใน jobs อธิบายแบบย่อว่า O(layers), จึงไม่ควรใช้เป็น benchmark claim

### 2.2 Raster, strokes และ composition

| PhotoCraft file:symbol:line | สิ่งที่ implementation มี | Moxzk mapping / เกณฑ์ทดสอบ |
|---|---|---|
| `crates/raster/src/lib.rs:Surface:87` | sparse tiles, default pixels และ `Arc<Tile>` | original artwork กับ InpaintPatch ไม่ต้อง clone image เต็มทุก edit |
| `crates/raster/src/lib.rs:Surface::tile_mut:173` | `Arc::make_mut` ทำ COW เมื่อแก้ tile | undo snapshot ต้องไม่เปลี่ยนตาม stroke ใหม่ |
| `crates/raster/src/lib.rs:try_tile_mut:182`, `try_write_region:196` | fallible allocation | page ใหญ่ต้องคืน error/recover ได้; ไม่ hard crash เพียงเพราะ allocation ล้มเหลว |
| `crates/raster/src/lib.rs:take_tiles:561`, `put_tiles:591` | ส่ง tile ownership เข้า/ออกแทน copy pixels | ใช้ได้ถ้า brush/repair benchmark ชี้ว่าจำเป็น; ยังไม่บังคับทุก page ให้เป็น tiled surface |
| `crates/paint/src/lib.rs:StrokePoint:46`, `dabs:133`, `apply_stroke:181` | ข้อมูล stroke, pressure และ paint rasterization แยก UI | `app/ui/canvas/stroke_data.py:StrokeData:23`, `StrokeKind:15`, `stroke_rasterizer.py:rasterize_mask:45/rasterize_repair:113` |
| `crates/compose/src/lib.rs:render:86`, `render_tiled:91` | CPU composition เป็นเส้นทางอ้างอิง | original + patches + text object ตาม z order; overlays/search highlights ต้องไม่ติด export |
| `crates/compose/src/lib.rs:render_bands:208` | ส่งผลเป็น bands เข้า sink | export page ใหญ่โดยไม่เก็บ float image เต็มหลายชุด |
| `crates/compose/src/lib.rs:render_reduced_damage:329` | thumbnail/view refresh เฉพาะ damaged area | brush, text move และ live preview ไม่ re-render ทุก page |
| `crates/ui-egui/src/gpu_canvas.rs:GpuCanvas:108`, `fits_canvas:235`, `supports:286` | GPU capability/memory checks และ device health | เพิ่ม CPU compose + UI texture fallback และ error route; CPU compositor ไม่ได้แปลว่า eframe window ไม่มี GPU dependency |

256×256 tiles ของ PhotoCraft เป็นทางเลือกสำหรับ edited raster/history ไม่ใช่คำตอบอัตโนมัติของทุก image. OCR/ONNX รับ dense tensors จึงยังต้องมี crop/contiguous buffer; ควรเลี่ยง roundtrip tiled→dense→tiled ทั้ง page ทุก stage. สำหรับ Moxzk การใช้ immutable original + bounded patches + texture cache อาจพอในระยะแรก แล้วตัดสินจาก memory profile ของงานจริง

### 2.3 ตัวหนังสือ, Thai, caret และ IME

| PhotoCraft file:symbol:line | งานที่แก้ | Moxzk ที่ต้องพิสูจน์ |
|---|---|---|
| `crates/text/src/lib.rs:TextEngine:46`, `layout:69`, `render:126`, `render_layer:134` | มี text model, layout และ raster cache แยกกัน | แทน `modules/rendering/render.py:pyside_word_wrap:285` และ `TextBlockItem` โดยใช้ layout เดียวสำหรับ edit, preview, export |
| `crates/text/src/fonts.rs:THAI_FAMILIES:67` | Thai font fallback มี Leelawadee/Tahoma/Noto | ต้อง support font เจ้าของจริง; bundled fallback เท่านั้นไม่พอ |
| `crates/text/src/layout.rs:Layouter::layout:437` | Parley/HarfRust shaping, line break, style runs | ไทยไม่มีเว้นวรรค, combining marks, mixed Thai/Latin/Japanese, bold/italic, line spacing, wrap/auto-fit |
| `crates/text/src/layout.rs:TextLayout::hit_test:232`, `caret_segment:277` | caret/hit-test จาก shaped clusters | คลิกเลือกข้อความแล้วตำแหน่งถูกแม้ rotate/scale และมีสระวรรณยุกต์ |
| `crates/text/src/layout.rs:byte_index:312`, `char_index:317` | แปลง char offsets และ UTF-8 byte offsets | Search spans ของ Python เป็น code-point indices ส่วน Qt ใช้ UTF-16 และ Rust ใช้ UTF-8; ต้อง normalize contract และห้าม slice กลาง code point |
| `crates/text/src/layout.rs:word_boundary:350` | caret word navigation | อ่าน implementation ก่อนนำมาใช้: ไม่ถือว่าคำไทยตรงกับ tokenizer เดิมโดยอัตโนมัติ |
| `crates/text/src/render.rs:rasterize:176`, `rasterize_warped:181` | rasterized glyph outlines/AA | outline fill, rotated text, antialias, clipping และ export resolution |
| `crates/ui-egui/src/type_tool.rs:edit_at:132`, `pointer_down:230`, `pointer_move:272` | hit-test และ selection บน canvas | move/edit/resize/rotate text object เดิม, retain object_id/z_value |
| `crates/ui-egui/src/type_tool.rs:ime_update:463`, events `667-668` | preedit/commit แยกกัน | ไม่ save/export composition ชั่วคราว; commit เป็น undo unit ที่เหมาะสม |
| `crates/ui-egui/src/type_tool.rs:837-843` | ส่ง caret rect ให้ OS วาง IME candidates | Windows candidate window ตาม caret ที่ zoom และ monitor DPI ต่างกัน |
| `crates/ui-egui/src/cjk_fonts.rs:10-14` | lazy fallback ต่อ script และระบุ egui HarfRust shaping | ไทยใน sidebar/settings/search/ชื่อ layers ต้องตรวจเช่นเดียวกับตัวหนังสือบนภาพ |

**แก้ความเข้าใจที่อาจเก่า:** egui source ปัจจุบันมี HarfRust shaping (`layout_shaped_run`, `shape_text`). Source PhotoCraft ที่ตรึงไว้เองบอกว่าไทย marks ใช้ font shaping ได้ และ UI ยังไม่มี bidi reorder; canvas text engine ใช้ Parley คนละ path. จึงไม่ควรกล่าวว่า egui วาด Thai ไม่ได้. อย่างไรก็ตามการมี shaping ไม่พิสูจน์การลบ/เลือก grapheme, word wrapping, composition, clipboard และ Ctrl+F selection ของ Moxzk. Sources: [egui text layout](https://raw.githubusercontent.com/emilk/egui/main/crates/epaint/src/text/text_layout.rs), [pinned UI fallback](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/ui-egui/src/cjk_fonts.rs), [pinned Thai tests](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/text/src/tests.rs#L1390).

PhotoCraft Thai tests มีกรณี Latin font ต้อง fallback เมื่อมี Thai font installed แต่ test skip ได้เมื่อไม่มี font; ไม่ใช่ golden Thai typography parity suite. Moxzk ต้องใช้ font fixture ที่อนุญาตให้แจกจ่าย, text fixture เดียวกันและ image snapshot ของผลเก่าเอง. `TextBlockItem.set_text` รองรับ HTML/rich text; Parley style runs ไม่ได้อ่าน Qt HTML schema ได้เอง ต้อง map subset ที่ save จริงและเก็บต้นฉบับที่ยังไม่เข้าใจ

Font fitting ต้องรักษา min/max size, width, alignment, line spacing, outline width และ error/overflow semantics. ICU dictionary ของ Parley กับ PyThaiNLP เดิมอาจหาจุดตัดคำต่างกัน; ให้เปรียบเทียบ fixture แล้วเลือก compatibility mode หากความต่างกระทบการจัดหน้า ไม่ยืนยัน pixel-identical ล่วงหน้า

### 2.4 Jobs, persistence, export และ Windows shell

| PhotoCraft file:symbol:line | invariant | Moxzk migration rule |
|---|---|---|
| `crates/engine/src/jobs.rs:JobCtx:39`, `cancelled:78`, `check:88` | progress/cancel flag; algorithms ต้อง check เอง | network/provider/model ต้องมี timeout และ cancel contract; cancel flag ไม่หยุด DLL ที่กำลังทำงานเอง |
| `crates/engine/src/jobs.rs:run:280`, `edit_job:349` | workers รับ snapshot | ไม่มี worker mutate Qt widget หรือ live project state |
| `crates/engine/src/jobs.rs:Session::poll_jobs:488` | apply result บน UI thread | event กลับต้องมี PageId และ source/config revision |
| `crates/engine/src/jobs.rs:apply_job:731-743` | document ปิด/เปลี่ยนแล้ว discard result | page reorder/replace/source edit ระหว่าง OCR/translation ต้องไม่รับ stale result |
| `crates/format/src/atomic.rs:AtomicFs:34`, `atomic_write:148`, `retry_rename:210` | temp file ข้าง destination, flush, replace, Windows retry | รับแนวคิด failure injection/atomic replacement; `.mxpr` SQLite transaction ยังเป็นรูปแบบหลัก ไม่เปลี่ยนเป็น `.pcraft` |
| `crates/engine/src/file_cmds.rs:encode:283`, `save_doc:298` | encode bytes แยก writing | save project กับ export artwork แยก invariant; CPU/export renderer ไม่รับ selection overlays |
| `crates/engine/src/file_cmds.rs:OutputClaims:909`, `check:913` | ตรวจ output name collision | export หลาย pages ห้าม overwrite input/ชนชื่อเงียบๆ |
| `crates/compose/src/lib.rs:render_bands:208` | streaming composition | big export มี memory ceiling และ interruptible progress |
| `packaging/windows/package.ps1:Get-PeHeader:75` | ตรวจ PE architecture/subsystem | Windows x64 GUI binary ไม่มี console และ installer บรรจุ DLL ถูก arch |
| `packaging/windows/package.ps1:63-67` | locked release build, static CRT | pattern นี้ไม่ได้รับประกัน DLL ภายนอกของ Moxzk จะใช้ static CRT ได้เหมือนกัน |

Source links for the mappings: [engine](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/engine/src/lib.rs), [history](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/ops/src/lib.rs), [raster](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/raster/src/lib.rs), [paint](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/paint/src/lib.rs), [compose](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/compose/src/lib.rs), [text layout](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/text/src/layout.rs), [type tool](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/ui-egui/src/type_tool.rs), [jobs](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/engine/src/jobs.rs), [atomic save](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/crates/format/src/atomic.rs), [Windows packaging](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/packaging/windows/package.ps1).

## 3. UI alternatives และเหตุผลในการเลือก prototype

| Candidate | fit กับ Moxzk | งาน/ความเสี่ยงที่เหลือ | สถานะข้อเสนอ |
|---|---|---|---|
| egui + eframe + wgpu | Rust-native app, PhotoCraft ให้ตัวอย่าง image editor/canvas/type/undo ที่อ่านได้ | rich text document editor, panels, docking, drag/drop ordering, accessibility และ native Windows details ต้องพิสูจน์ | **ตัวเลือกแรกสำหรับ feasibility spike** |
| Iced | Elm-style state/messages และมี wgpu/tiny-skia renderer | rewrite UI/canvas tools มากกว่าเมื่อเทียบกับ reference; ต้องตรวจ rich editor/IME/glyph parity เอง | fallback ถ้า egui editing behavior ไม่ผ่าน |
| Slint | declarative desktop UI และ custom renderer integrations | ต้องศึกษา canvas/text editor integration และเลือก license ที่เข้ากับการแจกจ่ายจริง | ทางเลือกที่ยังไม่ได้ source-audit ลึก จึงยังไม่ recommend เป็น default |
| Tauri + HTML UI + Rust core | browser text/input มีความสามารถกว้าง; ทำ sidebar/forms ได้ | Windows ใช้ WebView2; render/edit engine กับ browser state ต้อง sync และ HTML/JS/TS เพิ่ม | เหมาะเมื่อ native Rust UI fail และเจ้าของยอมรับ web UI; ไม่ควรเลือกเพราะเรียกว่า Rust backend อย่างเดียว |
| Rust + Qt bindings | เก็บ typography/widgets ที่ใกล้ของเดิม | ยังผูก Qt และ bindings/toolchain; ไม่ตรงทิศทางเปลี่ยน UI ของเจ้าของ | temporary bridge เฉพาะถ้ามีเหตุผลพิสูจน์ได้ ไม่เป็น target แรก |

Primary sources: [egui](https://github.com/emilk/egui), [Iced](https://github.com/iced-rs/iced), [Tauri WebView versions](https://v2.tauri.app/reference/webview-versions/), [wgpu](https://wgpu.rs/). Slint overview URL ที่ลองอ่านในรอบนี้ตอบ tool error จึงไม่ยืนยัน version/API/license ปัจจุบันจากความจำ; ต้องตรวจ source/official docs ก่อนใช้จริง

Prototype ต้องเปิด page เดียวแล้วทำได้ครบ: Thai UI labels, paste/IME, in-place text, resize/rotate, selection/highlight, brush/mask, picker sampling artwork, Ctrl+wheel/pan/shortcuts และ export. หากหนึ่งใน text workflow หลัก fail ให้เปรียบเทียบ Iced/native Windows text controls/Tauri ด้วย fixture เดียวกันก่อนผูกตัวเองกับ toolkit. ยังไม่จำเป็นต้องทำ full app shell เพื่อหาคำตอบนี้

## 4. Rust dependency route ที่ไม่ต้องมี Python ในแอปปลายทาง

| งานเดิม | Candidate และ source หลัก | ข้อเสนอและสิ่งที่ต้องพิสูจน์ |
|---|---|---|
| Text layout/raster | [Parley](https://github.com/linebender/parley), [Parley API](https://docs.rs/parley/latest/parley/) | เลือกก่อนเพราะตรง reference; ทำ Moxzk font fitting/runs/outlines เองรอบ engine; pin exact versions หลัง spike |
| Text alternative | [cosmic-text](https://github.com/pop-os/cosmic-text), [API](https://docs.rs/cosmic-text/latest/cosmic_text/), [rustybuzz API](https://docs.rs/rustybuzz/latest/rustybuzz/) | cosmic-text มี shaping/layout/editing; rustybuzz เป็น shaper ไม่ใช่ rich document/editor/export ทั้งชุด. ไม่เพิ่มสอง text engines ใน production โดยไม่มีเหตุผล |
| PNG/JPEG/WebP/BMP/AVIF | Rust `image` / codec crates ที่ตรง format | ต้องตรวจ decoded samples, orientation, alpha, RGB/BGR, JPEG quality และ AVIF decode ที่ Moxzk รับจริง; PhotoCraft optional AVIF export ไม่พิสูจน์ AVIF import parity |
| Detection/OCR/inpaint ONNX | [ort](https://docs.rs/ort/latest/ort/), [ONNX Runtime](https://github.com/microsoft/onnxruntime) | มี Rust binding จริง; อ่าน `2.0.0-rc.13` ตอนตรวจ ซึ่งยังเป็น RC. pin binding กับ runtime DLL/API version และ EP ที่ตรงกัน. Port preprocess/postprocess/tokenizer/decode ด้วย; inference สำเร็จอย่างเดียวไม่ถือ parity |
| CPU/AMD/NVIDIA profiles | [ORT DirectML](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html) | CPU mandatory; DirectML สำหรับ Windows ต้อง sequential execution/disable memory patterns และไม่เรียก Run พร้อมกันบน session เดียว. CUDA เป็น optional profile ต้องตรวจ version pairing แยก |
| Future Windows acceleration | DirectML docs ระบุ sustained engineering และแนะนำ WinML สำหรับ development ใหม่ | ไม่ย้าย existing model profile ไป WinML พร้อม rewrite ทั้งแอปโดยไม่มี spike; รักษา provider seam เพื่อเลือก runtime ภายหลัง |
| OpenCV algorithms | [opencv-rust](https://github.com/twistedfall/opencv-rust) | เริ่มใช้เฉพาะ modules ที่ต้องรักษา behavior เดิม เช่น resize/contours/morphology/inpaint; ต้องมี OpenCV/Clang build deps และ native distribution. ลด default features; อย่าแทนทุก cv2 operation ด้วย handwritten Rust เพื่อให้เป็น pure Rust |
| PDF import/export | [pdfium-render](https://github.com/ajrcarey/pdfium-render) | มี render/image extraction/document creation จริง แต่ต้องจัดหา Pdfium binary/version/license notices. PDF extraction กับ rendering อาจต่างผลจาก pypdfium2/PDFium เดิม; freeze corpus. `thread_safe` serializes calls จึงไม่แปลว่า parallel PDF acceleration |
| CBZ/ZIP | [zip-rs](https://github.com/zip-rs/zip2) | import lazy entries, bounded extraction, natural sort, export CBZ/ZIP; ไม่โหลดทุก page ก่อนเปิด project |
| CB7/7z | [sevenz-rust2 API](https://docs.rs/sevenz-rust2/latest/sevenz_rust2/) | library มี encode/decode เส้นทาง; ต้อง verify compression/encryption compatibility + maintained release/license ก่อนเลือก lock. External 7-Zip ที่ใช้อยู่เป็น fallback ที่ไม่มี Python ได้ |
| CBR/RAR | existing 7-Zip/WinRAR executable adapter | Rust `zip` ไม่อ่าน RAR. รักษา external tool detection/prompt ที่เจ้าของใช้ไว้ก่อน; อย่าประกาศ RAR parity เพราะอ่าน ZIP ได้ |
| EPUB | [epub-rs](https://github.com/danigm/epub-rs) หรือ ZIP + XML parser | repo ระบุ reading EPUB; ไม่ถือว่ามี export EPUB และไม่ถือว่าทุก EPUB ต้อง render HTML. พิสูจน์ image discovery/order/relative URI/fixed-layout corpus เดิม; export ตาม capability เดิมที่ตรวจจริง |
| `.mxpr` SQLite | [rusqlite](https://github.com/rusqlite/rusqlite) | bundled SQLite ช่วย Windows packaging; เก็บ schema/blob hashes/lazy materialization ตาม project state v2, transaction + schema compatibility; ไม่แทนเป็น PhotoCraft ZIP format |
| HTTP/Ollama/online translation | Rust HTTP client + JSON + async runtime ที่เลือกตามจริง | provider URLs/auth/errors/retry/cache/prompts อยู่ใน adapter; retain Ollama external process model ไม่ฝัง LLM framework ใหม่ |
| Credentials | [keyring-rs ecosystem](https://github.com/open-source-cooperative/keyring-rs) หรือ Windows Credential Manager/DPAPI bindings | ปัจจุบัน keyring แยก core/stores; เลือก Windows store ที่จำเป็น ไม่ compile CLI ที่ดึง stores ทุก platform. Migration ต้องอ่าน Qt settings เก่าอย่างตั้งใจ และไม่ส่ง keys ไป project file/log |
| Windows integration | [windows-rs](https://github.com/microsoft/windows-rs) | จำกัด feature/bindings: DWM/window frame, DPI, app dirs, file dialogs, registry, signing. Native API ไม่ใช่ต้องรับทั้ง umbrella dependency มาใน every crate |
| Microsoft OCR / OneOCR | [Windows.Media.Ocr](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr.ocrengine?view=winrt-26100) + existing OneOCR source | public WinRT OCR **ไม่ใช่** Snipping Tool OneOCR engine เดิม. ถ้าคง OneOCR ต้อง port dynamic DLL calls + current runtime discovery/version/signature checks + isolation; ไม่มี public API promise ที่พิสูจน์ในรอบนี้ |

การมี crate อยู่จริงและ docs สดเป็น feasibility evidence ไม่ใช่ compatibility signoff. ก่อน lock dependency ต้องตรวจ Rust MSRV, Windows x64 binaries, license files, native ABI/CRT, active release/history และ footprint จาก feature set ที่เลือกจริง. ยังไม่ได้ compile candidates, benchmark binary size หรือวัด RAM บนเครื่องนี้

### OneOCR เป็น native risk ที่ควรแยกชัดเจน

`modules/ocr/oneocr_runtime.py:REQUIRED_FILES:14` ต้องใช้ `oneocr.dll`, `oneocr.onemodel`, `onnxruntime.dll`; `discover_snipping_tool:36` อ่าน installed package, version/architecture และ Authenticode; `install_from_snipping_tool:87` จัดวาง runtime version. สิ่งเหล่านี้ไม่หายเพียงเพราะย้ายภาษา. Rust ต้องใช้ runtime version ที่เชื่อถือได้และ package discovery ที่ไม่ rely บน Python package, พร้อม subprocess/native worker เพื่อจำกัด crash. คง public Microsoft OCR เป็นอีก adapter ตาม behavior เดิม หากไม่มี OneOCR DLL ให้รายงาน unavailable ไม่สลับ engine เงียบๆ เพราะผล OCR อาจต่าง

### รูปแบบ `.mxpr` ที่เป็น blocker สำคัญกว่า GUI shell

`app/projects/project_state_v2.py:is_sqlite_project_file:26`, `_init_schema:45`, `save_state_to_proj_file_v2:230`, `_load_from_legacy_state_blob:691`, `load_state_from_proj_file_v2:732` แสดงว่า SQLite file recognition ไม่ได้พิสูจน์ทุก record ข้างใน portable. Source ปัจจุบันใช้ MsgPack typed tags (`parsers.py`) และ legacy ZIP/state.msgpack ไม่พบ pickle ในเส้นทางนี้. ต้องทำ native Rust decoder ของ arrays/colors/paths/Qt enum numbers/rich text subset และ legacy state blob โดยไม่โหลด Qt หรือ Python objects. รักษา unknown payload และ source originals จนมี roundtrip evidence; แอป Python เก่าใช้เป็น development oracle ได้ แต่ไม่เป็นข้อกำหนดเพื่อเปิดไฟล์ใน Rust final app

## 5. ความหมายของ no-Python acceptance

Final installer/portable เปิดบน Windows ที่ไม่มี Python, uv, pip หรือ Python site-packages ได้; ไม่มี bundled interpreter, `python*.dll`, PySide6, PyTorch Python package, PyO3 หรือ Python worker. ทุก retained Detection/OCR/inpaint path ที่กำหนดใน feature matrix ต้องรันผ่าน native runtime. Helpers ของ vendored training/model code ไม่ใช่ active product feature ทั้งหมด; แยก active/optional/legacy จาก source และ fixtures ก่อนตัดสิน scope ไม่เปลี่ยน engine หรือถอด required feature เงียบ ๆ. Ollama/7-Zip/native DLL ที่ตั้งใจเป็น dependencies ต้องแสดง install/discovery/error behavior ชัดเจน

Build/export model ขั้นเตรียม artifact อาจใช้ Python บนเครื่องพัฒนาเป็นการชั่วคราว แต่ต้องบันทึกว่าเป็น artifact preparation ไม่ใช่ runtime feature. หากเจ้าของต้องการแม้แต่ build/dev tooling ไม่มี Python ให้ขยายเกณฑ์นี้แยก เพราะ ONNX export ของบาง upstream model อาจยังใช้ Python; อย่าแอบฝัง exporter ในแอป

ความเบาต้องวัดหลังตัด Python แต่ยังไม่ตั้งเปอร์เซ็นต์ลดเอง: cold launch, idle private bytes/working set, model-warm RAM/VRAM, page load/export peak, installer excluding/including model cache, task p50/p95, GPU/CPU fallback. Native model weights และ inference buffers มักเป็นก้อนใหญ่ที่ภาษาใหม่ไม่ได้ลดเอง; รวม test no installed Python และ binary dependency manifest ใน release gate

## 6. Matt skills: local เทียบ current upstream ครบ directory

Local source metadata: `skills-lock.json` บันทึก `source = mattpocock/skills`, `skillPath` และ `computedHash`; hash เหล่านี้ไม่ใช่ Git commit และไม่ได้บอกวันที่ install. Upstream ที่อ่านจริง: `49dd158d1076134a641b33efb035946536778336`, repository package changelog `1.3.1`. Sources: [pinned Matt skills tree](https://github.com/mattpocock/skills/tree/49dd158d1076134a641b33efb035946536778336), [changelog](https://github.com/mattpocock/skills/blob/49dd158d1076134a641b33efb035946536778336/CHANGELOG.md).

วิธีตรวจ: ใช้ entries ของ Matt ใน lock จำนวน 38 รายการ; หา SKILL.md upstream ตาม stored path หรือ exact folder name เมื่อย้าย; เปรียบเทียบ **ทุกไฟล์ใต้ directory** ด้วย relative path + SHA256 รวม agents metadata, references, templates และ scripts แล้วตรวจซ้ำด้วย canonical LF text comparison เพื่อแยก CRLF-only drift. ทั้งสองวิธีให้จำนวน changed/identical/missing ตรงกัน. ไม่เปรียบเทียบแค่ SKILL.md. `.agents/skills/graphify` ไม่ใช่ Matt entry จึงไม่นับในจำนวนนี้

ผล: **21 directories เปลี่ยน**, **16 directories เหมือนเดิมทั้ง directory**, **1 skill ไม่พบแล้วใน upstream**. Upstream มี 38 skill directories เพราะมี `chief-of-staff` ใหม่แทนจำนวนที่หายไป; จำนวนเท่ากันไม่แปลว่าไม่มี update

| Skill | สถานะเต็ม directory | ไฟล์ที่ต่าง / ผลต่อรอบนี้ |
|---|---|---|
| improve-codebase-architecture | changed | `SKILL.md`; เปลี่ยน domain doc convention จาก CONTEXT.md เป็น GLOSSARY.md. Local user-invoked skill ใช้ได้กับรอบ architecture planning นี้; ไม่ต้องอัปเดตก่อนอ่าน repo |
| codebase-design | changed | `DESIGN-IT-TWICE.md`; entrypoint SKILL.md เหมือนเดิมแต่ supporting instructions เปลี่ยน จึงต้องตรวจ directory ทั้งหมด |
| research | identical | เหมาะกับ source legwork ที่แบ่งให้ subagent และบันทึกพร้อม citations |
| prototype | identical | ใช้ภายหลังเพื่อพิสูจน์ Thai editor / ONNX / `.mxpr` โดยไม่ทำ full rewrite ก่อน; รอบนี้ยังไม่รัน prototype |
| grilling | changed | `SKILL.md`; เพิ่ม separators/ปรับ wording ของคำถาม ใช้เฉพาะ tradeoff ที่ต้องถามเจ้าของ |
| domain-modeling | changed | `CONTEXT-FORMAT.md` ถูกแทนด้วย `GLOSSARY-FORMAT.md`, `SKILL.md` |
| tdd | changed | `SKILL.md` |
| code-review | changed | `SKILL.md` |
| diagnosing-bugs | changed | `SKILL.md`, `scripts/hitl-loop.template.sh` |
| implement-spec | changed + moved | จาก `skills/in-progress/` เป็น `skills/engineering/`; `SKILL.md`, `agents/openai.yaml` เปลี่ยน. เหมาะเมื่ออนุมัติ implement spec ทั้ง graph แล้ว ไม่ใช้รอบ planning |
| pr | changed + moved | ไป `skills/engineering/pr`; `SKILL.md`, เพิ่ม `CREDITS.md` |
| retro | identical + moved | ไป `skills/engineering/retro`; เนื้อหา directory เหมือน local |
| resolving-merge-conflicts | removed | CHANGELOG ระบุลบและไม่มี dedicated replacement; local ยังอยู่ |
| chief-of-staff | new upstream | ไม่ได้ติดตั้งใน local; ไม่จำเป็นต่อ Rust migration นี้ |

Changed อีก 12 directories ที่ไม่ได้แจกแจงเหตุผลข้างบน: `ask-matt`, `claude-handoff`, `git-guardrails-claude-code`, `handoff`, `implement`, `setup-matt-pocock-skills`, `teach`, `to-tickets`, `triage`, `wait-what`, `wayfinder`, `wizard`.

Identical ทั้งหมด 16: `grill-me`, `grill-with-docs`, `loop-me`, `migrate-to-shoehorn`, `prototype`, `research`, `retro`, `scaffold-exercises`, `setup-pre-commit`, `setup-ts-deep-modules`, `to-questionnaire`, `to-spec`, `writing-beats`, `writing-for-agents`, `writing-fragments`, `writing-shape`.

ข้อเสนอ: ใช้ `improve-codebase-architecture` + `codebase-design` + `research` ในรอบนี้และส่งมอบ candidate report/migration evidence. เมื่อเริ่ม implementation ใช้ `prototype`, `tdd`, `code-review` ตามงานจริง. `setup-ts-deep-modules` / `migrate-to-shoehorn` ผูก TypeScript ไม่เหมาะกับ Rust/Python migration โดยตรง

ผลเปรียบเทียบข้างบนเป็น snapshot ก่อนติดตั้ง ขณะที่ domain document ยังชื่อ `CONTEXT.md`. หลังเจ้าของสั่งอัปเดตและขอใช้ชื่อใหม่ ได้ติดตั้ง skills จริงและย้าย domain document ไป root `GLOSSARY.md` โดยคงเนื้อหาเดิมครบ พร้อมแก้ references ใน AGENTS/README/รายงาน. ดู [installation report](SKILLS_AND_ARCHITECTURE.md) และ [revision/hash manifest](skill-installation.json)

## 7. ข้อเสนอด้าน architecture ที่มีเหตุผลจากหลักฐาน

1. **Strong: deepen PageState mutation/history module.** นำ content edit, object order, stroke/patch application และ dirty revision ไว้ใกล้ invariant เดียว แทน mapping Qt undo commands แบบหนึ่งต่อหนึ่ง. Leverage คือ manual, automatic และ search edits ได้ behavior เดียว; locality ทำให้ replay/test bug ข้าม flows ง่ายขึ้น. Deletion test: ลบ UI-specific state copies ที่ไม่ได้เพิ่ม invariant แล้ว complexity ไม่ควรถูกย้ายไป callers
2. **Strong: deepen text layout module.** layout/runs/cluster offsets/font fitting/outline และ export ต้องอยู่ด้วยกันหลัง small interface; UI handles caret/selection/events. มี seam ของ font provider และ rendering output ที่เป็น variation จริง. ลด text metrics ที่วัดด้วย engine หนึ่งแล้ว export อีก engine หนึ่ง
3. **Strong: deepen PipelineEngine result application.** task snapshot + stable PageId/source digest/config digest + UI-thread apply; keep OCR/inpaint/translation adapters เนื่องจากมีหลาย providers จริง. การย้าย Qt signals อย่างเดียวไม่แก้ stale result invariant
4. **Worth exploring: COW tile raster module.** ให้ thumbnail/patch export/history ใช้ immutable rasters + memory budget ก่อน แล้วใช้ tile representation หาก memory evidence ชี้ว่าพอคืนค่า maintenance cost. PhotoCraft มี leverage ต่อ Photoshop-sized documents มากกว่า Moxzk regular pages จึงไม่ควรจัดเป็น mandatory stage ตั้งแต่เริ่ม
5. **Speculative: full PhotoCraft command registry หรือ 25 crates.** หน้าตาของ code organization ไม่ใช่เจ้าของ workflow. เริ่มจำนวน Rust modules/crates เท่าที่ compiler layering และ native adapters ต้องการจริง; อย่าสร้าง forwarding modules ที่ interface พอกับ implementation

คำศัพท์ architecture ในส่วนนี้ใช้ module/interface/depth/seam/adapter/leverage/locality ตาม local `codebase-design`; เป็น candidate framing เท่านั้น ไม่ freeze interface signatures ก่อน feasibility evidence

## 8. สิ่งที่ยังไม่ได้ยืนยันและต้องมี release gate

- Thai keyboard/IME/selection และ layout matching Qt/PIL/PyThaiNLP บน font งานจริง: ยังไม่ได้ทดสอบ Rust prototype
- Live online provider / API payload behavior / response parser: ต้องใช้ fixture และ manual integration ภายหลัง; รอบนี้ไม่ส่ง credentials หรือ request ที่คิดเงินจริง
- ONNX preprocess/postprocess ทุก detector/OCR/inpaint, CUDA/DirectML DLL pairing: ยังไม่ได้รัน native model inference
- OneOCR DLL ABI/crash isolation: ตรวจ Python source แล้ว แต่ยังไม่ port หรือ validate binding
- `.mxpr` SQLite / legacy portable conversion / Qt HTML subset / old Webtoon state into regular pages: ต้องมี copied corpus; ห้ามแก้ source project ของเจ้าของ
- Image/PDF/EPUB/RAR/7z parity: มี library path ที่เป็นไปได้ แต่ยังไม่มี corpus outcome ของ Rust
- Windows installer without Python, app/settings migration, DWM/DPI/file associations: ยังไม่มี package build
- No performance, binary size, memory or installer reduction claims are measured here

ยอมรับว่า route นี้ feasible เมื่อ spikes ให้ผลผ่านกับ fixture และ installation constraints ที่ระบุ; ยอมรับว่า migration complete เมื่อ feature matrix ของ Moxzk ทุก retained capability มี end-to-end outcome และ Python-free clean-machine package ผ่าน. PhotoCraft จะช่วยลดงานคิด/ลองของ canvas ได้ แต่ไม่แทนการพิสูจน์ทั้ง workflow
