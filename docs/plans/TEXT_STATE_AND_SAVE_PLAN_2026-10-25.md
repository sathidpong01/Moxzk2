# แผนให้ข้อความล่าสุดตรงกันทุก flow และลดงาน Save ตามผลวัด

วันที่ 25 ตุลาคม 2026 — สถานะ: งาน correctness, page admission และการวัด Save ทำแล้ว พร้อมผล automated และ native acceptance ตามขอบเขตที่ระบุ ส่วน incremental/stable allocator ยังไม่เปิดใช้ตาม G1 ดู [ผล implementation และข้อจำกัดการตรวจ](../research/TEXT_STATE_AND_SAVE_RESULTS_2026-10-25.md)

สถานะปัจจุบันแทนข้อความ «วางแผนเท่านั้น» ในเนื้อหาแบบร่างด้านล่าง Sketch และ checklists เดิมเก็บไว้ให้เทียบข้อเสนอ รายงานผลแยกสิ่งที่ทำจริง ข้อเปลี่ยนจาก sketch และการตรวจที่ยังไม่ครบ

อัปเดตรอบตรวจละเอียด: เพิ่มส่วน R ด้าน page identity, ผลทดสอบ full writer/reader บนภาพสังเคราะห์ห้าหน้า และแผนป้องกัน stale results การลบ/ย้ายหน้าไม่ใช่ข้อจำกัดของ SQLite/MessagePack และยังไม่พบเหตุการณ์ห้าหน้าปะปนจากผลทดลองที่ระบุไว้ด้านล่าง

## เป้าหมายและขอบเขต

เจ้าของพิมพ์ แปล หรือแก้ข้อความแล้วสั่ง Save, สลับหน้า หรือ Export ได้ผลล่าสุดตรงกัน ทั้งข้อความ OCR, คำแปล, rich text และตำแหน่งที่จัดวาง จากนั้นตรวจว่ามีงานเตรียม Save ทั้งโปรเจกต์ที่คุ้มจะลดหรือไม่

คง Python/PySide, Windows, SQLite + MessagePack และ `.mxpr` v2 ใช้ project state และ Undo เดิม ไม่ย้าย desktop ไปใช้ headless ProjectSession ไม่เพิ่มตารางข้อความหรือ SQL ต่อการพิมพ์หนึ่งตัวอักษร ส่วนรูปเดี่ยวและ ZIP ยังคง PNG/JPG/WebP ตามงานล่าสุด

คำยืนยันเดิมว่าไม่มีโปรเจกต์ Webtoon เก่าไม่ได้อนุญาตให้ทิ้งข้อมูลในโปรเจกต์รายหน้าที่ใช้อยู่ ใช้สำเนาภาพและโปรเจกต์ กับ settings แยกในการตรวจ เก็บ unknown fields, assets, history และ AI/manual ownership ที่รูปแบบเดิมรองรับ

งานนี้ใช้ `architect`, `how`, `codebase-design` และการเทียบสองแบบตาม `arena` ใช้หลัก Laziness Protocol เลือกปรับ module เดิมก่อนเพิ่มโครงสร้างใหม่ เอกสารนี้เป็นทั้งข้อเสนอ interface และลำดับตรวจ ไม่ใช่หลักฐานว่าทดสอบหรือเปลี่ยน runtime แล้ว

## สิ่งที่โค้ดปัจจุบันทำอยู่แล้ว

| ส่วน | Source และพฤติกรรมที่ตรวจ |
|---|---|
| ข้อความระหว่างแก้ | `TextController.update_text_block_from_edit`, `update_text_block_from_item` ปรับ TextBlock และ QTextDocument ของ Text object ส่วน `_schedule_text_change_command` รวมการพิมพ์เป็นกลุ่ม Undo ด้วย timer 400 ms |
| Undo | `TextEditCommand` เรียก `TextController.apply_text_from_command` กลับไปหาวัตถุด้วย object_id และคืน plain text หรือ HTML |
| สถานะหน้าที่เก็บได้ | `ImageStateController.save_current_image_state` → `save_image_state` เก็บ viewer state, strokes และ blocks ลง `image_states` |
| Search และหน้าไม่แสดง | `SearchReplaceController._apply_block_text_with_html` ปรับ blocks และ saved HTML พร้อมปรับ live item เมื่อแสดงหน้านั้น ใช้ `apply_text_delta_to_document` ร่วมกับ Editor แล้ว |
| แปลและ Story | Manual, selected pages, Batch และ Story มีทั้งผลรายกรอบกับผลทั้งหน้า ต้องรักษา object_id, source digest และ story_generated_translation |
| Snapshot ก่อน Save | `ProjectController._capture_save` เรียก `snapshot_project_state` และ `SaveOrder.capture` เก็บ snapshot แยกจาก state ที่ผู้ใช้แก้ต่อ |
| Autosave | มี debounce 800 ms, flush pending text ก่อนตรวจ dirty และมี per-page Batch save ที่ข้าม queue ซึ่ง Batch ยึดอยู่แล้ว |
| การเซฟสำเร็จ | `_complete_project_save` รวมกฎ success, dirty revision, recovery และ recent project หลังตรวจ ticket แล้ว |
| Writer | `project_state_v2._save_state_to_proj_file_v2` ประกอบและ encode ทุกหน้า แต่เทียบ row_blob แล้วเขียนเฉพาะแถวที่ต่าง มี blob/fingerprint reuse, transaction rollback และการเรียง writer อยู่แล้ว |

การมีทั้ง TextBlock, live QTextDocument และ saved viewer state ไม่ใช่ข้อผิดพลาดในตัวเอง แต่ละอย่างมีหน้าที่ต่างกัน แผนต้องทำให้กฎส่งข้อมูลระหว่าง representation ชัดขึ้น ไม่บังคับให้เหลือ dict เดียวโดยเสีย rich text หรือเพิ่มสำเนาที่สี่

การพบว่า Manual Save กับ Autosave เรียก flush ต่างจุดกันยังไม่พิสูจน์ว่าข้อความหาย ต้องตรวจผ่านการพิมพ์แล้วสั่งงานทันที รวมผลจาก focus change และ timer ด้วย

### หลักฐานเดิมที่จำกัดขอบเขตงาน

