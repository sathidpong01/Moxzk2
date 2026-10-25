# ผลทดลองข้อความและ Clean บนภาพ 6 หน้า

วันที่ 23 ตุลาคม 2026 ใช้ Python/PySide ที่ commit `78198d97254b7bd34d1eec029af292e9430ae0ea` ตาม [แผนรวม](../plans/TEXT_AND_CLEAN_TEST_PLAN_2026-10-23.md) ผลรอบแรกเพียงพอให้เลือกงานพัฒนาถัดไป แต่ยังไม่ใช่การยอมรับ gesture และ batch/Webtoon ครบทางเดิน ไม่มีการเปลี่ยนโค้ดแอปจริงหรือรูปแบบเซฟ

**ควรแก้การส่ง mask ที่เหลือจาก fast fill ไป LaMa และขอบเขตการจัดรูปแบบหลายข้อความก่อนเพิ่มโมเดลใหม่** CTD มีประโยชน์กับตัวอักษรตกแต่งบางกรณี แต่ผลชุดนี้ไม่สนับสนุนให้ใช้แทน mask เดิมทั้งหมด NS/Telea ยังไม่แสดงเหตุผลพอให้เปลี่ยนตัวเติมภาพหลัก

## ชุดทดลองและวิธีเทียบ

ใช้ภาพต้นฉบับ 6 ไฟล์ตามแผน รวม 65 TextBlock จาก RT-DETR-v2 ONNX ของ Moxzk ที่ threshold 0.3 แช่แข็งกรอบ ขอบฟอง และ object ID ใน [manifest](../../build/text-clean-trial-2026-10-23/manifest.json) ก่อนสร้าง CTD mask ทุกคู่ใช้กรอบชุดเดียวกัน ภาพปก P3 ตั้งใจทดลองลบกรอบเครดิต ตราวงกลม และบริเวณชื่อเรื่องที่ detector ตรวจพบเป็นกรณีตกแต่ง ไม่ถือว่าสิ่งเหล่านี้เป็นบทพูด

- C1 ใช้ `build_block_mask_data` เดิมกับ CTD segmentation/refinement แล้วจำกัดขอบเขตค้นหาด้วยกรอบเดิมบวก 32 พิกเซล และ bubble clipping เดิม ใช้ LaMa manga dynamic ONNX ตัวเดียวกัน CPU และ Resize 1024 ผ่าน `InpaintingHandler` เดิม
- CTD ใช้ weights SHA-256 `1a86ace74961413cbd650002e7bb4dcec4980ffa21b2f19b86933372071d718f` และฟังก์ชันต้นฉบับที่ pin ไว้ `eeaddaace660a4cfff4210c40c81e11fa9299f60` เรียกเฉพาะ OpenCV DNN กับ refinement ที่ดึงจาก AST ไม่โหลด wrapper ทั้งแอป ไม่ใช้ CTD detector แทนกรอบ Moxzk และไม่ใช่การรัน BallonsTranslator-Pro เต็มโปรแกรม
- C2 ตรึง mask เดิมและกรอบครอปรวม ใช้ preprocessing ร่วม ย่อด้านยาวไม่เกิน 1024 ด้วย Pillow bicubic และ mask nearest จากนั้นเทียบ LaMa, OpenCV NS และ Telea radius 3 ใช้ composite เฉพาะ mask เดิม ตรวจ SHA-256 ของภาพและ mask ที่ส่งเข้าแต่ละตัวว่าตรงกัน LaMa ยังมี padding ตามสถาปัตยกรรมของตัวเอง
- ประกาศบริเวณอนุญาตก่อน Clean เป็นกรอบค้นหาข้อความและบริเวณฟองที่อนุญาตให้เติมสี แยกจาก glyph mask และเก็บ hash ไว้ ไม่มีการขยายขอบเขตย้อนหลังเพื่อให้ผ่าน
- ข้อความใช้คำไทยคงที่ 3 ชุดบน 3 กรอบแรกของแต่ละหน้า รวม 18 กรณี เป็นข้อความทดสอบความยาวและวรรณยุกต์ ไม่ใช่คำแปลหรือผลวัด OCR

