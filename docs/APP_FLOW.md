# แผนและสถานะ Moxzk Avalonia

**Toast — 24 พฤศจิกายน 2026:** แจ้งผลไฟล์ งานประมวลผล และ Settings ด้วยพื้นสีตามสถานะและขนาดตามข้อความ รายละเอียดกางลงด้านล่างและเปิดย้อนหลังจากแถบสถานะได้ ความคืบหน้าและหน้าตรวจผลอยู่ที่เดิม ดู [พฤติกรรมและเกณฑ์รับงาน](TOAST_NOTIFICATIONS_PLAN.md)

**อ่านหลายภาษาและตรวจท้ายงาน — 24 พฤศจิกายน 2026:** Local Auto ตรวจชนิดอักษรรายกรอบแล้วเลือกโมเดลเอง ไม่ต้องตั้งภาษาต้นฉบับ ดาวน์โหลดชุดเสริมตามที่ใช้หรือเตรียมทั้งหมดใน Settings (~85 MiB) โหมด Automatic ทำขั้นตอนที่เลือกจนจบแล้วรวมจุดอ่านไม่มั่นใจ/อ่านไม่ได้/ขั้นตอนที่ไม่สำเร็จให้ตรวจครั้งเดียวท้ายงาน ไม่ตั้งด่านตรวจเองระหว่างขั้น ผลที่อ่านไม่ออกยังว่างและไม่ถูกลบทิ้ง ข้อความที่แก้เองยังมีเจ้าของเดิม ตัวเลือก Review รายขั้นที่ตั้งเองยังใช้ได้ ดู [ผลตรวจและข้อจำกัดล่าสุด](verification/auto-multilingual-and-final-review.md) ข้อความ Latin-only และการบังคับตรวจกรอบไม่ชัดในบันทึกก่อนหน้านี้เป็นประวัติก่อนการเปลี่ยนครั้งนี้

**แก้การอ่านและ VRAM — 23 พฤศจิกายน 2026:** ตัวอ่านในเครื่องยังเป็น Latin-only; เลือก Google อ่านภาพหลายภาษาได้จากแถบงาน เมื่อบางกรอบอ่านไม่ได้จะรอตรวจรายกรอบ ไม่ยกเลิกทั้งหน้า และมีปุ่มอ่านกรอบที่เหลือด้วย Google โดยเก็บต้นฉบับที่แก้เอง GPU ตรวจ VRAM ว่างใหม่ต่อกรอบ ใช้โมเดลครั้งละตัว และกลับ CPU ที่ขนาดเดิมเมื่อไม่พอ ดู [ผลทดสอบจริงและข้อจำกัด](verification/reading-and-adaptive-vram.md)

**หน้าทำงานแบบง่าย — 23 พฤศจิกายน 2026:** นำต้นแบบ HTML ที่เจ้าของเลือกมาปรับในแอปจริง: ปุ่มงานหลักพร้อมชื่อ ขอบเขตเริ่มต้นทั้งเรื่อง ตรวจกรอบบนภาพเดิม อ่าน/แปลต่อจากกรอบที่แก้แล้ว และตรวจร่างใน inspector พร้อมเลือกอัตโนมัติรายขั้นตอน เก็บ Settings/Undo/Stop/Retry และระบบประมวลผลเดิม ดู [วิธีใช้และขอบเขตตรวจ](verification/guided-workspace.md) บันทึกที่ให้เปิดรายงานหรือกลับจากหน้าตรวจด้านล่างเป็นประวัติก่อน flow นี้

**Clean performance — 23 พฤศจิกายน 2026:** เจ้าของให้เริ่มแก้ความเร็วแล้ว ใช้โมเดลซ้ำภายในแอปโดยแยก cancellation ต่อคำขอ ผลวัดตัวอย่างเดิมซ้ำบนภาพ School Festival ทั้ง 4 หน้าเร็วขึ้นประมาณ 5.8–6.1 เท่า (เฉพาะกรอบที่วัดหลังโหลดโมเดลแล้ว) ครั้งแรกยังมีค่าโหลดโมเดล ดู [หลักฐานและข้อจำกัด](verification/clean-performance.md) ข้อความ “พักไว้” ในบันทึกวันที่เก่าด้านล่างเป็นประวัติ

**ปรับปรุง 21 พฤศจิกายน 2026:** เพิ่ม workflow 5 ขั้นที่เลือก Skip / Review / Automatic แยกกัน, ทั้งเรื่องทีละขั้นหรือจบทีละหน้า, Settings จริง, Google อ่านต้นฉบับจากภาพและแนบภาพช่วยแปลแยกตัวเลือก, Clean/Fit อัตโนมัติ และ recipe/draft resume แล้ว ดู [แผนที่อนุมัติ](CONFIGURABLE_WORKFLOW_PLAN.md) และ [วิธีใช้/หลักฐาน/ข้อจำกัดล่าสุด](verification/configurable-workflow.md) รายการเก่าด้านล่างเป็นประวัติก่อนความสามารถชุดนี้ ไม่ใช่ข้อจำกัด runtime ปัจจุบัน

