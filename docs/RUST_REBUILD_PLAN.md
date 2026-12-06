# แผนสร้าง Moxzk รุ่น Rust จากศูนย์

- **สถานะ** แผนสำหรับเริ่มงาน ณ 6 ธันวาคม 2026
- **ต้นแบบ** Moxzk Avalonia `main` ที่ `f859188d8c8d3936975ea9ae566a15ce571e5607` บน Windows
- **ปลายทาง** แอป Windows x64 ที่เขียน UI, เอกสาร และการควบคุมงานด้วย Rust ใช้โมเดล ไฟล์พจนานุกรม และ native runtime เดิมผ่านตัวเรียก และทำงานแทนรุ่น Avalonia ได้ในเส้นทางที่รองรับทั้งหมด

[รายการตรวจรับและหลักฐาน Win32](RUST_CLONE_ACCEPTANCE.md) · [แหล่งอ้างอิง Storytold](research/STORYTOLD_RUST_REFERENCES.md) · [สเปก .mzk และผลวัด](RUST_MZK_FORMAT.md) · [ค่าประมวลผลที่ต้องรักษา](RUST_PROCESSING_BASELINE.md) · [บันทึกการตัดสินใจ RepoBrain](../.repobrain/decisions/log.md)

## 1. เป้าหมาย UI 99% และ workflow 90%

