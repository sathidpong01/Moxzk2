# Prompt สำหรับย้ายเครื่องหรือเปลี่ยนเซสชัน

## เริ่มต่อหลัง Phase 1D

อ่าน AGENTS.md, STATUS.md และ [ผล 1D](../verification/comic-translate-1d.md) ก่อน หากได้รับคำสั่งเริ่ม 2A ให้ทำตาม PLAN.md ทดสอบแก้ต้นฉบับญี่ปุ่นที่มีคำแปลแล้วและ Undo โดยรักษารูปแบบคำแปล พัก OCR ไม่เรียกแปลออนไลน์ งาน 1D แจ้งตรวจคราบเท่านั้น ไม่วน Clean ซ้ำ อ้างอิงตัวอย่างที่พลาด 49-1 และมาสก์ว่าง 26-8

## Prompt เดิมสำหรับ Phase 1B

```text
ทำงานต่อใน Moxzk Avalonia บน Windows สาขา main ตอบภาษาไทย อ่าน AGENTS.md และเอกสารที่กำหนดก่อนแก้ ตรวจ git status และ HEAD รักษางานค้างและภาพของเจ้าของ เปิด docs/comic-translate/STATUS.md, PLAN.md, README.md และ docs/verification/comic-translate-1a.md ตรวจว่ามี PaintStroke.Restore.cs แล้ว

ทำ Phase 1B เท่านั้น เพิ่มตัวควบคุมแปรงใกล้ภาพที่ใช้ค่าเดียวกับ Inspector สำหรับแปรงทาสี ยางลบ และคืนภาพจาก Clean รักษา Undo การซูม การดูดสี Escape และ F11 อ่าน drawing_manager.py จากซอร์สอ้างอิงตาม README ก่อนแปลงแนวคิดเป็น C# และ Avalonia หากไม่มี ZIP ให้ดึง revision ตาม README ทดสอบ --paint และ --restore ตามหลักฐาน 1A ถ้าไม่มี copy.moxzk ให้สร้างสำเนาทดสอบจากชุดอังกฤษหน้า 1 และ 5 ตามขั้นตอน Phase 0 ตรวจจอเล็กและใหญ่ตาม PLAN.md ทำภาพเปรียบเทียบและอัปเดตสถานะส่งต่อ

พัก OneOCR ที่ 0-OCR.3 ไม่เรียกแปลออนไลน์ ไม่เพิ่มระบบสมาชิก เครดิต หรือรูปแบบ export ใหม่ ไม่ commit หรือ push จนกว่าจะสั่ง
```

## เครื่องใหม่

ใช้ checkout ที่มีงานล่าสุด ถ้ายังไม่มีโค้ด ใช้ PowerShell จากโฟลเดอร์แม่ที่ไม่มีโฟลเดอร์ชื่อนี้

```powershell
git clone --branch main https://github.com/sathidpong01/Moxzk2.git "Moxzk Avalonia"
Set-Location "Moxzk Avalonia"
git status -sb
git rev-parse HEAD
```