รูปต้นฉบับและค่าตั้งเจ้าของมี hash ตรงก่อนและหลังทดลอง การตั้งค่าทดลองและ `.mxpr` แยกใน `build/text-clean-trial-2026-10-23/` ใช้ environment ที่มีอยู่แล้ว ไม่มีการเพิ่ม dependency เข้า `.venv` หลัก ข้อมูลนำเข้าและผลทดลองอยู่ในเครื่อง

บันทึกรุ่นจริงจาก imports ใน [versions.json](../../build/text-clean-trial-2026-10-23/versions.json) และ [versions-cv.json](../../build/text-clean-trial-2026-10-23/versions-cv.json) ใช้ Python 3.12.14, PySide6 6.11.2, ONNX Runtime 1.30.0 ในทางเดิน Moxzk และ OpenCV 5.0.0 ใน environment ทดลองเดิม LaMa SHA-256 คือ `de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9`

## ผล Clean แยกสองชุด

การอ่านภาพต่อไปนี้เป็นการประเมินภาพจริงและครอปทุกกรอบ ไม่มี clean ground truth จึงไม่รายงานเปอร์เซ็นต์ความแม่นจากจำนวนพิกเซล

| ภาพ | ผลที่เห็น | ข้อสรุปสำหรับภาพนี้ |
|---|---|---|
| P1 อังกฤษ ขาวดำ | mask เดิมลบกล่องบทพูดเรียบกว่า CTD ที่ยังมีรอยจาง ชื่อบนเสื้อใน CTD เหลือรอยรูปอักษร ส่วน NS/Telea ทำให้บริเวณชื่อบางส่วนเป็นปื้น | คง mask เดิมและ LaMa/hybrid สำหรับฟองเรียบ CTD ยังไม่ผ่านแทนทั้งหมด |
| P2 จีนแนวตั้ง | ทั้งคู่ลบบทพูดหลักได้ ขอบฟองและสกรีนโทนรอบนอกยังอยู่ ภาพ CTD ไม่เห็นข้อได้เปรียบพอให้เปลี่ยนค่าเริ่มต้น | baseline เดิมเหมาะกับชุดนี้ ไม่สรุปว่าเท่ากันทุกพิกเซล |
| P3 ปกสี | mask เดิมลบเครดิตและตราวงกลมได้มากกว่า CTD ที่แทบคงตราวงกลมไว้ ชื่อเรื่องหมุนเอียงอยู่นอก/เกินกรอบที่ตรวจพบส่วนหนึ่ง ทั้งคู่ลบชื่อไม่ครบ CTD มีรอยและการเปลี่ยนภาพที่เห็นได้ NS/Telea ทำให้เส้นและพื้นเป็นปื้น | ไม่ผ่านการลบข้อความตกแต่งทั้งปกอัตโนมัติ ต้องเลือกพื้นที่และตรวจ mask ด้วยคน |
| P4 `T43_15` | บทพูดหลักลบได้ทั้งคู่ ที่ `P4-B12` คำ WINK mask เดิมลบขอบฟองตกแต่งไปด้วย ส่วน CTD เก็บขอบฟองไว้แต่ยังมีรอยอักษรจาง ที่จุดไข่ปลา `P4-B13` CTD ไม่ลบ | CTD เป็นตัวเลือกสร้าง mask เฉพาะงานที่ต้องรักษาขอบตกแต่ง พร้อม preview/แก้ mask |
| P5 `T43_16` | บทพูดทั่วไปใช้ได้ทั้งคู่ ตัวอักษร CALL ME บนโทรศัพท์ลบได้เพียงบางส่วนทั้งสอง mask NS/Telea ทำให้บางจุดเละโดยไม่แก้การครอบคลุมข้อความ | ปัญหาหลักคือขอบเขต mask และความหมายของสิ่งที่จะลบ การสลับ filler อย่างเดียวไม่พอ |
| P6 `T43_17` | ฟองส่วนใหญ่ลบได้ แต่ `P6-B3` เหลืออักษรสีน้ำตาลใน hybrid ทั้ง mask เดิมและ CTD ส่วน fixed-mask LaMa ลบได้ พบข้อบกพร่องในการส่ง residual mask ต่อ ดู ablation ด้านล่าง ตัวอักษรบนกระดาษยังลบไม่ครบ | แก้ทางเดิน fast fill/residual ก่อนตัดสินเปลี่ยนโมเดล |

