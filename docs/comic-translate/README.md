# Moxzk • แผนพัฒนาจาก Comic Translate

ข้อเสนอ ณ 27 ธ.ค. 2026 บน main ของ [Moxzk2](https://github.com/sathidpong01/Moxzk2/tree/cbfa4570908202ed4486a29f07797f2a75e9dab4) ที่ cbfa4570908202ed4486a29f07797f2a75e9dab4 มีเครื่องมือวัดและผล Phase 0 กับ 0-OCR ตาม STATUS.md เพิ่ม [การตรวจคอลัมน์ตกหล่น](../verification/comic-translate-oneocr-1.md) โดยเลือกคืนได้เอง และ [อ่านซ้ำเฉพาะกรอบที่มีปัญหา](../verification/comic-translate-oneocr-2.md) รวมถึง [จัดกลุ่มและเรียงข้อความญี่ปุ่น](../verification/comic-translate-oneocr-3.md) และ [คืนภาพจาก Clean](../verification/comic-translate-1a.md) กติกาที่เจ้าของอนุมัติใน AGENTS.md และ docs/APP_FLOW.md มีผลก่อนข้อเสนอ

**เริ่มต่อ** เปิด [PROMPTS.md](PROMPTS.md) แล้วใช้ข้อความเริ่มงานพร้อมรหัสใน [PLAN.md](PLAN.md) ดูจุดหยุดล่าสุดใน [STATUS.md](STATUS.md) ทุกครั้ง

**ผลที่มีแล้ว** อ่าน [baseline](../verification/comic-translate-0.md) และ [ผลเทียบ OneOCR](../verification/comic-translate-oneocr.md) เจ้าของใช้ OneOCR เป็นหลัก แยกการตรวจจับ การตัดภาพ การอ่าน การจัดบรรทัด และผลที่ส่งแปลออกจากกัน

## ต้นทางที่ตรวจแล้ว

- ใช้ [Python main ที่ล็อกไว้](https://github.com/ogkalu2/comic-translate/tree/bafc1af7664b0466cd95f6176b4097853ef84382) ที่ bafc1af7664b0466cd95f6176b4097853ef84382 ตามไฟล์ใน SOURCES.txt เครื่องเดิมมี sparse checkout ใน artifacts/reference/comic-translate อยู่ในรายการที่ Git ข้าม
- [Release 3.0.0](https://github.com/ogkalu2/comic-translate/releases/tag/v3.0.0) ระบุ Restore, movable controls, linked editing, Finish และ rotated lettering ส่วน [3.0.2](https://github.com/ogkalu2/comic-translate/releases/tag/v3.0.2) ระบุการทำต่อ [3.0.3](https://github.com/ogkalu2/comic-translate/releases/tag/v3.0.3) ระบุการเตือนภาพเสีย และ [3.1.0](https://github.com/ogkalu2/comic-translate/releases/tag/v3.1.0) ระบุ OCR และ recovery
- ตรวจด้วย git rev-parse v3.1.0 ได้ 8977b91a4f7a40c3917c5a268e9e7d78e1d818da ซึ่งเป็น commit 10 ก.ย. 2026 ก่อนการแก้ Clean ในเดือน ต.ค. อย่าใช้ tag นี้แทน snapshot ด้านบน และอย่าอนุมานว่าซอร์ส Python ตรงกับ Desktop 3.x ทุกจุด
- ศึกษา logic และตัวอย่างทดสอบ แล้วเขียน C# ตามโครงสร้างของ Moxzk ไม่รันหรือติดตั้ง Python ต้นทางในแอป ชุดย้ายเครื่องเก็บไฟล์อ้างอิงเดิมกับ LICENSE (Apache-2.0) ถ้าดัดแปลงเนื้อโค้ดโดยตรงให้เก็บที่มา ข้อความสิทธิ์ ระบุไฟล์ที่แก้ และตรวจ NOTICE กับเงื่อนไขไฟล์นั้นก่อนแจกจ่าย

## แผนที่อ้างอิง

เส้นทาง Python ด้านล่างอยู่ใน snapshot ส่วนเส้นทาง C# เริ่มที่ src/Moxzk.Desktop เว้นแต่ระบุอื่น

| งาน | หลักฐานจากต้นทาง | จุดเชื่อม Moxzk และข้อจำกัด |
|---|---|---|
| 1A–B คืนภาพและแปรง | app/ui/canvas/drawing_manager.py ดู start_stroke ถึง end_stroke และ erase_at ส่วน app/ui/canvas/webtoons/scene_items/patch_manager.py ดู load_patches | Controls/PageCanvas.Paint.cs, Imaging/PaintStroke.cs, Imaging/PatchDrawing.cs, MainWindow.Paint.cs ดูวิธีรับอินพุตและจัดชั้นเท่านั้น ยังไม่พบโค้ด Restore 3.x ตรงตัว |
| 1C ขอบหนา | [การแก้พร้อมเทสต์](https://github.com/ogkalu2/comic-translate/commit/48510dd129c359e69d284819414a879f8ce5ef96) modules/utils/image_utils.py ใน build_block_mask_data และ tests/test_free_text_outline_mask.py | Cleaning/CleanMaskSuggestion.cs ขยาย SFX ตามขนาด 2–8 px กรณีทั่วไปในทางเดินนี้ 2 px ตรวจขอบ crop และขั้น refine ด้วย |
| 1D ตรวจคราบ | pipeline/inpainting.py และ modules/utils/image_utils.py ดูการจำกัด mask | Cleaning/ResidualInk.cs และ LocalClean.cs มี Refine, RepairDialogue และ Damaged แล้ว การเพิ่ม Review เป็นข้อเสนอของเรา |
| 2A–C แก้ต้นฉบับและทำต่อ | app/controllers/batch_report.py ดูรายงานและ pipeline/batch_processor.py ดูลำดับงาน รายละเอียดสถานะรายกรอบอิงบันทึกรุ่น | Editing/EditorDocument.cs ใน UpdateSource, Editing/PageTranslation.cs, Processing/WorkflowRun.cs, MainWindow.Automation.Steps.cs, Persistence/WorkflowCache.cs ออกแบบตามสิทธิ์การเขียนของเรา |
| 2D ภาพเสีย | อิงบันทึกรุ่น 3.0.3 | Imaging/ImageImport.cs มีขีดจำกัด 64 MiB ที่ ReadAsync และ decode อยู่แล้ว ตรวจผู้เรียกก่อนเพิ่มงาน |
| 3A–C หมุนและ Fit | modules/detection/utils/geometry.py ใน calculate_polygon_angle, modules/utils/textblock.py, pipeline/batch_processor.py ที่ rotation=blk.angle, app/ui/canvas/save_renderer.py ที่ setRotation | Controls/PageCanvas.cs, MainWindow.Lettering.cs, Imaging/AutomaticLettering.cs, Imaging/ThaiBalloonLayout.cs, Imaging/PageExport.cs พบวิธีวัดมุมและส่งมุมไปวาด แต่ยังไม่ยืนยันเส้นทาง Auto ทั้งชุดใน Desktop |
| 3D ลดงานซ้ำ | [การใช้ผลร่วมกัน](https://github.com/ogkalu2/comic-translate/commit/b60f15e8468f85a83245d2b1019a44a21485ea72) PreparedBlockMasks.bubble_segmentation, modules/utils/bubble_segmentation.py, pipeline/inpainting.py และ tests/test_bubble_segmentation_reuse.py | วัด Cleaning/FlatBalloonFill.cs, LocalClean.cs และ Imaging/BalloonSafeArea.cs ก่อน ผลการแยกบอลลูนกับพื้นที่ปลอดภัยสำหรับวางอักษรอาจคนละความหมาย |

## เตรียมแหล่งอ้างอิงบนเครื่องใหม่

ถ้ามี ZIP แตกแล้วอ่าน reference/comic-translate ได้ทันที ตรวจ SHA256SUMS.txt จากรากที่แตกไฟล์ด้วยคำสั่งใน PROMPTS.md หากมีเฉพาะเอกสาร ให้รันจากราก Moxzk ใน PowerShell โดยใช้ปลายทางใหม่เท่านั้น

```powershell
$ref = 'artifacts/reference/comic-translate'
$pin = 'bafc1af7664b0466cd95f6176b4097853ef84382'
if (Test-Path $ref) { throw 'ตรวจ HEAD และ status ของสำเนาที่มีอยู่ หรือใช้โฟลเดอร์ใหม่' }
git clone --filter=blob:none --no-checkout --single-branch --branch main https://github.com/ogkalu2/comic-translate.git $ref
if ($LASTEXITCODE) { throw 'clone failed' }
git -C $ref sparse-checkout set modules pipeline app tests
if ($LASTEXITCODE) { throw 'sparse checkout failed' }
git -C $ref checkout --detach $pin
if ($LASTEXITCODE -or (git -C $ref rev-parse HEAD) -ne $pin) { throw 'wrong revision' }
git -C $ref status --short
```

ถ้าดึง commit ไม่ได้ ให้ใช้ไฟล์ที่ตรวจ checksum ผ่านใน ZIP ระบุข้อจำกัดหากขาดไฟล์ ห้ามใช้ main ล่าสุดแทนโดยเงียบ ๆ การเปลี่ยนเครื่องไม่ต้องใช้ .env, โทเคน, recovery หรือรูปงานส่วนตัวจากเครื่องเดิม