[รายงาน Save วันที่ 21 ตุลาคม](../performance/PYTHON_SAVE_2026-10-21.md) บันทึก snapshot, rollback และ ordering fixes ไว้แล้ว ตัวอย่างสังเคราะห์ 300 หน้าใช้เวลา page serialization ราว 7–8 ms และ snapshot ราว 30 ms ส่วน snapshot โปรเจกต์จริงสำเนา 33 หน้าเคยวัดได้ 97.4 ms หนึ่งครั้ง ตัวเลขเหล่านี้เป็นประวัติ ไม่ใช่ benchmark ของโค้ดล่าสุดหรือหลักฐานว่าการเซฟช้าในปัจจุบัน

[รายงาน workflow วันที่ 22 ตุลาคม](../performance/PYTHON_WORKFLOW_2026-10-22.md) พบว่า inference/provider มีสัดส่วนมากกว่า Save ในตัวอย่างที่วัด จึงไม่กำหนดให้ incremental save ต้องถูกสร้างเสมอ และไม่รื้อ safety fixes เพื่อทำให้ flow ดูสั้นลง

## แบบที่เลือกและทางเลือกที่พิจารณา

| แบบ | ข้อดี | ต้นทุนและข้อสรุป |
|---|---|---|
| A: ทำจุด commit หน้าปัจจุบันให้ชัดใน module เดิม | interface เล็กที่ Save/Search/navigation/Export ใช้ร่วม มี locality ของการปิด pending edit และ capture เพิ่ม leverage โดยไม่ย้าย Qt และ Undo | เลือกเป็นฐาน แต่ต้องตรวจ callers ว่าอยู่ UI thread และไม่สลับหน้าไปก่อน commit |
| B: ย้ายทุกการแก้เข้า plain PageState ที่เป็นเจ้าของข้อมูลตลอดเวลา | มีโอกาสเพิ่ม depth และลด coordination ระหว่าง callers ได้มาก | ต้องย้าย QTextDocument, format/group commands, Search, OCR และ Batch พร้อมกัน มิฉะนั้นเพิ่มอีก copy ไม่เลือกเป็นเฟสปกติ เก็บไว้เฉพาะเมื่อ A แก้ ownership ที่พิสูจน์แล้วไม่ได้ |

ไม่เพิ่ม adapter เพื่อแยก SQLite/MessagePack เพราะ task นี้ไม่มี storage variation ใหม่ seam ที่ต้องทำให้ชัดคือการ commit หน้ากับการจับ snapshot ไม่ใช่ระบบเก็บข้อมูลใหม่

```mermaid
flowchart TD
    A[แก้บน Canvas หรือ Sidebar] --> B[Text object และ TextBlock ตามกฎเดิม]
    B --> C[commit pending Undo ของหน้าต้นทาง]
    C --> D[capture PageState ของหน้าปัจจุบัน]
    D --> E[Save / Search / สลับหน้า / Export]
    F[ผล OCR / แปล / Story ของหน้าไม่แสดง] --> G[ตรวจ generation / revision / manual ownership]
    G --> H[เผยแพร่ PageState ในช่วงสั้น]
    H --> I[snapshot ก่อนเริ่ม Save worker]
    E --> I
    I --> J[writer เดิม + SQLite transaction]
    J --> K[ack เฉพาะข้อมูลที่ commit สำเร็จ]
```

Search และ Export อ่านข้อมูลหลัง commit แต่ไม่ได้บังคับ Save `.mxpr` ก่อนทำงาน ส่วนผลของหน้าไม่แสดงไม่ต้องสร้าง widget ขึ้นมาเพื่อ commit

## Interface sketch สำหรับการตรวจแบบ A

ตัวอย่างนี้อยู่ในเอกสารเท่านั้น ไม่สร้าง scaffold หรือเปลี่ยนชื่อ production ในช่วงวางแผน

```python
# caller: Save, Search, ZIP และ navigation ที่ต้องอ่านหน้าล่าสุด
main.image_ctrl.save_current_image_state()

# caller: รูปเดี่ยว commit ก่อนอ่าน renderer เดิม
self.save_current_image_state()
final_rgb = self.main.image_viewer.get_image_array(paint_all=True)

# caller: Save worker ยังคงรับ independent snapshot
snapshot = project_ctrl._capture_save(destination)
```

Contract ที่ต้องพิสูจน์ของ `save_current_image_state()` คือ commit pending edit ขณะหน้าต้นทางและ undo stack ของหน้านั้นยัง active แล้วจับ viewer/blocks/strokes ให้ตรงกัน เรียกซ้ำโดยไม่มีการเปลี่ยนต้องไม่เพิ่ม Undo หรือทำให้โปรเจกต์ dirty ใหม่

ข้อเสนอนี้มีเงื่อนไข: ก่อนขยาย contract ต้องจำแนก callers ที่เป็น consumer action ออกจาก calls เพื่อ capture-only/refresh ใน Search, Layers, Manual และ OCR รวมทั้งตรวจ reentrancy ห้ามเติม flush ทุก call ทันที เพราะอาจตัดกลุ่มการพิมพ์หรือ push command ระหว่าง caller กำลังวนอ่าน state หากมี capture-only caller ที่ต้องคงพฤติกรรม ให้รักษางาน capture ระดับล่างเดิม และวาง commit เฉพาะ consumer action โดยไม่เพิ่ม flags หรือ wrappers หลายชั้น

ถ้าจำเป็นต้องเปิด interface ของการ flush ให้ rename `_commit_pending_text_command` และย้าย callers จริงในรอบเดียว ไม่เพิ่ม forwarding wrapper อีกชั้น ไม่ย้าย Qt widgets หรือ QUndoCommand เข้า processing code

ไม่กำหนด `apply_everything(change, flags...)` ไว้ก่อน การรวมกฎแก้ source, translation และ layout ต้องเริ่มจากความซ้ำที่ตรวจพบและรักษาความต่างของแต่ละ flow

## ลำดับงานและจุดจบที่ตรวจได้

