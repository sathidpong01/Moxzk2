# แผนลดความซับซ้อน ถอด Webtoon และลดรูปแบบ Export

สถานะ ณ 25 ตุลาคม 2026: ทำ implementation P1–P6 และเอกสาร P7 แล้ว Full suite ล่าสุด 532 passed, 81 subtests ผ่าน การตรวจ native บางรายการยังไม่ครบตามข้อจำกัดในรายงาน ดู [ผลการเปลี่ยนแปลงและข้อจำกัด](../research/PAGE_ONLY_ARCHITECTURE_RESULTS_2026-10-24.md)

รายการด้านล่างเป็นเกณฑ์ตรวจเดิม ช่องที่ยังไม่ทำเครื่องหมายไม่ได้หมายความว่าโค้ดยังไม่เริ่ม ตารางผลในรายงานแยก implementation, automated checks และ native checks เพื่อไม่อ้างว่าทดสอบด้วยมือครบทุก flow

วันที่: 24 ตุลาคม 2026

## เป้าหมายและข้อตกลง

ทำให้ Moxzk ใช้กับมังงะแยกหน้าเป็นหลัก ถอด Webtoon ออกจากตัวแอปทั้งหมด แล้วลดขั้นตอนซ้ำจาก architecture review ทั้ง 9 รายการ งานแต่ละช่วงต้องจบด้วยพฤติกรรมที่ตรวจได้ ไม่เพิ่ม framework เพื่อรวบทุก flow เข้าไว้ด้วยกัน

เจ้าของยืนยันว่าไม่ได้ใช้ Webtoon และไม่มีโปรเจกต์เก่าที่ต้องรองรับ จึงไม่ทำ migration, compatibility adapter หรือ fallback สำหรับโปรเจกต์ Webtoon เก่า การยืนยันนี้ไม่อนุญาตให้ลบไฟล์ภาพ โปรเจกต์ หรือ settings อื่นในเครื่อง

แผนนี้แทนที่เฉพาะข้อเลื่อนงานถอด Webtoon ใน `docs/PYTHON_RETURN.md` ตามคำขอใหม่ของเจ้าของ ข้อกำหนดหยุด Rust และคง Python/v2 ยังเหมือนเดิม

คง Python/PySide, Windows และแนวทาง English/Thai ตาม README หยุด Rust ต่อไป คงการทำหลายหน้าด้วย Batch, selected pages, StoryMemory, OCR review, Clean Preview และการแก้ข้อความที่เพิ่งเพิ่ม

ขอบเขตเพิ่มเติมของเจ้าของ: เหลือ Export เพียง ZIP และรูปเดี่ยวของหน้าที่เปิดอยู่ ตัดรูปแบบอื่นรวมถึง auxiliary exports ออกทั้ง UI และ implementation การ Save/Save As `.mxpr`, Autosave และ Recovery เป็นงานเก็บโปรเจกต์ ไม่ใช่ Export ที่ถูกตัด ส่วนรูปแบบนำเข้าไม่ได้ถูกลดตามคำขอนี้

การนำภาพยาวเข้ามาเป็นภาพหนึ่งหน้ายังใช้เส้นทางภาพปกติ ขอบเขตนี้ไม่เพิ่มตัวแบ่งภาพยาวหรือโหมดต่อหน้าใหม่ และไม่สัญญาว่าจะประมวลผลภาพยาวที่มีขนาดใดก็ได้

## โครงสร้างเป้าหมาย

```mermaid
flowchart TD
    A[นำเข้าและจัดลำดับหน้า] --> B[PageState รายหน้า]
    B --> C[Editor หน้าปัจจุบัน]
    B --> D[Batch หรือ selected pages]
    C --> E[OCR / แปล / Clean / วางข้อความ]
    D --> E
    E --> F[TextBlock / Text object / InpaintPatch]
    F --> G[Undo และอัปเดต PageState]
    G --> H[Save / Autosave / Recovery / Export]
```

เหลือพิกัดรายหน้าในงานแก้ไข ไม่ต้องมี scene รวมหลายหน้าและการแปลงพิกัด Webtoon ส่วนหน้าที่ต่างกันจริง เช่น scheduling ของ Manual และ Batch หรือ provider adapter ยังแยกกันได้

ใช้ deletion test ทุกครั้ง: ลบแล้วขั้นตอนที่ไม่จำเป็นต้องหายไปจริง ส่วนกฎที่ซ้ำให้รวมใน module เดิม เพื่อเพิ่ม depth ผ่าน interface ที่ caller ต้องรู้น้อยลง ให้ locality ของกฎอยู่จุดเดียว และได้ leverage ต่อหลาย callers/tests ไม่สร้าง seam หรือ adapter สำหรับ variation ที่ยังไม่มี

