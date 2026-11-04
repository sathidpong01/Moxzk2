# แผนเชื่อม UI compact เข้ากับ Python/PySide

วันที่ 2 พฤศจิกายน 2026 · สถานะ: เจ้าของยอมรับแนวทางและขอบเขต popup แล้ว ยังไม่ใช่ implementation

เอกสารนี้เป็นส่วนต่อของ [แผน UX หลัก](COMPACT_TOOLS_UX_PLAN_2026-11-02.md) ตามคำขอให้วางการเชื่อมต่อก่อนแก้แอป แบบที่ยึดคือเครื่องมือทั้งหมดอยู่แผงขวา แถบลอยเหนือข้อความ และชื่อแท็บแนวตั้งเฉพาะหน้าที่เปิดอยู่ รวมหน้า OCR และบริบทเรื่องด้วย HTML ใช้ตรวจแบบเท่านั้น

## 1. ข้อสรุปเรื่องเจ้าของข้อมูลและคำสั่ง

ใช้ controller และเส้นทางบันทึกเดิม โดยเพิ่มการแสดงผลอีกตำแหน่งให้การจัดรูปแบบข้อความ

```mermaid
flowchart TD
    Inspector[คุณสมบัติในแผงขวา] -->|ค่าที่ผู้ใช้ยืนยัน| Text[TextController]
    Floating[แถบลอยบน viewport] -->|ค่าที่ผู้ใช้ยืนยัน| Text
    Viewer[ImageViewer / TextBlockItem] -->|การเลือก ตัวอักษรที่ไฮไลต์ และ geometry| Text
    Text -->|ใช้ command เดิม| Undo[Undo stack ของหน้าต้นทาง]
    Undo -->|redo / undo| Live[Text object + TextBlock ของหน้าจริง]
    Live -->|อ่านสถานะกลับ| Text
    Text -->|แสดงค่าโดยปิดสัญญาณย้อนกลับ| Inspector
    Text -->|แสดงค่าโดยปิดสัญญาณย้อนกลับ| Floating
    Live -->|capture ผ่าน flow เดิม| Save[ProjectController / snapshot / .mxpr]
```

| สิ่งที่ต้องรู้ | เจ้าของที่ใช้จริง | หน้าที่ของ UI ใหม่ |
|---|---|---|
| ข้อความ รูปแบบ ตำแหน่ง และ identity ของ object ที่เปิดอยู่ | `TextBlockItem`, `TextBlock`, live `image_states` ตาม flow เดิม | อ่านค่าและส่งคำขอแก้ไข ไม่เก็บสำเนาโปรเจกต์เอง |
| สิ่งที่เลือกและการแก้รูปแบบ | `ImageViewer` + `TextController` | แสดงหนึ่ง object / หลาย object / ช่วงตัวอักษร / ไม่มีการเลือกให้ตรงกัน |
| ประวัติแก้ไข | `undo_stacks[path]` และ `undo_group` | ทุกคำสั่งใช้ stack ของหน้าต้นทางเดิม |
| ข้อเสนอ OCR และสถานะงาน OCR | `OCRReviewController` | เปลี่ยนรายการ/รายละเอียด/ปุ่มตามสถานะที่ controller ส่งมา |
| กฎ อภิธานศัพท์ และโน้ตของโปรเจกต์ | Settings controls ที่ `TranslationContextPanel` ใช้ร่วมอยู่แล้ว + flow บันทึกโปรเจกต์ | จัดวาง controls เดิม ไม่เพิ่ม editor อีกชุดที่เก็บค่าคนละที่ |
| ความจำ AI และ facts ของหน้า | flow story memory เดิมใน `controller.py` / pipeline | อ่านข้อมูลและส่งคำขอ rebuild/review/clear ผ่านเจ้าของเดิม |
| หน้า inspector ที่เปิด | `inspector_stack` และ panel keys เดิม | ชื่อ/ไอคอนของแท็บตาม stack ไม่สร้างสถานะ active ซ้ำ |

`TextController` ปัจจุบันเป็นคลาส Python ธรรมดา ไม่ใช่ QObject จึงไม่ประกาศ Qt Signal ลงในคลาสนี้โดยตรง ใช้ signal ของ widgets ส่งเข้าฟังก์ชัน controller และให้ controller อัปเดตการแสดงผลผ่าน method ตามโครงเดิม ส่วน worker ยังคงรับ/คืนข้อมูล ไม่รับ widget ของ toolbar ไปทำงาน