| ช่วง | งาน | เกณฑ์จบ |
|---|---|---|
| P0 | บันทึก baseline และทำแผนที่ผู้เขียน/ผู้อ่าน | มีรายการ mutation พร้อม thread, identity, Undo และผลต่อ persistence ครบตามตารางด้านล่าง |
| P1 | ตรวจและทำ contract commit หน้าปัจจุบัน | immediate typing → consumer เห็นและบันทึกข้อความล่าสุด การสลับหน้าไม่ส่ง command ไปผิด Undo stack |
| P2 | รวมเฉพาะกฎ text publication ที่ซ้ำจริง | callers ไม่ต้องประสานข้อมูลซ้ำ และลบเส้นทางเดิมในรอบเดียว ถ้าไม่มีความซ้ำที่คุ้ม ให้จบด้วยหลักฐานโดยไม่สร้าง module ใหม่ |
| R0–R2 | ตรวจ identity และเสริมการรับผล/คำสั่งให้ผูกกับหน้าต้นทาง | ห้ามใช้ full save เป็นวิธีแก้ผลที่เผยแพร่ผิดหน้าก่อน snapshot ดูกรณีและ gates ในส่วน R |
| P3 | วัด Save ล่าสุด | แยกต้นทุนที่ UI กับ worker และตรวจผลลัพธ์จริง มีหลายรอบและบันทึกความแปรปรวน |
| G1 | ตัดสินใจ incremental save | ทำต่อเมื่อมี delay ที่สัมพันธ์กับ snapshot/encoding และ prototype ลดงานจริงได้เกิน noise มิฉะนั้นหยุดหลัง correctness |
| P4 | เพิ่ม text-only incremental save เฉพาะเมื่อผ่าน G1 | มี baseline ปลายทางที่พิสูจน์ได้และผลเทียบกับ full save ตรงกัน ไม่พลาด assets/manifest/unknown fields |
| P5 | ตรวจรวมและรายงาน | focused/full tests ตาม scope และ native Windows flow บนสำเนา พร้อมแยกสิ่งที่ไม่ได้ตรวจ |

### P0: ตามการเปลี่ยนข้อมูลให้ครบก่อนรวม

- [ ] เก็บ working-tree diff/source baseline เพื่อไม่ปนงาน Text/Clean, Webtoon removal และ Export ล่าสุด ห้าม restore ไฟล์ของเจ้าของ
- [ ] ทำรายการผู้เขียน TextBlock.text/translation, saved text_items_state, HTML, layout และ AI ownership พร้อม object_id และ page path ที่ใช้จริง
- [ ] ระบุ thread ของการแก้บน UI, queued callbacks และ Batch publications ตรวจขอบเขต PROJECT_STATE_LOCK ไม่ถือว่า snapshot ที่แยกแล้วพิสูจน์ว่า capture ระหว่าง mutation ปลอดภัย
- [ ] แยก consumer/capture-only/refresh callers ของ save_current_image_state และตรวจการเรียกซ้อนระหว่าง signals ก่อนตัดสินใจขยาย contract
- [ ] บันทึก actual flow และตรวจ tests ที่มีอยู่ก่อนเพิ่มกรณีใหม่ ไม่ใช้ test count หรือแผนก่อนหน้าแทน baseline ของรอบ implementation

| ผู้เขียนหรือ consumer | จุดที่ต้องตรวจ | สิ่งที่ต้องรักษา |
|---|---|---|
| พิมพ์ Canvas/Sidebar และ manual text | text.py, commands/text_edit.py และ text format/group commands | cursor, rich spans, ไทย/emoji, กลุ่ม Undo, object_id |
| Source OCR/OCR review | manual_workflow.py, ocr_review.py และ review commands | source ไม่ใช่ translation, กรอบที่ยังไม่ render, review acceptance และ source digest |
| Search current/all | search_replace.py และ Search commands | หน้าปัจจุบัน/หน้าไม่แสดง, saved HTML, Replace all Undo |
| Translate/retranslate/selected/Batch | manual_workflow.py, commands/translation.py, pipeline/batch_processor.py | ผลสำเร็จที่ทำแล้ว, manual edits, stale generation และการ cancel |
| Story/cache | modules/translation/story_facts.py, service.py, pipeline/cache_manager.py | draft provenance, source facts และคำแก้ที่ผู้ใช้ทำเอง |
| Clean/Repair/image history | image.py, clean_preview.py และ image/inpaint/brush commands | patch, strokes, image refs และ stale preview |
| Page/global metadata | page insertion/deletion/reorder, skip, languages, chapter names, notes/glossary/memory/report | จัดประเภทสิ่งที่เปลี่ยนหน้า เทียบกับ manifest โดยไม่ถือว่าทุก dirty มาจาก text |
| Save/Recovery/Export/navigation/close | projects.py, image.py, controller.py | ปิด pending input ก่อนอ่านข้อมูล โดยยังคง queue และ shutdown behavior เดิม |

### P1–P2: พิสูจน์ความตรงกัน แล้วลด coordination

- [ ] ทดสอบพิมพ์แล้วสั่ง Ctrl+S, Save As, ZIP, รูปเดี่ยว, Search/Replace, สลับหน้า และปิดโปรเจกต์ก่อน 400 ms ใช้ Qt events จริง ไม่เรียก flush เองก่อน assert
- [ ] เปรียบเทียบ source, translation, plain text ที่มองเห็น, HTML spans, layout target และ ownership หลัง reopen พร้อม Undo/Redo
- [ ] ถ้าพบ failure ให้ trace จุดแรกที่ข้อมูลผิด แก้ shared commit/publication rule และย้าย callers ที่ได้รับผลจริง ไม่เพิ่ม guard ปิดอาการ
- [ ] เมื่อ Autosave ตรวจ dirty ต้อง commit ข้อความก่อนตรวจ ไม่ย้าย capture ไป worker ที่อ่าน live widget
- [ ] ให้ batch/offscreen publications เป็นข้อมูลที่พร้อมใช้ก่อน emit สัญญาณบอกหน้าสำเร็จ ใช้ lock เฉพาะช่วงเผยแพร่ ไม่ถือ lock ระหว่าง model/network/file I/O
- [ ] รักษาการจับคู่โดย object_id และ fallback สำหรับข้อมูลที่ reader เดิมรองรับ ไม่เปลี่ยน desktop page keys เป็น PageId ในงานนี้
- [ ] สรุปก่อน/หลังว่าลบการประสานกี่เส้นทาง และตรวจ deletion test: ถ้าลบ helper แล้วไม่มีกฎกระจายกลับ callers ให้ลบทิ้ง

### P3–G1: วัดก่อนเลือกทำ incremental save

เริ่มจาก `tools/benchmark_project_save.py` ซึ่งรับ `--output` เป็นโฟลเดอร์ใหม่อยู่แล้ว ใช้โฟลเดอร์เฉพาะใต้ build และต่อยอดเครื่องมือนี้ก่อนสร้างอีกตัว ตัวอย่างสังเคราะห์เดิมเป็นภาพ 32×32 และ profile_text จึงต้องเพิ่ม fixture ที่มี TextBlock, HTML, strokes และผล Clean ตาม flow จริงด้วย

วัด 10/100/300 หน้า และสำเนาบทที่เป็นตัวแทนงานเจ้าของ แยก first save, unchanged save, แก้คำเดียว, rich format, offscreen Replace all, global-only change, image/history change, Save As และ Recovery