## ลำดับและสถานะ

| ช่วง | งาน | พึ่งพา | เกณฑ์จบหลัก |
|---|---|---|---|
| P0 | เก็บ baseline และทำรายการ references | ไม่มี | แยกของเดิมกับงานใหม่ และมี flow รายหน้าสำหรับเทียบ |
| P1 | ถอด Webtoon ครบวงจร | P0 | แอปเปิดและทำ Batch รายหน้าได้ ไม่มี runtime route Webtoon |
| P1E | เหลือ Export ZIP และหน้าปัจจุบัน | P1 | สอง flow ทำงานจริง ไม่มีเมนู/worker/settings ของ Export ที่ถอด |
| P2 | ตัด test-only paths และงานเก่าที่ไม่ใช้ | P1E | tests ข้าม seam จริง ไม่มี legacy mock branch/JSON ไปกลับ/no-op hooks |
| P3 | ลดขั้นตอนซ้ำใน navigation, models, settings | P1E | แต่ละงานย่อยมีผลตรวจของตนเอง |
| P4 | รวม text delta | P2 | Editor และ Search ใช้กฎร่วมโดยรักษา rich text และ Undo |
| P5 | รวม save completion policy | P1E | Manual/Autosave/Batch ใช้กฎร่วมโดยยังเซฟถูกลำดับ |
| P6 | รวมกฎ translation orchestration ที่ยังซ้ำ | P2 | Manual/selected pages/Batch ใช้กฎ context/cache/Story ร่วมเท่าที่พฤติกรรมตรงกัน |
| P7 | ตรวจทั้งแอปและเอกสาร | P2–P6 | tests และ native workflow รายหน้าผ่าน พร้อมรายงานข้อจำกัด |

ลำดับปฏิบัติเริ่ม P0 → P1 → P1E → P2 แล้วทำ P3–P6 เป็นงานย่อยที่จบและตรวจได้ ถอด Export ที่เลิกใช้ก่อนรวม Save และ Batch เพื่อไม่ refactor implementation ที่กำลังจะลบ ห้ามลง refactor หลายช่วงพร้อมกันจนแยกสาเหตุเมื่อพังไม่ได้

## P0: เก็บ baseline ก่อนลบ

- [x] บันทึก working-tree diff และไฟล์ใหม่ที่มีอยู่ก่อนเริ่ม แยกงาน Text/Clean ล่าสุดออกจากการลบ Webtoon ห้าม restore/stage การแก้ไฟล์ภาพของเจ้าของโดยอัตโนมัติ
- [x] ตรวจ source และ callers ปัจจุบันอีกครั้ง ไม่ใช้ line number ในรายงานเก่าแทน source หลัง refactor
- [x] เก็บรายการ Webtoon references ทั้ง production, tests, UI strings, resources, settings, packaging และ tools ด้วย `rg` ตรวจแต่ละรายการก่อนจัดเป็นลบหรือเก็บ
- [x] รันชุดทดสอบปัจจุบัน เก็บ log, exit code และ failures ที่เกิดก่อนงานนี้ ห้ามนับจำนวน tests ที่ลดเพราะลบ feature ว่าเป็นการแก้ failure
- [x] สร้าง fixture ใหม่จากสำเนาภาพมังงะ มีหน้าแปลแล้ว หน้าว่าง กรอบที่ตกหล่น manual text, rich text, Clean patch และภาษาไทย ใช้ settings แยกจากของเจ้าของ
- [ ] เก็บภาพหรือสถานะสำหรับเปรียบเทียบ Import → Edit → Batch → Save/reopen → Export ไม่ต้องสร้าง fixture รองรับ Webtoon เก่า

หมายเหตุ baseline ก่อนแผน: broad run ล่าสุดเป็น 511 passed และหนึ่ง assertion เก่าเกี่ยวกับ badge; assertion ได้แก้แล้วและ focused run 66 tests ผ่าน ไม่ใช่หลักฐานว่าชุดใหญ่หลังแก้ผ่านแล้ว ดู `docs/research/TEXT_CLEAN_IMPLEMENTATION_RESULTS_2026-10-24.md`

## P1: ถอด Webtoon โดยไม่เหลือโหมดหลอก

### ขอบเขตที่ต้องตามให้ครบ