## 2. เส้นทางเดิมที่มีผลต่อการออกแบบ

- `controller.py` สร้าง controllers แล้วเพิ่ม `TextTools` เข้า `text_tools_layout` ก่อน `connect_ui_elements()` ดังนั้นการวัดขนาดและเชื่อมแผงต้องครอบคลุม controls ที่เพิ่มภายหลังด้วย
- `TextController.connect_text_item_signals()` เชื่อม selection, deselection, text changes, highlighted-character properties และ rotation อยู่แล้ว ใช้จุดเหล่านี้เป็นต้นทาง refresh แทนการสแกน scene ด้วย timer
- `bold()`, `italic()`, `underline()` และการเลือกฟอนต์บางส่วนอ่านค่าจาก main-window widgets จึงยังใช้เป็นคำสั่งจาก toolbar อีกชุดโดยตรงไม่ได้
- `_apply_format_to_selected()` ใช้ `TextFormatCommand` และรวมหลาย object เป็น Undo macro ส่วนการพิมพ์ใช้ timer และ `TextEditCommand` ซึ่งมี page target ของต้นทาง
- `TextFormatCommand._apply()` สร้างข้อความ/รูปแบบกลับจาก snapshot และล้าง cursor selection จึงต้องตรวจการรักษาช่วงตัวอักษรหลัง command ถูก push ไม่ใช่ดูเฉพาะก่อนกดปุ่ม
- การอัปเดตค่าปัจจุบันใน `set_values_for_blk_item()` และ `set_values_from_highlight()` ซ้ำกัน และ helper บางตัว disconnect/connect ปุ่มเพื่อหลบ feedback ต้องปรับพร้อมการเพิ่ม toolbar ไม่ปล่อยให้สอง presentation ใช้การปิดสัญญาณคนละระบบ
- `render_settings()` อ่านสี ขอบ B/I/U การจัดแนว และระยะบรรทัดจาก widgets; `TextLayersController.add_text()` อ่านฟอนต์ ขนาด และสี; `ProjectController` อ่าน render settings เพื่อบันทึก preferences และ batch renderer ก็อ่าน settings นี้ด้วย ดังนั้นช่องแสดง “หลายค่า” เป็นเรื่องการเชื่อมข้อมูลจริง ไม่ใช่แค่เปลี่ยนป้าย
- `PageTarget` ตรวจ document generation และ page lifetime; การที่ target ยังอยู่ในโปรเจกต์ไม่ได้แปลว่าหน้านั้นยังเป็นหน้าที่เปิดอยู่ ต้องตรวจหน้าที่เปิดและชุด object ของ interaction ด้วย

แหล่งที่ตรวจ: `app/controllers/text.py`, `app/ui/commands/textformat.py`, `text_edit.py`, `app/controllers/layers.py`, `app/controllers/projects.py`, `app/ui/main_window/builders/workspace.py`, `modules/utils/document_state.py`, controllers ของ OCR/shortcuts/translation rules และ `controller.py` ไม่ถือว่าต้นแบบ HTML พิสูจน์พฤติกรรมเหล่านี้แล้ว

## 3. แยกคำสั่งที่แก้ข้อมูลออกจากการแสดงสถานะ

ส่วนที่จะปรับใน `TextController` มีสองทางที่ชัดเจน:

1. **อ่านแล้วแสดง:** คำนวณ formatting state จาก selection จริง แล้วอัปเดตแผงขวากับแถบลอยโดยใช้ `QSignalBlocker` กับ controls ที่เกี่ยวข้องทั้งหมด รวม B/I/U และ alignment ด้วย ทางนี้ห้ามสร้าง Undo command, เปลี่ยน dirty revision หรือเรียก AI
2. **รับคำสั่ง:** รับค่าที่ผู้ใช้เลือกอย่างชัดเจน ตรวจ target ปิดกลุ่มการพิมพ์ที่ค้างเมื่อจำเป็น แล้วใช้ commands เดิมแก้ข้อมูล จากนั้นอ่านสถานะกลับมาแสดงทั้งสองจุด

โครง interface ที่เสนอสำหรับ implementation (ชื่ออาจปรับตามของเดิม แต่ความรับผิดชอบนี้ต้องคงอยู่):