บันทึกเวลา pending commit/current-page capture, snapshot codec, page encoding, row fetch/compare, blob read/hash, SQLite transaction และช่วงที่ UI รับ input ไม่ได้ พร้อมจำนวนหน้าที่ capture/encode/write, bytes ที่อ่าน, failures และ output parity แยกรัน profiler ออกจากรันจับเวลา เปรียบเทียบด้านละอย่างน้อยห้ารอบแบบสลับกัน พร้อม median และ range ภายใต้เงื่อนไข warm/cold เดียวกัน

ก่อนวัดกำหนด claim ให้ชัด เช่น ลดช่วงหยุดรับ input ระหว่าง Autosave เมื่อแก้หนึ่งหน้าของบทขนาดที่ใช้งานจริง ไม่ตั้งเป้าเปอร์เซ็นต์ย้อนหลังหลังเห็นผล ถ้าเวลาอยู่ที่ SQLite หรือ assets อย่าอ้างว่าลด page encoding จะแก้ได้

**หยุด P4** หาก Save ไม่มี delay ที่เกี่ยวกับงานเตรียมทุกหน้า หรือผล prototype อยู่ในช่วงความแปรปรวน ปิดแผนได้ด้วย P1/P2 และผลวัด ไม่มี requirement ว่าต้องเพิ่มแคช/revision เพราะทำแผนไว้แล้ว

## R: ความปลอดภัยเมื่อเพิ่ม ลบ ย้าย หรือเปิดหน้ากลับ

ส่วนนี้เป็นข้อกำหนด correctness ก่อน P4 ไม่ขึ้นกับว่า Save ช้าหรือไม่ ส่วน R3 ที่เปลี่ยนวิธีอ้างอิง assets ทำเมื่อเลือกเดินต่อด้าน partial save เท่านั้น การเพิ่ม/ลบ/ย้ายหน้าต้องยังปลอดภัยแม้เลือกเก็บ full save ต่อไป

### R0: แยก identity และบันทึกสิ่งที่พิสูจน์แล้ว

| ตัวระบุ | ความหมายในระบบปัจจุบัน | สิ่งที่ห้ามใช้แทน |
|---|---|---|
| index ใน image_files | ตำแหน่งที่แสดงและจัดลำดับ | ไม่ใช่เจ้าของข้อความหรือเป้าหมายถาวรของ callback |
| full page path | key ของ desktop page state, history, patches และ undo_stacks | ไม่ใช่ basename และอาจเปลี่ยนเป็น temp path เมื่อ reopen |
| object_id | ตัวตนของ TextBlock/Text object ภายในหน้าที่เกี่ยวข้อง | ไม่ใช่ตัวระบุหน้าหรือภาพทั้งหน้า |
| numeric image ref ใน unique_images | อ้าง asset/version ที่ writer บรรจุในไฟล์นั้น | ไม่ใช่เลขหน้าและยังไม่เป็นเลขคงที่ข้ามทุก Save |
| blob hash | ตรวจเนื้อหาและใช้ blob dedup | ไม่ใช่ page identity ภาพ byte เหมือนกันอาจมีคำแปลต่างกัน |
| document generation | อายุของเอกสารที่เปิดอยู่สำหรับปฏิเสธงานเก่า | path ที่ตรงกันไม่พอเมื่อเปิดไฟล์เดิมใหม่ |
| page lifetime | ข้อเสนอสำหรับแยกหน้าเก่าที่ถูกลบจากหน้าใหม่ซึ่งนำ path เดิมกลับมา | ไม่เท่ากับ page index และไม่จำเป็นต้องเป็น persistent UUID ในเฟสแรก |

ข้อเท็จจริงจาก source รอบละเอียด:

- Desktop ใช้ path เป็น key และ page list เก็บ full path ใน UserRole การย้ายหน้ารักษา current path แล้วคำนวณ index ใหม่ จึงไม่ควรกล่าวว่าลบหน้ากลางแล้วข้อมูลต้องเลื่อนตาม index เสมอ
- `handle_image_deletion` ลบสมาชิกและ state ของหน้าในโปรเจกต์ ไม่ unlink ภาพต้นฉบับในดิสก์ การลบไฟล์ภาพจาก Explorer เป็นอีกกรณีหนึ่ง
- การแทรก/ลบ/ย้ายหน้าปัจจุบันแก้ collections โดยตรง ไม่ใช่ structural QUndoCommand การลบยังเอา Undo stack ของหน้านั้นออก **แผนนี้ไม่เพิ่ม Undo การลบหน้าหรืออ้างว่ามีแล้ว** การตรวจ Undo ด้านล่างหมายถึง text/format/Repair/image-history commands ที่มีอยู่
- การแทรก exact path เดิมมี input shape ที่เสี่ยง: `thread_insert` initialize dict ที่ path เดิมอีกครั้ง ขณะที่ list อาจมี path ซ้ำ ต้อง reproduce และกำหนดให้รักษางานเดิมก่อนคิดเพิ่ม PageId ทั้งระบบ
- `SetImageCommand` รับ origin path ตอนสร้าง แต่ redo/undo ปัจจุบันอ่านหน้าจาก curr_img_idx; pending text command ยังไม่เก็บ page/generation ชัดเจน ทั้งสองเป็นจุดที่ต้องทดสอบ ไม่ใช่ข้อยืนยันว่า UI ปัจจุบันสั่งผิดหน้าแล้ว
- Navigation มี request/index/path checks และ Batch ตรวจ generation พร้อม tuple(image_files) อยู่แล้ว ส่วน task runner ทั่วไปเพียงส่ง callback กลับ Qt thread ไม่ได้ทำ admission check ให้ทุก caller

### หลักฐานที่รันเพิ่มในรอบวางแผน

ใช้ production writer/reader กับ host ข้อมูลที่สร้างขึ้นใหม่ ภาพ A–E มี source/translation/object_id และสีเฉพาะ แต่ใช้ basename เดียวกันในคนละโฟลเดอร์:

| การทดลอง | ผลและขอบเขต |
|---|---|
| full save A B C D E | ครบห้าหน้า text/image refs ถูกต้อง |
| ลบ C จาก state แล้ว full save | เหลือ A B D E โดย D/E ยังจับภาพกับข้อความถูก |
| ย้ายเป็น E A D B | ลำดับเปลี่ยนตามที่กำหนด ข้อความผูกหน้าถูก |
| เพิ่ม image history ของ D | writer สร้าง refs ที่สัมพันธ์กันครบ แม้ allocation เปลี่ยน |
| full Save As และ recovery container | ไฟล์ครบและ reader เปิดกลับได้ |
| เซฟเมื่อ source ที่ต้องใช้หาย | เกิด error และข้อมูลในฐานเดิมไม่เปลี่ยนหลัง rollback |
| เปิด normal/Save As/recovery ด้วย reader และ materialize lazy assets | ตรวจ text/image/history ถูก และ path ของสี่หน้าที่ชื่อไฟล์เหมือนกันยังแยกกัน |
| สอง path ที่ basename และ PNG bytes เหมือนกัน แต่ข้อความ/object_id ต่างกัน | writer เก็บสอง asset IDs แต่ dedup เหลือหนึ่ง blob; reader ยังคืนสองหน้าและคำแปลแยกกัน |

ผลอยู่ที่ `build/text-save-plan-2026-10-25/save-identity-rehearsal/results.json` และ `reader-results.json` นี่เป็นการทดลอง full storage path ไม่ใช่การกดลบหน้าบน desktop, Undo, worker race หรือการพิสูจน์ partial save ที่ยังไม่สร้าง

กรณีภาพเหมือนกันมีหลักฐานเพิ่มที่ `save-identity-rehearsal/shared-content/results.json` ส่วน Recovery ในการทดลองนี้หมายถึง container อิสระที่ writer เขียนครบ ไม่ใช่การจำลองแอปล่มและกู้คืนผ่าน UI

รัน existing safety tests: `test_project_save_consistency.py`, `test_save_job_callbacks.py`, `test_project_session.py`, `test_image_navigation_cache.py`, `test_page_list_diagnose.py` ได้ **44 passed, 2 subtests passed**, exit 0 ดู `build/text-save-plan-2026-10-25/pytest-existing-safety.log` ผลนี้ไม่แทนกรณีใหม่ที่ยังต้องเพิ่ม

### R1: ป้องกัน state ชนกันและคำสั่งผิดหน้า

- [ ] ใช้ full path จากรายการจริงสำหรับ delete/reorder โดยไม่เดาหน้าแรกจาก basename ถ้ามีชื่อซ้ำ หาก caller เก่ายังส่ง basename ต้องย้าย caller หรือ reject ความกำกวม
- [ ] ป้องกันแทรก exact normalized path ที่อยู่แล้ว ค่าเริ่มต้นคือไม่เพิ่มซ้ำและไม่ reset state/Undo เดิม อนุญาตชื่อไฟล์เหมือนกันคนละโฟลเดอร์และภาพ byte เหมือนกันคนละหน้า ไม่เพิ่มฟีเจอร์ clone page ใน task นี้
- [ ] ทดสอบ Windows case/path aliases และ normalization ที่ application ใช้จริง ก่อนใช้ string equality เป็น duplicate policy
- [ ] ผูก pending text group และ image-history commands กับหน้าต้นทางและ document lifetime ไม่ค้นเจ้าของใหม่จาก current index ตอน replay ตรวจว่าหน้ายังอยู่และเป็น lifetime เดิมก่อน apply
- [ ] ก่อนเปลี่ยน membership/order จัดการ pending typing และ retire navigation requests ตาม contract ไม่อาศัยการปิดปุ่ม UI อย่างเดียว
- [ ] การลบหน้าต้องเอา membership/state/patch/cache/Undo ownership ของหน้านั้นออกอย่างสอดคล้อง ตรวจ Story page membership และ current selection โดยไม่ลบไฟล์ภาพต้นฉบับหรือ blob ที่หน้าอื่นยังอ้าง
- [ ] ยืนยันพฤติกรรมเมื่อไม่เหลือหน้า: current index, canvas, Save/reopen, recovery และ callbacks ไม่อ่าน index ติดลบหรือคืนหน้าที่ลบไปแล้ว

### R2: รับผล background ก่อนเขียน state ทุกครั้ง

ใช้ interface ที่ซ่อน admission policy ไว้จุดเดียวใน module เดิมที่เป็นเจ้าของ state ไม่เพิ่ม generic task framework TaskRunner ยังจัดคิวและ Qt dispatch ส่วน caller ต้องส่งเป้าหมายงานให้ชัด

Sketch ของข้อมูล plain ที่เสนอ ไม่ใช่การเพิ่ม production type ตอนวางแผน:

```python
@dataclass(frozen=True)
class PageTarget:
    document_generation: int
    page_path: str
    page_lifetime: str
    expected_revision: int
```

reuse revision ของหน้าที่เพิ่มเพื่อ correctness นี้ใน P4 หากเดินต่อ ไม่สร้าง revision อีกชุดสำหรับ save โดยไม่มีเหตุผล หากแต่ละ block แก้แยกกันได้ ใช้ source/ownership checks ที่มีอยู่ร่วมด้วย ไม่ทับทั้งหน้าเพียงเพราะ page target ยังอยู่

page_lifetime เป็น runtime token: สร้างใหม่เมื่อ insert/reimport/แทนที่ตัวหน้า คงเดิมเมื่อ reorder หรือแค่เปลี่ยน current selection การแก้เนื้อหาหรือภาพภายในหน้าเดิมเปลี่ยน content revision ไม่สร้าง lifetime ใหม่ทุกครั้ง expected_revision หมายถึง content revision ของหน้าต้นทาง ไม่ใช่ global _dirty_revision และไม่ใช่เลข Undo index

ก่อน publication ต้องตรวจ document generation → membership → lifetime → expected content/source applicability → block identity/manual ownership แล้ว apply ภายใต้ช่วง lock สั้นเดียวกัน ผลล้มเหลวต้องไม่เขียน ไม่สร้างหน้าที่ลบใหม่ และไม่ clear busy/dirty ของ document ใหม่ Finished/error callbacks ที่ไม่แก้เนื้อหาก็ต้องตรวจเจ้าของ UI job ด้วย

กรณีลบ C แล้วนำ path ของ C กลับมา งาน OCR/Translate เก่าของ C ต้องถูกปฏิเสธแม้ path/index เหมือนเดิม เพราะ page lifetime เปลี่ยน ส่วนงานที่เผยแพร่สำเร็จก่อนลบแล้วต้องยังอยู่ในหน้าที่เหลือ ไม่ rollback ทั้งบทเพราะงานล่าสุดถูกปฏิเสธ

ใน Batch ใช้ cancellation guards เดิมต่อ แต่ตรวจซ้ำทันทีที่กำลัง publication หลัง model/network call จบ เพราะ membership อาจเปลี่ยนระหว่างรอ ห้ามถือ lock ระหว่าง inference หรือ file I/O

### R3: แบบตัวอ้างอิง assets สำหรับ partial save