| ส่วน | ไฟล์และเส้นทางเริ่มตรวจ | การเปลี่ยนที่ต้องการ |
|---|---|---|
| UI และ controller | `controller.py`, `app/controllers/webtoons.py`, `app/ui/main_window/builders/workspace.py`, `window.py` | ลบปุ่ม โหมด signal connections และ controller ที่ใช้เฉพาะ Webtoon |
| Canvas | `app/ui/canvas/image_viewer.py`, `event_handler.py`, `interaction_manager.py`, `drawing_manager.py`, `rectangle.py`, `text_item.py`, `app/ui/canvas/webtoons/` | ลบ manager, layout, loading และ scene รวมหลายหน้า เหลือ flow รายหน้า |
| Manual และ review | `app/controllers/manual_workflow.py`, `ocr_review.py`, `text.py`, `rect_item.py`, `layers.py`, `search_replace.py` | ลบสาขา visible-area และการรอ/สลับหน้าแบบ Webtoon คงพฤติกรรมรายหน้า |
| Processing | `pipeline/main_pipeline.py`, `pipeline/webtoon_batch/`, `pipeline/virtual_page.py`, `pipeline/webtoon_utils.py`, `pipeline/engine.py`, handlers ของ detection/OCR/translation/segmentation/inpainting | ลบ Webtoon processor, virtual pages, chunks, stitching, `PageTask.is_webtoon` และ helpers ที่หมด callers คง shared handlers และ regular Batch |
| Clean Preview | `app/controllers/clean_preview.py`, `app/ui/clean_preview.py` | เหลือ snapshot และ patch ของหน้าปัจจุบัน คง editable mask, revision และ stale-result protection |
| Save และ Export | `app/controllers/projects.py`, `app/controllers/image.py`, `app/projects/project_state.py`, `project_state_v2.py`, `session.py`, `storage.py` | ลบการเก็บ/restore โหมดและ Webtoon view state รวมถึงการรวบ scene items หลายหน้า คง serializer และข้อมูลรายหน้าที่จำเป็น |
| ค่าตั้งต้นและ assets | settings, shortcuts ถ้ามี, `app/catalog.py`, `resources/static/webtoon-toggle.svg`, resource manifests, `resources/translations/mx_th.ts` และ packaging | ลบรายการและ UI strings เฉพาะ feature หลังยืนยันไม่มี caller regenerate `.qm` ตามเครื่องมือของโปรเจกต์ อย่าลบ dependency ที่งานรายหน้ายังใช้ |
| Tests, tools และเอกสาร | tests ผสมและ tests เฉพาะ, tools, README, CONTEXT | ลบ test เฉพาะ Webtoon แยกกรณีรายหน้าใน mixed tests ให้อยู่ต่อ แก้เอกสาร active usage |

- [x] ทำเป็นหนึ่งช่วงที่สอดคล้องกันทั้ง callers และ implementation ไม่ส่งมอบสภาพซ่อนปุ่มแต่เก็บระบบเดิมไว้
- [x] ไม่เหลือ `webtoon_mode = False` ถาวร, dummy manager, no-op Webtoon method หรือ compatibility adapter เพื่อหลบการแก้ callers
- [x] ก่อนลบ helper ที่อยู่ในไฟล์ชื่อ Webtoon ตรวจว่า shared callers ต้องใช้ความสามารถใดจริง ย้ายเฉพาะพฤติกรรมที่ยังจำเป็น ไม่ copy ทั้งไฟล์ไปเปลี่ยนชื่อ
- [x] ตรวจ branches ของ commands ใน `app/ui/commands/translation.py`, `inpaint.py`, `box.py`, `base.py` และ `app/ui/text_layers_panel.py` ด้วย ไม่ตามเฉพาะ controllers
- [x] เก็บ `modules/detection/utils/slicer.py` เพราะ `ImageSlicer` ยังมี callers ใน `rtdetr_v2.py` และ `rtdetr_v2_onnx.py` การหั่นภาพภายใน detector ไม่ใช่ Webtoon mode
- [x] เอา Webtoon fields ออกจาก snapshot, writer, reader assignment และ headless data model ที่เกี่ยวข้อง ไม่เพิ่ม format version หรือ migration เพียงเพื่อเอา UI mode ออก ไม่เพิ่ม reader สำหรับโปรเจกต์ Webtoon เก่า
- [x] ไม่ขยายงานไปทิ้ง reader/serializer รายหน้าทั้งชุดเพียงเพราะมันอ่านไฟล์เก่าได้
- [x] ลบค่าตั้งเฉพาะ Webtoon ที่ทราบชื่อแน่ชัดถ้ามี ห้าม clear QSettings ทั้งก้อนหรือแก้ค่าของเจ้าของเพื่อทดสอบ
- [x] เก็บรายงานและผลทดลองเก่าไว้เป็นประวัติ ระบุว่า Webtoon ถูกถอด ไม่แก้ประวัติให้เหมือนเคยทดสอบแบบรายหน้าเท่านั้น