ใช้ Windows x64 และ .NET SDK ตาม global.json ตรวจด้วย `dotnet --version` และทำตาม [README หลัก](../../README.md#run) ซอร์สและเทสต์ถึง 1A อยู่บน main แล้ว หากมี checkout เดิมให้ตรวจงานค้างก่อนอัปเดตด้วย `git pull --ff-only origin main` เมื่อไม่มีงานชนกัน ห้ามใช้ study.patch ทับโค้ดล่าสุด

**ไฟล์เสริม** สำหรับอ้างอิงแบบออฟไลน์ ให้แตก Moxzk-Comic-Translate-Handoff.zip ภายในราก repo ที่ artifacts/handoff ให้เห็น artifacts/handoff/docs/comic-translate/PLAN.md และ artifacts/handoff/reference/comic-translate/LICENSE ถ้าตำแหน่งต่างออกไปบอก path ใน prompt ด้วย ตรวจไฟล์จากราก repo

```powershell
$root = 'artifacts/handoff'
Get-Content "$root/SHA256SUMS.txt" | ForEach-Object {
    $sum, $file = $_ -split '  ', 2
    if ((Get-FileHash -LiteralPath (Join-Path $root $file) -Algorithm SHA256 -ErrorAction Stop).Hash -ne $sum) { throw "ตรวจไฟล์ไม่ผ่าน $file" }
}
```

ZIP มีแผน ตัวอย่างโค้ดอ้างอิง และ patch สำรองจากฐาน cbfa4570 ไม่มีตัวโปรแกรม Moxzk, SDK, โมเดล, คีย์หรือไฟล์งานส่วนตัว ถ้า docs/comic-translate ใน repo ใหม่กว่า ให้ใช้ฉบับนั้นและอ่าน STATUS.md ก่อนเสมอ

## เริ่มหรือทำต่อโดยไม่ต้องมีประวัติแชต

```text
ทำงานต่อใน Moxzk Avalonia บน Windows สาขา main ตอบไทย อ่าน AGENTS.md และเอกสารที่กำหนดก่อนแก้ ใช้ docs/comic-translate/README.md, PLAN.md, ONEOCR.md, STATUS.md และ SOURCES.txt ถ้าไม่มี ให้อ่านจาก artifacts/handoff/docs/comic-translate แล้วคัดลอกเฉพาะเอกสารที่ขาดมาไว้ใน docs/comic-translate โดยไม่ทับฉบับใหม่ ตรวจ HEAD, git status และงานค้างจริงก่อนเชื่อสถานะ ห้ามย้อนหรือแตะงานอื่นของเจ้าของ

ก่อนเขียน C# ให้เปิดไฟล์ Python และ tests ที่เกี่ยวข้องจาก artifacts/handoff/reference/comic-translate หรือ artifacts/reference/comic-translate ที่ล็อก revision ตาม README ถ้าไม่มีให้ดึงตาม README ตรวจว่าพฤติกรรมใดมีซอร์สจริงและส่วนใดมีแค่ release notes เทียบกับโค้ดปัจจุบันผ่าน Serena และตรวจ AXAML โดยตรง ใช้ skill avalonia และ skill เฉพาะด้านที่เกี่ยวข้องเมื่อเริ่มพัฒนา แปลงแนวคิดเป็น C# ตามโครงสร้างเดิม ไม่เพิ่ม Python runtime ไม่ยก UI เขามาทั้งชุด

ถ้าไม่ได้กำหนดระยะ ให้ทำงานแรกที่ยังไม่เสร็จใน STATUS.md ถ้าเป็นงาน 0 ให้เก็บ baseline แล้วทำ 0-OCR ต่อในรอบเดียว ลงมือแก้จริงพร้อมเทสต์ ไม่หยุดแค่เสนอแผน รักษา Undo งานแก้มือ การเปิดไฟล์เก่า และการทำงานต่อโดยไม่ส่งข้อมูลเอง งดสมาชิก ระบบเครดิตและรูปแบบ export ใหม่ ใช้ mock สำหรับคลาวด์ ห้ามใช้ Google จริงโดยไม่มีคำสั่งเฉพาะ ไม่ commit หรือ push เว้นแต่สั่ง

ทดสอบตาม PLAN.md และ README อัปเดต STATUS.md กับ docs/verification ระบุไฟล์ที่เปลี่ยน ผลจริง ข้อจำกัด และรหัสถัดไป หากพบว่าบางข้อทำแล้วให้พิสูจน์ด้วยเทสต์ก่อนข้าม
```

## ต่อจากผลวันที่ 27 ธ.ค. 2026

```text
อ่าน docs/comic-translate/STATUS.md และ docs/verification/comic-translate-{0,oneocr,oneocr-1,oneocr-2,oneocr-3}.md ก่อน ฐาน 109 หน้าวัดแล้ว ทำ 1A แล้ว อ่าน docs/verification/comic-translate-1a.md ต่อด้วย 1B ตาม PLAN.md พัก OneOCR ไว้ที่ 0-OCR.3 อย่าเปิดแปลสดเอง หากฉันสั่งให้ไปทาง OCR ก่อน มีระบบเตือนคอลัมน์ตกหล่นแล้วใน 0-OCR.1 ให้ตรวจ ja10-9, ja68-3 เทียบกับ ja47-1 และ ja50-4 ทดสอบกับข้อมูลอื่นที่ยังไม่ใช้วางเกณฑ์ก่อนตัดสินใจ ห้ามนำ E ไปแทน A ทั้งหมด
```

หากมี Moxzk-Private-Review.zip ให้แตกไว้ในโฟลเดอร์ส่วนตัวนอก Git แล้วอ่าน START-HERE.md ภายใน มีภาพญี่ปุ่น WebP และผลทดสอบส่วนตัวที่ไม่ส่งขึ้น GitHub การทำ 1B ใช้ชุดอังกฤษใน Git ได้ ชุด WebP จำเป็นเฉพาะงานที่ต้องเทียบญี่ปุ่นชุดเดิม ห้ามลบหรือแทนที่ภาพ PNG ใน repo เพื่อรันงานนี้


## ต่อท้ายเพื่อเทียบ OneOCR อย่างเดียว

```text
ทำ baseline 0 เฉพาะส่วนจำเป็นและงาน 0-OCR ตาม ONEOCR.md ให้ครบ O1–O5 ฉันใช้ OneOCR เป็นหลัก ตรวจ Python ที่ล็อกไว้ก่อน ดูการหากรอบภาพ ตัดบรรทัด จับคู่ เรียงแนวตั้ง แยกฟุริงานะและรวมข้อความของเขา เทียบกับ Moxzk โดยตั้ง OneOCR โดยตรง ตรวจแยกผลดิบ ผลจากตัวช่วยจีน การกรองคำสั้น การกลับสี และข้อความที่จะส่งแปล ใช้ภาพชุดเดียวกัน ตรวจทั้งกรอบอัตโนมัติและกรอบที่ตรึงไว้

ถ้ารัน Comic Translate Desktop แบบ local ได้ ให้ยืนยันรุ่นและตัวเลือก OneOCR แล้วเทียบผลจริงด้วย ถ้ายืนยันไม่ได้ ให้แยกช่องนี้ว่ารอตรวจและทำชุดอื่นต่อ ห้ามอ้างว่า PPOCR หรือ Microsoft Azure เป็น OneOCR ทำต้นแบบ C# ในส่วนทดสอบและวัดผลทีละปัจจัย สร้างหน้าภาพเปรียบเทียบพร้อมเลขกรอบ ข้อความดิบ ข้อความสุดท้าย คะแนน และเวลาที่ใช้ ระบุจุดแรกที่ทำให้คำหายหรือเรียงผิด พร้อมจัดลำดับสิ่งที่ควรแก้ บันทึกผลและอัปเดต STATUS.md หยุดที่รายงานก่อนเปลี่ยนพฤติกรรมแอป ไม่ส่งภาพออกคลาวด์
```

## ต่อท้ายเพื่อทำระยะ 1 ทั้งชุด

```text
ต่อจาก 1A ที่ทำเสร็จแล้ว ทำ 1B–1D ตาม PLAN.md โดยทดสอบสอง patch ซ้อนและ Undo ซ้ำหลังทำแผงแปรง ใช้ test_free_text_outline_mask.py สร้างเทสต์ C# ก่อนปรับ mask เปรียบเทียบขอบที่เหลือและลายเส้นที่เสีย ตรวจคราบผ่าน Review เดิม ส่งภาพก่อนหลังกับผลการเปิดใหม่และ export หยุดขอบเขตที่ระยะ 1
```

## ต่อท้ายเพื่อทำระยะ 2 ทั้งชุด

```text
ทำ 2A–2D ตาม PLAN.md ตรวจผล 1A ก่อนเชื่อมสถานะ Clean เริ่มจากแก้ OCR หลังแปลแล้วเลือกใช้คำเดิมหรือแปลใหม่ ให้ปุ่มทำงานต่อเลือกเฉพาะงานขาด ทดสอบกรอบ A–E ด้วย mock และบันทึก ID ที่ถูกเขียนจริง ทดสอบแทรก ลบ ย้าย หยุด ทำต่อ recovery การแก้มือและภาพเสียปนดี ห้ามเริ่ม cloud ตอนเปิดไฟล์ สรุปผลและหยุดที่ระยะ 2
```

## ต่อท้ายเพื่อทำระยะ 3 ทั้งชุด

```text
ทำ 3A–3D ตาม PLAN.md เริ่มมุมมือกับการเลือกและ export ให้ตรงกัน ทำ Fit ไทยแล้วจึงคำนวณมุมจาก polygon ตรวจญี่ปุ่นแนวตั้งและการคงมุมมือในงานแปลใหม่ วัดงานวิเคราะห์บอลลูนที่ซ้ำจริงก่อนเพิ่ม cache เทียบผลเปิดปิดด้วยภาพและเวลา ถ้าไม่คุ้มให้คงทางเดิมพร้อมหลักฐาน สรุปผลทั้งสามระยะจากสิ่งที่ตรวจได้
```

## ก่อนย้ายเซสชันครั้งถัดไป

```text
ตรวจ git status และ diff ของงานนี้ อัปเดต docs/comic-translate/STATUS.md ตามแบบ ระบุไฟล์ใหม่ที่ Git ยังไม่ติดตาม เทสต์ที่ผ่านและยังค้าง สรุปคำสั่งเริ่มรอบถัดไปหนึ่งชุด ถ้าต้องย้ายเครื่องสร้าง ZIP ส่งต่อฉบับใหม่จากเอกสารล่าสุด โค้ดอ้างอิงเดิม และสำเนาเฉพาะการแก้ของงานนี้ที่ยังไม่อยู่บน remote พร้อม revision ฐานและ checksum ห้ามรวม .env คีย์ ข้อมูลผู้ใช้ recovery หรือการแก้ที่ไม่เกี่ยวข้อง ตรวจแตก ZIP ก่อนส่งลิงก์
```


## เมื่อต้องการต่อยอด OneOCR หลัง 0-OCR.2

```text
อ่าน AGENTS.md, docs/comic-translate/STATUS.md และ docs/verification/comic-translate-oneocr-2.md ตรวจว่า checkout มี OneOcrRetry.cs แล้ว ถ้าขาดให้อ่านวิธีใช้ study.patch ด้านบน เก็บ baseline-ocr1.patch ไว้สำหรับสร้างฐานเทียบใน checkout แยกเท่านั้น เปิด artifacts/comic-translate/oneocr-2/index.html ในเครื่องที่รันผล ตรวจ en05-9, en05-13, en11-3 และ ja38-7 เทียบกับกรณีไม่เสนอ en23-16, ja27-5 และ ja72-7 วัดกับภาพชุดอื่นก่อนปรับเกณฑ์ ตรวจว่าไม่มีผลทับข้อความเดิมเองและ Undo ได้ รันชุดอังกฤษและญี่ปุ่นเดิมซ้ำแยกโฟลเดอร์ เก็บผลก่อนและหลังพร้อมภาพ ไม่เรียกแปลออนไลน์ ไม่ทำระบบสมาชิกหรือเพิ่มรูปแบบ export
```


## ทำต่อหลัง 0-OCR.3

```text
อ่าน AGENTS.md, docs/comic-translate/STATUS.md และ docs/verification/comic-translate-oneocr-3.md ตรวจว่ามี GroupVertical ใน OneOcrNative.cs แล้ว หากย้ายเครื่อง ใช้ study.patch ล่าสุดกับฐาน cbfa4570 เพียงชุดเดียว ไฟล์ baseline-ocr1.patch และ baseline-ocr2.patch สำหรับสร้างผลเก่าใน checkout แยกเท่านั้น เปิด artifacts/comic-translate/oneocr-3/index.html ที่เครื่องทดสอบ ดู ja12-13, ja17-8, ja63-5 และ ja68-2 เทียบกับ ja33-5, ja47-1 และ ja50-4 หากทำ OCR ต่อ ให้ตรวจเครื่องหมายจุดแนวตั้งและคำสั้นที่หลุดในคอลัมน์คะแนนต่ำด้วยภาพชุดอื่นก่อนเปลี่ยนเกณฑ์ อย่าแทน : ทั้งระบบ รักษาการตรวจร่าง Undo และผลผู้ใช้เดิม ทดสอบซ้ำครบชุด แยกผลลงโฟลเดอร์ใหม่ ไม่แปลออนไลน์ ไม่เพิ่มระบบสมาชิกหรือ export
```