```text
TextController
  read_format_state() -> immutable UI snapshot
  refresh_format_controls() -> render inspector + floating bar without commands
  capture_format_target() -> page target + object IDs + character range/revision
  on_font_size_change(value, target=...) -> validate and submit existing command
  on_font_dropdown_change(family, target=...) -> use concrete size from context
  set_bold(value, target=...)
  set_italic(value, target=...)
  set_underline(value, target=...)
  set_alignment(value, target=...)

FloatingTextToolbar(QWidget) — proposed new UI module
  font_family_requested(str), font_size_requested(float)
  bold_requested(bool), italic_requested(bool), underline_requested(bool)
  alignment_requested(Qt alignment)
  set_format_state(snapshot) -> display only, no outward edit signal
  set_selection_anchor(viewport rectangle) -> position only
  dismiss() -> hide and release the current interaction
```

ใช้ signal ที่ระบุค่าของ property จริง ไม่ใช้ dispatcher แบบ `execute("bold", arbitrary_dict)` และไม่เพิ่ม global event bus การย้ายปุ่มเดิมยังใช้ instance เดิม ส่วน toolbar มี controls ของตัวเองเพราะต้องแสดงพร้อมแผงขวา ทั้งสองชุดอ่าน snapshot เดียวกัน ไม่สั่งงานโดยแกล้งคลิกปุ่มของอีกชุด

Snapshot นี้เป็นข้อมูล UI ชั่วคราว เช่น scope, จำนวนที่เลือก, font/size/colour/style ที่เหมือนกันหรือ mixed และสถานะที่แก้ได้ ไม่ใช่ model ของโปรเจกต์อีกชุด ไม่บันทึกลง `.mxpr` และไม่จำเป็นต้องแยกไฟล์ types ขนาดใหญ่ หากมีคลาส snapshot เล็กให้วางใกล้โค้ดเจ้าของ ไม่สร้าง framework สำหรับ controls อื่นทั้งแอป

การเปลี่ยน method ที่อ่าน widget ต้องย้าย callers ทั้ง `connect_ui_elements()` และจุด connect/disconnect ภายใน `TextController` ในรอบเดียวกัน แล้วเลิกใช้ทางเก่าที่ซ้ำ ตัวเลขที่พิมพ์ให้ commit เมื่อผู้ใช้ยืนยัน/ออกจากช่องตาม behavior ที่ตกลง ส่วนลูกศร/ล้อเมาส์ยังต้องแก้ค่าได้ทันทีตาม flow เดิม การ refresh จาก code ต้องไม่ถูกนับเป็นการยืนยันของผู้ใช้

## 4. ค่ารูปแบบที่ใช้สร้างข้อความ/Render ต้องยังเป็นค่าจริง

การแสดง mixed จะไม่เขียน `None`, `—`, ค่าสมมติ หรือสถานะสามค่า ลงไปในค่า defaults ที่ Render / Add text / Save preferences อ่าน

- ให้ `TextController` ถือ working formatting values ที่มีค่าจริงจากการโหลด controls/preferences เดิม และคำนวณ mixed snapshot แยกสำหรับแสดงผล
- เก็บกติกาเดิมที่การเลือก active object และการเปลี่ยน controls มีผลต่อ working values ไว้ก่อน รวมความแตกต่างระหว่าง `default_font_family` กับฟอนต์ของ active object ไม่เปลี่ยนกติกานี้เป็น “ค่าเริ่มต้นใหม่ของทุกหน้า” โดยพลการ
- เมื่อเลือกหลาย object ให้การแสดง mixed เป็น read-only จนผู้ใช้แก้ property นั้นโดยเจตนา ค่าจริงที่ใช้เป็น fallback ไม่หายเพียงเพราะเห็น mixed
- `render_settings()` ยังคงคืน `TextRenderingSettings` แบบเดิม แต่แหล่งค่าที่ใช้ต้องเป็นค่าจริง ไม่ parse จากช่องแสดง mixed
- การเพิ่มข้อความให้อ่านค่าจริงที่ controller จัดไว้ แทนการอ่าน caption/ช่องว่างจาก combo หรือ spin box ที่กำลังแสดง mixed รวมกรณีเพิ่มข้อความตกหล่นจาก OCR
- ไม่เปลี่ยน schema, preference keys หรือ format ของ preset แค่ย้ายเจ้าของการอ่านค่าให้ตรงหน้าที่ ต้องเปรียบเทียบ Add text และ Render ก่อน/หลังด้วย fixture เดียวกันก่อนยืนยันว่า behavior เท่าเดิม

นี่เป็น working defaults สำหรับการสร้างงานใหม่ ไม่ใช่สำเนารูปแบบของทุก object ในโปรเจกต์ รูปแบบของ object เดิมยังอ่านจาก object นั้นเป็นหลัก