เกณฑ์จบ: production import ไม่อ้าง package ที่ลบ, UI ไม่มีโหมด Webtoon, ไม่มีสาขา mode หรือการสร้าง manager ที่ลบทิ้ง, regular Batch ใช้งานได้ และ Save/reopen ของ fixture ใหม่รักษาข้อความ/patch/layout ได้ `rg` อาจยังพบคำนี้ในเอกสารประวัติและแผน ซึ่งต้องแยกจาก executable references

## P1E: เหลือ Export ZIP และรูปเดี่ยวของหน้าที่เปิดอยู่

### พฤติกรรมที่เก็บไว้

1. **ZIP**: ส่งออกภาพหน้าที่อยู่ในขอบเขตของ ZIP flow เดิม รักษาลำดับหน้า ชื่อไฟล์ และตัวเลือกจัดกลุ่มที่ยังใช้จริง ไม่เพิ่ม UI เลือกหน้ารูปแบบใหม่จากคำขอนี้ ภาพต้องประกอบ text, Clean patches และ Repair ที่แสดงเป็นผลลัพธ์แล้ว
2. **รูปหน้าปัจจุบัน**: ส่งออกภาพเต็มหน้าที่เปิดอยู่ผ่าน flow `save_current_image` ไม่ใช่ screenshot เฉพาะ viewport หรือภาพหลายหน้ารวมกัน คง image encodings ที่ flow เดิมรองรับก่อน เช่น PNG/JPEG/WebP/BMP คำขอจำกัดประเภทการส่งออก ไม่ได้เลือก image encoding ใหม่

ทั้งสอง flow ต้องไม่ส่งออกกรอบเลือก mask, overflow badge, OCR review markers หรือ editor overlays และต้องใช้การแก้ล่าสุดที่ยังไม่ได้ Save โดยไม่บังคับเซฟ `.mxpr` ก่อน

### พฤติกรรมที่ถอด

- [x] ลบ public Export CBZ, CB7, PDF และ PSD รวมถึง generic format selector ที่เหลือหลาย format โดยไม่จำเป็น ถ้า ZIP เป็นตัวเลือกเดียวให้เข้าคำสั่ง ZIP ได้ตรง ไม่เพิ่มเมนูขั้นกลางที่มีรายการเดียว
- [x] ลบ Export Raw Text, Export Translated Text และ Export Inpainted Image ซึ่งเป็น auxiliary output ของ Automatic Mode รวมถึง bulk standalone-image output หากมีเส้นทางสาธารณะเหลือหลัง audit ไม่ลบ temporary rendered images ภายในที่ ZIP writer ต้องใช้
- [x] ลบ UI controls, callbacks, plan/worker branches, settings keys/defaults, raw/translated/cleaned output-directory plumbing และ localization เฉพาะ Export ที่เลิกใช้ ไม่ใช้ checkbox false ถาวรเพื่อเก็บ implementation ไว้
- [x] ปรับหรือเอาหน้า Export settings ออกเมื่อไม่มี controls ที่ใช้จริงเหลือ ตรวจว่า Autosave settings ที่ UI อาจจัดอยู่ใกล้กันยังอยู่ครบ ไม่ลบด้วยการเหมารวมชื่อหมวด

### ไฟล์และ seam ที่ต้องตรวจ

| ส่วน | เส้นทางเริ่มตรวจ | สิ่งที่ต้องรักษา |
|---|---|---|
| เมนูและปุ่ม | `app/ui/main_window/builders/nav.py`, `controller.py` | ปุ่ม Export ZIP, รูปปัจจุบัน, Save/Save As project และ import controls |
| Export plan/workers | `app/controllers/projects.py`, `app/ui/export_chapters_dialog.py`, `tests/test_export_progress.py` | ZIP scope/order/group naming ที่ยังใช้งาน, progress, cancel และ error handling อย่าลบ chapter grouping เพียงเพราะเคยใช้ร่วมกับ PDF/PSD |
| รูปปัจจุบันและ renderer | `app/controllers/image.py:save_current_image`, `app/ui/canvas/save_renderer.py` | latest text/patch/repair, full image dimensions และการซ่อน editor overlays |
| Format writers | `modules/utils/archives.py`, `app/controllers/psd_exporter.py`, `psd_support.py` | ZIP creation และ import/archive materialization ที่ใช้ module เดียวกัน |
| Automatic auxiliary output | `pipeline/batch_processor.py`, `app/ui/settings/export_page.py`, `settings_page.py`, `settings_ui.py` และ callers ของ export settings | Batch results ใน PageState, provider responses, project cache, Save และ Autosave |
| Assets/dependencies | localization/resources, `packaging/moxzk.spec`, requirements และ tests/tools | dependency ใดที่ PSD/PDF/7z import หรือ shared renderer ยังใช้ต้องอยู่ต่อ |