ปรับสถานะ 15 พฤศจิกายน 2026 — ข้อ 6 ส่วน packaging: เพิ่ม Windows x64 ZIP/installer แบบ self-contained, identity แยก **Moxzk Avalonia 2.5.0-preview.1**, เลข build จาก Git และ CI สำหรับตรวจ/เก็บ artifacts แล้ว ตรวจในเครื่องผ่านทั้ง full smoke, ติดตั้ง, เปิด–ปิดแอปจริง, OCR/ไทย/บันทึก/ส่งออกจาก payload ที่ติดตั้ง และถอนการติดตั้งโดยเก็บข้อมูลผู้ใช้ ดู [หลักฐานแพ็กเกจ](verification/windows-package.md) งานพัฒนาตามลำดับ 1–6 ครบแล้ว; live Google/คุณภาพหน้าจริง/IME และ remote CI ยังไม่ถือว่าผ่าน และ Clean performance ยังคงพักไว้

ปรับสถานะ 15 พฤศจิกายน 2026 — ข้อ 6 ส่วนกู้คืน: แอปเก็บสำเนาแยกทุก 30 วินาทีเมื่อมีงานยังไม่บันทึก ใช้ `.moxzk`/atomic writer เดิม ไม่ทับไฟล์ต้นฉบับและไม่เปลี่ยนสถานะ Save หน้าต่างอื่นไม่แย่งสำเนาที่กำลังใช้อยู่ เปิดกู้คืนเป็นเอกสารใหม่ที่ต้องบันทึกเอง ดู [หลักฐานกู้คืน](verification/recovery.md) ส่วน packaging ส่งมอบต่อในรอบเดียวกันตามสถานะด้านบน

ปรับสถานะ 15 พฤศจิกายน 2026 — ข้อ 5 ส่วน flow ต่อเนื่อง: ▶ เพิ่ม **Detect → OCR → Translate · ตรวจผลก่อนต่อขั้น** เชื่อมหน้าตรวจเดิมด้วยปุ่มต่อขั้น โดยอ่านเฉพาะกรอบที่รับแล้วและแปลเฉพาะต้นฉบับที่ยืนยันแล้วซึ่งยังไม่มีคำแปล รักษาหน้าต้นทาง Stop/retry/Undo และข้ามงานที่ล้มเหลวได้ OCR เกิน 256 กรอบไปต่อชุดที่เหลือได้ ดู [หลักฐาน flow](verification/guided-workflow.md) Clean ยังคงเป็นคำสั่งแยกและพักเรื่อง performance ตามเดิม

ปรับสถานะ 14 พฤศจิกายน 2026 — ข้อ 5 ส่วนแปลใหม่: เจ้าของเลือกให้เริ่มแปลใหม่ทุกกรอบที่มีต้นฉบับในหน้าที่เลือก รวมคำแปลที่แก้ด้วยมือ โดยเก็บตำแหน่ง/รูปแบบและ Undo ต่อหน้า เพิ่มตัวเลือกใน ▶ เดิม พร้อมจำนวนที่จะทับ, Stop/retry และรายงานตามขอบเขตที่จับไว้ ดู [หลักฐานแปลใหม่](verification/page-retranslation.md) สถานะ flow ต่อเนื่องอยู่ในรอบ 15 พฤศจิกายนด้านบน และ Clean performance ยังคงพักไว้

ข้อ 4 ทำแล้ว: ยุบ Review เข้าปุ่มคลิปบอร์ด **ตรวจผลคิวล่าสุด / Review latest queue** ด้านบน ตัดแท็บ Review และปุ่ม placeholder ที่ไม่มี flow อีก 10 จุด เพิ่มทางเข้า workflow ใน Help/F1 ดู [หลักฐาน UI](verification/workspace-commands.md) ไม่เพิ่ม mode, Settings หรือ Repair ใหม่

ปรับสถานะ 13 พฤศจิกายน 2026: ย้าย runtime จาก Ollama เป็น Google Gemini Developer API เพียงช่องทางเดียว ตามคำขอของเจ้าของ หลักฐาน implementation ใหม่แยกจาก checkpoint Ollama เดิมและการใช้งาน Google key จริง ดู [Google verification](verification/google-api.md) ประวัติรายละเอียดอยู่ใน Git และ `verification/`

เป้าหมายคือแอปเดสก์ท็อป Avalonia สำหรับงานแปลการ์ตูนส่วนตัวบน Windows ใช้ UI อังกฤษ/ไทย และ **Google Gemini Developer API เป็นช่องทางแปลเพียงทางเดียว** แทน Ollama Cloud ตามเงื่อนไขการใช้งานที่เจ้าของแจ้ง ไม่มีตัวเลือก provider หรือ fallback กลับ Ollama/local แผนปรับตามการใช้งานของเจ้าของได้ ไม่ต้องสร้างทุกปุ่มจากแอปเก่า และไม่มีข้อกำหนดรองรับ `.mxpr` หรือ settings ของ Python