## 5. การเลือกข้อความ → กดแถบลอย → Undo

ลำดับ interaction ที่ต้องใช้กับทั้ง toolbar และ controls จัดรูปแบบใน inspector:

1. เมื่อเลือก object หรือไฮไลต์ตัวอักษร เก็บ page target, ชุด `object_id`, รูปแบบที่แสดง และตำแหน่ง anchor/position ของ `QTextCursor` พร้อม revision ของ document ที่ใช้กับช่วงนั้น ใช้ตำแหน่งของ Qt โดยตรง ไม่แปลงเป็น index ของ Python string
2. ก่อน focus ย้ายเข้า font combo, spin box, colour dialog หรือ popup ให้จับ context นี้ก่อน scene เสีย focus การย้าย focus เข้า controls จัดรูปแบบที่รู้จักไม่ถือเป็นการเปลี่ยน selection; การคลิก object ใหม่หรือพื้นที่ว่างตาม gesture เดิมยังเปลี่ยน selection ได้ตามปกติ
3. เมื่อผู้ใช้ยืนยันค่า ตรวจว่า document generation/page lifetime ยังตรง หน้าต้นทางยังเปิดอยู่ object IDs ยังมีอยู่และยังเป็นชุดที่กำลังแก้ รวมถึง character revision/range ยังใช้ได้ ถ้าเปลี่ยนหน้า ลบ object หรือ Undo ทำให้ context เก่าใช้ไม่ได้ ให้ยกเลิก interaction และ refresh ห้ามย้ายคำสั่งไปใช้กับ selection ใหม่แทน
4. หา Undo stack ของหน้าต้นทางและตรวจให้ผ่าน **ก่อนแก้ object** ไม่ใช้ `activeStack()` โดยไม่เทียบกับหน้าเป้าหมาย เพราะ helper เดิมมีการแก้ item ก่อนตรวจว่า stack มีอยู่จริง
5. ปิดกลุ่มการพิมพ์ที่ค้างผ่าน `_commit_pending_text_command()` ตามเดิม แล้วสร้างหนึ่ง formatting operation เมื่อมีหลาย object ใช้หนึ่ง macro ที่เก็บการเปลี่ยนแต่ละ object ใน stack เดียว
6. Single object + character range ใช้ช่วงเดิม; single object ไม่มี range ใช้ทั้ง object; หลาย object ใช้รูปแบบทั้ง object ตามกติกาเดิม ไม่ผสมช่วงตัวอักษรจากคนละกล่อง
7. หลัง push command ให้คืนช่วงตัวอักษร/focus ถ้ายังเป็น document และ object เดิม เพราะ command apply อาจล้าง selection หรือสร้าง document content กลับมา จากนั้นอ่าน formatting state ใหม่และแสดงทั้งสองจุด
8. Undo/Redo ใช้คำสั่งเดิม แล้ว refresh ทั้งสอง presentation จากสถานะจริง ไม่ส่งค่าจากช่อง toolbar กลับไป reapply

Context ของ popup เป็นข้อมูลชั่วคราวและทิ้งเมื่อจบ interaction ไม่เก็บ raw scene item ที่อาจถูกลบไว้ใช้โดยไม่มีการ resolve ด้วย identity ใหม่ ถ้า font chooser คืนผลหลังเปลี่ยนหน้า ผลนั้นต้องถูกทิ้ง

### Popup ที่ต้องเชื่อมเพิ่มเติม

ดู inventory ที่เจ้าของยอมรับแล้วใน [แผน UX หลัก](COMPACT_TOOLS_UX_PLAN_2026-11-02.md) ซึ่งแยก popup เดิมกับส่วนที่จะย่อเพิ่ม รายละเอียดขอบ ระยะบรรทัด/มุมหมุน และหน้าขยาย OCR/บริบท/ความจำ AI อยู่ในขอบเขต โดยยังคง controls หลักและค่าปัจจุบันตามที่ระบุไว้บนแผง