- [x] ตรวจ caller ของ `make_cbz` และ generic `make` ก่อนลบ ZIP ปัจจุบันใช้ `make_cbz` ร่วมกับ CBZ จึงต้องเก็บหรือทำให้ ZIP implementation มีชื่อ/หน้าที่ตรง ไม่ลบเพราะชื่อมี CBZ
- [x] ถอด `psd_exporter.py` ได้เมื่อไม่เหลือ export callers แต่ PSD importer และ `psd_support.py` หรือ Photoshop dependency อาจยังจำเป็น ไม่ลบ dependency จนกว่าจะพิสูจน์ว่า input flow ไม่มี caller
- [x] คง PDF/EPUB/comic/archive/PSD import ตามที่รองรับเดิม การตัด output format ไม่ใช่การตัด input format
- [x] ไม่ทำ migration ของ export preferences ที่เลิกใช้ เก็บเฉพาะ compatibility ที่ surviving settings ต้องการ ไม่ clear settings ทั้งก้อน
- [x] ใช้ fixture ZIP หลายหน้าและรูปหน้าปัจจุบันที่มีภาษาไทย rich text, Clean patch และ Repair ตรวจเปิดผลลัพธ์จริง ขนาด สี จำนวนไฟล์ ชื่อและลำดับต้องตรง
- [x] ตรวจ failed/cancelled export ไม่รายงานสำเร็จและไม่เปิดเผยไฟล์ปลายทางที่ดูสมบูรณ์แต่ไม่ครบ ตรวจ overwrite/cancel ตาม flow เดิม และเก็บผลลัพธ์สำเร็จที่ผู้ใช้มีอยู่แล้ว
- [x] ลบ tests เฉพาะรูปแบบที่ถอด แต่คงกรณี shared renderer/import/progress/ZIP ที่อยู่ในไฟล์ผสม ปรับ documentation ให้มี output สองประเภทเท่านั้น

เกณฑ์จบ: ใช้งาน Export ได้เพียง ZIP และรูปหน้าปัจจุบันจริง UI และ worker ไม่มีทางเลือก format เก่าค้างไว้ Save/reopen และ Batch ไม่พึ่ง auxiliary output ที่ลบ และ supported import flows ไม่เปลี่ยนโดยไม่ตั้งใจ

## P2: ตัดส่วนที่ไม่ทำงานให้ผู้ใช้จริง

- [x] ใน `pipeline/translation_handler.py` ลบ `_OriginalTranslator` และทางแยกตามคลาสที่ถูก monkeypatch ให้ tests ใช้ translation interface ที่ production ใช้จริง เมื่อถอด Webtoon แล้วให้สำรวจว่าทางแยกใดยังเหลือก่อนแก้
- [x] ใน `pipeline/inpainting.py` และ callers ลบ signature negotiation ของ `call_inpaint_image` หลังปรับ test adapters ให้รับข้อมูลแบบเดียวกับ implementation จริง คง `blk_list` สำหรับ mask behavior ที่ใช้จริง
- [x] ใน `pipeline/batch_processor.py` ลบการ dump/load JSON เพียงเพื่อตรวจ dictionary ไม่ว่าง หากต้องตรวจคำแปลให้ตรวจกฎที่ผู้ใช้สังเกตได้ ไม่เพิ่ม validator ซ้อนโดยไม่มี requirement
- [x] หลัง P1E ไม่มี raw/translated JSON export แล้ว ตรวจและลบ JSON serialization ที่เหลือไว้สำหรับ export ที่เลิกใช้ ลบ `log_skipped_image` ที่เป็น no-op และ plumbing ที่มีไว้เรียกมันเท่านั้น แยกจาก diagnostics และ `image_skipped` จริง JSON สำหรับ provider, cache หรือ project persistence ไม่ใช่สิ่งที่ต้องลบ
- [x] ลบ `run_threaded_immediate` ใน `controller.py` และ `app/controllers/task_runner.py` หากยังไม่มี production caller ปรับ test parametrization ใน `tests/test_model_lifecycle.py` ให้ตรวจเส้นทางที่เหลือจริง
- [x] ลบ `CanvasContext` และ import ที่ไม่ใช้หลังตรวจ callers อีกครั้ง ไม่ลบ scene/viewer support ของ brush commands ที่มีการใช้จริง

เกณฑ์จบ: tests ของ retranslation, cancellation, inpainting และ model lifecycle เรียก implementation จริง รวมถึง skip/retry และสอง Export ที่เก็บไว้ยังให้ผลถูกต้อง ไม่มี auxiliary export จาก Batch ไม่แทนที่ tests เดิมด้วยการตรวจ private helper อย่างเดียว