**Detect หลายหน้า — 13 พฤศจิกายน:** เจ้าของให้เริ่มข้อ 3 แล้ว เพิ่มคิวเลือกหน้าและตรวจรับผลทีละหน้า โดยรักษา Stop/retry, ID, draft และ Undo ต่อหน้า ดู [หลักฐาน](verification/batch-detection.md) รอเจ้าของลอง flow จริง ข้อ 4 ดำเนินการแล้วตามสถานะ 14 พฤศจิกายนด้านบน; Clean performance ยังพักไว้

**สถานะ Google/ไทย:** Google API/thinking controls commit แล้วเป็น `b08fe98c` และเจ้าของสั่งเดินหน้าขั้นไทยต่อ: dictionary wrapping พร้อมตรวจอัตโนมัติแล้ว รอประเมินหน้าจริง การใช้งาน Google key/project จริงยังไม่ถูกยืนยันจากคำสั่ง commit อ่าน [ขอบเขตย้าย Google API](GOOGLE_API_MIGRATION.md) และ [หลักฐานไทย](verification/thai-layout.md) ข้อมูลเงื่อนไข Ollama ที่เจ้าของแจ้งเป็นเหตุผลการตัดสินใจ ไม่ใช่การรับรองราคาของ Ollama ทั้งบริการ

## อ่านสถานะอย่างไร

- **ทำแล้ว**: มีโค้ดและหลักฐานตรวจที่ระบุไว้ ไม่ได้แปลว่าผ่านฮาร์ดแวร์/ทุกภาษา/ทุกภาพแล้ว
- **ยังขาด**: ยังไม่มีความสามารถนั้นใน branch หรือยังมีปุ่ม placeholder
- **คุณภาพ/ขอบเขตที่เหลือ**: ทำงานได้ภายในขอบเขตปัจจุบัน แต่ยังมีข้อจำกัดหรือยังไม่ได้ประเมินเพียงพอ
- **พักไว้**: เจ้าของให้เลื่อนงานนั้น ห้ามถือว่าเป็นงานถัดไปโดยอัตโนมัติ
- **ข้อเสนอ**: ลำดับที่แนะนำหลังการตรวจครั้งนี้ ยังไม่ใช่การอนุมัติให้เริ่มพัฒนาทั้งรายการ

## ภาพรวม flow ทั้งแอป

นำเข้ารูป/เปิดโปรเจกต์ → จัดหน้า → ตรวจจับหรือลากกรอบต้นฉบับ → OCR และยืนยันต้นฉบับ → แปลเป็นชุดต่อหน้า พร้อมบริบทสะสมที่เปิด/ปิดได้ → เตรียม mask/ตรวจและใช้ผล Clean → จัดข้อความและตรวจล้น → บันทึก `.moxzk` / export PNG หรือ ZIP

แต่ละการประมวลผลยังสั่งแยกได้ หรือเลือก flow Detect → ตรวจกรอบ → OCR → ยืนยันต้นฉบับ → Translate ผ่าน ▶ โดยเจ้าของรับผลที่ต้องการก่อนกดต่อขั้น ไม่รัน Clean ต่อท้ายอัตโนมัติ การ Clean ไม่ใช่ขั้นบังคับของทุกหน้า