ชุด A คือ P1–P3 ให้เหตุผลคง baseline สำหรับบทพูดและให้คนคุมการลบปก ชุด B คือ P4–P6 แสดงทั้งประโยชน์เฉพาะจุดของ CTD และข้อบกพร่องของ hybrid เดิม จึงยังเลือก mask ตัวเดียวเป็นผู้ชนะทุกภาพไม่ได้

Detector ยังเก็บ footer เครดิต/ชื่อเรื่องของ P4–P6 เป็น `text_free` ด้วย ผลทดลองแบบทุกกรอบลบสิ่งเหล่านั้นจริง การใช้งานควรให้เลือก/ยกเว้นข้อความที่จะลบ ไม่ตีความผลทดลองนี้เป็นการอนุมัติลบเครดิตอัตโนมัติ เสียงประกอบและข้อความที่ detector ไม่พบยังอยู่ ไม่ใช่กรณีที่ filler ถูกสั่งแล้วล้มเหลว

## แยกสาเหตุของอักษรที่เหลือใน P6

ทดลอง P6 อีกสองทางโดยคงภาพ mask LaMa config และ routing เดิม แล้วเปลี่ยนเพียง fast-fill step หรือ residual-spill filter

1. ปิด fast fill ทั้งขั้น ภาพ `P6-B3` สะอาดขึ้นชัดเจนจากภาพจริง
2. คง fast fill แต่ตัดเฉพาะ `if cleaned_blocks` ตอนท้าย `_apply_fast_bubble_cleanup` ที่ล้าง residual นอก union ของ bubble clip ที่เติมสำเร็จ ภาพจุดนี้สะอาดขึ้นเช่นกัน ตรวจนอกบริเวณที่อนุญาตยังเป็นศูนย์

Trace พบ `P6-B3` ไม่ได้เป็นบล็อกที่ fast fill สำเร็จ แต่ final spill filter ยังตัด residual ในกรอบของมันออก ข้อมูล diagnostic ระบุพิกเซล 596 จุดภายใน mask ซึ่งยังมืดใน hybrid แต่สว่างใน no-fast output ในจำนวนนี้ 248 จุดถูก final filter ตัดทิ้งก่อน LaMa และ 348 จุดยังส่งให้ LaMa ตัวเลขนี้อธิบายทางเดินข้อมูล ไม่ใช่คะแนนคุณภาพ การปิด filter ช่วยภาพที่เห็นจริง แต่ยังไม่ใช่หลักฐานว่าลบการป้องกันนี้ทิ้งใน production ได้ เพราะมันมีหน้าที่กัน mask ล้ำขอบฟอง

แนวทางแก้ถัดไปควรจำกัดการตัด spill ตามบล็อกที่เติมสำเร็จจริงและรักษา residual ของบล็อกข้างเคียง พร้อม regression เรื่องฟองทับกันและขอบฟอง ไม่ควรปิด fast fill หรือ bubble protection ทั้งระบบจากตัวอย่างเดียว

หลักฐาน [trace](../../build/text-clean-trial-2026-10-23/fastfill-trace.json), [spill-only ablation](../../build/text-clean-trial-2026-10-23/spill-ablation.json) และ [ภาพเทียบสี่ทาง](../../build/text-clean-trial-2026-10-23/spill-focus.png)

## กฎสีและรอยต่อจาก Pro