- Colour: ใช้ `ColorPickerPopup` เดิมจากทั้งสอง presentation จับ target ก่อน `choose()` และตรวจอีกครั้งหลังได้ผล เพราะมี nested event loop; cancel ไม่ส่ง formatting command และการซ่อนระหว่าง eyedropper sampling ยังเป็น interaction เดิม ไม่ถือว่าผู้ใช้ยกเลิก
- Outline / spacing / rotation popovers ที่เสนอ: รับ snapshot เดียวกับ inspector แล้วส่ง explicit values กลับเข้า TextController เมื่อยืนยัน ไม่แก้ item โดยตรงและไม่อ่านค่าจาก widget ของอีก presentation; ค่า draft ไม่ไหลไป working defaults ก่อน Apply
- Preset menu: ต่อฟังก์ชัน save/delete/apply ของ `TextTools` เดิมหนึ่งครั้ง คง validation/confirmation และรูปแบบข้อมูล presets; ไม่สร้างเส้นทาง QSettings อีกชุด
- Expanded context editor ที่เสนอ: draft → validate → ตรวจ project/ค่าต้นทางของ field → เขียนผ่าน control เดิมหนึ่งครั้ง → dirty/save hooks เดิม; Cancel ไม่แตะ field และไม่แจ้งว่าเซฟลงดิสก์แล้ว
- Expanded OCR/memory viewers ที่เสนอ: read-only projection ของ origin ที่ระบุ ไม่รับบทเป็น controller ของ acceptance หรือ memory maintenance; เมื่อ origin หมดอายุให้ระบุว่าเป็น snapshot เก่าหรือปิด ไม่เปลี่ยนไปอ้างข้อมูลอีกหน้าโดยเงียบ ๆ
- Dialog เดิมของ remembered correction, font roles, Add text และ Clean preview: ใช้ entry point เดิม ไม่ต่อเมนูใหม่ข้าม validation, origin guards หรือ apply/confirm step ที่มีอยู่ ตรวจชื่อ scope โดยเฉพาะ font roles ที่เป็น application preference กับ Auto ของข้อความที่เลือก

เพิ่ม acceptance checks สำหรับ popup: เปิด/ปิดโดยไม่ Apply แล้ว dirty/Undo ไม่เพิ่ม, Cancel คงค่าเดิม, Escape ปิดชั้นในก่อน, eyedropper ยังคืน focus/range ถูก, เปลี่ยนหน้า/โปรเจกต์ขณะ dialog เปิดแล้วผลไม่แก้ target ใหม่, กดยืนยันครั้งเดียวไม่ทำงานซ้ำ และเมนู/หน้าต่าง child ไม่ทำให้ toolbar หายก่อน interaction จบ ใช้ tests ของ colour picker, Clean preview, emotion fonts และ translation rules ที่มีอยู่เป็นฐาน

## 6. เหตุการณ์ใดต้องอัปเดตอะไร

| เหตุการณ์ | จุดเชื่อม | งานที่ทำ |
|---|---|---|
| เลือก/เลิกเลือก text object | `connect_text_item_signals()` และ selection path เดิม | commit งานพิมพ์เมื่อเปลี่ยน target, อ่าน selection ใหม่, refresh ทั้งสองจุด, show/hide toolbar |
| ไฮไลต์บางคำ | `text_highlighted` / `set_values_from_highlight` | update character context และ formatting state โดยไม่เปลี่ยนข้อความ |
| ผู้ใช้แก้ค่าจัดรูปแบบ | signals ของ controls ที่ผูกครั้งเดียวใน composition root | explicit value → controller → commands → refresh |
| พิมพ์ในคำแปลหรือบนภาพ | `update_text_block_from_edit` / `update_text_block_from_item` | รักษา text-delta, cursor และ timer grouping เดิม; refresh เฉพาะข้อมูลที่เปลี่ยน ไม่ replace editor ทุก keystroke |
| ย่อ/ขยาย/หมุนกล่อง | geometry notifications เดิม + hook ที่ขาดจริง | อัปเดตขนาด/มุมที่แสดงและ anchor; ห้าม refresh จนสร้างคำสั่งจัดรูปแบบซ้ำ |
| Undo/Redo ของหน้าปัจจุบัน | `undo_group.indexChanged` หลัง apply | อ่าน object/current cursor ใหม่แล้ว refresh controls; คง dirty/revision hooks เดิม |
| ซูม เลื่อน scrollbar pan หรือ resize viewport | view transform / scroll / resize hooks | ขยับ toolbar เท่านั้น ไม่สร้าง snapshot โปรเจกต์ ไม่ commit การพิมพ์เพียงเพราะเลื่อนภาพ |
| เริ่ม drag/resize/rotate/Space-pan/paint | input lifecycle เดิม | ซ่อน toolbar ชั่วคราว แล้วคืนหลังจบถ้า selection ยังใช้ได้ |
| เปลี่ยนหน้า/โปรเจกต์ หรือลบ object | navigation/delete lifecycle | จบ interaction ปล่อย popup/context ซ่อน toolbar ล้างข้อมูลเก่าที่ควรล้างตาม flow เดิม |
| เปลี่ยน inspector panel จาก UI หรือ code | `inspector_stack.currentChanged` | sync tab, icon, ชื่อแนวตั้งเฉพาะ active และ readiness ของ panel โดยไม่เริ่ม AI |
| เปลี่ยนคีย์ลัด/ภาษา/ธีม | hooks ของระบบเดิม | update tooltip, accessible names, translated labels และ palette ไม่สร้าง dirty project edit |