| ส่วนของแผนเดิม | สิ่งที่ทำแล้ว | ส่วนที่ยังขาด / ขอบเขตที่ต้องรู้ |
|---|---|---|
| 1. เริ่มโปรเจกต์ | นำเข้าหลายภาพ, New/Open, Save/Discard/Cancel, สำเนากู้คืนอัตโนมัติและเลือกกู้คืนหลังแอปล่ม | กู้เฉพาะเนื้อหาที่รับเข้าเอกสารแล้ว ไม่กู้ Undo/viewport/คิวหรือร่างที่ยังไม่รับ |
| 2. จัดการหน้า | เพิ่ม/แทรก/ลากไฟล์จาก Windows, ลากจัดหน้า, ย้าย/ลบ, Undo/Redo, ID คงที่แม้แทรกกลาง | คีย์ลัดจัดหน้ายังจำกัดในรายการหน้าตามที่ตกลง; canvas ไม่ใช่พื้นที่ drop ไฟล์ |
| 3. แก้ข้อความและรูปแบบ | พิมพ์/ย้าย/ย่อขยายกรอบเดี่ยว, ฟอนต์ค้นหาได้, ขนาด/B/I/U/สี/แนว/ขอบ/ระยะบรรทัด, ตัวเลขและ slider ซิงค์, เตือนล้น/ป้องกัน export, ใช้รูปแบบทั้งหน้า/โปรเจกต์, dictionary wrapping ไทยในจุดร่วม canvas/Fit/export | ไทยรอประเมินหน้าจริงและการจัดบรรทัดเชิงบรรณาธิการ; ยังไม่มีจัดกรอบตามพื้นที่บอลลูนอัตโนมัติ |
| 3. เลือกหลายข้อความ | Ctrl/Shift/ลากคลุม, รูปแบบร่วมแบบ mixed, ย้ายทั้งชุด, Fit แยกขนาดแต่ละกรอบ, ลบทั้งชุด, Undo/Redo ทั้งชุด | ขยายกรอบเป็นชุดและแก้เนื้อหาหลายกรอบพร้อมกันยังไม่มี; ยังไม่ได้ตัดสินใจว่าต้องเพิ่มใน workflow นี้ |
| 4. ทำงานทีละหน้า/กรอบ | ตรวจจับหน้านี้และตรวจผล/ลำดับก่อนเพิ่ม, OCR กรอบที่เลือกและแก้ก่อนยืนยัน, แปลกรอบที่เลือก, Clean แบบตรวจตัวอย่างก่อนใช้ | ตรวจกรอบทีละหน้าทั้งจากคำสั่งเดี่ยวและคิว; OCR English/Latin; ไม่มี semantic reading-order หรือการเข้าใจผู้พูดจากภาพ |
| 5. ประมวลผลหลายหน้า | เลือกหน้าเพื่อ Detect, OCR, แปล, แปลใหม่ หรือ Clean เป็นคิวแยก รวม flow ตรวจรับ Detect → OCR → Translate; Stop/report/retry; ผลกลับหา ID เดิม | flow เก็บคำแปลเดิม มีจุดรับผลก่อนต่อขั้น และ Clean แยก; แปลใหม่ทับคำแปลเป็นอีกคำสั่งที่เลือกเอง |
| 6. ตรวจ OCR และบริบท | ตรวจ/แก้/ยืนยัน OCR หนึ่งหรือหลายผล, เก็บ draft ใน session, คำแปลเป็นชุดต่อหน้า, บริบท/ศัพท์สะสมอัตโนมัติ เปิด/ปิดได้, owner notes/glossary, ประวัติแยกตามงาน | แปลใช้ข้อความต้นฉบับที่ยืนยันแล้ว ไม่ส่งรูปเพื่ออ่านเนื้อเรื่อง; draft/คิวที่ยังไม่ยืนยันไม่ถูกบันทึกในโปรเจกต์ |
| 7. Clean และซ่อมภาพ | ระบาย/ลบ mask ในหน้าต่าง Clean, ช่วยสร้าง mask, preview/compare/accept, Clean หลายกรอบ, patch บันทึก/export/Undo ได้ | ความเร็ว mask พักไว้; ไม่มีแปรง/ยางลบ/Repair บน workspace หลัก และตัดปุ่มหลอกออกแล้ว; งานภาพลายซับซ้อนยังต้องตรวจคุณภาพ |
| 8. ค้นหาและจัดชั้น | ค้น/แทนที่ Source/Lettering ทั้งโปรเจกต์, เลือกผลตาม ID, จัดชั้นเดี่ยวและทั้งชุด, แถวชื่อเป็นข้อความจริงและตามลำดับภาพ | ไม่มีการจัดลำดับ source regions ที่รับเข้าแล้วด้วยเครื่องมือ Layers; การจัดชั้นคำแปลไม่เปลี่ยนลำดับอ่านต้นฉบับ |
| 9. บันทึก/export/ปิด | `.moxzk` format 8, อ่าน format 1–7, atomic Save/สำเนากู้คืนทุก 30 วินาที, PNG/ZIP, เก็บ source/patch/context/order | checkpoint ไม่แทน Ctrl+S และอาจเสียการแก้ไขหลังสำเนาล่าสุด; installer/release pipeline เป็นงานถัดไป |

## สถานะงานตามแผนและการตรวจที่ยังเหลือ

### A. การจัดข้อความไทย: ช่องว่างด้านคุณภาพที่เจ้าของพบ

Fit และการเตือนล้นทำแล้ว รวมถึง Fit หลายกรอบ การป้องกันตัดข้อความใน export ไม่เท่ากับการตัดคำหรือแบ่งบรรทัดที่อ่านสวย ตัวอักษรอาจเล็กหรือแบ่งคำไม่เหมาะ แม้พอดีกรอบทางเรขาคณิตแล้ว