เรียก `classify_bubble_colored` จาก Pro revision `1cb5af0ca9b87919ffdfe0626167612815baf030` บน bubble interior ชุดเดียวกับ guard เดิม รวม 51 ฟอง นี่เป็นการเทียบ classifier ไม่ใช่ผล Clean เต็มทางเดินของ Pro พบสองกรณีที่ Pro จัดว่าเป็นสี แต่ Moxzk ยอมรับพื้นเรียบ ยังไม่มีภาพที่พิสูจน์ว่าการเปลี่ยนไปใช้ classifier นี้แก้ข้อเสียบนชุดจริงได้

ภาพจำลองที่ติดป้ายแยกจากภาพจริงยืนยันว่า guard เดิมยอมรับพื้นขาวและพื้นสีเรียบ และปฏิเสธ gradient ตัวอย่าง Pro ส่งทั้งพื้นสีเรียบและ gradient ไป inpaint ได้ตามกฎของมัน การเป็นภาพสีอย่างเดียวจึงยังไม่ใช่เหตุผลให้เลิกเติมสีพื้นเรียบ

การแจ้งเตือน mask กินเกิน 60% ของฟองเป็น threshold diagnostic ที่เลือกสำหรับการทดลองนี้ ไม่มีฟองจริงในชุดนี้ถูกแจ้ง จึงยังไม่มีหลักฐานรองรับนำ threshold นี้ไปบล็อกงานจริง ส่วนการปิด Gaussian feather ของ fast fill ใน P2 ให้ residual mask เดิมและต่างจากเดิมเพียง 242 พิกเซล ไม่เห็นเหตุผลให้เพิ่ม feather อีกชั้น ทั้งหมดอยู่ใน [guard-results.json](../../build/text-clean-trial-2026-10-23/guard-results.json)

## เครื่องมือข้อความและข้อมูลโปรเจกต์

| ขั้น | ผล runtime | สถานะ |
|---|---|---|
| T1 | ตัวเลือกจากกรอบและการเลือกเพิ่มในต้นแบบระบุสมาชิกได้ ย้ายสองชิ้นระยะเท่ากัน ชิ้นที่สามไม่เปลี่ยน Undo/Redo หนึ่งกลุ่มคืนครบทุกหน้า | ผ่านระดับ component ต้นแบบ ยังไม่ยอมรับ gesture จริง |
| T2 | แอปปัจจุบันใช้ font family/size/color/rotation กับกลุ่ม แต่ spacing/alignment/bold/italic/underline/outline width มีผลเฉพาะชิ้นปัจจุบัน ต้นแบบเรียก helper เดิมให้ครบกลุ่มแล้ว Undo/Redo และใช้ preset ซ้ำได้คงที่ | พบความไม่สอดคล้องจริง ควรแก้ก่อนเพิ่ม UI preset |
| T3 | ข้อความไทยคงอักขระครบ 18 กรณี สามกรณียังล้นเมื่อถึงขั้นต่ำ 10 pt คือ P1-B2, P5-B2 และ P5-B3 | ไม่ผ่าน auto-fit แบบรับประกัน ต้องแจ้ง overflow และให้ขยายกรอบ/ปรับข้อความ |
| I1 | adapter OCR/translation จำลองรักษาข้อความแก้มือและชิ้นนอกกลุ่ม การรัน Clean จริงเฉพาะสองกรอบแรกของแต่ละหน้ามีพิกเซลนอกบริเวณเลือกเปลี่ยนเป็นศูนย์ | ผ่าน prototype/data scope ยังไม่มีคำสั่งเลือกกลุ่มครบทางเดินใน UI |
| I2 | สร้าง `.mxpr` จริง 6 หน้า ทั้งบนภาพเดิมและภาพ Clean ที่คำนวณแล้ว เปิดใหม่ตรวจ object ID, layer, ข้อความแก้มือ, ตำแหน่ง, รูปแบบ และ export เท่ากันระดับ decoded pixels | ผ่าน regular project ระดับ component ไม่เท่ากับ live Clean toolbar, batch หรือ Webtoon เต็มทางเดิน |