Toolbar เป็นลูกของ `image_viewer.viewport()` และคงขนาดบนหน้าจอ ใช้ bounds ของ selection mapped เข้า viewport; ไม่ใส่เป็น QGraphicsItem ใน scene จึงไม่เป็น page content ที่ Save/Export ต้องกรองทิ้ง เพิ่ม hook สำหรับ scroll/resize ที่ขาดจากจุด scale/setTransform เดิมให้ครบ หาก geometry events มาถี่ให้รวมการจัดตำแหน่งหนึ่งครั้งใน event loop ห้าม polling ทั้ง scene หรือคำนวณ page-content hash ทุก mouse move

## 7. การเชื่อมหน้า OCR

```mermaid
flowchart LR
    Panel[OCRReviewPanel] -->|read / accept / restore / translate signals เดิม| C[OCRReviewController]
    C -->|plain request copies| Worker[OCR / Translation worker]
    Worker -->|result + existing admission checks| C
    C -->|show_review / status / refresh_actions| Panel
    C -->|accept / translate / restore commands เดิม| Page[หน้าต้นทาง + Undo]
```

- คง signals `read_page_requested`, `read_selected_requested`, `accept_selected_requested`, `accept_all_requested`, `retranslate_requested`, `add_missing_requested`, `restore_selected_requested`, `result_selected` แล้วเชื่อมไว้ครั้งเดียวใน `OCRReviewController.__init__` ตามเดิม
- เปลี่ยน visual table/list และเพิ่ม selected detail โดยยังเก็บ review key ใน `Qt.UserRole`; `selected_index()` คืน key เดิม ไม่เอาเลขแถวที่เปลี่ยนหลังเรียง/แสดงผลไปอ้าง block
- ให้ `refresh_actions()` เป็นที่เดียวที่ตัดสิน busy, accept ได้หรือไม่, pending count และข้อความ contextual action UI ไม่คำนวณสิทธิ์ยอมรับจากคำที่แสดงบนปุ่มเอง
- `show_review()` และ `update_current_texts()` อัปเดต list/detail โดยไม่ emit คำสั่งยอมรับ ชี้/เลือกแถวมีผลเฉพาะ preview/location เดิม
- หลัง Accept ใช้ `_change()` และ ReplaceBlocksCommand เดิม; หลังแก้/Undo ให้ controller อ่านค่าปัจจุบันกลับมาใหม่ ข้อเสนอที่ source เปลี่ยนไปแล้วต้อง recheck ก่อนยอมรับ
- Missing / restore route ยังคงผ่าน `add_missing` / `restore_selected`; แยกจาก Accept all และรักษา explicit placement การดับเบิลคลิกที่มีอยู่ต้องไม่ต่อ signal ซ้ำจนสร้างสอง object
- Worker ไม่อัปเดต panel โดยตรง ให้ callback ของ controller ตรวจ request/page target/source ก่อนใช้ผลและ refresh กรณีคืนผลช้าหลังเปลี่ยนหน้าหรือเอกสารต้องไม่ทับหน้าที่เปิดอยู่
- แปลข้อความค้างยังใช้ `_pending_indices()` / `translate_corrected()` และ provider ที่ตั้งไว้ การยอมรับ OCR ไม่เริ่มแปลเอง ไม่ผูก OCR row เข้ากับ formatting toolbar ราวกับ row นั้นเป็น rendered text object เสมอ

## 8. การเชื่อมบริบทและความจำเรื่อง