| ทางเลือก | ข้อพิจารณา | คำตัดสินในแผน |
|---|---|---|
| full save และรับผลให้ถูกหน้า | ป้องกันปัญหาปัจจุบันโดยไม่เปลี่ยน persistent refs | เป็น baseline ที่ต้องผ่านก่อน และเป็น fallback ที่ถูกต้อง |
| รักษา numeric refs ใน v2 ที่มี lineage ชัด | ลดการเปลี่ยน refs ของแถวที่ไม่แก้ โดยไม่เปลี่ยนทุก desktop key | เลือกศึกษา/ทดลองเมื่อผ่าน G1 ก่อนเปิดใช้ delta |
| persistent PageId และเปลี่ยน desktop maps ทั้งระบบ | รองรับ page clones/ย้าย source โดยไม่ผูก path ได้มากขึ้น แต่กระทบ UI/Undo/reader/workers กว้าง | ไม่รวมเป็นงานบังคับตอนนี้ แยกเสนอเมื่อ owner flow ต้องการ หรือแบบเล็กพิสูจน์ว่าไม่พอ |

รายละเอียดที่ prototype ของ numeric refs ต้องทำได้:

1. เก็บ lineage จาก reader ว่า runtime path ที่ remap แล้วมาจาก numeric ref ใดของเอกสาร/ปลายทางนั้น แล้วส่ง lineage ไปกับ independent snapshot **ห้าม parse ID จากชื่อ temp folder หรือเดาจาก basename/hash**
2. คง ref เดิมสำหรับ asset/version เดิม เพิ่ม ref ใหม่สำหรับเวอร์ชันภาพใหม่ การย้ายลำดับหน้าไม่ทำให้ refs ถูกแจกใหม่ และไม่ recycle ref ที่ baseline/retained snapshot ยังอาจอ้าง
3. แยก content dedup ใน blobs จาก page identity ภาพเหมือนกันใช้ blob ร่วมได้ แต่ห้ามรวม image_file_ref ของสอง page จน reader remap ไป path เดียวแล้ว dict ของหน้าหนึ่งทับอีกหน้า
4. การสร้าง allocator/high-water mark ให้ใช้ metadata เดิมได้เฉพาะเมื่อพิสูจน์ semantics และ reader compatibility แล้ว ยังไม่สรุปว่าเพิ่ม key ได้โดยไม่ตรวจย้อนหลัง ห้ามอ้าง stable refs ข้าม Save As/reopen ก่อนทดสอบ lineage จริง
5. Save As/new destination/recovery ใช้ full capture ในรุ่นแรก ไม่ยก baseline ของไฟล์อื่นมาใช้ การ reopen หรือ target ถูกแทนที่ต้องทิ้ง runtime baseline ที่เชื่อถือไม่ได้ Project rename/move ต้อง remap หรือ invalidate baseline และ lazy provenance ผ่าน remap_project_file_path ให้ครบด้วย ตรวจ move failure แล้วย้อนกลับโดยไม่ปิด source connection ที่ Save As ยังใช้
6. Reader ต้องเปิด refs แบบ sparse/non-contiguous ได้ และยัง remap state/history/patch/selection ครบ ใช้ full save เป็นทางกลับเมื่อ lineage ไม่ครบ แทนการเติม mapping ที่เดาเอง
7. คง v2 wire shape เมื่อทำได้ หากจำเป็นต้องเปลี่ยนความหมายของ fields จน reader เดิมอ่านผิด ให้หยุดทบทวน version/migration ในแผน ไม่แอบเปลี่ยนรูปแบบภายใต้คำว่า optimization
8. ไม่ลบ orphan blobs หรือ VACUUM เพื่อประหยัด SSD ใน task นี้ เพราะ Undo/history/Save As อาจยังพึ่งข้อมูลอยู่ การ garbage collection ต้องมี reachability plan แยก

### R4: ตรวจ reference closure และ transaction

ก่อน commit ให้ตรวจเฉพาะ optional refs ที่มีค่าจริง: image_data_ref=None เป็นสถานะปกติได้ และ metadata/orphan rows อาจไม่มี image_file_ref ส่วน active pages ที่ writer เขียนใหม่ต้องมี source image ref ที่ resolve ได้ ทุก ref ที่มีค่าใน image_file_ref/image_data_ref/history ต้องพบใน unique_images และชี้ blob ที่มีจริง ตรวจ history cursor ตามกฎเมื่อมี history และตรวจ patch png_hash ที่ใช้จริง ลำดับหน้าห้ามมี key ซ้ำแบบที่ path-keyed desktop แทนแยกไม่ได้ อย่าเพิ่ม strict reader rule แล้วย้อนกลับไปปฏิเสธ v2 ที่เคยอ่านได้โดยไม่ทดสอบ compatibility

ห้ามบังคับว่าทุก page_state row ต้องอยู่ใน image_files เสมอ เพราะ writer/reader ปัจจุบันรองรับ orphan state จาก histories/metadata ต้องจำแนก active pages กับ retained rows และเก็บ unknown fields ตาม semantics เดิมก่อนกำหนด deletion set

การตรวจ refs อยู่ใน application writer เพราะ refs บรรจุอยู่ใน MessagePack ไม่ใช่ SQL columns ที่ตั้ง foreign key ได้ตรง ๆ SQLite ยังให้ transaction/rollback ได้ตามเดิม นี่เป็นข้อตกลงของ representation ที่เราเลือก ไม่ใช่ข้อห้ามของไลบรารี

PRAGMA integrity_check ผ่านไม่ได้ยืนยันว่า text/image/history graph ถูก ต้องตรวจ closure เพิ่มตามข้างต้น ผล rollback ที่ทดสอบเป็น application-error rollback ไม่ใช่หลักฐาน power-loss durability และ normal SQLite Save ไม่ใช่การแทนไฟล์ทั้งก้อนแบบ atomic rename

ถ้าพบ dangling ref, collision หรือ baseline ไม่ตรง ให้ยกเลิก transaction และรายงาน error ที่บอกหน้าต้นทาง ห้ามแทนภาพใกล้เคียง ข้ามหน้าเงียบ ๆ หรือ mark clean ข้อมูลใหม่ต้อง acknowledge หลัง commit สำเร็จเท่านั้น

### R5: ชุดตรวจที่ต้องเพิ่มก่อนอนุญาต delta