13 พฤศจิกายน หลัง commit Google `b08fe98c` เจ้าของให้เริ่มขั้นนี้แล้ว: ใช้พจนานุกรม ICU ของ Windows และวัดฟอนต์จริงเพื่อเลือกบรรทัดในจุดร่วม canvas/Fit/export โดยไม่แก้ข้อความที่เก็บหรือบรรทัดที่เจ้าของใส่เอง เพิ่มตรวจ Segoe UI/MN Kha Ki/ตัวหนาเอียง สระวรรณยุกต์ ประวัติ และ PNG/ZIP แล้ว ดู [หลักฐานไทยและขอบเขตทดสอบ](verification/thai-layout.md) ยังรอเจ้าของประเมินหน้าจริง; กรอบเดิมอาจต้อง Fit ใหม่ ไม่รวมการจัดบรรทัดเชิงบรรณาธิการหรือขยายกรอบตามบอลลูนเอง ดู [known issues](KNOWN_ISSUES.md)

### B. การเริ่มงานหลายหน้า: batch detection ส่งมอบรอทดสอบจริง

กด ▶ เลือก Detect และหน้าเพื่อรันคิว → เปิดหน้าตรวจเดิมพร้อมรายการเลือกหน้า/สถานะ → เลือกกรอบและจัดลำดับ → รับเฉพาะหน้านั้น หน้าต่างปิด–เปิดต่อได้โดยร่างยังอยู่ (`MainWindow.DetectionBatch.cs`) ผลยังไม่เข้าโปรเจกต์จนรับ และ Undo แยกต่อหน้า

Stop เก็บผลที่เสร็จแล้ว; retry เฉพาะหน้าที่ยังไม่เสร็จ/ล้มเหลวที่ข้อมูลยังตรง การแทรก/ย้ายหน้าไม่เปลี่ยนปลายทาง งานเก่าที่ถูกลบ/เปลี่ยนกรอบไม่กลับมาใช้ได้เพราะ Undo ผลที่รับแล้วไม่ถูกนำมาใช้ซ้ำ การตรวจกรอบยังทีละหน้าตามขอบเขตที่ตกลง ดู [verification](verification/batch-detection.md)

### C. ทางเข้าคำสั่ง/UI — เก็บแล้ว 14 พฤศจิกายน

ตัด `SegmentButton`, `RenderButton`, `ManualModeButton`, `AutomaticModeButton`, `ReuseRegionsButton`, `RetranslateButton`, `AppSettingsButton`, `BrushTool`, `EraserTool`, `RepairTool` และ `ReviewTab` ออกจาก workspace พร้อม icon resources ที่หมดการใช้งาน ทางเข้าตรวจผลคงเหลือปุ่มคลิปบอร์ดด้านบน **ตรวจผลคิวล่าสุด / Review latest queue** ซึ่งเปิดหน้าตรวจ/รายงานเดิมตามชนิดคิว ไม่สร้างหน้าตรวจหรือ state ซ้ำ

Help/F1 อธิบายทางเข้าที่เหลือและเลื่อนได้ในหน้าต่างขั้นต่ำ ปุ่มคำสั่งที่ใช้ได้จริงยังเปิด/ปิดตาม state เช่น ไม่มีหน้า ไม่มีสิ่งที่เลือก หรือคิวกำลังประมวลผล ไม่ได้ลบปุ่มเพียงเพราะเริ่มต้น disabled

ใช้ flow ที่มีอยู่ดังนี้:

- Detect/OCR/Clean เปิดหน้าตรวจหลังประมวลผล และคิวเปิดกลับได้จากคลิปบอร์ด; OCR เดี่ยว Cancel ยังทิ้งผลตามเดิม ไม่เพิ่มการเก็บ draft ของงานเดี่ยว
- ระบาย/ลบ mask ใน Clean editor หลังเลือกกรอบต้นฉบับแล้วกด Clean หรือเลือกคิว Clean ผ่าน ▶
- คำแปลแสดงบนภาพทันที จัดรูปแบบ/Fit ใน Properties และ export ผ่านปุ่มส่งออก
- ประมวลผลทีละคำสั่งหรือกด ▶ เลือกหนึ่งชนิดงานและหลายหน้า โดยใช้กรอบเดิมตามเงื่อนไขของคำสั่ง
- แปลกรอบที่เลือกซ้ำผ่าน Translate; แปลใหม่ทั้งหน้าหรือหลายหน้าผ่านตัวเลือก **แปลใหม่ทุกกรอบ · ทับคำแปลเดิม** ใน ▶ แสดงจำนวนและรวมคำแปลที่แก้ด้วยมือก่อนเริ่ม ไม่เพิ่มปุ่มบน toolbar ซ้ำ
- ตั้งค่าการแปล/credential/model ผ่านเฟืองข้างโมเดล; Settings ของแอปโดยรวมยังไม่มี

### D. การบันทึกระยะยาวและการส่งมอบ

เจ้าของสั่งเดินแผนต่อจนครบแล้ว จึงเพิ่ม autosave แบบสำเนากู้คืนแยกจาก Save ปกติ ทุก 30 วินาทีเมื่อมีงานเปลี่ยน สำเนาใช้ format เดิมและไม่เขียนทับต้นฉบับ เปิดกู้คืนเป็นงานใหม่ที่ยังไม่บันทึก โดยรักษางานที่เปิดอยู่หากกู้คืนล้มเหลวหรือยกเลิก Save/Discard/Close รอ writer ก่อนลบสำเนาของตัวเอง ดู [หลักฐาน](verification/recovery.md)

