# Phase 1B · ปรับแปรงใกล้ภาพ

ตรวจ 28 ธ.ค. 2026 บน Windows x64 สาขา main ฐาน 0ee1967c ใช้ .NET SDK 10.0.403 และ Avalonia 12.1.5

## วิธีใช้

เลือกทาสีด้วย B ยางลบด้วย E หรือคืนภาพจาก Clean ในแผงเก็บรอยภาพ กดชื่อเครื่องมือเหนือแถบซูมเพื่อเปิดแผง สลับเครื่องมือและปรับขนาด ความแข็งขอบ และความทึบได้แม้ซ่อน Inspector ด้วย F11 โหมดคืนภาพเลือกชั้นแรกที่แตะหรือทุกชั้น Clean ได้ ลูกศรย้ายแผงไปอีกฝั่งเมื่อบังภาพ

กด Enter ในช่องตัวเลขเพื่อกลับไปวาด กด Esc บน Canvas เมื่อเปิดแผงเพื่อพับโดยยังใช้เครื่องมือเดิมได้ ขณะลาก Esc ยกเลิกเส้นตามเดิม ปรับค่าและย้ายแผงไม่เพิ่มประวัติเอกสาร

## ที่มาและการเชื่อมต่อ

ตรวจ [drawing_manager.py](https://github.com/ogkalu2/comic-translate/blob/bafc1af7664b0466cd95f6176b4097853ef84382/app/ui/canvas/drawing_manager.py) ตั้งแต่ start_stroke ถึง erase_at และ [patch_manager.py](https://github.com/ogkalu2/comic-translate/blob/bafc1af7664b0466cd95f6176b4097853ef84382/app/ui/canvas/webtoons/scene_items/patch_manager.py) ที่ load_patches ใช้แนวคิดหนึ่งคำสั่งต่อเส้นและแยกชั้นรายหน้า ต้นทางมีขนาดแปรงกับยางลบแยกกัน ใน Moxzk ใช้เส้นผ่านศูนย์กลางเดียวในพิกัดภาพผ่าน Inspector และคง PaintStroke เดิม

MainWindow.axaml และ MainWindow.Paint.cs ผูกค่าแผงเข้ากับ Inspector และเรียกเครื่องมือเดิม MainWindow.axaml.cs ดูแลคีย์เมื่อเปิดแผง MainWindow.WorkspaceMemory.cs เก็บ BrushOnRight เฉพาะเครื่อง ใช้การจัดชิดขอบของ Avalonia เพื่อให้ตำแหน่งตามขนาด Canvas โดยไม่เก็บพิกัดจอ ไม่เปลี่ยนไฟล์ .moxzk หรือการส่งออก

## ผลตรวจ

- ./scripts/build.ps1 ผ่าน รวม smoke tests ทั้งชุดและ publish Windows x64 ตรวจ Moxzk.Desktop.exe และ Moxzk.Mcp.exe ใน artifacts/build/latest ได้ build 1592.g0ee1967c.dirty ดู artifacts/build/build.log และ artifacts/brush/release.log
- ภาพเปรียบเทียบในเครื่องอยู่ที่ `artifacts/brush/index.html` เปิดพร้อมโฟลเดอร์ before, after และ win32c
- PaintChecks ผ่านก่อนและหลังแก้ ทดสอบเพิ่มด้วย Avalonia Headless ทั้งสลับสามเครื่องมือ คลิกคืนทุกชั้น พิมพ์ 37 px แล้ว Enter เลื่อนค่าและแก้ตัวเลขสองทางเมื่อซ่อน Inspector ตรวจตำแหน่งประวัติและ revision คงเดิม ตรวจ I, Alt, Esc, Undo/Redo, คืนภาพที่ตัวคูณซูม 0.8 และ 1.6 บันทึก เปิดใหม่ และเทียบ PNG กับ ZIP
- ปรับหน้าต่างเดียวกันเป็น 1100×650 และ 1920×1080 ที่ 100% และ 150% ผ่าน Headless ครบสี่กรณี ตรวจแผงอยู่ใน Canvas เหนือแถบซูม ปุ่มทำงานหลักอยู่แยกจาก Canvas ภาพ 150% มีขนาด 1650×975 และ 2880×1620 พิกเซล
- Restore หน้าอังกฤษ 1 และ 5 จากสำเนาที่ตรวจ SHA256 แล้ว ภาพต้นฉบับ ก่อนคืน คืนชั้นเดียว และคืนทุกชั้น ตรงกันทุกไบต์ทั้ง 8 PNG ระหว่าง restore-before และ restore-after ภาพ paint-export.png ตรงกันด้วย
- WorkspaceNativeChecks บน Windows 100% ใช้หน้าต่างจริงและส่งข้อความเมาส์กับคีย์ผ่าน Win32 ตรวจ B/E, F11, เปิดแผงและย้ายฝั่ง เอกสารยังสะอาด ทดสอบบันทึกและเปิดใหม่ 31 หน้า รอบแรกที่คลิกทันทีหลังเปลี่ยน layout เคยคลิกทะลุถึงภาพในสำเนาทดสอบ จึงรอให้ hit test ตรงปุ่มก่อนส่งข้อความ หลังปรับผ่านสามรอบติดกันใน win32c, win32d และ win32e
- เครื่องมีจอเดียว ยังไม่ได้ลองย้ายข้ามจอจริงหรือใช้เมาส์กายภาพ ไม่ได้เรียกแปลสด

## ทำซ้ำ

เตรียมสำเนา 0/en01 และ 0/en05 ตาม [1A](comic-translate-1a.md) เลือกโฟลเดอร์ใหม่สำหรับการทดสอบ Windows แต่ละรอบ

```powershell
$env:DOTNET_ROOT = "$HOME/.dotnet"
dotnet build tests/Moxzk.Smoke -c Release -p:RestoreLockedMode=true -warnaserror -o artifacts/brush-ui
$smoke = "./artifacts/brush-ui/Moxzk.Smoke.exe"
& $smoke --paint artifacts/brush/after
& $smoke --restore artifacts/brush/restore-after
$folder = "artifacts/brush/native-$([guid]::NewGuid())"
& $smoke --workspace-native $folder save
& $smoke --workspace-native $folder restore
./scripts/build.ps1
```
