# ตรวจ Workspace Memory และ Focus Mode ใน Windows

13 ธันวาคม 2026 · main ที่ f046b363 พร้อมการแก้ไขใน worktree · .NET SDK ตาม global.json และ Avalonia 12.1.5 · ดู [แผน](../UI_REDESIGN_PLAN.md)

## สถานะที่เก็บ

ไฟล์ `%LOCALAPPDATA%\Moxzk\Avalonia\workspace.json` แยกจากโปรไฟล์ Google และไฟล์ .moxzk เขียนหลังการเปลี่ยนแปลงสงบ 450 ms และรอการเขียนครั้งสุดท้ายเมื่อปิดปกติ เก็บประวัติมุมมองไม่เกิน 100 เส้นทาง ใช้แฮชของเส้นทางเต็มกับ PageId และตำแหน่งกลางภาพในพิกัดหน้าต้นฉบับ สเกล 0 หมายถึง Fit ย้ายหรือเปลี่ยนชื่อไฟล์แล้วจะเริ่มประวัติที่เส้นทางใหม่ เปิด .moxzk ด้วยตนเองตามเดิม

## ผลตรวจ

- เก็บภาพฐานจาก smoke ก่อนเปลี่ยนที่ `artifacts/workspace-l0-checks` ตัวอย่าง `ui-empty.png` และ `workspace-floating-pages.png` การ publish รอบฐานถูกขัดจังหวะจากการแก้ AXAML ระหว่างทำงาน จึงใช้เฉพาะหลักฐาน smoke ของรอบนั้น
- [PageManagementChecks](../../tests/Moxzk.Smoke/PageManagementChecks.cs) ทดสอบไฟล์ค่าเสีย หน้าว่าง ปิดซ้าย เลือก Layers พับตัวอักษร เข้าออก F11 ปิดขณะโฟกัส เปิดหน้าต่างใหม่ เปิดไฟล์เดิม และซ่อนขวาขณะเลือก Search แล้วกางกลับ ตรวจ Undo และความสะอาดของเอกสารตามขอบเขตของชุดทดสอบ
- พบและแก้กรณีแผงลอยขึ้นขณะคืนรางใต้เมาส์ที่นิ่ง และกรณี Canvas เคลื่อนเมื่อเปลี่ยนจากหน้าว่างเป็นหน้าที่มีภาพ ทดสอบแผงลอยด้วยเมาส์ เลื่อน คลิกหน้า ปิดด้วย Esc และออกนอกแผง รวมถึงลากวาง
- [WorkspaceNativeChecks](../../tests/Moxzk.Smoke/WorkspaceNativeChecks.cs) รันแยกสองโปรเซส Windows โดยใช้ MainWindow กับที่เก็บทดสอบและตัวปิดกั้น cloud โหลดชุด Image English ทั้ง 31 หน้า บันทึกสำเนา มาที่หน้า 20 ซูม 100% ตั้งแผง 190 และ 375 เลือก Layers เปิดตั้งค่าหมวดการทำงาน ปิดโปรแกรมขณะโฟกัส เปิดอีกโปรเซสและโหลดสำเนา ตรวจหน้าที่เลือก สเกล ความกว้างแผงและหน้าต่าง แท็บ หมวด และสถานะบันทึก ภาพอยู่ใน `artifacts/workspace-native-ca70ac` ชื่อ empty, layers, focus, restored และ settings
- ทดสอบ `--guided-workspace` กับหน้า 1, 10, 20, 31 โดยตรวจ Detect แยกจากรอบ guided ที่จำลองการประมวลผล ตรวจ toolbar, F6, การแก้กรอบและ Undo, เปิดงานซ้ำ และ rendering ใน `artifacts/workspace-guided-86b91a` ตรวจ `--search`, `--layers`, `--story` และ `--editor-only` แยกด้วย
- [SearchChecks](../../tests/Moxzk.Smoke/SearchChecks.cs) เปลี่ยนเกณฑ์เมื่อเปิดไฟล์ใหม่ตามข้อกำหนดจำแท็บ ยืนยันว่าแท็บ Search เปิดอยู่และคำค้น คำแทนที่ รวมทั้งผลลัพธ์เดิมถูกล้าง

## ตรวจซ้ำ

ใช้ PowerShell จากรากโปรเจกต์ สร้างโฟลเดอร์ทดสอบใหม่ต่อรอบ ทั้งสองโปรเซสใช้โฟลเดอร์เดียวกัน

```powershell
$run = Join-Path 'artifacts' ('workspace-native-' + [guid]::NewGuid().ToString('N'))
dotnet run --project tests/Moxzk.Smoke -c Release -- --workspace-native $run save
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --workspace-native $run restore
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --page-management artifacts/workspace-pages
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --guided-workspace "$run-guided"
```

## ขอบเขตที่ยังไม่ได้ยืนยัน

ยังไม่ได้เปลี่ยน DPI หรือถอดจอจริง ตรวจการย่อ/ขยายทุกกรณี จับเวลาเฟรมเทียบฐาน หรือทดสอบการปิด animation ของ Windows ด้วยตนเอง ยังไม่ได้ทดสอบทุกชุดของการสลับแท็บระหว่าง Review และการพิมพ์ด้วย IME จริง การเปิดทั้งบทใช้ตรวจพื้นที่ทำงานและการเปิดไฟล์ ไม่มีการแปล 31 หน้าผ่าน Google จริง