- `TranslationContextPanel` จัด controls ของ `settings_controls.extra_context`, `project_glossary`, `project_memory`, flag และ generated-memory editor เดิมลงส่วนพับใหม่ การพับเป็น UI state และไม่ emit `textChanged`
- รักษา `textChanged → mark_project_dirty` และ `_validate_glossary → parse_glossary` เดิม ไม่เพิ่มการบันทึกต่อช่อง การบันทึกจริงใช้ ProjectController ตามโครงเดิม
- ปุ่ม Remember correction ต่อ `TranslationRuleController.remember` เดิม ให้ preview dialog เป็นจุดยืนยันก่อนเพิ่ม glossary/notes และคง selected-correction identity checks หลังรอ AI
- Rebuild, review, retranslation และ clear ต่อ entry points เดิมใน `controller.py` แยกกัน; menu item ใหม่เพียงแทน presentation ของปุ่ม ไม่ควรเชื่อม signal ของปุ่มเดิมและ QAction ใหม่ซ้ำจนทำงานสองรอบ
- Clear menu → ยืนยันขอบเขตการล้าง → `clear_story_memory()`; cancellation ห้ามเรียก clear; ไม่ล้าง manual rules/glossary/notes
- สถานะงานยังมาจาก story-memory progress/failed/updated hooks เดิม ส่วน readiness ของปุ่ม/menu ต้อง sync พร้อมกัน รวม existing busy controls ใน `ManualWorkflowController` ไม่ย้ายปุ่มไปเมนูแล้วปล่อย QAction กดขณะงานเดิมกำลังรัน
- Rebuild ยังตรวจ project identity/revision ก่อน apply; review คงกติกา AI draft/manual edits; retranslation ใช้ selection ของ page list หรือหน้าปัจจุบันตาม entry point เดิม ไม่มีการอ่าน scope จาก caption หรือเพิ่ม chain “rebuild แล้วแปลใหม่” เอง

## 9. ลำดับประกอบและไฟล์ที่ต้องเชื่อมจริง

1. สร้าง Settings controls และ workspace widgets ตาม init flow เดิม จัด tool row ให้อยู่เหนือ `inspector_stack` ภายใน dock เดียวกัน ไม่อยู่ใน Tools page ที่ถูกซ่อนเมื่อเปิด OCR/Story
2. สร้าง floating QWidget เป็นลูก viewport แต่ยังไม่ bind target และเริ่มซ่อนไว้ ห้าม constructor เรียก model, formatting command หรืออ่าน controller ที่ยังไม่ถูกสร้าง
3. สร้าง controllers เดิมตามลำดับ และเพิ่ม `TextTools` แบบเดิมหรือแทนตำแหน่งอย่างชัดเจน ห้ามเหลือทั้ง layout เก่าและใหม่สองชุด
4. ผูก widget→controller ในจุดประกอบเดียวหลังทั้งคู่พร้อม คง connections ที่ controller เดิมเป็นเจ้าของ ไม่สร้าง controller ซ้ำเมื่อสลับ tab
5. โหลด/คืน preferences และ project context ตามเดิมโดยปิดสัญญาณ display ที่จำเป็น แล้ว sync concrete working style, controls/readiness/active tab ครั้งแรก การเปิดโปรแกรมและโปรเจกต์ต้องยังเป็น clean baseline
6. เชื่อม change/lifecycle hooks และจัดขนาดขั้นต่ำหลังมี controls ครบ รวม TextTools ที่เพิ่มภายหลัง แยกการ refresh การแสดงผลจากการวัด layout และจากการ commit editor

| ตำแหน่ง | ขอบเขต |
|---|---|
| `app/ui/main_window/builders/workspace.py`, `window.py` | จัด dock/tool row/stack/tab, เก็บ panel labels ตาม key, update active text จาก stack, focus/viewport lifecycle ที่ root เป็นเจ้าของ |
| `controller.py` | composition wiring, Undo refresh hook, story commands/readiness และการเชื่อมเดิม ไม่ย้าย processing logic มาใส่ widget |
| `app/controllers/text.py` | explicit formatting values, target/character context, concrete working values, read/display refresh และคำสั่งเดิม |
| proposed `app/ui/canvas/floating_text_toolbar.py` | QWidget presentation + typed request signals + popup lifetime/position behavior; ไม่เพิ่ม project store |
| `image_viewer.py`, `event_handler.py`, `text_item.py` | selection/manipulation/transform notifications เท่าที่ขาดจริง; ไม่ polling และไม่แก้ page state เพื่อย้าย toolbar |
| `textformat.py`, `text_edit.py` | รักษา page-bound/identity-based Undo; ปรับเฉพาะสิ่งจำเป็นเพื่อรักษา cursor/refresh และพิสูจน์ด้วย regressions |
| `layers.py`, `TextController.render_settings()`, callers ของ render/preferences | ย้ายการอ่านค่าจริงที่เกี่ยวกับ mixed display และตรวจว่า Add text / Render / saved preferences ยังตรง behavior เดิม |
| OCR panel/controller และ context panel/translation-rule controller | re-layout + presentation requests โดยรักษา semantic/admission/persistence paths ตามข้อ 7–8 |
| stylesheet, shortcuts และ translations เดิม | shared tooltip style, active shortcuts/labels และ states; helper ใหม่เล็กเฉพาะ formatting ที่ซ้ำจริง |