## P3: ลดงานซ้ำในจุดเข้าแอปแต่ละส่วน

ทำสามรายการนี้แยกกัน แต่ละรายการจบด้วย check ของตัวเอง

### P3a: แทรกหน้าแล้วโหลดครั้งเดียว

- [x] ตรวจ `app/controllers/image.py` เส้นทาง `thread_insert`, selection signal และ `_run_async_nav_load` ใช้ navigation seam เดียว
- [x] คงลำดับหน้า selection, thumbnail update, captured page state และ stale-navigation checks ใช้ signal suppression ที่มีอยู่เมื่อจำเป็น
- [ ] ตรวจ Insert และ drag/drop ว่าแสดงหน้าที่แทรกถูกต้องเพียงเส้นทางเดียว สลับหน้าเร็วแล้ว callback เก่าไม่ย้อนมาแทนหน้าใหม่ Undo การแทรก/ลบยังทำงาน

### P3b: เตรียมไฟล์โมเดลครั้งเดียวต่อ initialize

- [x] ตรวจ `modules/utils/download.py`, Manga OCR, script detector, LaMa และ AOT ใช้ path mapping จากการเตรียมชุดไฟล์รอบเดียว พิจารณา `file_path_map` ที่มีอยู่ก่อนเพิ่ม interface
- [x] คง checksum, download/retry, active runtime และ partial-file handling ไม่สร้างสถานะ global ว่าไฟล์ปลอดภัยตลอดไป
- [x] ตรวจจำนวนครั้งของการ verify ด้วย instrumentation ที่ใช้ตรวจพฤติกรรมจริง ตรวจ missing/corrupt asset และเรียกโมเดลจริงอย่างน้อยหนึ่งตัวด้วยภาพสำเนา ไม่วัดเป็น speedup จากจำนวน calls อย่างเดียว

### P3c: สร้าง Settings จากข้อมูลชุดเดียว

- [x] ตรวจ `settings_ui.py`, `settings_page.py`, `app/catalog.py` และ `window.py` ให้เติม controls จาก bundled capabilities ชุดเดียว ไม่สร้าง hardcoded controls แล้วล้างเติมใหม่
- [x] คง canonical provider IDs, labels, language restoration, Ollama และ Custom คง credential handling เดิม
- [ ] ตรวจ startup และ save/reload preferences ใน settings แยก ตรวจเลือก provider แล้วค่าที่บันทึกไม่เปลี่ยนโดยไม่ตั้งใจ

## P4: ให้ Editor กับ Search ใช้กฎ text delta ร่วมกัน

- [x] รวม implementation ที่ `TextController._apply_text_item_text_delta` และ `_apply_text_delta_to_document` ใช้ซ้ำไว้ใน text module ที่เหมาะกับ callers จริง ไม่สร้าง general document framework
- [x] ตรวจ normalization ของ newline และตำแหน่ง QTextCursor ซึ่งใช้ UTF-16 อย่าใช้ดัชนี Python ตรง ๆ โดยถือว่าเท่ากันทุกอักขระ
- [x] คงการรักษา rich text, selected spans, Undo และการ sync `TextBlock`, live Text object และ saved text state
- [ ] ตรวจแก้ผ่าน sidebar, แก้บน canvas, Replace current, Replace all, หน้าที่ยังไม่แสดง, สลับหน้า และ save/reopen ด้วยภาษาไทย อักขระ supplementary และข้อความหลายบรรทัด

เกณฑ์จบ: กฎ delta มี implementation เดียวที่ callers ใช้จริง สี/outline/font spans และข้อความที่ไม่ได้แทนที่ยังอยู่ การยุบกฎนี้ไม่รวมงานเปลี่ยน identity ของ rectangle/text ทั้งระบบ

## P5: รวม save completion policy โดยคงลำดับการเซฟ

- [x] รวมกฎร่วมของ `_on_batch_page_done`, `autosave_project` และ `run_save_proj` ใน ProjectController module เดิม ไม่เพิ่ม module ที่เพียงส่งต่อ calls
- [x] รักษากฎ save failed, ticket current, Dirty Revision, recovery clear, recent project และ mark clean
- [x] คง scheduling ของแต่ละ trigger โดยเฉพาะ Batch Autosave ที่ไม่ควรเข้าคิวที่ batch ยึดอยู่ และไม่แทน `current_worker` ที่ Cancel ใช้
- [x] คง snapshots, SaveOrder, rollback และความสะอาดของโปรเจกต์เมื่อแก้ต่อระหว่าง Save
- [x] ตรวจ Manual Save, Save As, debounce Autosave, Batch per-page Autosave, error→finished, save ซ้อน, document replacement และ recovery ด้วย fixture ใหม่