| กรณี | Assertion หลัก |
|---|---|
| A B C D E ลบ C ขณะดู D/ขณะ C มี pending typing | เหลือ A B D E; D/E คง source/translation/object_id/HTML/ภาพ/patch ของตน ไม่มี command C ไปอยู่ stack D |
| ย้าย D ก่อน B แล้วใช้ Undo/Redo ข้อความ/Repair บน D | เปลี่ยนเฉพาะ D ตามตัวตน ไม่ตาม index เก่า |
| ลบ C แล้ว reimport path เดิมก่อน old result กลับ | lifetime ใหม่; old nav/OCR/Translate/Clean result ไม่ถูกเผยแพร่ |
| สอง folder มี 001.png และสองหน้ามีภาพ byte เหมือนกัน | สอง state/คำแปลยังแยก ไม่ merge จาก basename หรือ hash |
| ใส่ exact path เดิมซ้ำ รวม case/path aliases | ไม่ reset งานเดิม ไม่เกิด list ซ้ำที่ชี้ dict entry เดียว |
| เพิ่ม/ตัด history หรือ branch หลัง Undo | current image กับ retained histories ของทุกหน้ายัง resolve ถูก แม้ refs ไม่ต่อกัน |
| ลบ/ย้ายระหว่าง Batch, source/manual edit ระหว่างรอ AI | งานเก่าถูก reject ก่อน publication; completed valid pages และ manual edits ยังอยู่ |
| เปิดโปรเจกต์อื่น/ชื่อไฟล์เดิมก่อน callback finished | ไม่เปลี่ยน state, dirty, busy หรือ destination baseline ของเอกสารใหม่ |
| Partial payload ละเว้น D/E | D/E ไม่ถูกตีความเป็น deletion; explicit removed C หายตาม policy จริง |
| Save As, Recovery, failed commit, superseded job | แต่ละปลายทางครบ แยก baseline และ rollback ไม่เลื่อน revisions |
| Project rename/move สำเร็จหรือล้มเหลว | cached connection/lazy DB provenance/baseline อ้างไฟล์ที่ถูกต้อง และ rollback ไม่ทำให้ source ใช้ไม่ได้ |
| ลบหน้าสุดท้าย/ลบทุกหน้า | ไม่ resurrect pages ไม่อ่าน index ที่ใช้ไม่ได้ และ empty-project persistence มีพฤติกรรมที่กำหนด |
| ลบไฟล์ต้นฉบับจากภายนอก | ใช้ lazy blob ที่มีได้ตาม policy หรือ error ชัดเจน ไม่มี substitute/skip เงียบ |
| มี dangling image ref/blob/patch ใน fixture สำเนา | validator ปฏิเสธการเผยแพร่ที่ผิดและฐานปลายทางเดิมยังเปิดได้ |

ใช้ decoded semantic comparison ร่วมกับ rendered-image comparison และเปิดด้วย production reader ไม่ใช้เลข ref เท่ากันเป็นหลักฐานเดียว เพราะ full reference save อาจแจกเลขต่างกันแต่ชี้ภาพถูก ต้องตรวจทั้ง integrity และเนื้อหา ไม่ใช้ภาพเหมือนกันอย่างเดียวเพราะสองหน้าที่ภาพเหมือนกันยังมีข้อความคนละชุดได้

R0–R2 ผ่านจาก behavioral tests และ native delete/reorder/current-page workflow ก่อนประกาศ identity hardening สำเร็จ R3–R5 ผ่านก่อนเปิด partial save หากยังทำไม่ครบ ให้คง full save โดยยังทำ R1/R2 ที่จำเป็นต่อ correctness ต่อได้

### P4: เงื่อนไขบังคับของ text-only incremental save

ส่วนนี้เป็นแบบร่างเมื่อผ่าน G1 ไม่ใช่ข้อสั่งให้ implement ตอนนี้:

1. คง project Dirty Revision เดิม reuse content revision รายหน้าจาก R2 เมื่อ writers ถูกติดตามครบ ไม่เพิ่มระบบนับรุ่นอีกชุดเพื่อ Save ใช้ monotonic token การ Undo/Redo ถือเป็นการเปลี่ยนใหม่ ไม่ใช้ undo index เป็น version
2. baseline ที่เชื่อถือได้ต้องผูกกับ document generation และ normalized destination เริ่มจาก active project ปลายทางเดียว ไม่ต้องสร้าง cache framework หลายปลายทาง ถ้าไม่รู้ baseline ให้ full save
3. First save, Save As, Recovery และ document replacement ใช้ full snapshot/save ในรุ่นแรก Recovery ต้องเปิดได้ด้วยตนเอง และไม่ทำให้โปรเจกต์หลัก clean
4. Text-only delta ใช้ mapping image refs เดิมที่ปลายทางนั้นยืนยันแล้ว ปัจจุบัน assign_image_id สร้างเลขตาม traversal ของ in_memory_history, image_files และ history การเพิ่ม/ลบ/เปลี่ยนภาพหรือ history อาจเปลี่ยนเลขของหน้าอื่น จึงใช้ full save เมื่อ structural assets/history/membership เปลี่ยนจนกว่าจะมีเหตุผลแยกปรับ mapping
5. ถ้า mutation ไม่เข้ากลุ่มที่ยืนยันได้ ให้ใช้ full save ห้ามเดาว่าเป็น text-only จากการที่หน้า active ไม่เปลี่ยน และห้ามเทียบด้วยการ serialize ทุกหน้าก่อนแล้วอ้างว่า incremental snapshot แล้ว
6. Partial capture ต้องมี contract แยกจาก full capture ชัดเจน ตัว writer เดิมคำนวณ old_keys - new_keys เพื่อลบหน้า **ห้ามส่ง changed-pages subset เข้า writer เดิมตรง ๆ** การลบหน้าต้องอิง membership ครบหรือ explicit removals
7. manifest/global metadata, new blobs, fingerprints, page rows และ removals ที่เกี่ยวข้องต้อง commit ใน SQLite transaction เดียวกัน คง lazy image reuse และ unknown page fields
8. worker รับ captured state และ captured tokens เท่านั้น เมื่อ commit สำเร็จจึงเลื่อน baseline ตาม token ที่เซฟจริง ภายใต้ writer ordering เดิม ไม่ใช้ revision ปัจจุบันตอน callback มา
9. แยก durable acknowledgement จาก UI mark-clean: งานเก่าอาจ commit สำเร็จแต่ UI มี edit ใหม่แล้ว ต้องบันทึกว่าปลายทางเซฟถึงไหนโดยยังคง dirty รุ่นใหม่ ส่วน failed/superseded jobs ต้องไม่เลื่อน baseline
10. คง SaveOrder, generation checks, rollback และ scheduling เดิม โดยเฉพาะ per-page Batch Autosave ที่ต้องไม่เข้าคิวที่ Batch ยึดหรือเปลี่ยน current_worker ของ Cancel

