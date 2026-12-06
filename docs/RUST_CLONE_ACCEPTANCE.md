# รายการตรวจรับ Moxzk Rust เทียบกับ Avalonia

ต้นแบบคือ Avalonia `main` ที่ `f859188d8c8d3936975ea9ae566a15ce571e5607` รายการนี้ล็อกเกณฑ์ก่อนสร้างแอป Rust ใช้คู่กับ [แผน Rust](RUST_REBUILD_PLAN.md), [App flow](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/APP_FLOW.md), [UI baseline](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/UI_BASELINE.md), [baseline โมเดล](RUST_PROCESSING_BASELINE.md) และ [สเปก .mzk](RUST_MZK_FORMAT.md)

## สิ่งที่ใช้เทียบและวิธีตัดสิน

- [ดัชนีปุ่ม เมนู ช่องกรอก layout คีย์ และ handlers](reference/rust-clone/avalonia-controls.tsv) ระบุไฟล์กับเลขบรรทัด รวม control ที่ markup ซ่อนไว้, เมนูที่สร้างจาก C#, การเปลี่ยน enabled/visible และ focus รายการจากซอร์สเป็นจุดให้เดินตรวจ ส่วนเส้นทางที่เข้าถึงได้จริงวัดจากสถานะด้านล่าง
- **UI ≥99%** ใช้ตำแหน่ง `x, y, width, height` หน่วย DIP อ้างจากขอบ client ของหน้าต่างเดียวกันในทุก scene ที่ล็อกไว้ใน [manifest](reference/rust-clone/avalonia-layout-manifest.json) จับคู่ชื่อ semantic control กับ ID ต้นแบบ วัดเมื่อ viewport, DPI, ฟอนต์, selection และ panel state เท่ากัน เทียบแต่ละค่าภายใน **1 DIP** กับ baseline และตรวจลำดับกับ panel ที่เป็นเจ้าของ รายการที่หายหรือย้ายเกินค่าเผื่อเป็นความต่างในตัวหารเดิม รูปไอคอนในพื้นที่กดเดิมเทียบความหมาย แสง/ขนาด และชื่อช่วยการเข้าถึงแยกจากตำแหน่ง
- **Workflow ≥90%** ตัวหารคือรายการ `W01–W96` ด้านล่าง นับหนึ่งจุดผ่านเมื่อทางเข้า การกระทำ ลำดับหรือจุดตัดสินใจ และผลตรงกับแถว จุดที่ปรับให้ดีขึ้นมีหลักฐานก่อน–หลังและนับเป็นความต่าง ข้อที่ยังไม่มีหลักฐานนับว่ายังไม่ผ่าน ต้องผ่านอย่างน้อย **87 จาก 96** และปิดกรณีการใช้งานทุกแถวให้ทำจนจบได้
- **ข้อบังคับด้านข้อมูล** แถวที่มี **◆** ต้องผ่านทุกแถว ได้แก่ การรักษาข้อมูล, ขอบเขตและสิทธิ์ส่งข้อมูล, การกันผลเก่ากลับมาทับงาน, Safe Save/Recovery และความถูกต้องของ output ผลรวม UI/flow ไม่ชดเชยข้อผิดพลาดกลุ่มนี้
- เทียบหน้าต่าง 1440×900 และ 1100×650 เป็นขนาดหลัก และ 1000×560 สำหรับเงื่อนไขที่แถบเครื่องมือขึ้นสองบรรทัด บันทึก client size ที่จับได้จริง พร้อม PNG, bounds, enabled state, DPI, backend และ source SHA อ่านหลักฐาน Win32, headless และ test แบบ replay เป็นคนละชนิด
- เมื่อรายการใน TSV ไม่ปรากฏใน runtime scene ให้ตรวจ ancestor/handler และจัดเป็นพบใน scene อื่น, คำสั่งไดนามิก, ชิ้นส่วน template, หรือเส้นทางที่ไม่มีทางเข้าใน UI ปัจจุบัน ระบุเหตุผลจากซอร์สหรือการเดินจริงก่อนตัดออกจาก clone การที่ control มีชื่อใน XAML อย่างเดียวไม่ยืนยันว่าผู้ใช้กดถึง

## ผังหน้าต่าง เมนู และจุดรับโฟกัส