ชื่อ scope ของ panel เก็บเป็น keys `tools/layers/search/ocr/story` เดิม ไม่ใช้ caption แปลภาษาเป็น identity และการสลับจาก code เช่น Open story context ต้องผ่าน stack hook เดียวกับการคลิก tab ด้วย ใช้ `setAccessibleTabName` เพื่อเก็บชื่อเต็มแม้ inactive tab ไม่มี text

## 10. หน่วยงานและเกณฑ์ผ่านก่อนต่อชิ้นถัดไป

| หน่วย | สิ่งที่เชื่อม | หลักฐานที่ต้องได้ |
|---|---|---|
| W1 | dock/tool row/active-only vertical tab | หก tools เข้าถึงได้ทุก panel, คลิกและเปิดจาก code ชื่อ active ตรงกัน, ไม่ทำ project dirty |
| W2 | explicit formatting + shared read/display + concrete defaults | แก้จาก inspector ได้เหมือนเดิม, refresh ไม่เพิ่ม Undo, mixed ไม่ไหลไป Add text/Render/preferences, ย้าย callers ครบ |
| W3 | floating bar + focus/target/geometry | ทั้งสองจุดแสดงตรงกัน, font popup ไม่ทำ range หาย, one/many/partial selection ถูกต้อง, undo/redo refresh, stale popup ไม่แก้หน้าอื่น, toolbar ไม่ export |
| W4 | OCR compact requests/results/details/actions | ไม่ยอมรับเอง, stable result key, no-reading/stale/missing/restore ทำถูก route, one click ไม่สร้าง object และ double-click ไม่สร้างซ้ำ |
| W5 | manual context / AI-memory section / menus | ใช้ controls/store เดิม, collapse ไม่ dirty, clear cancellation ไม่ล้าง, busy menu ไม่หลุด, provider result ต้องยังตรง project/selection |
| W6 | การเชื่อมครบ + saved project + desktop geometry | แก้→Undo→เปลี่ยนหน้า→Save→reopen เก็บ source/style/context ถูก, ไทย/อังกฤษและ DPI ไม่ล้น, มีภาพ Qt จริงและผลตรวจเก็บไว้ |

ใช้ tests เดิมที่ระบุในแผนหลักเป็นฐาน เพิ่ม regression เฉพาะ invariants ของการเชื่อมใหม่ วัด interaction/geometry จาก native app ด้วย fixture/viewport/DPI เดียวกัน และบันทึกผลใน `docs/performance/compact-tools-<date>/` ไม่ใช้ browser timing เป็นหลักฐานว่า Python เร็วขึ้น

ก่อน W3 ให้ทำ Qt reproduction สั้น ๆ ของ font combo/colour dialog กับ cursor selection และการ update หลัง Undo เพราะ API มีอยู่ไม่ได้พิสูจน์ focus ordering; ก่อน W2 ให้ capture baseline ที่ Add text/Render/preferences อ่านค่าจริง เมื่อพบข้อจำกัดให้ปรับภายในขอบเขตข้างบน ไม่ขยายเป็น state-management rewrite

## สถานะของเอกสารนี้

เชื่อม W1–W6 ใน Python/PySide แล้ว โดยใช้ TextController, page Undo, OCR requests และ context editors เดิม ผลทดสอบ native Qt, Save/reopen, การตรวจภาษา/ธีม, ภาพหน้าจอ และข้อจำกัดที่ยังไม่ได้ตรวจบนจอจริงอยู่ใน [รายงานผล](../performance/compact-tools-2026-11-02/RESULTS.md) ตัวเลข layout เป็นหลักฐาน geometry จาก offscreen Qt และข้อมูลสังเคราะห์ ไม่มีข้ออ้างว่า OCR/แปลเร็วขึ้นหรือผ่านการใช้งานกับโปรเจกต์ส่วนตัวทุกแบบแล้ว