เพิ่ม installer/ZIP และ CI artifacts ของ Avalonia แล้ว โดยใช้ identity/version แยกและตรวจ build/install/uninstall บน Windows ในเครื่อง ดู [VERSIONING.md](VERSIONING.md) และ [หลักฐาน](verification/windows-package.md) ยังเป็น unsigned development preview และไม่ได้เผยแพร่สู่สาธารณะ

## ข้อจำกัดปัจจุบันที่ต้องแยกจากฟีเจอร์ขาด

| งาน | ขอบเขตปัจจุบัน |
|---|---|
| Detect | หน้าปัจจุบันหรือคิวเลือกหลายหน้า ตรวจรับทีละหน้า ไม่เกิน 256 candidates ต่อหน้า, 32 ล้านพิกเซล, สัดส่วนไม่เกิน 3.5:1; ลำดับตั้งต้นบนลงล่าง/ซ้ายไปขวา แก้ก่อนรับผลได้ |
| OCR | English/Latin ในเครื่อง; คิวรับกรอบต้นฉบับว่างที่มีอยู่ สูงสุด 256 กรอบ; ไม่ตรวจจับ/แปลต่อเอง |
| Translate | Google Gemini API เท่านั้น ผ่าน stateless Interactions/JSON schema; ใช้ accepted source, รักษาคำแปลเดิมในคิวปกติ; หน้าทั่วไปส่งรวม ส่วนหน้าใหญ่แบ่ง chunk แล้วรับทั้งหน้า; controlled tests ไม่ยืนยันสิทธิ์/คุณภาพในบัญชีจริง |
| บริบท | สรุป/ศัพท์อัปเดตร่วมกับการแปลและนำไปใช้ต่ออัตโนมัติ ไม่มีขั้นอนุมัติบริบท; ปิดการสะสมได้; owner guidance ไม่ถูก AI เขียนทับ; ข้อมูลอิงข้อความ ไม่ใช่ visual speaker inference |
| Clean | คิวสูงสุด 32 กรอบ/64 MiB draft, ไม่มี continuation offset อัตโนมัติ; การยอมรับผลเป็นการกระทำแยก; preview ยังต้องตรวจ texture |
| Fit | ย่อขนาดในกรอบเดิม ไม่แก้พื้นที่บอลลูน; floor 12 source px หรือขนาดเดิมที่เล็กกว่า; กรอบที่ยังไม่พอดีคงขนาดเดิม/เตือน/บล็อก export |
| Search | แสดงได้ 500 matching frames แต่ Replace all ครอบคลุมผลทั้งโปรเจกต์; literal search ไม่ใช่ regex |
| Multi-selection | ชุดข้อความชั่วคราวในหน้าเดียว ไม่รวม source region, ไม่เป็น persistent group; resize/content editing ยังทีละกรอบ |

## เรื่องที่พักไว้และขอบเขตที่ไม่ต้องสร้างกลับ

- **Clean mask responsiveness**: เจ้าของให้จดไว้และไปพัฒนาจุดอื่นก่อน ยังไม่ระบุว่าช้าตอนเตรียม mask, วาด หรือ inference และไม่มี benchmark ดู [KNOWN_ISSUES.md](KNOWN_ISSUES.md)
- รักษา flow แปล/บริบทเดิม: [PAGE_TRANSLATION_CONTEXT_PLAN.md](PAGE_TRANSLATION_CONTEXT_PLAN.md) เป็นแผนประวัติที่ทำเสร็จและเจ้าของยืนยันแล้ว รวม carryover และการตัดปุ่มอนุมัติบริบทออก การเปลี่ยน provider ครั้งนี้แก้ transport/schema/settings โดยไม่เพิ่มหน้าวิเคราะห์หรือขั้นยืนยันบริบท ดู [หลักฐานเดิม](verification/story-carryover-fix.md) ซึ่งไม่ใช่หลักฐาน Google
- ไม่ย้าย Python/Rust กลับมา ไม่เพิ่มตัวอ่าน `.mxpr`, provider selector, fallback หรือ local translation; Google เป็นการแทนที่ช่องทางเดิมตามคำขอ ไม่ใช่ระบบหลาย provider
- Group resize, rich text, ระบบผู้พูดจากภาพ, อ่านลำดับเรื่องอัตโนมัติ และงานออกแบบอื่นที่ไม่มีขอบเขตตกลง ยังไม่ใช่งานที่ค้างจากการรับปาก

## ลำดับงานที่ดำเนินการครบแล้ว