Headless Qt ต้องลงทะเบียนไฟล์ Tahoma ที่ติดตั้งอยู่ใน Windows ให้ test process ก่อนอ่านผลอักษรไทย การรันแรกที่ไม่ลงทะเบียนมี missing glyph และถูกแทนด้วยผลที่ calibrate แล้ว ไม่ถือเป็นข้อบกพร่องของแอปจริง

ชุด regression ที่เกี่ยวข้องผ่าน **30 tests และ 4 subtests** ครอบคลุมเซฟ/เปิดใหม่ rotation manual OCR cancellation/page binding save callbacks การจับคู่ object และ Unicode แนวตั้ง ดู [ผลเต็ม](../../build/text-clean-trial-2026-10-23/text/regression-output.txt) การตรวจ batch/Webtoon ในรายงานนี้จำกัดอยู่ที่ unit/component cases ที่มีชื่อ ไม่ใช่การยอมรับงานทั้งบท

รายละเอียด [รายงานข้อความ](../../build/text-clean-trial-2026-10-23/text-results.md), [project ที่รวม Clean กับข้อความ](../../build/text-clean-trial-2026-10-23/text-clean/text-trial.mxpr), [ผล assertions](../../build/text-clean-trial-2026-10-23/text-clean/results.json) และ [ภาพ layout](../../build/text-clean-trial-2026-10-23/text-clean/fit-contact.png)

## งานที่ควรพัฒนาต่อจากหลักฐาน

1. แก้ residual mask ของฟองข้างเคียงที่ถูก final spill filter ตัด แล้วเทียบ P6 พร้อมกรณีขอบ/ฟองทับกันก่อนรับเข้าแอป
2. ทำให้ตัวควบคุมรูปแบบทั้งหมดใช้ selected group สอดคล้องกัน และเก็บหนึ่ง Undo ต่อหนึ่งคำสั่ง จากนั้นเพิ่ม marquee/group move/preset บน identity และ command model เดิม
3. เพิ่มการแสดง mask ก่อน Clean และเลือก/ยกเว้นบล็อกได้ โดยเฉพาะเครดิต ชื่อเรื่อง และตัวอักษรบนภาพ ใช้ CTD เป็นตัวเลือกเฉพาะจุดที่ mask เดิมทำลายขอบตกแต่ง
4. แสดง overflow ของข้อความไทยอย่างชัดเจน การตั้ง preset ต้องเลือกว่าเก็บขนาดหรือรัน fit ใหม่ ไม่ปล่อยให้สำเร็จเงียบเมื่อข้อความยังล้น
5. หลังงานข้างต้นจึงยอมรับ live selection/drag ร่วมกับ edit/zoom/pan และ selected-group OCR/Translate/Clean พร้อม batch/Webtoon ไม่เพิ่ม curve/wave/grid หรือโมเดลหนักเพื่อกลบข้อบกพร่องที่ระบุสาเหตุแล้ว

## หลักฐานและการรันซ้ำ

หลังนำผลมาปรับแอปและล้างพื้นที่เมื่อ 24 ตุลาคม 2026 ได้ลบ `indra-env`, `hf-cache` และ CTD สำเนาที่อยู่ใน `build/clean-comparison-2026-10-23/` แล้ว คำสั่งที่อ้าง environment นั้นด้านล่างเป็นประวัติการทดลองเดิม ต้องสร้าง environment พร้อม dependency ของการทดลองขึ้นใหม่หากต้องการรันซ้ำ ไฟล์ภาพ/JSON และสคริปต์ยังอยู่ ส่วน CTD ที่แอปใช้เก็บเพียงสำเนาหลักใน `%LOCALAPPDATA%/Moxzk/models/detection/` การเทียบ implementation ปัจจุบันใช้ `.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/production_compare.py` โดยไม่ต้องติดตั้ง OpenCV เพิ่ม ดู [ผลการนำไปใช้](TEXT_CLEAN_IMPLEMENTATION_RESULTS_2026-10-24.md)