เกณฑ์จบ: tests ตรวจผ่าน interface การเซฟทั้งสามเส้นทางจริง ไม่ได้พิสูจน์เพียง helper ใหม่ ไม่มีกรณี save เก่าทับใหม่หรือ failure ทำให้โปรเจกต์ถูก mark clean

## P6: รวมเฉพาะกฎแปลที่ยังซ้ำหลังถอด Webtoon

- [x] ทำแผนที่ callers ที่เหลือของ `TranslationService`, `Translator`, `PipelineEngine`, `TranslationHandler`, selected-page workflow และ regular Batch อย่าถือว่ารายการจาก review ก่อนลบยังตรงทั้งหมด
- [x] เปรียบเทียบ context, cache read/write, cancellation, Story checkpoints และ final flush ก่อนย้าย ความต่างที่เป็น requirement ให้เก็บไว้และเขียนข้อทดสอบรองรับ
- [x] ย้ายกฎร่วมเข้า translation module ที่มีอยู่ ให้ callers จัด scheduling, UI และ Undo ต่อไป ไม่รวมทุก flow เป็น universal pipeline
- [x] ย้าย callers และลบ implementation เดิมในช่วงเดียวกัน ไม่เพิ่ม compatibility forwarding ที่จะค้างถาวร
- [x] ตรวจ single-block reference context, force retranslate, whole page, selected pages, Batch, cached results, manual-edited translation, provider failure และ cancel ระหว่างบท
- [ ] ตรวจ Story final group และ source digest ด้วย deterministic test adapter แล้วตรวจเส้นทาง provider จริงที่กำหนดไว้ในการตรวจรับ บันทึก model/settings/request counts โดยไม่พิมพ์ credentials

เกณฑ์จบ: callers ที่ย้ายใช้กฎร่วมจริง การแก้ context/cache/Story ไม่ต้องแก้ implementation ซ้ำตาม flow และ completed pages/manual edits ยังอยู่เมื่อเกิด failure หรือ cancel

## P7: ตรวจรับทั้งแอปและปิดงาน

| กลุ่ม | สิ่งที่ต้องตรวจหลังรวมงาน |
|---|---|
| Startup และ inputs | เปิดแอป, New, Home/recent, images, supported documents/archives และ PSD ที่มี fixture พร้อมใช้ |
| จัดหน้า | Insert/drag-drop/reorder/delete/skip/navigation, Undo และ thumbnail/full-page cache |
| Manual | Detect, เติม missed region, OCR ที่ไม่ทับ source เก่า, OCR review, Translate, Segment, Clean และ Render |
| Text | manual text/layers, group selection/move/format/preset, ไทยล้นกรอบ, fit/expand, Search/Replace, color picker, Undo/Redo |
| Clean | Standard และ optional CTD, brush/Repair/Eraser, mask edit, Preview→Apply, cancel, stale callback และการเปลี่ยนหน้า |
| Batch และ Story | ทั้งบท/selected pages/retry/skips, context/glossary/notes/checkpoints, progress และ cancel เก็บงานที่สำเร็จแล้ว |
| Persistence | Save/Save As/Autosave/Recovery, reopen, rich text, layout target, patch และข้อมูลใหม่ที่สร้างในแผนนี้ |
| Export | ZIP ที่เปิดอ่านได้ มีหน้าครบและลำดับถูกต้อง และรูปเดี่ยวเต็มหน้าที่เปิดอยู่ เปรียบเทียบข้อความ/patch/repair กับ saved layout ตรวจไม่มี PDF/CBZ/CB7/PSD/raw/translated/cleaned auxiliary export |
| Settings/runtime | language/theme/font/shortcuts/provider IDs/keyring, model download/device/cache/OneOCR lifecycle |
| Distribution | source startup, worker entry และ packaged smoke เมื่อมีการสร้าง bundle สำหรับส่งมอบจริง |