1. **ย้ายการแปลเป็น Google API เพียงช่องทางเดียว**: ตั้งค่า Google key/โมเดล → REST client และ structured output → เชื่อมแปลกรอบ/หน้า/คิวพร้อมบริบท → ทดสอบ quota/blocked/cancel/stale/Undo/save/export → ทดสอบจริงกับ key ของเจ้าของ ดู [ลำดับย้ายและเกณฑ์รับงาน](GOOGLE_API_MIGRATION.md) ไม่เพิ่มขั้นตอนกดรับบริบท และไม่ถือว่ารุ่นใหม่หรือ list models ยืนยันสิทธิ์ใช้ฟรี
2. **คุณภาพการจัดคำ/บรรทัดภาษาไทย**: ใช้หน้าจริงที่เจ้าของเคยรายงานและหลายขนาดกรอบ/ฟอนต์ ตรวจข้อความครบ อ่านลื่น และ screen/export ตรงกัน งานนี้แก้ผลลัพธ์ที่ต้องใช้ทุกหน้า
3. **Detect หลายหน้า**: พัฒนาแล้ว รอเจ้าของทดสอบจริง: คิวเลือกหน้า → review ต่อหน้า → รับ/Undo ต่อหน้า พร้อม Stop/retry/ID เมื่อมีรูปแทรก ดู [หลักฐาน](verification/batch-detection.md)
4. **เก็บทางเข้า UI ที่ซ้ำหรือยังเป็น placeholder**: ทำแล้ว 14 พฤศจิกายน ใช้คลิปบอร์ดตรวจผลคิวล่าสุดเป็นทางเข้าเดียว ตัดปุ่มที่ไม่มี flow และเพิ่ม Help/F1 ดู [หลักฐาน](verification/workspace-commands.md) รอเจ้าของประเมินหน้าจริง ไม่สร้าง Settings หรือ Repair เพิ่ม
5. **Flow ต่อเนื่องและ retranslate ตามขอบเขตที่เลือก**: ส่วนแปลใหม่ส่งมอบ 14 พฤศจิกายน ดู [หลักฐาน](verification/page-retranslation.md) ส่วน flow Detect → ตรวจกรอบ → OCR → ยืนยัน → Translate ส่งมอบ 15 พฤศจิกายน ใช้หน้าตรวจเดิมและกดต่อขั้น ไม่เพิ่ม confirmation ซ้ำก่อนทุกหน้า อ่าน [ขอบเขตและหลักฐาน](verification/guided-workflow.md) รอเจ้าของประเมินการใช้งานจริง
6. **Autosave/recovery และ packaging**: ส่งมอบแล้ว 15 พฤศจิกายน สำเนากู้คืนแยกต้นฉบับและ Windows preview ZIP/installer พร้อม CI ตรวจและเก็บ artifacts ดู [กู้คืน](verification/recovery.md), [แพ็กเกจ](verification/windows-package.md) และ [VERSIONING.md](VERSIONING.md) ผ่านการตรวจในเครื่อง ไม่เผยแพร่สู่สาธารณะอัตโนมัติ

ลำดับนี้แทนลำดับวันที่ 10 พฤศจิกายน: Google API พร้อม thinking selector commit แล้วเป็น `b08fe98c`; ข้อ 2 ส่งมอบ dictionary wrapping และข้อ 3 ส่งมอบคิว Detect ข้อ 4 เก็บทางเข้า UI แล้ว 14 พฤศจิกายน ข้อ 5 ส่วนแปลใหม่ส่งมอบ 14 พฤศจิกายนและ flow ต่อเนื่องส่งมอบ 15 พฤศจิกายน ข้อ 6 กู้คืนและ packaging ส่งมอบแล้วตามคำสั่งเจ้าของให้ทำต่อจนครบ การส่งมอบ source/controlled/local checks ไม่ถือว่าได้ live Google หรือ owner acceptance แล้ว Clean performance ยังคงพักไว้

## หลักฐานและงานตรวจที่เหลือ

15 พฤศจิกายน flow ต่อเนื่อง: locked restore/Release build ผ่าน 0 warnings/errors, full smoke ผ่าน exit 0 และ focused flow ผ่าน exit 0 รวม Detect/OCR จริงและ Google จำลอง, หน้าซ้ำ/แทรก/ย้าย, รับผลก่อนต่อขั้น, OCR 257 กรอบต่อชุดที่เหลือ, key ยังไม่พร้อม, หน้าล้มเหลว/หน้าว่าง, Stop/retry/จบ flow, ลบหน้าแล้ว Undo และ New ตรวจภาพ setup/review ที่ 1100 × 650 แล้ว ดู [หลักฐาน](verification/guided-workflow.md) รอ Google key จริงและ native owner acceptance