เปิด [แกลเลอรีในเครื่อง](http://127.0.0.1:8768/index.html) เพื่อเลือกสองภาพเทียบและสลับซูมพิกเซลจริง หรือเปิด [HTML ที่บันทึกไว้](../../build/text-clean-trial-2026-10-23/index.html) โดยตรงเมื่อ server หยุด ผลแต่ละหน้าเก็บ original, boxes, allowed area, mask, Clean ทั้งห้ารูปแบบ และครอปทุกบล็อก ภาพย่อไม่ใช้แทนการดูภาพขยาย

สคริปต์ทั้งหมดอยู่ใน `build/text-clean-trial-2026-10-23/` ซึ่งเป็น scratch ที่ไม่ได้ track ใน Git หากล้าง build หลักฐานภาพ/weights/สคริปต์จะหาย รายงานนี้เก็บข้อค้นพบถาวรไว้ใน docs แต่การรันซ้ำยังต้องมี source images และ model assets ตาม manifest

```powershell
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/prepare.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/clean_trial.py --crops
build/ocr-comparison-2026-10-23/indra-env/Scripts/python.exe build/text-clean-trial-2026-10-23/ctd_mask_trial.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/clean_trial.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/fixed_filler_trial.py --lama
build/ocr-comparison-2026-10-23/indra-env/Scripts/python.exe build/text-clean-trial-2026-10-23/fixed_filler_trial.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/guards_trial.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/selected_and_ablation.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/trace_fastfill.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/spill_ablation.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/text-trial.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/text-trial.py --clean-base
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/text-regression.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/text-contact.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/text-contact.py --clean-base
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/gallery.py
.venv/Scripts/python.exe build/text-clean-trial-2026-10-23/verify_trial.py
```

ใช้หลัก Build the Lever ด้วยสคริปต์ที่ทำงานและตรวจข้อมูลซ้ำได้ ใช้ Prove It Works ด้วยภาพจริง การตรวจ hash และการเปิด `.mxpr` จริงกลับมาเทียบ ส่วนเวลาใน JSON เป็นเพียง single diagnostic observations รวมค่าเก็บข้อมูลบางส่วน ไม่ใช้จัดอันดับความเร็ว ไม่มี warmup/interleaved 5 รอบ จึงไม่มี speed winner ในรายงานนี้

[บันทึกการตัดสินใจ](../../build/text-clean-trial-2026-10-23/decisions.tsv) ถูกเขียนย้อนหลังจากหลักฐานใน run นี้ timestamps เป็นเวลาบันทึก ไม่ใช่เวลาที่แต่ละเหตุการณ์เกิด จึงไม่ใช้ log นี้แทน trace เวลา execution

## Attention

ตรวจทานโดย independent agent บนโมเดลตระกูลเดียวกับผู้ทดลอง เนื่องจาก session นี้ไม่มีโมเดลต่างตระกูลให้ใช้ เป็นข้อจำกัดเมื่อเทียบกับการทบทวนข้ามโมเดล ตรวจซ้ำ manifest ของ fixed-filler, CTD RGB path, ภาพ ablation ของ P6, ขอบเขตข้อความในรายงาน และรัน `verify_trial.py` ผ่าน ข้อแก้จาก audit คือระบุการเขียน decision log ย้อนหลังให้ชัด ไม่มีหลักฐานรับรอง live gestures หรือ full batch/Webtoon เพิ่มจากการทบทวนนี้

ยังไม่ตรวจสิทธิ์การแจกจ่าย weights/โค้ด upstream ให้ครบสำหรับนำเข้าแอป และยังไม่รัน full Pro application หรือโมเดล CUHK/MAT/diffusion การทดลองนี้อนุญาตให้ประเมินผล ไม่ได้อนุมัติ dependency หรือการแจกจ่ายใหม่