- เริ่มใน repo ใหม่พร้อม git history และ Cargo ของตัวเอง ใช้ Avalonia เป็นโปรแกรมอ้างอิงที่เปิดควบคู่กันได้ การศึกษาหรือ port โค้ดจาก Storytold เป็นรายส่วนได้เมื่อมีประโยชน์และตรวจเงื่อนไข license/NOTICE แล้ว
- **หน้าต่างและตำแหน่ง UI อย่างน้อย 99%** ยึดการจัดวางจาก Avalonia ทั้งหน้าต่างหลัก, Canvas, Pages, Layers, Inspector, toolbar, Settings และ dialog ตรวจตำแหน่ง ขนาด การจัดแนว การ dock และลำดับของปุ่มที่มีอยู่ ใช้ตำแหน่งและพื้นที่กดเดิมเมื่อนำไอคอน Storytold มาแทน
- **Workflow เดิมอย่างน้อย 90%** รักษาทางเข้า ลำดับงาน จุดตรวจรับผล คีย์ลัดและ focus ที่ผู้ใช้คุ้นเคย ส่วนที่เปลี่ยนมีไว้ปรับปรุงการทำงานเท่านั้น ทุกงานที่อยู่ในตารางฟีเจอร์ยังต้องทำจนได้ผลครบ ใช้ตัวอย่างจาก Storytold แทนหรือปรับของเดิมเมื่อพิสูจน์ได้ว่าชัดขึ้น ใช้ขั้นตอนน้อยลง ทำงานลื่นขึ้น หรือจัดการข้อผิดพลาดได้ดีขึ้น
- ใช้ไอคอนจาก Storytold แทนสัญลักษณ์เดิมเมื่อสื่อคำสั่งเดียวกันหรือใกล้เคียงจนผู้ใช้เข้าใจได้ถูกต้อง เลือกจากความหมายของปุ่มในบริบทนั้นและตรึงที่มาไว้ คำสั่งเฉพาะของ Moxzk ที่ไม่มีรูปเหมาะสมให้ใช้สัญลักษณ์เดิม ดู [ตารางเทียบไอคอน](research/STORYTOLD_RUST_REFERENCES.md#ไอคอนสำหรับ-moxzk)
- รุ่น Rust ใช้ `.mzk` แบบ SQLite v1 สำหรับ Open, Save และ Save As เก็บ bytes ของภาพต้นฉบับและ thumbnail ของ Pages แยกตารางเพื่อให้เปิดรายการหน้าได้โดยอ่านภาพขนาดย่อ การเปิดหรือแปลงเซฟเก่า `.moxzk` และ `.mxpr` อยู่นอกขอบเขตรุ่นแรก [สเปก .mzk](RUST_MZK_FORMAT.md)
- รองรับค่าเครื่อง ค่าโปรเจกต์ และพฤติกรรมการคงค่าตามลำดับปัจจุบัน ใช้พื้นที่ settings/cache/recovery ใหม่สำหรับ Rust เพื่อติดตั้งคู่กันได้ มีทางนำเข้าค่าที่รองรับจากสำเนา settings และเลือกว่าจะนำเข้าคีย์ผ่าน Windows Credential Manager หนึ่งครั้งหรือใส่ใหม่ เก็บ ID โปรไฟล์เมื่อจำเป็นต่อการอ้างอิง และไม่พาคีย์เข้า JSON, logs หรือไฟล์โปรเจกต์
- เก็บโมเดลและ dictionary ชุดเดิม รวมถึงขั้นเตรียมภาพ การตีความผล เกณฑ์ routing และ fallback เปลี่ยนตัวเรียกภาษา C# เป็น Rust โดยตรึง runtime ที่ check แล้วเป็นค่าเริ่มต้น การปรับโมเดล ตัวตรวจ หรือ performance เพิ่มเติมเป็นงานหลังจากผ่านการเทียบ
- **เงื่อนไขความถูกต้องต้องผ่านครบ** เช่น ID/order, raw source text, byte ภาพต้นฉบับ, archive semantics, Undo/Recovery, ขอบเขตการเขียน และการอนุญาตส่งข้อมูล ผลที่ต้องเทียบภายใต้เงื่อนไข เช่น PNG จาก rasterizer คนละตัวหรือ inference ข้าม GPU ให้กำหนดขอบเขตความต่างจาก repeat runs ของ Avalonia และตรวจรอยสำคัญด้วยคน ส่วน Google ใช้ replay response เดียวเพื่อเทียบ และใช้ live run ที่เจ้าของอนุญาตตรวจ integration จริง
- ยึดพฤติกรรมที่เจ้าของกำหนดใน `APP_FLOW` และพฤติกรรมที่ตรวจในซอร์สปัจจุบัน หากเจอเอกสารเก่าขัดกับซอร์ส ให้บันทึกความต่างพร้อม test case ก่อนนำไปใช้ เรื่องที่ต้นแบบยังรอการยืนยันเก็บสถานะไว้ในรายการตรวจ

[สัญญาการใช้งาน](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/APP_FLOW.md) · [หน้าตาและการควบคุม](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/UI_BASELINE.md) · [เจ้าของข้อมูลและอายุของงาน](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/CONTEXT.md) · [สเปกไฟล์ของ Avalonia สำหรับอ้างอิงพฤติกรรม](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/PROJECT_FORMAT.md)

## 2. ทางเลือกเทคนิคที่ควรลองก่อนล็อก

| ชั้น | ตัวเลือกแรก | สิ่งที่ต้องผ่านก่อนเลือกจริง |
| --- | --- | --- |
| หน้าต่างและ UI | ทดลอง `egui/eframe + winit` หนึ่ง stack บน Windows เพราะมีแนวทางอ้างอิงจาก PhotoCraft และ DeckCraft ใช้ version ที่เข้ากันได้ชุดเดียว | คีย์ลัดและ focus scope, Thai UI/IME, การสลับ Inspector/Canvas, Narrator, file dialog/drag-drop, 100/125/150% DPI และการย้ายข้ามจอ ทดสอบทั้ง backend มาตรฐานและเฉพาะจุดที่ fork จำเป็น ถ้าไม่ผ่านให้เทียบกับแนวทางใช้ native text input หรือใช้ DirectWrite สำหรับ text/layout ก่อนเลือก framework ทั้งแอป |
| Canvas และการวาด | ใช้ภาพ composited กับ overlay แยกชั้น แนว PhotoCraft สำหรับ viewport/Paint และ FigCraft/DeckCraft สำหรับ editable text box, glyph และ caret ทดลองส่ง scene เดียวสู่ renderer ของ Canvas และ offscreen export | ภาพต้นฉบับ, Clean, Paint, lettering อยู่ลำดับถูกต้อง การ clipping, premultiplied alpha, sampling, outline และ aspect ถูกทั้งบนจอและ PNG ทดสอบ software/offscreen และการเสีย GPU device โดยยังแก้เอกสารและ export ได้ |
| ภาษาไทย | ทดลอง Parley/HarfRust หรือ HarfRust + layout บาง ๆ ตามกรอบจริง เลือกฟอนต์จากระบบ Windows อย่างคงที่ ใช้ Windows ICU เป็นตัวเทียบพฤติกรรมต้นแบบก่อน และลอง `craft-text`/ICU4X เมื่อจุดตัดคำและนโยบายคำกว้างเกินกรอบผ่านชุดเทียบ | จุดตัดบรรทัด, baseline, line spacing, fallback, grapheme, caret/selection, width/height และ outline ใช้ layout instance หรือข้อมูล glyph เดียวกันกับ Fit/export เปรียบเทียบทั้งฟอนต์ที่เจ้าของใช้และฟอนต์หาย เคสโต้ตอบผ่าน Windows จริง |
| รูปและไฟล์ | ใช้ SQLite ผ่าน `rusqlite` สำหรับ `.mzk` และไลบรารีภาพที่รองรับ codec เดิม แยก artwork, ภาพ Clean/Paint และ JPEG thumbnail 320 px | เทียบ decode/resize/encode, alpha, EXIF/color handling ตามต้นแบบ ตรวจ Save แบบแก้เฉพาะหน้า, Save As, rollback เมื่อ process ล่ม, ความถูกต้องของ ID และการโหลด thumbnail โดยไม่ถอดภาพเต็ม |
| Inference | ONNX Runtime Windows CPU/CUDA ชุดเดิมผ่าน `ort` หาก pin/load DLL และเวอร์ชัน API ได้ ใช้ binding C API แบบแคบเมื่อ binding ระดับสูงปรับค่า provider/session เดิมไม่ได้ | probe เวอร์ชันจริงและ tensor contract ตาม baseline โหลด CUDA ใน worker แยก ONNX DLL ของ parent ให้เป็น CPU และตรวจว่ารัน provider ที่ตั้งใจจริงผ่าน profiling/probe |
| OCR และ Cloud | ใช้โมเดล ONNX ของ OCR เดิมและพอร์ตการเตรียมภาพ, routing, decoder, normalization ที่ Avalonia ใช้ ทำ Windows OneOCR adapter ผ่านของที่ติดตั้งถูกต้อง และทำ HTTP adapter ของ Google Developer API | เทียบ script routing, confidence/geometry/order, text และข้อผิดพลาดจาก fixture เดิม ตรวจ request schema/permission และ response validation ผ่าน replay โดยใช้ชื่อโมเดลที่ผู้ใช้เลือกใน Settings |

อ่าน **PhotoCraft** สำหรับ Canvas/Paint, **FigCraft** สำหรับกล่องข้อความไทย/IME/Fit และ **DeckCraft** สำหรับ glyph/caret/render เป็นสามตัวแรก ใช้ **`craft-text`** หรือแนวทางใน WordCraft/KhianKrub เมื่อต้องหาจุดตัดคำไทย เพิ่ม LightCraft/DesignCraft/VectorCraft เฉพาะโจทย์ cache, worker หรือ outline การใช้หลายแอปผ่าน Cargo พร้อมกันจะดึง document model และชุด dependency ต่างกันเข้ามา ควรย้ายเฉพาะ behavior หรือใช้ crate เล็กที่มี API ตรงงาน [ตาราง Storytold](research/STORYTOLD_RUST_REFERENCES.md)

## 3. ส่วนประกอบและสัญญาระหว่างกัน

เริ่มด้วย Cargo package เดียวและแยก module ตามเจ้าของข้อมูล แยก crate เฉพาะเมื่อโปรแกรมทดสอบหรือ worker ต้องใช้ส่วนเดียวกันอย่างเป็นอิสระ

| ส่วน | สิ่งที่เป็นเจ้าของ | ข้อมูลที่ผ่านขอบเขต |
| --- | --- | --- |
| `document` | Project/Page/Region/Text/Patch/Paint, stable IDs, ลำดับ, command, undo/redo, dirty baseline, revision และกติกาความเข้ากันได้ของผล | ใช้ page snapshot ที่อ่านอย่างเดียวสำหรับงานหนัก ตอบกลับเป็นผลที่มี target ให้ตรวจและแปลงเป็น document command |
| `desktop` | หน้าต่างกับ panels, focus/shortcuts, viewport กับ pointer capture, คำสั่งเริ่ม/หยุด, draft ของการพิมพ์/ลาก/ระบาย, progress/toast | ปล่อย command ครั้งเดียวเมื่อ gesture หรือการแก้ที่ต้องรวม history เสร็จ ยกเลิก preview ด้วย Escape/capture loss/เปลี่ยนเจ้าของตามต้นแบบ |
| `render` | สัดส่วน source pixel ↔ viewport, image/cache lifetime, text layout, compositing, offscreen render | รับ snapshot และ font/viewport params ผล layout ส่ง glyph/ตำแหน่ง/บรรทัด/overflow/caret/hit geometry ให้ทุก caller ใช้ร่วมกัน Render export จาก page snapshot บน 96 DPI source pixel dimensions |
| `storage` | SQLite `.mzk`, transaction ของ Save, Save As แบบ staging, image import, thumbnail, recovery lease, workflow cache, local preferences | ตรวจเวอร์ชันและ metadata ก่อนแทนเอกสารที่เปิดอยู่ โหลดภาพเต็มของหน้าที่ใช้และ thumbnail ของแถวที่เห็น เก็บ Recovery และ WorkflowCache เป็นคนละวงจร เก็บ secrets ใน Credential Manager |
| `workflow` | scope, recipe precedence, job state, Stop/Review/Apply/Retry, ready/notes, run snapshots, page dependencies | job capture ข้อมูลเฉพาะ stage และ (generation) ที่จำเป็น ปล่อย draft แยกจากข้อมูลที่รับแล้ว ขณะ apply ตรวจ document/page lifetime กับ revision/fingerprint ของ input ที่งานนั้นอาศัย |
| `processing` | Detect, OCR, translation, mask/Clean, model inventory, CPU/GPU runtime และ cache | ใช้รูป/geometry/settings ที่ capture แล้วและคืน typed outputs, diagnostics กับ actual provider การ publish เข้าหน้าจอหรือเอกสารเกิดที่ caller ผ่านกติกาเดียว |

ข้อกำหนดที่ต้องคงไว้ตั้งแต่เริ่มเขียน

1. `PageId` คงที่ขณะเรียงหน้าใหม่ การลบแล้ว Undo คืน page identity ตามสัญญาเอกสาร ส่วนงานค้างที่ target นั้นถูกลบหมดสิทธิ์เผยแพร่ผล แม้ Undo หรือเปิดเอกสารเดิมขึ้นมาใหม่ การเปลี่ยน selection เปลี่ยนเพียงมุมมอง
2. ขอบเขต stale ต่างกันตาม stage เช่น เปลี่ยน accepted source/crop ทำให้ OCR result เก่า แต่การย้าย lettering ไม่ได้เปลี่ยน OCR crop ขณะที่แปลต้องตรวจ writable ID และ source/context/output ตาม scope การจัดสไตล์หรือย้ายกรอบอย่างเดียวไม่ควรทำให้แปลไปผิดกรอบหรือถูกปฏิเสธเกินจำเป็น
3. Source artwork คง bytes เดิม SourceRegion, editable lettering, Clean patch และ Paint tile มีเจ้าของอิสระ เก็บความสัมพันธ์ตอนลบ/Undo ตามต้นแบบ การซ้อนภาพเรียง artwork → Clean patches → Paint → lettering ส่วนกรอบเลือก, mask draft, hover และ cue ใช้บน Canvas เท่านั้น
4. document apply และ save baseline ตรวจ lifetime ทุกครั้ง ตอน Save จบ document อาจมี edit ที่ใหม่กว่า snapshot จึงต้องคงสถานะ dirty อย่าวาง inference, decode/encode งานใหญ่, hash model หรือเขียนไฟล์บน UI loop
5. ใช้ UTF-8 และ boundary ที่ไม่แบ่ง grapheme ภายใน model/editor แปลง offset ที่ API boundary ตามหน่วยที่ใช้ คงกติกาที่ผู้ใช้เห็น เช่น เพดาน Story ที่นับ UTF-16 และการเรียงข้อความ ตรวจ ID, finite values และความสอดคล้องของ fingerprints เมื่อบันทึกแล้วเปิด `.mzk` ซ้ำ
6. เริ่ม cloud request เฉพาะ user action เทียบชนิด request ว่า text-only, crops หรือ page และ binding กับโปรไฟล์ที่ capture ไว้ Open/Recovery คืนข้อมูลในเครื่อง การ Retry, การแนบภาพ และการเขียนทับ accepted output ต้องรักษาขอบเขตที่ผู้ใช้เลือก

[EditorDocument](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Editing/EditorDocument.cs) · [สัญญาโปรเจกต์และงานค้าง](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/CONTEXT.md) · [Canvas](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.cs) · [Recipe](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/WorkflowRecipe.cs) · [Workflow state](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/WorkflowRun.cs)

## 4. รายการงานและเกณฑ์ผ่านตามลำดับ

### 0 บันทึกต้นแบบที่รันซ้ำได้

- Pin source SHA กับ build manifest, SDK/runtime, hashes ของ executable และ dependency lock, fixture/image hash พร้อมลำดับ, model file+dictionary hash, OCR/GPU/Windows/font/driver environment และ settings ที่ใช้จริงต่อการทดสอบ บันทึกค่าเป็นสามแหล่งคือ default จากซอร์ส, preference ที่ runtime โหลดจริง, ค่าเฉพาะ run/fixture
- สร้างรายการปุ่ม เมนู context, ช็อตคัต, panel, dialog, error และ enabled state ตามเส้นทางจาก AXAML และ code-behind แล้วตรวจด้วย Avalonia ผ่าน Windows จริง เก็บ screenshot ที่ระบุ DPI, viewport, ฟอนต์, page, zoom และ feature state ผล headless ใช้เทียบ layout ขั้นแรก
- กำหนดรายการตำแหน่ง UI และจุดตรวจ workflow ที่จะใช้เป็นตัวหารก่อนพอร์ต รวมงานปกติและงานที่หยุด ล้มเหลว หรือกลับมาทำต่อ ผูกแต่ละปุ่มกับคำสั่งและชื่อที่ใช้กับ accessibility จากนั้นเริ่มเทียบไอคอนจากความหมายของคำสั่ง [วิธีนับ 99% และ 90%](#6-หลักฐานสำหรับเปรียบเทียบสองเวอร์ชัน)
- ใช้ภาพดิบอย่างน้อยหนึ่งหน้าและสร้างเอกสารเทียบจากคำสั่งเดียวกันในสองแอป ใช้ชุดหลัก 31 หน้า โดยใช้เลข 1, 10, 20, 31 สำหรับ smoke และครบชุดสำหรับ end-to-end พร้อมตัวอย่างภาษาญี่ปุ่น/จีนให้ตรงกับ OCR จริง สร้าง fixture `.mzk` สำหรับเทสต์ไฟล์เมื่อกำหนด schema แล้ว
- บันทึกหลักฐาน Stable result format ภายในชุดทดสอบ เช่น ปุ่ม/ขอบเขต, page and object IDs, commands+history, job transitions, crop and model trace, decoded pixel hashes, export order, timing และ peak RSS/VRAM การบันทึกคำแปลจริงหรือภาพของเจ้าของให้เก็บเฉพาะสำเนาที่ใช้ทดสอบในเครื่อง
- **ผ่านเมื่อ** ทุกแถวใน `5` มี Avalonia entrypoint, กรณีอ้างอิงและวิธีเทียบที่รันซ้ำได้ ข้อมูลที่ยังขาดระบุสถานะตามจริงและบล็อกเฉพาะ milestone ที่อาศัยข้อมูลนั้น

### 1 ตัดสิน graphics, input และ typography ด้วยตัวอย่างเล็ก

- สร้าง Rust shell ที่แสดงภาพหนึ่งหน้าและ text object หนึ่งกรอบในพิกัด source pixel รองรับ zoom/pan, hit test, พิมพ์/วาง/เลือก/Undo, Fit, สี/ขอบ/underline, overflow และ offscreen PNG เมื่อ Double-click/Enter จาก Canvas ให้โฟกัสและเลือกข้อความใน Inspector พร้อมอัปเดตตัวอย่างบน Canvas ตาม `FocusTextEditor` ของต้นแบบ [Canvas entry points](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.cs#L417) · [Inspector focus](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.axaml.cs#L538-L553)
- เทียบข้อความไทยมีและไม่มีเว้นวรรค, `ก่อนมั้ง`, คำที่กว้างเกินกรอบ, ท่าทางขึ้นบรรทัด manual, ไทยผสมอังกฤษ/ตัวเลข/emoji, รูป glyph ที่มีสระซ้อน, ฟอนต์จริงและ fallback รวมถึง extreme outline widths เทียบ Canvas กับ PNG ทั้งใน Rust และกับ Avalonia
- เปิดแอปจริงบน Windows ทดลองสลับภาษา, การพิมพ์เร็ว, caret/backspace/selection, focus ที่เลือกจาก canvas/inspector, clipboard, Ctrl+Z ที่ editor เทียบกับ document, pointer capture loss, keyboard-only และ Narrator ใช้ font family, weight และ DPI เดียวก่อนวิเคราะห์ความต่าง
- **ผ่านเมื่อ** ทีมเลือกหนึ่ง renderer และหนึ่ง host จากผลวัด/ผล interaction ระบุความต่างของ rasterization ที่ยอมรับได้ และผ่านกฎ whole-word fallback กับ shared Canvas/Fit/PNG

### 2 เปิดไฟล์ แก้แล้วเซฟได้ก่อนพอร์ตงานโมเดล

- สร้าง document commands สำหรับ Import, New/Open, insert/reorder/remove, standalone/linked source, layers, group edits และ undo/redo ทำ Save/Save As, หน้า Pages ที่โหลด thumbnail, Recovery, PNG/ZIP shell และ preferences ใน milestone เดียวกับการนำเข้าไฟล์ [schema และเกณฑ์ตรวจ .mzk](RUST_MZK_FORMAT.md)
- ทดสอบ Rust สร้าง → บันทึก `.mzk` → เปิดใหม่ เทียบข้อมูลที่บันทึกและ bytes ภาพต้นฉบับ ทดสอบไฟล์เสีย เวอร์ชันที่ไม่รองรับ ลิงก์ไม่ถูกต้อง ขนาดเกิน ปลายทางถูกล็อก ยกเลิก เขียนไม่สำเร็จ และปิด process ระหว่าง Save ทดสอบ Open ที่เลือกเซฟเก่าให้แจ้งชนิดไฟล์ที่รองรับและคงเอกสารที่เปิดอยู่
- **ผ่านเมื่อ** แก้โปรเจกต์ใน Rust บันทึกและเปิด `.mzk` ใหม่ได้ครบ failed open/save/export คงข้อมูลก่อนหน้า Recovery คืนเป็นเอกสารใหม่ที่ยังไม่บันทึก

### 3 ทำงานแก้หน้าและจัดข้อความครบ

- ขยาย Canvas/Pages/Layers/Inspector ให้ตรงทางเข้าเดิม รวม multi-select, marquee, pan/fit, line spacing, typography presets/propagation, ordering, Fit รายกรอบ/กลุ่ม, scoped Search & Replace และ focus rules
- ใช้ไอคอน Storytold ที่เทียบความหมายไว้แล้วในตำแหน่งเดิม ทดสอบการแยกปุ่มที่ใกล้กัน เช่น Redo กับ Retry และ Fit page กับ Fit text เทียบขนาดบน DPI เดียวกันและใช้การทดสอบคีย์บอร์ดเพื่อให้ชื่อและทางเข้ายังชัดเจน
- พอร์ต Paint/Erase/Compare และ eyedropper ตามต้นแบบ ปรับแค่ข้อมูลที่จำเป็นต่อ undo และวาดผ่าน pipeline เดียว เทียบ stroke ที่ข้าม tile, soft edge, stroke cancel, clipping ที่ขอบภาพ และ sampled color จากชั้นที่เลือก
- **ผ่านเมื่อ** focused test จาก `5` ทั้งหมดผ่าน พร้อม walkthrough บน desktop จริงที่มี page switching, Undo/Redo และ output audit โดยยังไม่พึ่งผลโมเดล

### 4 พอร์ต Local Detect/OCR/Clean แบบเทียบผลก่อนต่อ workflow

- ใช้โมเดลเดิมกับ adapter แล้วทำ comparison ระดับขั้น preprocessing → tensor → outputs → accepted candidates ตาม [ค่าประมวลผล](RUST_PROCESSING_BASELINE.md) เริ่ม CPU ก่อน แล้วเปิด optional CUDA หลัง parent/worker boundary ผ่าน
- ลำดับตรวจ Detect และ reading order → OCR อังกฤษ/ญี่ปุ่น/จีน/Local Auto/OneOCR กับ fallback → mask/flat fill/adaptive/full crop → Clean patch acceptance/OCR บนภาพเดิม ใช้ fixture ระดับ region ก่อน จากนั้นทดสอบ batch และทั้งบท
- เพิ่ม cancellation, queued waiter, corrupted/missing model, cache re-init, native failure, CPU fallback และ recovery ของ GPU แยกจากกรณี user Stop ทำ launch/probe บนเครื่อง CPU-only และ NVIDIA จริง ใช้ debug/model trace เพื่อยืนยัน actual path
- **ผ่านเมื่อ** ผ่านจุดเทียบ geometry, text, mask, provider และ accepted patches ตาม protocol ใน `6` และตรวจ runtime packaging โดยไม่อาศัย Toolkit/SDK ที่ติดตั้งไว้จากการพัฒนา

### 5 พอร์ต Google API, Story และ scope ของคำแปล

- ทำ settings profiles ของงานอ่าน/แปล, model list/thinking, key storage, language, schema, timeouts/limits, image modes และ paths ที่ตรวจคำตอบจาก mock/replay ตั้งแต่วันแรก
- ทำ selected translation, page Translate, explicit Retranslate, batch order, context/glossary/automatic memory switch, invalid context/failed tail และ Undo ที่ atomic ต่อหน้า เทียบหน้าที่เป็น reference-only กับ writable จริง ให้ timeout/cancel/decode failure รักษางานที่รับแล้ว
- **ผ่านเมื่อ** payload ที่ normalize แล้วและการ apply state ตรงกันใน replay และ live run ที่ได้รับอนุญาตยืนยัน API/โมเดลจริงพร้อมตรวจเนื้อหาบทแปลในชุดตัวอย่างที่เลือก

### 6 เชื่อม guided workflow และแยกงานค้างออกจากงานพร้อม

- รวม step ทีละขั้นและตั้งทั้งห้า Skip/Review/Automatic, ByStage/ByPage, scope ทั้งเรื่อง/หน้านี้/บางหน้า, prerequisites, Continue/Stop/Retry, guided reviews และ final notes/readiness ใช้ทางเดิมเป็นฐาน แล้วนำการออกแบบจาก Storytold ที่ทำให้งานดีขึ้นมาแทนหรือปรับใช้พร้อมผลเทียบ
- ตรวจกรณีผู้ใช้เปลี่ยนหน้า/แก้ข้อมูลขณะงานรัน, เพิ่ม/ย้าย/ลบหน้า, review/cancel, cloud authorization, file reopen และ cache เสีย/หาย Compare report ล่าสุดและ finalized notes หลัง Save/Open ตามแหล่งข้อมูลในเครื่อง
- **ผ่านเมื่อ** ทั้งชุด 31 หน้าเดินตั้งแต่นำเข้าถึง output แบบ editable และ export ได้ทั้งสองแอป และ suite ของ partial failures/Stop รักษาเอกสารและรายงานถูกต้อง

### 7 ปิดงาน Windows และให้เจ้าของยอมรับแทนรุ่นเดิม

- สร้าง reproducible Windows x64 package จาก clean checkout ระบุ release/hash/signing ตามช่องทางแจกจริง ตรวจบน Windows ที่สะอาดทั้งกรณี CPU-only และเครื่อง GPU ที่รองรับ รวม driver mismatch, โหลด optional model/runtime ขาดตอน, upgrades, rollback และ uninstall ที่รักษา project files
- ทำ keyboard/accessibility, IME, multi-DPI, clipboard/drop และดิสก์/ฟอนต์กรณีจริงอีกครั้งกับ package เป้าหมาย ทำ performance runs ตาม `6` แล้วให้เจ้าของทำงานจากรูปดิบ บันทึก `.mzk` เปิดใหม่และทำต่อจนส่งออก
- **ผ่านเมื่อ** ตำแหน่ง UI เทียบได้อย่างน้อย 99% และ workflow เดิมอย่างน้อย 90% ตามวิธีนับด้านล่าง งานเดิมทำได้ครบ เงื่อนไขความถูกต้องผ่านทั้งหมด และเจ้าของยืนยันว่าทดแทนในการใช้งานจริงได้

## 5. ตารางความครบถ้วนของฟีเจอร์

ตารางนี้สรุปกลุ่มฟีเจอร์สำหรับแผนพัฒนา รายการรายคำสั่งและเกณฑ์ตรวจ 96 ข้ออยู่ที่ [รายการตรวจรับ](RUST_CLONE_ACCEPTANCE.md) ใช้คู่กับ [ดัชนีจากซอร์ส](reference/rust-clone/avalonia-controls.tsv) และ [ตัวเรียก smoke](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/Program.cs)

| พื้นที่ | งานที่ต้องทำได้และกรณีที่ต้องรักษา | ชุดเทียบต้นแบบ |
| --- | --- | --- |
| เริ่มงาน, shell และ help | start/empty, import ได้ก่อน setup, ไป Settings เมื่อมี prerequisite, Save/Cancel คง scope, หน้าต่าง modal, help/tooltips/กลุ่ม focus, toast/history/ตำแหน่งระดับสถานะ | `GuidedWorkspaceChecks`, `ToastChecks`, AXAML, UI baseline |
| Pages และการนำเข้า | หลายรูป, drop, natural ordering, ชื่อซ้ำ, แทรก/ย้าย/ลบ/Undo, thumbnail และ selection คืนเมื่อทำได้, invalid codec/size | `PageManagementChecks`, `EditorPropertyChecks`, ชุดตรวจโหลด/สร้าง thumbnail จาก `.mzk` |
| Canvas และ movement | fit/zoom/pan/Space, zoom anchoring, marquee/group selection, move/nudge/clamp, overlay และการเปลี่ยน tool | `CanvasPanChecks`, `MovementChecks`, `GroupLayerChecks` |
| Source/link และ Layers | draw/resize source, order ที่อ่าน, source wording, standalone/linked text, select and delete ตามเจ้าของข้อมูล, layer top/bottom/up/down, Undo | `SourceRegionChecks`, `LayerChecks`, `DeletionChecks`, `GroupLayerChecks` |
| ข้อความและ typography | พิมพ์/แก้, local vs document Undo, family search, size, bold/italic/underline, alignment, spacing, fill/outline, propagation, mixed multi-selection, fit and overflow | `LetteringChecks`, `OutlineChecks`, `FontControlsChecks`, `TypographyChecks`, `MultiTypographyChecks`, `GroupFitChecks`, `ThaiLayoutChecks` |
| งานภาพและสี | Brush/Eraser/Compare, tile/stroke/history, Picker/eyedropper, compositing แยก layer และ current stroke cancellation | `PaintChecks`, `ColorPickerChecks` |
| Find & Replace และประวัติ | Source/Lettering, มุมมองผล/ข้าม match, replace one/all, เอกสาร Undo/Redo และ history popup, ไฟล์เดิมไม่เปลี่ยนหากยกเลิก | `SearchChecks`, `EditHistoryChecks` |
| Detect | รายหน้า/หลายหน้า/ขั้นเดียว, detached text, preserve existing, inclusion/reading order, stale/cancel/error, actual model/threshold | `DetectionChecks`, `DetectionBatchChecks`, `AutomationChecks` |
| OCR | selected/queued, อ่านต้นฉบับ Local Auto/บังคับภาษา/OneOCR/Google, review/edit/accept, unreadable/rotation/script fallback, retains accepted text | `OcrChecks`, `OcrBatchChecks`, `AutoOcrChecks`, `OneOcrChecks`, `ReadingRegressionChecks` |
| Translate และ Story | selected, ordinary/retranslate, optional image input, Google preferences/profiles/timeout, story notes/glossary/memory, page chunks และ bounded acceptance | `TranslationChecks`, `BatchChecks`, `StoryChecks`, `StoryCarryoverChecks` |
| Clean | area/mask/preview/accept, แปรงแก้ mask และ batch/retry, guide and detached behavior, adaptive crop/flat path, alpha clipping, CPU/CUDA switch/fallback | `CleanChecks`, `CleanMaskChecks`, `CleanBatchChecks`, `CleanResourceChecks`, `CleanPerformanceChecks`, `GpuChecks` |
| การเดินงานครบ | ลำดับและขอบเขตทั้งห้าขั้น, step policies, traversal, Continue/Stop, edited drafts/accepted/manual wins, notes & Retry, ready pages | `WorkflowChecks`, `AutomationChecks`, `AutomaticFinishChecks`, `RealChapterChecks` |
| โปรเจกต์และ output | Save/Save As/Open/New/close prompt สำหรับ `.mzk`, recovery leases, progress/cache reattach, PNG current/ZIP all/ZIP ready only, overflow gates, atomic/cancel | เทียบพฤติกรรมจาก `ProjectChecks`, `RecoveryChecks`, `ThaiLayoutChecks`, `AutomationChecks` และเพิ่มชุดตรวจไฟล์ `.mzk` |

ตัวอย่างคีย์ลัดสำคัญจากซอร์สคือ Ctrl+O นำเข้าภาพ, Ctrl+Shift+O เปิดโปรเจกต์, Ctrl+N, Ctrl+S, Ctrl+Shift+S, Ctrl+0, Ctrl+F/F3/Shift+F3, Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z, Ctrl+, สำหรับ Settings, F1/F6, T/R/V/Space, ปุ่มลูกศรและ Shift สำหรับ nudge, และ layer arrangement Alt+ลูกศร เก็บ scope และ precedence ของ text editor, canvas, Layers และ modal จึงต้องทดสอบคู่กับ focused control [คีย์หน้าต่าง](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.axaml.cs) · [คีย์ Canvas](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.cs) · [UI baseline](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/UI_BASELINE.md)

## 6. หลักฐานสำหรับเปรียบเทียบสองเวอร์ชัน

| กลุ่ม | วิธีตรวจ |
| --- | --- |
| เอกสารและความปลอดภัยของข้อมูล | เทียบ project semantics กับ byte ต้นฉบับ, IDs/ลำดับ/geometry/text/styles/context/history outcomes; fuzz/negative fixtures แบบจำกัดสำหรับไฟล์เสีย, unsupported version, invalid dimensions, links และ duplicate entries; fault injection ที่ write/flush/replace/close |
| หน้าต่างและตำแหน่ง UI ≥99% | ใช้รายการตำแหน่งอ้างอิงที่ล็อกไว้ในขั้น 0 แต่ละรายการคือองค์ประกอบในหน้าต่างและสถานะที่ระบุ ตรวจพิกัดและขนาดเทียบกรอบหน้าต่าง การจัดแนวและลำดับบน viewport/DPI เดียวกัน ใช้ค่าเผื่อจากการจับภาพต้นแบบซ้ำในเงื่อนไขเดียวกัน นับจำนวนที่ผ่านหารด้วยจำนวนรายการทั้งหมด การเปลี่ยนรูปไอคอนในพื้นที่กดเดิมตรวจแยกด้านความหมายและการมองเห็น |
| Workflow เดิม ≥90% | ใช้จุดตรวจที่ล็อกไว้ในขั้น 0 แต่ละจุดระบุทางเข้า การกระทำ ลำดับสัมพัทธ์ จุดที่ต้องตัดสินใจ และสถานะหลังทำในสถานการณ์หนึ่ง นับจุดที่ตรงหารด้วยจำนวนจุดทั้งหมด จุดที่ย้ายหรือยุบเพื่อให้ดีขึ้นนับเป็นความต่างและยังอยู่ในตัวหาร ตรวจเพิ่มแยกว่าผู้ใช้ยังทำงานเดิมจนจบได้ทุกกรณี |
| ไอคอนและข้อความไทย | เทียบไอคอนที่ขนาดปุ่มจริง ภาวะปกติ/เลือก/ปิดใช้ รวมชื่อสำหรับโปรแกรมอ่านหน้าจอและคำอธิบายปุ่ม ส่วนตัวหนังสือให้เทียบบรรทัด ขอบเขต และผล Fit ก่อนดู pixel diff ของ glyph/marks/outline |
| CPU model parity | รัน runtime/weights/threads เดียวกัน เก็บหมายเลขโมเดล actual provider, tensor shape/order/dtype และผลตรวจราย stage เทียบผล deterministic แบบ exact เมื่อ Avalonia repeat ตรงกัน วัด tolerance เฉพาะขั้นที่มีหลักฐานว่าผันแปรและระบุการปัดเศษ |
| GPU parity | ทดสอบ NVIDIA จริงด้วยรุ่น driver/VRAM เดียวกัน เทียบ CPU→CPU และ CUDA→CUDA แยกกัน validate CUDA path, shape/alpha/region, adaptive routing, warm switching และ original-resolution fallback ตรวจภาพที่แตกต่างด้วยคน |
| Google | CI ใช้ fixtures/replay ทั้ง success, invalid JSON/schema, หายหรือซ้ำ ID, rate limit, timeout, deleted/changed target และ unaccepted draft เทียบ masked requests และ canonical response state ส่วน live แยกเป็น test lane ที่ผู้ใช้อนุญาต |
| ความเร็ว/ทรัพยากร | ใช้ machine/profile/config เดียวกัน รันแยก process และเก็บ cold/warm, elapsed stages, p50/p95 ตามจำนวนตัวอย่าง, peak RAM/VRAM, ตำแหน่ง fallback, request count และขนาด payload/package จริง บันทึก cache state, focus/load และ source SHA ใช้ชุดหนึ่งหน้าและทั้ง 31 หน้า ทดลองชุด warm/cold แยกกันและสลับลำดับสองแอป ตั้งเกณฑ์ regression หลังเก็บความแปรปรวนของต้นแบบ |
| ความพร้อมใช้งาน | กระบวนการ Release บน clean Windows, native IME, UIA/Narrator, GPU/CPU install, resume after crash, ไม่มีไฟล์เสียหลัง Update, เปิด `.mzk` ที่บันทึกไว้และส่งงานจริงซ้ำได้ |

สำหรับแต่ละจุดที่เปลี่ยน ให้บันทึก **พฤติกรรม Avalonia → สิ่งที่นำมาจาก Storytold → ผลก่อน/หลัง** และระบุว่ากระทบรายการตำแหน่ง UI หรือจุดตรวจ workflow ใด เลือกหลักฐานตามปัญหา เช่น จำนวนขั้นเตรียมงานลดลง ข้อความบอกจุดแก้ได้ชัดขึ้น หรือเวลาเปิด preview ลดลง ใช้ผลก่อน/หลังตัดสินว่าจะนำมาแทน ปรับให้เข้ากับ Moxzk หรือเก็บแบบเดิม ตรวจว่าการเปลี่ยนยังผ่านเกณฑ์ความถูกต้องและการใช้งานด้วยคีย์บอร์ด

ผลวัดเดิมใช้เป็นจุดตั้งต้นได้เมื่อบันทึกขนาด crop, firmware/driver, fixture, provider และ source SHA ประกอบ ตัวเลขจาก Clean รุ่นเก่าก่อน adaptive crop/flat fill และตัวเลขซึ่งได้จาก GPU คนละสภาพแวดล้อมเก็บเป็นประวัติ ผลที่ใช้ตัดสินการย้ายต้องวัดจากต้นแบบที่เลือกใน `0` [Clean performance](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/clean-performance.md) · [CUDA](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/optional-gpu.md) · [adaptive VRAM](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/reading-and-adaptive-vram.md) · [eyedropper](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/color-picker.md)

## 7. RepoBrain ตั้งแต่ต้นทาง

ใช้ RepoBrain CLI `2.1.0` ที่ pin source commit `1dffe03126cb7c76863ba9335da0400c1945aa83` เก็บ baseline และการตัดสินใจใน Avalonia ด้วยคำสั่ง `rb report` และ `rb log-decision` จริง โฟลเดอร์นี้เป็น handoff ให้ repo Rust เมื่อเริ่มงาน ส่วนค่าที่อ่านจากซอร์สและหลักฐานทดสอบให้อ้างไฟล์เจ้าของเหมือนเดิม

1. ยกเฉพาะรายงานและการตัดสินใจที่ตรวจได้พร้อม source/artifact SHA และแผนนี้เข้า repo ใหม่ ตั้งกติกาให้ค้น baseline ทุกครั้งก่อนแก้พฤติกรรมที่เทียบ Avalonia แยก observation, accepted decision, จุดที่ต้องวัด และผลรันทดสอบชัดเจน
2. แต่ละ milestone ใช้ `rb report … --workspace <repo>` บันทึก command, SHA, fixture, output location และผล ใช้ `rb log-decision … --workspace <repo>` เมื่อเลือก library, ไอคอน หรือปรับวิธีทำงาน ระบุ source link, รายการที่เปลี่ยน และผลเทียบที่ยืนยันประโยชน์ ชุดบันทึกเป็นข้อความ local และเรียกใช้ได้โดยไม่มี model backend
3. ถ้าจะสร้างดัชนีและใช้ `rb-ask` ให้ตั้ง RepoBrain engine แยกจาก CLI ใช้ checkout ที่สะอาดและ committed ตามข้อกำหนดของ refresh เลือก backend ที่อนุญาตให้ใช้กับซอร์สของเจ้าของและ smoke-test คำตอบเทียบ source locations ก่อนใช้ค้นงานจริง เก็บ artifacts, secrets, archives และภาพทดสอบส่วนตัวนอก index และสร้าง generation แยกตาม commit
4. เวลา rebaseline ให้เพิ่ม entry ใหม่พร้อม old/new SHA และรายการ gate ที่กระทบ เก็บข้อมูลที่ยังใช้ได้จาก generation ก่อนหน้า และให้ implementation/test เป็นคำตัดสินสุดท้ายเมื่อบันทึกขัดกัน

[RepoBrain offline logging](https://github.com/study8677/repobrain/blob/1dffe03126cb7c76863ba9335da0400c1945aa83/docs/en/USAGE.md#L71-L91) · [CLI source](https://github.com/study8677/repobrain/blob/1dffe03126cb7c76863ba9335da0400c1945aa83/cli/src/rb_cli/cli.py#L568-L587)

## 8. สถานะก่อนเริ่มสร้าง

- baseline นี้ยึด source `f859188d` และ worktree Avalonia บน `main` ที่สะอาดก่อนเพิ่มเอกสาร Build ที่ `artifacts/build/latest` ชี้ `35ffba44` และ manifest ของ build นั้นระบุ `tests: skipped` ให้ใช้ผลการตรวจ baseline ใหม่ตาม `RUST_PROCESSING_BASELINE` เมื่ออ้างว่ารัน `main` แล้ว
- ตัวเลือก renderer, editor/IME bridge และ OCR adapter ยังขึ้นกับผลขั้น 1 และ 4 เครื่องมือหรือ crate ที่อ้างถึงยังไม่ถือว่าผ่านการประกอบเข้ากับ Moxzk จนกว่าจะมี Windows proof และ checks
- ล็อกตัวหารสำหรับ UI 99% และ workflow 90% แล้วที่ 38 scene, 2,886 จุดวัดและ 96 กรณี เมื่อสร้าง Rust ให้ใช้ [รายการตรวจรับ](RUST_CLONE_ACCEPTANCE.md) และ [ตัวเทียบ layout](<D:/Project/Moxzk Avalonia/scripts/check-rust-clone-layout.py>) เป็นเกณฑ์ส่งมอบ
- RepoBrain ที่ใช้รอบนี้เป็น offline CLI และบันทึกจริงใน repo การสร้างดัชนีด้วยโมเดลยังเป็นงานเมื่อเริ่ม repo Rust และเลือก backend
- เอกสารนี้เป็นแผนและ baseline สำหรับเริ่ม repo ใหม่ ยังไม่มี Cargo workspace หรือไบนารี Rust ให้ใช้แทน Avalonia