- [x] รัน full suite หลังรวมงาน เก็บผลทั้งหมดและอธิบาย failures ที่ยังอยู่ ห้ามอ้างจำนวน baseline เก่าว่าเป็นผลใหม่
- [ ] ทดสอบ native Windows workflow ด้วยสำเนาภาพมังงะครบตั้งแต่นำเข้าถึงเปิดไฟล์ที่บันทึกและ export ไม่ใช้ test-only path แทนการใช้งานจริง
- [x] ตรวจ source/resources/tests ไม่มี executable Webtoon references หรือ flag false ถาวรที่ใช้หลบ callers ค้นคำที่เกี่ยวกับ lazy Webtoon, virtual pages และ scene conversion เพิ่มจากชื่อ `webtoon`
- [x] ตรวจ references ของ resource ที่ลบและ import graph ตรวจ installer smoke หากสร้าง installer มิฉะนั้นระบุว่าไม่ได้ตรวจ packaged build
- [x] อัปเดต README และ CONTEXT ให้ตรงกับแอปรายหน้า เปลี่ยนคำอธิบายที่มี Webtoon ใน active UI และเอกสาร แต่คงรายงานผลอดีตไว้
- [x] ทบทวน diff อิสระ แยกความซับซ้อนจำเป็นกับส่วนซ้ำที่ยังเหลือ บันทึกผลจริงพร้อมสิ่งที่ไม่ได้ตรวจ

## ผูกกลับกับรายการ architecture review เดิม

| รายการเดิม | ช่วงที่รับผิดชอบ | หลังถอด Webtoon |
|---|---|---|
| 1. test-only legacy branches | P2 | ลบส่วน Webtoon ใน P1 แล้วเก็บเส้นทางที่ยังเหลือ |
| 2. duplicate insertion load | P3a | เหลือ regular-page navigation อย่างเดียว |
| 3. JSON roundtrip/no-op hooks | P2 | ลบ Webtoon hooks ไปกับ P1 แล้วลด regular Batch |
| 4. repeated model verification | P3b | ใช้กับโมเดลจริงที่เหลือ ไม่ยกเลิก checksum |
| 5. duplicate text delta | P4 | รวม Editor และ Search รายหน้า |
| 6. save completion policy | P5 | ไม่ต้องรวบ Webtoon scene ก่อน save |
| 7. translation orchestration | P6 | เหลือ Manual/selected pages/regular Batch |
| 8. static catalog initialization | P3c | ลบเฉพาะข้อมูล Webtoon ถ้ามีก่อน แล้วรวม construction |
| 9. unused immediate/CanvasContext | P2 | ตรวจ callers ใหม่ก่อนลบ |

ขอบเขตเพิ่มเติม: Webtoon → P1 และ Export ที่เลิกใช้ → P1E การตัด auxiliary export ทำให้รายการ JSON ไปกลับใน P2 เล็กลง ต้องสำรวจสิ่งที่เหลือใหม่ก่อนแก้

## งานที่ไม่รวมและการแบ่งงาน

ยังไม่ refactor headless ProjectSession bridge เพราะเป็นโอกาสปรับภายหลัง และ storage seam มี SQLite/in-memory adapters จริง ไม่เอา archive extractors, provider adapters หรือแคชต่าง representation มารวมเพียงเพราะชื่อคล้ายกัน ไม่เพิ่มฟีเจอร์ใหม่ ไม่ลบโมเดลหรือ environment เพิ่มจากงาน cleanup ที่ทำเสร็จแล้ว

P1 มี shared mutable state หลายจุด จึงใช้ผู้แก้หลักหนึ่งรายประสาน contracts และให้ผู้ตรวจอ่านส่วนข้างเคียงอย่างอิสระ หากแบ่ง implementation ให้แบ่งเจ้าของไฟล์ชัด ห้ามหลายคนแก้ controller/canvas/state พร้อมกันโดยไม่มีข้อตกลง หลัง P1, P3 แต่ละงานแยกทำได้ แต่ไม่แก้ model downloader พร้อมกันกับผู้แก้ provider initialization โดยไม่กำหนด interface ที่ตกลงกัน

ใช้ tests และ settings แยก ไม่ให้ผู้ทดสอบหลายรายเขียน `.mxpr` หรือไฟล์ภาพเดียวกัน ให้แต่ละช่วงมี diff และหลักฐานของตัวเอง การลดจำนวนบรรทัดไม่ใช่เกณฑ์สำเร็จหากความรู้และลำดับที่ caller ต้องจำยังเท่าเดิม

แผนนี้อ้าง findings จาก source review วันที่ 24 ตุลาคม 2026 และข้อกำหนด `docs/PYTHON_RETURN.md` เจ้าของอนุญาตเริ่ม implementation หลังรวมข้อกำหนด Export แล้ว ผลตรวจล่าสุดอยู่ในรายงานที่ลิงก์ไว้ต้นเอกสาร

การตรวจทานแผนแบบ read-only แยกอีกชุดยืนยันลำดับถอด Webtoon ก่อน และเพิ่มรายการ virtual-page helpers, commands, localization, mixed tests และ detector slicer ข้างต้น ต่อมาได้ตรวจ implementation แยกอีกครั้งและแก้ cancellation ของ ZIP กับ metadata เจ้าของคำแปลใน cache ตามข้อพบ