Sketch แสดงความต่างของ payload โดยไม่เพิ่ม production types ล่วงหน้า:

```python
# ข้อเสนอ conditional ภายใน storage module เท่านั้น
def capture_for_save(destination) -> FullSnapshot | TextPageDelta:
    raise NotImplementedError

# TextPageDelta ต้องมี captured generation/destination/revisions,
# changed page payloads, global snapshot และ baseline image-ref mapping
# การไม่พบหน้าหนึ่งใน delta ไม่ได้แปลว่าลบหน้านั้น
def write_captured_save(capture, destination) -> None:
    raise NotImplementedError
```

ตอนลงมือใช้ module และ entry point เดิมให้มากที่สุด sketch นี้แสดง completeness contract ไม่ใช่เหตุผลให้เพิ่ม public save interface คู่ขนานถาวร หากต้องเปลี่ยน interface ให้ย้าย callers และลบตัวเก่าในรอบเดียว

## การตรวจรับ

ต่อยอด `test_project_reopen_edits.py`, `test_project_save_consistency.py`, `test_save_job_callbacks.py`, `test_search_replace_sync.py`, `test_search_replace_navigation.py`, `test_text_block_item_matching.py`, text group/fit/format, OCR review, Story/cache ownership, Undo, `test_page_export.py` และ `test_export_formats.py` เพิ่มเฉพาะพฤติกรรมที่ยังไม่ครอบคลุม ไม่แทน tests ด้วย helper tests ที่ข้าม consumer จริง

| กรณี | หลักฐานผ่านที่ต้องเก็บ |
|---|---|
| พิมพ์ไทย/emoji/หลายบรรทัดแล้วสั่งงานทันที | ข้อความล่าสุด, rich spans, source/translation และ Undo ถูกหน้าทั้งก่อนและหลัง reopen |
| เปลี่ยนหน้า/Replace all/offscreen translation | กลับหน้าเดิมแล้วข้อความไม่ย้อน และ Export อ่านค่าเดียวกับหน้า |
| AI draft → manual edit → cache/Story | ไม่ทับหรือจัดประเภทงานแก้เองเป็น AI ใหม่ |
| OCR block ไม่มี Text object | แก้ source/translation และเซฟได้โดยไม่สร้าง widget บังคับ |
| แก้ต่อระหว่าง Save/Save ซ้อน/error→finished | snapshot เดิมคงที่ งานใหม่ยัง dirty งานเก่าไม่ทับงานใหม่หรือ clear recovery ผิด |
| เปลี่ยนโปรเจกต์/เปิดชื่อไฟล์เดิมกลับ | stale callbacks ไม่แก้ baseline หรือ UI ของเอกสารใหม่ |
| เพิ่ม/ลบ/สลับหน้าและ history ของหน้าอื่น | ตัวอ้างอิงภาพทุกหน้ายังถูกต้อง และใช้ full path ตาม contract |
| normal destination/Save As/Recovery | แต่ละไฟล์เปิดได้ครบ ไม่มีการนำ baseline อีกไฟล์มาข้ามข้อมูล |
| full reference เทียบ delta หลัง mutation หลายแบบ | decoded page/manifest/asset refs และ unknown fields เท่ากัน render ภาพตรงกัน ไม่มีแถวหน้าอื่นหาย |

Native Windows acceptance ใช้ภาพสำเนาและ settings แยก ตรวจ typing → immediate Save/reopen, สลับหน้า, Undo และรูปเดี่ยว/ZIP ทั้งเลือกชนิดไฟล์และเปิดผลลัพธ์ ตรวจ hash input/settings ก่อนและหลัง Full suite รันหลัง implementation รวมครบ ส่วน installer smoke ทำเมื่อมีการสร้าง bundle จริงและระบุให้ชัดหากไม่ได้ทำ

## เงื่อนไขเปลี่ยนแบบและการส่งมอบ

หาก A ต้องเพิ่ม copy/map/signal synchronization อีกชุดเพื่อรักษากฎเดียวกัน หรือแก้หลายครั้งแล้วยังล้มเพราะ ownership เดิม ให้หยุดและกลับไปเทียบแบบ B ด้วย reproduction เดิม ห้ามขยายเป็น DocumentManager หรือ event bus เพื่อรักษาแนวทางแรกไว้

Deliverables เมื่อได้รับคำสั่ง implement: caller/mutation map, correctness changes พร้อมผลตรวจ, benchmark ใหม่, คำตัดสิน G1 และผล conditional optimization ถ้ามี README/CONTEXT เปลี่ยนเมื่อพฤติกรรมหรือศัพท์จริงเปลี่ยน ไม่แก้ glossary ให้พูดถึงโครงสร้างที่ยังไม่มี

## สรุปการตรวจแบบร่าง

เก็บ grounding และสอง candidate ที่ `build/text-save-plan-2026-10-25/` แบบ A เป็นฐาน เพราะแก้ consumer coordination ผ่าน interface เดิม แบบ B ใช้ท้าทาย premise และเพิ่มข้อกำหนด per-destination acknowledgement, numeric image-reference mapping และ partial-map deletion ที่ต้องรักษา ไม่ได้เลือกการย้าย authoritative PageState ทั้งระบบ

ผู้ตรวจแยกให้คะแนนตาม rubric ห้าข้อ: text correctness, scope/locality, save durability, measurement gate และ behavioral verification แบบ A ได้ 23/25 ส่วน B ได้ 20/25 คะแนนเป็นการตัดสินแบบร่าง ไม่ใช่ผล benchmark ผู้เขียนเห็นตรงกันให้เลือก A และนำข้อจำกัด storage จาก B มาเพิ่ม พร้อมเพิ่มการตรวจ reentrancy/capture-only callers ตามข้อพบของผู้ตรวจ

ผู้ตรวจแบบร่างเป็นอิสระแต่ใช้ model family เดียวกัน เนื่องจากเครื่องมือรอบนี้ไม่มีรุ่นต่าง family ที่ skill ตั้งไว้ รอบแรกอิง source/tests ที่อ่านและประวัติใน repo รอบตรวจละเอียดรัน existing tests และ full writer/reader rehearsal ตามผลใน R0 แล้ว ยังไม่ได้รัน benchmark หรือ native acceptance และยังไม่ได้แก้ production ข้อพบจาก source ที่ยังไม่ reproduce ถูกแยกจากผลทดลองที่ผ่านแล้ว