| พื้นที่ | สิ่งที่เทียบจากหน้าต่างและการนำทาง |
| --- | --- |
| หน้าต่างหลัก | แถบชื่อและหน้าต่างย่อ/ขยาย/ปิด, Undo/Redo และ dropdown ประวัติ, Settings, รางไฟล์ซ้าย, Pages แบบ dock/preview, grip ปรับขนาด, Canvas กลาง, Inspector ขวาหรือ shortcut rail เมื่อพับ, toolbar ขั้นตอนเหนือ Canvas, สถานะด้านล่างและ toast ใต้ชื่อ |
| เมนูไฟล์และ Help | New/Open, Recovery, Import/Insert, Save/Save As, flyout Export, flyout วิธีใช้และคีย์ลัด, dialog เลือกไฟล์, การเตือนเปลี่ยนงานที่ยังไม่ Save, error import |
| Workflow | scope picker, เมนูทำทีละขั้น, slot ปุ่มหลัก, options menu, แถบ prerequisite/progress, review ใน Canvas/Inspector และหน้าต่าง workflow ที่สลับขั้น/เลือกหน้า/ขั้นสูง พร้อมรายการรายงาน |
| Canvas | Select/Hand/Add Text/Region, zoom bar ที่ซ่อนตามกิจกรรม, menu ตามกรอบที่เลือก, ชุด typography ลอยตามขอบกรอบ, วาดกรอบ/ลาก/resize/marquee, เครื่องมือ Paint และเปรียบเทียบภาพ |
| Inspector | Properties/Layers/Search, source/translation editors, ฟอนต์/size/alignment/B-I-U, popover สี/ขอบ/ระยะบรรทัด/geometry, More tools, Fit, ประวัติรอบ และ review controls ตาม stage |
| Settings | Google AI, workflow, รูปสำหรับ Google, โมเดลท้องถิ่น, GPU, ความพร้อมและการกู้คืน, footer Save/Cancel คงตำแหน่ง รวม popover ขั้นสูง/ปุ่มช่วยเหลือและแจ้งผล |
| Review/Recovery | selected Detect/Read/Clean, batch สี่ชนิด, modal/report/queue, ready-only export, preview/context และ recovery list/startup แยกจากไฟล์ที่บันทึกไว้ |

[MainWindow](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.axaml) · [SettingsWindow](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Views/SettingsWindow.axaml) · [WorkflowWindow](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Views/WorkflowWindow.axaml) · [ColorPickerPanel](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/ColorPickerPanel.axaml) · [ToastHost](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/ToastHost.cs)

### คีย์ลัดและลำดับการรับอินพุต

| เจ้าของโฟกัส | สิ่งที่ต้องตรวจ |
| --- | --- |
| หน้าต่างหลัก | Ctrl+N, Ctrl+O, Ctrl+Shift+O, Ctrl+S, Ctrl+Shift+S, Ctrl+0, Ctrl+,, F1, Ctrl+F, F3/Shift+F3, Ctrl+Z, Ctrl+Shift+Z, Ctrl+Y และ Escape ตามกติกา modal/popover |
| การสลับพื้นที่ | F6 วน Pages → Workflow → Canvas → Inspector ส่วน Shift+F6 ย้อนกลับ ตรวจว่าข้ามจุดที่ปิดและคืนโฟกัสเมื่อปิด dialog |
| Canvas | V Select, T Add Text, R Source, Space pan แบบกดค้าง, scroll/pan/zoom, Ctrl+A scoped, ลูกศร 1 px กับ Shift+ลูกศร 10 px, Enter/ดับเบิลคลิกกรอบเปิดช่องที่ตรงใน Inspector, Delete และ Escape ตามโหมด |
| Paint และ Mask | B แปรง, E ยางลบ, I ดูดสี, Alt ดูดสีชั่วคราว, Enter/Escape ใน eyedropper, ยกเลิก stroke เมื่อหลุด capture ส่วน Clean mask ใช้ลูกศร/Shift, Space และ Delete ในพื้นที่ของตัวเอง |
| Pages และ Layers | Pages ใช้ Alt+↑/↓ เพื่อย้ายหน้า, Delete นำหน้าออก Layers ใช้ Ctrl/Shift สำหรับ selection, Ctrl+A เฉพาะ lettering, Alt+↑/↓ และ Alt+Shift+↑/↓ เพื่อจัดชั้น, Delete ตามขอบเขตที่เลือก |
| Text, font, slider และ history | Ctrl+A/Undo/Delete ทำงานกับช่องกรอกที่มีโฟกัสก่อนเอกสาร Font suggestions ใช้ลูกศร/Enter ช่องตัวเลขใช้ stepper และ wheel เมื่อโฟกัส Edit history ใช้ ↑/↓/Enter/Escape ส่วน toast/history ต้องคืนโฟกัสเมื่อ Escape |
| Detect preview และ dialog | Ctrl+0 คืนมุมมอง, +/− zoom, ลูกศร pan และ Esc ปิดเฉพาะ dialog ที่เป็นเจ้าของ ห้ามหลุดมาสั่ง Canvas หรือเอกสารที่อยู่ด้านหลัง |

