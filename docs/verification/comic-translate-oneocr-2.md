# Phase 0-OCR.2 · อ่านซ้ำจากภาพปรับแล้ว

ตรวจ 27 ธ.ค. 2026 บน Windows ด้วย OneOCR ในเครื่อง เทียบกับ [0-OCR.1](comic-translate-oneocr-1.md) เปิด artifacts/comic-translate/oneocr-2/index.html ได้แบบออฟไลน์ ไฟล์นี้มีภาพตัดจากชุดส่วนตัว

| ชุด | หน้า | กรอบ | อ่านซ้ำเพิ่ม | เสนอ | ไม่เสนอหลังอ่านซ้ำ |
|---|---:|---:|---:|---:|---:|
| อังกฤษ | 31 | 341 | 16 | 5 | 11 |
| ญี่ปุ่น | 78 | 576 | 20 | 1 | 19 |

ภาพต้นทางตรง SHA-256 เดิม กรอบ ภาพตัด บรรทัดดิบและข้อความตั้งต้นตรงกันทั้ง 917 กรอบ ข้อเสนอคืนคอลัมน์เดิม 9 กรอบยังอยู่ จำนวนครั้งที่เรียก OneOCR รวมการกลับสีเดิมเพิ่มจาก 1,019 เป็น 1,055 (+3.5%) ยังไม่ได้แยกวัดเวลาเพิ่ม

## ผลที่ตรวจจากภาพ

- en03-3 และ en11-5 อ่าน HUH3! และ HAH2! เป็น HUH ?! และ HAH ?!
- en05-9 ลดเส้นที่พาดตัวอักษร ได้ IT! กลับมาหลัง TO SHUT
- en05-13 เพิ่มความหนาเส้น อ่าน SOOOO / BOOOOO / OOORED. แทน B000OO / OOORED. คะแนนรอบสองเพียง 0.51 ควรดูภาพก่อนรับ
- en11-3 และ ja38-7 เดิมว่าง ได้ HUH ?! และ へへ
- ทั้งหกตรงกับที่ถอดจากภาพเมื่อไม่นับช่องว่างและการขึ้นบรรทัดใหม่ ใช้ภาพชุดนี้พัฒนากฎด้วย จึงยังประเมินความแม่นยำกับเรื่องอื่นไม่ได้ อีก 30 กรอบไม่เสนอ เช่น en14-4 อ่าน Vah คะแนนต่ำ และ ja27-5 อ่าน 小 ตัวเดียว ยังไม่ได้แก้ข้อความญี่ปุ่นที่ผิดแต่คะแนนสูงหรือหมุนภาพเอียงทั่วไป

## พฤติกรรม

OneOcrRetry.Select จำกัดขนาดแต่ละด้าน 20–640 px พื้นที่ไม่เกิน 120,000 px ข้ามเมื่อมีข้อเสนอคอลัมน์หรือคะแนนเฉลี่ยตั้งแต่ 0.83 เลือกจากกรอบว่าง รูปแบบตัวเลขปนคำและเครื่องหมาย คานะปนตัวละตินหรือเครื่องหมายบางชนิด และข้อความหลายบรรทัดนอกบอลลูน ปรับบนสำเนาขาวดำไล่เทา ขยายสองเท่า เติมขอบขาว 16 px แล้วอ่านเพิ่มครั้งเดียวตามวิธีที่เลือก รอบนี้ขยายอย่างเดียว 20 ลดความหนา 13 เพิ่มความหนา 1 ลดเส้นแนวนอน 2

OneOcrRetry.Offer ตรวจคะแนนและความสอดคล้องของข้อความตามวิธีที่ใช้ เช่น เช็กส่วนท้ายโดยเทียบ 0 กับ O แต่ผลเสนอใช้ข้อความจาก OneOCR โดยตรง ในหน้าตรวจใช้ปุ่ม “ดูผลอ่านซ้ำจากภาพปรับแล้ว” สลับร่างก่อนยืนยัน โหมดผู้ช่วยเก็บไว้ให้ตรวจได้ ไม่มีการเปลี่ยนภาพต้นฉบับ หน้ากาก Clean หรือเวอร์ชัน .moxzk

## รันซ้ำ

ใช้ 0/fixtures.sha256 และ oneocr-1 จากเครื่องเดิมใต้ artifacts/comic-translate ถ้าต้องสร้างฐานใหม่ ใช้ baseline-ocr1.patch ใน ZIP กับ checkout แยกที่ cbfa4570 ตามขั้นตอน 0-OCR.1 ส่วน checkout ปัจจุบันใช้ study.patch อย่างเดียว เตรียมชุดภาพและโมเดลตาม Phase 0 เก็บผลเก่าแยกก่อนรัน เพราะ read ข้ามหน้าที่มีผลแล้ว

```powershell
$env:DOTNET_ROOT = "$HOME/.dotnet"
& "$env:DOTNET_ROOT/dotnet.exe" build tests/Moxzk.Smoke -c Release -p:RestoreLockedMode=true -warnaserror -o artifacts/ocr2-ui
if ($LASTEXITCODE) { throw 'Build failed' }
$env:MOXZK_STUDY_OUTPUT = "artifacts/comic-translate/oneocr-2"
foreach ($mode in 'read','accept') {
    & ./artifacts/ocr2-ui/Moxzk.Smoke.exe --oneocr-study $mode
    if ($LASTEXITCODE) { throw "Failed $mode" }
}
& ./artifacts/ocr2-ui/Moxzk.Smoke.exe --retry-checks "$env:MOXZK_STUDY_OUTPUT/ui"
if ($LASTEXITCODE) { throw 'Retry check failed' }
& ./artifacts/ocr2-ui/Moxzk.Smoke.exe --column-checks "$env:MOXZK_STUDY_OUTPUT/columns"
if ($LASTEXITCODE) { throw 'Column check failed' }
Remove-Item Env:MOXZK_STUDY_OUTPUT
python -X utf8 scripts/oneocr-retry.py
```

ตรวจการรับบนสำเนา ข้อความที่เตรียมส่งแปลและ Undo ตรวจ Avalonia Headless ทั้งเดี่ยว คิว ผู้ช่วย ยกเลิก แก้มือ ป้องกันผลเก่า บันทึกและเปิดใหม่ ตรวจหน้า HTML ด้วย Chrome Headless ทั้งตัวกรอง ค้นหา เลื่อนกรอบและสลับผล ยังไม่ได้ทดสอบเมาส์จริงบนจอหรือเรียกแปลออนไลน์