14 พฤศจิกายน ส่วนแปลใหม่: locked restore และ Release build ผ่าน 0 warnings/errors, focused `--pages` และ full smoke ผ่าน exit 0 รวมชุดแปลใหม่ที่เลือกทับคำแปลเดิม การคงรูปแบบ Stop/retry/Undo และหน้า 65 กรอบที่แบ่ง request ตรวจภาพ setup/report ที่ 1100 × 650 แล้ว ใช้ controlled Google responses; ยังรอ Google key จริงและ native owner acceptance ดู [หลักฐาน](verification/page-retranslation.md)

13 พฤศจิกายน: Google client/settings/callers ย้ายแล้ว ตรวจสัญญา HTTP, migration/credential isolation และ flow แปล/บริบทกับข้อมูลควบคุม ดู [Google verification](verification/google-api.md) การแปลด้วย Google key/project จริงและการประเมินคุณภาพ/ความเร็วยังรอเจ้าของ ไม่ถือว่าผลทดสอบ Ollama เดิมครอบคลุม API ใหม่

ล่าสุดก่อนสรุปเอกสาร: Release build ผ่าน 0 warnings/errors และ full smoke ผ่าน exit 0 สำหรับ `9f33b25e` ดู [group-layers verification](verification/group-layers.md) และ logs `artifacts/group-layers-*.log` ชุดนี้ตรวจ controlled cloud contracts, local OCR, Clean ownership, UI input/rendering, history, project และ PNG/ZIP แต่ข้าม owner-image detection และ optional actual LaMa inference ที่ไม่ได้เปิด environment switches

รอบสรุปแผนวันที่ 10 พฤศจิกายนเปลี่ยนเฉพาะเอกสาร ตรวจรายการกับ owning source, local links และ diff ไม่รัน AI/inference หรือ benchmark หลักฐานรอบย้าย runtime วันที่ 13 พฤศจิกายนแยกไว้ข้างต้น

เจ้าของรายงานการใช้งานจริงของ manual/batch translation, OCR/Clean, page insertion/drop, save/export, Undo/Redo และบริบทตามบันทึกแต่ละช่วง แต่ไม่ได้แทนการตรวจทุก feature ทุกครั้ง การสั่ง commit ไม่ถูกนับเป็นรายงาน native acceptance เพิ่มเติม

งานตรวจที่ยังเหลือ: native acceptance ของงาน Fit/ลบ/จัดชั้นกลุ่มล่าสุด, Thai IME/caret/font fallback หลายแบบ, mixed-DPI, Narrator, ความรู้สึก zoom/pan/motion และคุณภาพ Detect/OCR/Clean บนตัวอย่างหลากหลาย ยังไม่ควรอ้างว่าผ่านครบจาก headless tests

| ขอบเขต | หลักฐานรายละเอียด |
|---|---|
| Workspace และ manual editing | [UI pass](verification/ui-workspace-polish.md), [source regions](verification/source-regions.md), [font controls](verification/font-controls.md), [outline](verification/text-outline.md) |
| เลือก/แก้ทั้งชุด | [selection/typography](verification/multi-typography.md), [movement](verification/lettering-movement.md), [Fit](verification/group-fit.md), [delete](verification/group-deletion.md), [layers](verification/group-layers.md) |
| หน้า/ไฟล์ | [page management/drop](verification/page-management.md), [projects/export](verification/projects-and-export.md), [format](PROJECT_FORMAT.md) |
| Detect/OCR | [detection](verification/detection.md), [batch detection](verification/batch-detection.md), [selected OCR](verification/selected-ocr.md), [batch OCR](verification/batch-ocr.md) |
| Translation/Story | [current page translation](PAGE_TRANSLATION.md), [carryover/live evidence](verification/story-carryover-fix.md) |
| Clean | [manual](verification/manual-clean.md), [mask assistance](verification/clean-mask-assist.md), [batch](verification/batch-clean.md) |
| Search/Layers | [search](verification/text-search.md), [layers](LETTERING_LAYERS.md), [group layers](verification/group-layers.md) |

## ขอบเขตความรับผิดชอบที่ต้องรักษา

`EditorDocument` ถือข้อมูล immutable, identity, selection และ history; `PageCanvas` ถือ viewport/input/preview; `PageDrawing` กับ `TextFitting` ใช้ความหมายเดียวกันบน canvas/export; processing รับ plain captured inputs และส่งผลกลับเป้าหมายเดิม; `MainWindow.Files` ประสานไฟล์/งานค้าง; `ProjectFile` กับ `AtomicFile` รับผิดชอบ persistence

ทุกงานใหม่ต้องรักษา manual edits, Undo/Redo, page/context dependencies, Stop และ stale-result rejection อัปเดต [CONTEXT.md](../CONTEXT.md) เมื่อ domain เปลี่ยน และใช้ [UI_BASELINE.md](UI_BASELINE.md) เป็นแนวทางปฏิสัมพันธ์ เอกสาร baseline ที่ลงวันที่เก่าบอกประวัติการออกแบบ ไม่ใช่สถานะฟีเจอร์ล่าสุด