[คีย์หน้าต่าง](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.axaml.cs#L588-L655) · [คีย์ Canvas](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.cs#L609-L672) · [Paint](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.Paint.cs) · [Pages](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.Pages.cs) · [Layers](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.Lettering.cs) · [Detection preview](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/DetectionPreview.cs)

## จุดตรวจ workflow 96 รายการ

### เริ่มงาน ไฟล์ และหน้าต่าง

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W01 | เปิดครั้งแรกแบบไม่มีหน้า | Canvas มีทางนำเข้าภาพ, Start และตัวเลือกที่ใช้กับหน้าไม่แสดง, ไม่มีข้อความสถานะไฟล์ว่างที่รบกวน |
| W02 | Import จากปุ่มและ Ctrl+O | เพิ่มภาพ เลือกหน้าแรกที่เพิ่ม แสดง thumbnail และคงตำแหน่ง toolbar/Canvas |
| W03 | Drop ไฟล์ภาพหลายไฟล์ | natural order ถูกต้อง คงชื่อซ้ำ แสดงตำแหน่งแทรก และเก็บภาพที่นำเข้าได้เมื่อมีไฟล์เสียปน |
| W04 | สลับหน้าด้วย Pages, wheel/scroll, เปิด preview ของ Pages ที่พับไว้ | selection/thumbnail ถูกหน้า คืนแถบชั่วคราวเมื่อออกจากพื้นที่ และคืนมุมมองตามกติกา |
| W05 | Insert ก่อนหน้าที่เลือก จากนั้นย้ายหน้าด้วยปุ่มและ Alt+ลูกศร | ลำดับเปลี่ยน ID เดิม ขอบบน/ล่างปิดคำสั่งที่ทำไม่ได้ Undo ได้ |
| W06 ◆ | Delete หน้า ขณะมี selection หรือผลประมวลผลค้าง | ถอนหน้าออกจากโปรเจกต์ ไม่ลบไฟล์ภาพต้นฉบับ Undo คืนหน้าเดียว ผลเก่ายังหมดสิทธิ์หลัง Undo |
| W07 ◆ | New/Open/Close ขณะ dirty แล้วเลือกบันทึก ไม่บันทึก หรือแก้ต่อ | กล่องถามแสดงที่ถูกทาง ยกเลิกหรือ Save ล้มเหลวคงงานเดิม และเปิดเอกสารใหม่เมื่อเงื่อนไขครบ |
| W08 ◆ | Save และ Save As แล้วกลับมาเปิด `.mzk` | ชื่อและ dirty status ถูกต้อง ลำดับ, source, lettering, patches, Paint, Story และ recipe อยู่ครบ |
| W09 ◆ | เปิดไฟล์เสีย, ไม่รองรับ, ถูกล็อก หรือยกเลิก picker | แสดงปัญหาหรือคงเงียบในกรณียกเลิกตามบริบท เอกสารที่เปิดอยู่ไม่ถูกแทน |
| W10 ◆ | แก้ต่อระหว่าง Save, Stop/Close หรือ Save As ถูกล็อก | snapshot ที่ commit เท่านั้นถูกทำเครื่องหมาย saved งานใหม่ยัง dirty ไฟล์ปลายทางเดิมอยู่ครบ |
| W11 | ย่อ/ขยาย, dock/undock panels, F6/Shift+F6 และ Help | ตำแหน่งสัมพันธ์ของ Pages, Workflow, Canvas, Inspector ตรงรูปอ้างอิงและแถบคำสั่งไม่ชนที่ขนาดแคบ |
| W12 | บันทึก/เกิด error/cancel แล้วเปิด toast details/history | สีและชื่อบอกสถานะตรงจริง Toast ไม่ดัน layout รายละเอียดเลื่อนได้และคืนโฟกัส |

[PageManagementChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/PageManagementChecks.cs) · [ProjectChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/ProjectChecks.cs) · [ToastChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/ToastChecks.cs)

### Canvas, Inspector และการแก้เอกสาร

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W13 | Fit page, wheel zoom, Hand, กด/ปล่อย Space, เปลี่ยนขนาดหน้าต่าง | จุดยึด zoom/pan และ fit scale ถูกต้อง การปรับขนาดคง manual zoom |
| W14 | T แล้วคลิกสร้างกล่อง, Enter หรือดับเบิลคลิกข้อความ | กล่องอยู่ในพิกัดภาพและ Inspector โฟกัสช่องคำแปลพร้อมเลือกข้อความ |
| W15 | R วาดกรอบทั้งสองทิศ ย้าย/resize และ Enter/ดับเบิลคลิก | กรอบอยู่บนภาพ ขอบเขตถูก clamp โฟกัสช่องต้นฉบับ และ undo การแก้เป็นขั้นที่ถูกต้อง |
| W16 ◆ | แก้ source ที่ผูก lettering จาก Canvas/Inspector/Layers | อ่านข้อมูล accepted source เดียวกัน และการย้ายกรอบตัวใดไม่ลากอีกกรอบตาม |
| W17 | ใช้ V, Ctrl+คลิก, marquee และ Ctrl+A ใน Canvas/Layers | scope เลือกตรงชนิด object และหน้า ปุ่ม group แสดงเฉพาะตอนรองรับ |
| W18 | Move/resize เดี่ยว ลาก group และ nudge ด้วยลูกศร | พิกัดและขอบจำกัดคงไว้ group รักษาระยะสัมพันธ์ release เป็น Undo ครั้งเดียว |
| W19 | Escape, สลับเครื่องมือ, สลับหน้า หรือเสีย pointer capture ขณะ gesture | ยกเลิก preview และคงข้อมูลที่ commit แล้ว |
| W20 ◆ | ลบ source region, lettering เดี่ยว หรือหลายรายการ | ลิงก์/source และ patches ที่ต้องเก็บยังอยู่ selection และลำดับคืนด้วย Undo |
| W21 | จัดชั้น front/back/up/down และ Alt shortcuts | รักษาลำดับสัมพัทธ์ของกลุ่ม เมื่อชนขอบปิดคำสั่งหรือทำเฉพาะส่วนที่ขยับได้ |
| W22 | เลือกฟอนต์จาก search, spinner/slider และใช้เมาส์หมุน | ใช้ผลค้นหาที่ตรง ค่าที่ปิดแล้วคืนค่าได้และคีย์แยกจาก Canvas |
| W23 | เปลี่ยน size, fill, outline, spacing, alignment, B/I/U | preview บน Canvas ตรงกับค่าที่เลือก ปิด popover/Undo ตรงกติกาเดิม |
| W24 | ใช้ floating toolbar เมื่อกรอบอยู่บน/ล่างหรือชิดขอบ | ย้ายไปด้านที่มีที่ว่าง เลี่ยงหลุดจอ และแก้ selection เดียวกับ Inspector |
| W25 | ใช้ typography กับกลุ่มหรือคัดรูปแบบในขอบเขตที่รองรับ | แก้เฉพาะฟิลด์ที่สั่ง ค่า mixed/indeterminate ตรงจริง รักษาข้อความและ geometry |
| W26 ◆ | Fit เดี่ยว, Fit กลุ่ม, Fit ที่ทำไม่ได้ และสั่งหยุดขณะ Fit | ใช้ผลแต่ละกรอบตามกฎเดิม กรอบที่จัดไม่ได้ยังเตือนล้น งานจาก selection เก่าไม่ทับงานใหม่ |
| W27 ◆ | ทดสอบคำไทยกว้างเกินกรอบ, มั้ง, vowel marks, emoji และ newline | ข้อความต้นฉบับคงเดิม Canvas/Fit/PNG/ZIP ใช้กติกา wrap/overflow ชุดเดียวกัน |
| W28 | พิมพ์หรือวางใน Inspector แล้ว Ctrl+Z/Delete/Space และสลับหน้า | ช่องกรอกคุม shortcut ตอนมี focus การแก้ commit ถูกหน้า กลุ่ม Undo ตรงกติกา |
| W29 ◆ | Undo/Redo จากปุ่ม คีย์ และข้ามไปในประวัติ | constraint หน้า/selection คืนถูกต้อง สร้าง edit ใหม่หลังย้อนแล้วตัด Redo branch |
| W30 | ค้นหาไทย/อังกฤษใน Source กับ Lettering, F3/Shift+F3, สลับผล | เลื่อนและเผยกรอบที่ถูกหน้า นับ accepted linked source ครั้งเดียว ชื่อ field/scope ชัด |
| W31 ◆ | Replace one/all, ยกเลิก หรือแก้เป้าหมายระหว่างค้น | แก้เฉพาะฟิลด์และ match ที่เลือก undo เป็นขั้นเดียว ผล stale ใช้ไม่ได้ |
| W32 | ใช้ Brush/Eraser ข้าม tile และที่ขอบภาพ | แสดง draft ต่อเนื่อง commit หนึ่ง stroke ต่อ Undo เห็นผลหลังเปิดไฟล์และส่งออก |
| W33 | Compare Paint, เลือกสี fill/outline/brush, ใช้ eyedropper | sample จากชั้นภาพก่อน lettering คืน focus ถึงช่องเดิม สีที่เลือกผูกกับคำสั่งถูกประเภท |
| W34 | สี HEX ผิด/ยกเลิก eyedropper/เปลี่ยนหน้าขณะลากสี | ป้องกันค่าผิดและไม่เผย draft ไปที่ selection อื่น |

[Canvas และโหมด](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Controls/PageCanvas.cs) · [ThaiLayoutChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/ThaiLayoutChecks.cs) · [ColorPickerChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/ColorPickerChecks.cs) · [SearchChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/SearchChecks.cs) · [EditHistoryChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/EditHistoryChecks.cs)

### Detect และ Read

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W35 | Detect ครั้งแรกเมื่อยังไม่มีโมเดล → ดาวน์โหลดหรือติดตั้งจากไฟล์ | มีทางแก้ตรงคำสั่ง ตรวจรุ่น/hash ก่อนใช้งาน และไม่แตะภาพต้นฉบับ |
| W36 | Detect หน้านี้ → เลือกทั้งหมด/ยกเลิกทั้งหมด/แก้ inclusion และลำดับ | แสดง candidate บน Canvas/preview ไม่เพิ่มกรอบซ้ำและเพิ่มเฉพาะที่ผู้ใช้ยอมรับ |
| W37 | Detect ที่ไม่มีผล, รูปผิดหรือยาวเกิน แล้วแก้เอง | แสดงข้อความงดผลเฉพาะกรณี คำสั่งสร้างกรอบด้วยมือยังใช้ได้ |
| W38 ◆ | batch Detect เลือกหลายหน้า เปลี่ยนหน้า Stop, reopen review, Retry | scope และ order คงอยู่ รับผลได้รายหน้า Retry เฉพาะงานค้าง/ล้มเหลวตามกฎ |
| W39 ◆ | Guided Detect แบบ Automatic เทียบกับ Review และทำเฉพาะขั้น Detect | Automatic ใช้ผลตามกฎ Review หยุดตรวจและแก้ได้ ขั้นเดียวคง recipe เดิมและ Undo ถูกหน้า |
| W40 | เรียก OCR รายกรอบจากปุ่มข้าง source/More tools/Canvas context | เปิดตัวอย่าง original crop, แก้ผลอ่านได้แม้ข้อความว่างและยกเลิกได้ |
| W41 ◆ | OCR จากกรอบที่เคย Clean, มี Paint หรือ lettering ทับ | input ยังเป็นภาพต้นฉบับ การรับผลเขียน accepted source ของกรอบเดิม |
| W42 | Local Auto และทางเลือก Japanese/Chinese/English/OneOCR/Google | คง UI และการเลือกตัวอ่าน รูปแบบรองรับ/ไม่รองรับแสดงข้อผิดพลาดกับทางแก้ที่ตรง |
| W43 ◆ | OCR batch เลือกหลายหน้า Edit draft, Accept one/all, Stop และ Retry | draft คงเมื่อเปลี่ยนแถว ไม่ทับ source ที่รับแล้ว และ stale target ไม่ถูกนำกลับมา Apply |
| W44 | อ่านไม่ออก/ผลว่าง/ข้อผิดพลาดตัวอ่าน | selected ยังพิมพ์แก้ได้ Auto ใช้ behavior ของ source ปัจจุบันและไม่สร้าง accepted text จากผลว่าง |
| W45 ◆ | จาก Local review เปลี่ยนเป็น Google สำหรับงานที่ยังขาด | ตรวจ prerequisites ก่อน เก็บ draft ที่ผู้ใช้แก้แล้ว ส่งเฉพาะกรอบที่เหลือใน scope ที่ยืนยัน |
| W46 ◆ | ลบ/ย้ายกรอบ, แก้ source, เปิดเอกสารใหม่ หรือ Undo ขณะ OCR รัน | ผลเก่าถูกปฏิเสธตาม input ที่เปลี่ยน การสลับหน้าหรือสไตล์อย่างเดียวไม่ redirect ผล |

[DetectionBatchChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/DetectionBatchChecks.cs) · [OcrBatchChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/OcrBatchChecks.cs) · [ReadingRegressionChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/ReadingRegressionChecks.cs)

### Google, Story และการแปล

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W47 ◆ | Start ก่อนตั้ง Google, เปิด Settings, Save/Cancel แล้วกลับมา | scope เดิมอยู่ ไม่มี request หรือรอบงานใหม่จนกด Start เอง |
| W48 ◆ | ตั้ง/เปลี่ยน/ลบโปรไฟล์, โหลด model list, ทดสอบ text/image | คีย์ถูก mask และแยกโปรไฟล์ ลบต้องยืนยัน ยกเลิกเก็บค่าเดิม คีย์ไม่อยู่ในโปรเจกต์หรือ log |
| W49 | เปลี่ยน model/ภาษาปลายทาง/thinking และ Advanced ของรูป | choices ที่แสดงตรง family ค่าที่บันทึกกลับมาเหมือนเดิม ค่ารายรอบถูก capture |
| W50 ◆ | แปลกรอบที่เลือกครั้งแรกและครั้งถัดไป | สร้าง linked lettering ครั้งแรก ครั้งถัดไปรักษา ID, geometry, style และ layer order |
| W51 ◆ | แปลหน้าหรือคิวปกติที่มีคำแปลเดิมอยู่บางกรอบ | เขียนเฉพาะ writable IDs ข้อความเดิมเป็น reference และไม่ถูกทับ |
| W52 ◆ | Retranslate แบบระบุหน้าแล้วรับ/ยกเลิก scope | บอกว่าจะทับคำแปลเก่า ส่งและเขียนเฉพาะหน้าที่อนุญาต คงสไตล์ หน้าเดิมที่ไม่ได้เลือก และ Undo ต่อหน้า |
| W53 ◆ | สลับ text-only, full-page translation, Google OCR crops/overview | แต่ละ request ส่งเท่าที่อนุญาตและใช้ original pixels ตรง ID; ค่าเก่าที่เป็น crop อย่างเดียวไม่เปิดการส่งเต็มหน้า |
| W54 ◆ | หน้าใหญ่ที่ต้องแบ่ง request, invalid/missing/duplicate IDs, network timeout/Stop | รอผลครบหน้าก่อน commit เก็บหน้าที่รับแล้ว Retry เฉพาะที่ยังไม่สำเร็จและไม่เขียนบาง chunk |
| W55 | แก้ Story notes/glossary, ปิด/เปิด accumulation | owner context แยกจาก automatic memory, เปิดใหม่และ Undo ได้, ปิดแล้วคงข้อมูลที่มี |
| W56 ◆ | ตรวจเรื่องต่อเนื่องหลัง source/order/owner context เปลี่ยน | ใช้เฉพาะ memory ที่เข้ากัน เก็บลำดับหน้าเดิมของคำขอและไม่ทับ manual edits |
| W57 ◆ | Selected translation, คิวแปลและ Retry เมื่อสลับหน้า/โปรไฟล์ระหว่างรัน | คำขอคง profile และ page/frame IDs เดิม ผลเก่าของ output/source ที่เปลี่ยนถูกปฏิเสธ |

[TranslationChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/TranslationChecks.cs) · [BatchChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/BatchChecks.cs) · [StoryChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/StoryChecks.cs) · [StoryCarryoverChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/StoryCarryoverChecks.cs)

### Clean, โมเดล และ GPU

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W58 | เปิด Clean ของกรอบเดี่ยว วาด/ลบ/ล้าง mask แล้ว Compare | แปรงและคีย์ทำในพื้นที่ crop; preview, before/after และปุ่มใช้ผลสัมพันธ์กับ mask ปัจจุบัน |
| W59 ◆ | Suggest mask ที่มีรอยวาดเดิม สั่งซ้ำ แก้ mask หลังได้ preview | คงรอยเดิมตามกฎ จำกัด mask ในกรอบและ invalidates preview เดิมเมื่อ input เปลี่ยน |
| W60 ◆ | ใช้ Clean/Undo/Redo แล้ว export หรือลบ region ที่เคย Clean | patch อยู่ในชั้นเดิมและโปร่งใสนอก mask ภาพต้นฉบับกับ source/lettering มีเจ้าของแยก |
| W61 ◆ | Clean batch เลือกหลายกรอบ เลือก/ปรับมาสก์ ตรวจ previews และรับผล | แสดงสถานะต่อกรอบ เก็บ draft เมื่อเปลี่ยนหน้า จำกัด scope และ Undo ตาม page application |
| W62 ◆ | Clean Stop/Retry, missing/corrupt model, เปลี่ยน region/mask หลัง capture | รักษา patch ที่ยอมรับแล้ว งานที่ยกเลิกหรือ stale ไม่ apply และ Retry ตามขอบเขตเดิม |
| W63 ◆ | ทดสอบ flat fill, adaptive crop, full crop และ detached text | รักษากติกา mask/crop/padding และ source alpha ตาม baseline เทียบ decoded pixels และรอยขอบ |
| W64 ◆ | มาสก์ Clean เกยกัน โดยเฉพาะบอลลูนกับเอฟเฟกต์นอกบอลลูน | ผลซ้อนกันตามกฎของ Avalonia ทั้ง Canvas และ Export และรอบที่ resume ใช้ draft เฉพาะเมื่อ input ยังตรง |
| W65 | เปิด Settings โมเดลแล้ว install/verify/ยกเลิก/ลองรุ่นผิด | แยก Detect, LaMa และ Local Auto แสดงขนาด/สถานะที่เกี่ยวข้องและรักษา model เดิมที่ยังใช้ได้ |
| W66 | GPU ไม่รองรับหรือยังไม่เตรียม runtime → ดูสถานะ/ติดตั้ง/ทดสอบ/Save/Cancel | ระบุ prerequisites, ค่า GPU เป็นค่าเฉพาะเครื่อง และเริ่ม CPU-first ตามค่าเริ่มต้น |
| W67 ◆ | CUDA ที่รองรับ, VRAM ต่ำ, worker เสีย, recover, Stop | ยืนยัน provider จริง, crop ที่ใหญ่เกินใช้ CPU ที่ขนาดเดิม, crop เล็กลอง GPU ได้ตามเดิม และ Stop ไม่เริ่ม CPU ต่อ |
| W68 | ทำงานซ้ำกับโมเดลเดิม สลับงาน mask กับ Clean | session/caches ถูกใช้ตาม baseline ตรวจ cold/warm แยกและไม่ทำให้ UI รอ |

[CleanMaskChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/CleanMaskChecks.cs) · [CleanBatchChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/CleanBatchChecks.cs) · [AutomaticFinishChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/AutomaticFinishChecks.cs) · [GpuChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/GpuChecks.cs)

### Guided workflow, งานค้าง และการส่งออก

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W69 | เลือก scope ทั้งเรื่อง/หน้านี้/บางหน้า เปิดและยกเลิก picker | ปุ่มหลักและเมนูทำทีละขั้นแสดง scope เดียวกัน Cancel คงขอบเขตเดิม |
| W70 | เลือก Skip/Review/Automatic แต่ละขั้น รวมเลือก Skip ทั้งหมด | ขั้นที่เปิดอยู่ตรงกับค่าที่เห็น เมื่อ Skip ทั้งหมดปุ่มใช้ค่าต้องปิดตามต้นแบบ |
| W71 | เปิด Advanced สลับ ByStage/ByPage และสลับกลับ | ค่าและหน้าที่เลือกยังอยู่ ขนาดหน้าต่างกับ footer คงที่ |
| W72 | Remember recipe, เปลี่ยนค่ารายเครื่อง และเปิดโปรเจกต์ใหม่ | recipe ในเอกสารมีลำดับก่อนค่าชั่วคราว/เครื่อง ค่าแต่ละชนิดกลับมาตามที่บันทึกไว้ |
| W73 ◆ | Start งานด้วย scope/recipe ที่เลือก แล้วเปลี่ยนหน้า/แก้ระหว่างรัน | jobs ผูกกับ original input/page; selection ที่เปลี่ยนไม่ย้ายผลหรือขยายขอบเขต |
| W74 | งานรอ/กำลังรัน/ตรวจ/ทำต่อ | activity/progress และปุ่มหลักแสดงสิ่งที่ทำได้จริง สถานะหน้าไม่สับสนกับความพร้อมส่งออก |
| W75 | Guided review Detect/Read/Translate/Clean/Fit ตาม policy | เปิด stage ที่ถูกใน Canvas/Inspector หรือหน้าต่างตรวจตามต้นแบบ หน้าที่ต้องตรวจถูก reveal |
| W76 ◆ | Accept/Skip รายกรอบหรือรายหน้า, ยอมรับแล้ว Undo | Apply เฉพาะ scope ที่เห็น การ Undo เอกสารไม่ requeue งานที่รับแล้วเอง |
| W77 ◆ | Stop, ทำต่อ, Retry, จบรอบ และเริ่มรอบใหม่ | รักษาผลรับแล้วและตัวเลือกเดิมตามสถานะ Retry/Continue แยกกัน งานเก่าที่หมดสิทธิ์ไม่ reapply |
| W78 ◆ | Save/Open หลังมีงานค้างหรือ draft cache หาย/เสีย | เปิดเนื้อหาที่รับแล้วได้ กู้ draft เฉพาะ cache ที่เข้ากัน งานใหม่ไม่เริ่ม cloud เพียงเพราะเปิดไฟล์ |
| W79 | จบรอบแล้วดูรายการตรวจท้ายงาน พร้อมปัญหาบางกรอบ | ปุ่มหลักไปยังจุดที่ต้องตรวจ Change/Reviewed/Next ไปกรอบที่ถูกและสั่งต่อได้ |
| W80 | ทำทีละขั้นจาก toolbar ทั้งห้าคำสั่ง | ใช้ขอบเขตเดียวกับ Start, ทำเฉพาะขั้นที่เลือก และไม่บันทึก override ไปทับ recipe |
| W81 | เปิดคิวล่าสุดหรือรายงานหลังทำงานเสร็จ/หยุด/ล้มเหลว | ป้ายชนิดรายงานตรงคิวล่าสุด กลับไปดูผลหรือ Retry ได้เฉพาะเมื่อมีงานรองรับ |
| W82 ◆ | Export PNG หน้านี้และ ZIP ทุกหน้า | รักษาขนาดภาพ พิกัด ลำดับ ชื่อปลอดภัยและลำดับไฟล์ ภาพไม่มี selection/guide และไม่เปลี่ยน dirty |
| W83 ◆ | Export ZIP เฉพาะหน้าพร้อมเมื่อจบบางส่วน | เลือกตาม readiness จริง คงเลขหน้าจากลำดับโปรเจกต์และแยกงานค้างจากงานที่พร้อม |
| W84 ◆ | Export หน้าที่มีข้อความล้น, ยกเลิก picker หรืองาน export ถูกขัดจังหวะ | ตรวจล้นเฉพาะ scope ที่ส่งออก ก่อนเขียน เปิดเผยเหตุผลและไม่เผยแพร่ ZIP บางส่วน |
| W85 ◆ | Export เปรียบเทียบ artwork, Clean, Paint, lettering และ marks | ลำดับชั้น ผล Fit และ clipping ตรงที่เห็น คงภาพต้นฉบับในไฟล์โปรเจกต์ |

[GuidedWorkspaceChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/GuidedWorkspaceChecks.cs) · [WorkflowChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/WorkflowChecks.cs) · [AutomationChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/AutomationChecks.cs) · [AutomaticFinishChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/AutomaticFinishChecks.cs)

### Recovery, การรับรอง Windows และงานจริง

| ID | ทำอะไร | ผลที่ต้องเห็น |
| --- | --- | --- |
| W86 ◆ | รอบ checkpoint ทำงานระหว่างพิมพ์ หรือรวมกับ Save ที่ผู้ใช้กด | checkpoint แยกจาก Save, dirty และ Undo ของงานปัจจุบันยังถูกต้อง |
| W87 ◆ | ปิด process ขณะมี checkpoint หรือ Save | เปิด Recovery เห็นเฉพาะสำเนาที่ไม่ถูก lease แอปเริ่มด้วยข้อมูลที่ commit สมบูรณ์ |
| W88 ◆ | Recover, Later/Escape, Delete copy, สำเนาเสีย หรือยกเลิก restore | กู้เป็นเอกสาร unsaved ใช้ Save As ระบุปลายทางได้ ลบได้เฉพาะสำเนาที่เลือกและคงต้นฉบับ |
| W89 | เปิด Windows package บนเครื่องสะอาด และใช้ app association/dialog | เปิดแอปและไฟล์ `.mzk` ด้วยทางเข้าที่ตกลงไว้ รองรับ CPU-only และคำสั่งหา model |
| W90 | ทุกปุ่มสำคัญใช้ keyboard-only, Narrator, focus visible, resize และ mixed DPI | อ่านด้วยชื่อ/สถานะที่เหมาะสม เข้าถึงคำสั่งหลักครบ ภาพกับพื้นที่กดสัมพันธ์กัน |
| W91 | พิมพ์ไทยจริงบน Windows, วาง/เลือก/ลบ/Undo, สลับภาษาและเปลี่ยน focus | ตำแหน่ง caret และ grapheme ถูกต้อง payload ที่ commit ตรงข้อความใน Canvas และ PNG |
| W92 ◆ | อัปเดต/ติดตั้งใหม่/ย้อนรุ่น/ถอนการติดตั้งแล้วเปิดงานที่บันทึก | ไฟล์โปรเจกต์และ output ของผู้ใช้ยังอยู่ การเปิด schema ไม่รองรับถูกปฏิเสธอย่างปลอดภัย |
| W93 | ใช้บท 31 หน้า เริ่มที่ import, ทำให้เสร็จด้วย workflow บน CPU | ใช้งานได้ตั้งแต่เริ่มถึง Save/Reopen และส่งออก มีรายงานเวลาต่อ stage และรายการต้องแก้ |
| W94 | ใช้บทเทียบกับ Google จริงในโปรไฟล์ที่ได้รับอนุญาต | scope/model/ภาพที่ส่งตรงกับที่เลือกและคนอ่านตรวจคุณภาพแปล ส่วน CI ใช้ replay |
| W95 | ใช้ NVIDIA จริงกับ clean crops หลายขนาดและ fallback | วัด RAM/VRAM และเวลา cold/warm ในเงื่อนไขเดียวกับ Avalonia และยังทำงานต่อได้เมื่อ GPU ใช้ไม่ได้ |
| W96 | เจ้าของลองทั้งเริ่มจากภาพดิบและเปิด `.mzk` กลับมาแก้ต่อ | ส่งงานได้จริง ไอคอนที่เปลี่ยนสื่อความหมายดี และทุกจุดที่ต่างจากเดิมมีผลก่อน/หลัง |

[RecoveryChecks](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/Moxzk.Smoke/RecoveryChecks.cs) · [สเปก .mzk](RUST_MZK_FORMAT.md) · [Windows package](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/windows-package.md) · [ชุดภาพ 31 หน้า](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/fixtures/Image%20English/README.md)

## วิธีรันและหลักฐานที่ต้องเก็บ

1. ใช้ `python scripts/check-rust-clone-inventory.py --check` จาก root Avalonia เพื่อตรวจว่ารายการยังตรงกับซอร์ส เมื่อมีการเปลี่ยนต้นแบบให้ regenerate แล้วตรวจรายการใหม่ก่อนอัปเดต score
2. ใช้ `Moxzk.Smoke --clone-layout <output>` สำหรับ workspace/settings/workflow ที่กำหนด และ `--clone-native-layout <output>` บน Windows desktop เพื่อจับ geometry ของหน้าต่าง Win32 ที่แยกจาก settings และ recovery จริง `--guided-workspace`, `--automation` และ `--automatic-finish` เก็บ geometry กับ screenshots สำหรับ review, progress และ finish states
3. ชื่อโฟลเดอร์และคู่ run สำหรับ freeze อยู่ใน [สคริปต์ตรวจ layout](<D:/Project/Moxzk Avalonia/scripts/check-rust-clone-layout.py>) ใช้ `python scripts/check-rust-clone-layout.py --freeze` หลังเก็บคู่ครบ และใช้ `--compare <candidate-root>` เมื่อ Rust ส่ง geometry JSON ของ scene เดียวกัน เครื่องมือเทียบตำแหน่งจุดที่ประกาศในแอป ส่วนองค์ประกอบภายใน template ของ Avalonia และตำแหน่งแถบ animation ระหว่างเฟรมไม่เป็นจุดวัด ใช้ geometry ของ progress rail และพฤติกรรมใน W74 ตรวจแทน
4. ใช้ `--workflow <results.json>` ตรวจรายงานที่มี key `W01–W96` แต่ละค่าระบุ `status` เป็น `same`, `improved`, `failed` หรือ `pending` พร้อม `evidence` เมื่อผ่าน และระบุ `before`, `after`, `benefit` สำหรับผลที่ปรับปรุง เก็บหลักฐาน Google, hardware, ขนาด window/DPI, ฟอนต์, keyboard layout และตัวอ่านกับผลจริงแต่ละรอบ

### ผลของต้นแบบในรอบที่ล็อก

- มี **38 scene และ 2,886 จุดวัด** ที่ผ่านการจับซ้ำสองครั้งภายใน 1 DIP แบ่งเป็น **18 scene บน Win32 ที่ได้ HWND จริง** และ **20 scene แบบ headless บน Windows** สำหรับสถานะ guided/review/report ตัวหารใช้ตำแหน่ง control ที่ประกาศในแอป การ self-check จากต้นแบบกลับเข้าตัวเทียบได้ 2,886/2,886
- ใช้คู่ที่รันคำสั่ง focused เดียวกันเป็นหลักฐานตัวเลขของ review และ final notes พบว่าการจับจาก full smoke แทน focused run ทำให้ความกว้างป้ายภาษาไทยบางจุดต่างกันทั้งที่ DPI และ client size เท่ากัน จึงเก็บภาพ full smoke เพื่อยืนยัน flow แยกจากคู่ geometry
- Build Release ผ่านโดยไม่มี warning/error และ full smoke ได้ **54 บรรทัด PASS / 0 SKIP** ด้วย fixture ที่ Detect เจอ 4 กรอบและ LaMa ที่ติดตั้งไว้ รัน guided, automation และ final notes แบบ focused ซ้ำผ่าน ใช้ Google responses จำลอง [Build log](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/build.log>) · [Full smoke log](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/full-smoke.log>)
- ภาพตัวอย่างด้านล่างเป็น client render จากหน้าต่าง Win32 ที่ DPI 96 และภาพ headless ของ workflow บน Windows ส่วนการพิมพ์ไทยด้วยแป้นจริง, Narrator, Windows DPI แบบผสม, GPU และ Google ทั้งบทมีจุดตรวจ W90–W95 แยกจากผลรอบนี้

[Windows workspace](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/win32/lettering-selected.png>) · [Settings GPU](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/win32/settings-gpu.png>) · [Workflow compact](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/guided/01-ready-smallest.png>) · [Detect review](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/guided/02-detection-review.png>) · [Final review](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/finish/review-focused-on-canvas.png>) · [Recovery](<D:/Project/Moxzk Avalonia/artifacts/rust-clone-baseline/f859188d/full/recovery-startup.png>)

รายการนี้ล็อกวิธีตรวจและตัวหารก่อนสร้าง Rust ที่ต้องเทียบจริง การรันต้นแบบให้หลักฐานของ Avalonia เท่านั้น คะแนน 99%/90% ต้องคำนวณหลังเก็บผลจาก Rust ตามเงื่อนไขเดียวกัน
