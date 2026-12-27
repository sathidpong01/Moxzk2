# Phase 1A · คืนภาพจาก Clean บน Canvas

ตรวจ 27 ธ.ค. 2026 บน Windows ใช้หน้าอังกฤษ 1 และ 5 จากสำเนา Phase 0 และภาพทดสอบสังเคราะห์

## วิธีใช้

เปิดแผงเก็บรอยภาพ เลือกไอคอนลูกศรวนข้างยางลบ ลากบนรอยที่ต้องการคืน แปรงใช้ขนาด ความแข็ง และความทึบเดียวกับ Paint เมื่อแตะชั้น Clean แรกแล้วจะล็อกชั้นนั้นตลอดเส้น ถ้าแปรงแตะซ้อนกันจะเลือกชั้นบนก่อน เปิด “คืนทุกชั้น Clean” เมื่อต้องการคืนภาพข้ามชั้นและรอยต่อ ปุ่มตาดูภาพก่อนทาสีช่วยเช็กกรณีสีทับอยู่ Escape ยกเลิกระหว่างลาก Ctrl+Z ย้อนหนึ่งเส้น

ทดสอบอ้างอิง [drawing_manager.py](https://github.com/ogkalu2/comic-translate/blob/bafc1af7664b0466cd95f6176b4097853ef84382/app/ui/canvas/drawing_manager.py) และ [patch_manager.py](https://github.com/ogkalu2/comic-translate/blob/bafc1af7664b0466cd95f6176b4097853ef84382/app/ui/canvas/webtoons/scene_items/patch_manager.py) เฉพาะวงจรการลากและจัดชั้น โค้ดคืนภาพเขียนใน Moxzk เอง

## ผลทดสอบ

เปิด artifacts/comic-translate/restore/index.html จากโฟลเดอร์เดียวกับรูปภาพ ทดสอบวงแปรง 60 px ความแข็งและความทึบเต็มที่ พิกเซลซ้อนนับเฉพาะจุดที่ alpha ของทั้งสองชั้นมากกว่าศูนย์ จำนวนที่เปลี่ยนเทียบสี RGB ของภาพหลัง Clean กับภาพหลังใช้แปรง

| กรอบ | จุดศูนย์กลาง | ซ้อน | เปลี่ยนเมื่อคืนชั้นเดียว | เปลี่ยนเมื่อคืนทุกชั้น |
|---|---|---:|---:|---:|
| en01-10/11 | 990,1490 | 5,606 | 2,692 | 2,703 |
| en05-8/10 | 615,1023 | 647 | 329 | 555 |

- ทั้งสี่ภาพเปลี่ยนเฉพาะวงแปรงและขอบเกลี่ย ระยะมากสุดจากกึ่งกลางถึงศูนย์กลางพิกเซลที่เปลี่ยนไม่เกิน 30.44 px หน้า 5 ที่จุดกึ่งกลางคืนชั้นเดียวยังเป็นสีขาว คืนทุกชั้นได้ RGB 212,212,212 เท่าต้นฉบับ
- ทดสอบการเลือกชั้นบน การเริ่มในพื้นที่ว่าง ลากเร็วข้ามชั้น เส้นย้อนทับที่ความทึบ 50% ขอบนุ่ม พื้นที่ว่างไม่สร้างประวัติ Undo/Redo และปฏิเสธ revision เก่า ใช้ LocalClean.GetTileBounds แบ่งภาพ 1,800 px ตรวจทั้งสองขอบของทุก tile
- ตรวจจริงผ่าน Avalonia Headless ที่ 1420×960 คลิกเครื่องมือและตัวเลือกทุกชั้น ดูพิกเซลระหว่างลาก ยกเลิก สลับซูมสองระดับ และตรวจการทาทับร่วมกับ Paint และ lettering ใช้เส้นทาง EndInteraction เดิมเพื่อยกเลิกเมื่อเสีย capture หรือเปลี่ยนหน้า ยังไม่ได้ลองเมาส์จริงหลาย DPI หรือจำลองการเสีย capture จากแอปอื่น
- ทดสอบบันทึกเปิดใหม่และโหลด checkpoint กู้คืน เทียบข้อมูล PNG ภาพพื้นหลังและผล PageExport.Render เทียบพิกเซลจาก CropPage ที่ OCR ใช้ ไม่ได้รันอ่านหรือแปลใหม่
- ใช้การลด alpha ด้วย DstOut บนสำเนา premultiplied ของชั้นเดิม วาดเส้นรวมจากต้นเส้นและเข้ารหัส PNG บน worker เมื่อปล่อยเมาส์ รักษา ID ขนาด ตำแหน่ง ลำดับ และชั้นโปร่งใสไว้เพื่อให้ HasMatchingPatch ยังตรงกับกรอบเดิม ตรวจ NeedsClean หลังเปิดใหม่กับทั้งสี่กรอบ ไม่มีการเพิ่มเวอร์ชัน .moxzk
- การป้องกัน Clean อัตโนมัติอาศัยขอบเขตและชุด tile ที่มีอยู่ กรอบที่ถูกย้ายหรือย่อขยายภายหลังอาจจับคู่ไม่ได้ ต้องตรวจใน 2B ยังไม่ได้วัดความลื่นบนหน้าที่ซ้อนหลายสิบชั้น ไม่ได้รันโมเดล Clean ใหม่

## ทำซ้ำ

ใช้ artifacts/comic-translate/0/en01 และ en05 ที่มี copy.moxzk ตาม [Phase 0](comic-translate-0.md)

```powershell
$env:DOTNET_ROOT = "$HOME/.dotnet"
& "$env:DOTNET_ROOT/dotnet.exe" build tests/Moxzk.Smoke -c Release -p:RestoreLockedMode=true -warnaserror -o artifacts/restore-ui
if ($LASTEXITCODE) { throw 'Build failed' }
& ./artifacts/restore-ui/Moxzk.Smoke.exe --restore artifacts/comic-translate/restore
if ($LASTEXITCODE) { throw 'Restore failed' }
& ./artifacts/restore-ui/Moxzk.Smoke.exe --paint artifacts/comic-translate/restore/ui
if ($LASTEXITCODE) { throw 'UI failed' }
Copy-Item scripts/restore-clean.html artifacts/comic-translate/restore/index.html
```

ตัวเลขในรายงานเป็นผลของการรันครั้งนี้ หากสร้าง Clean ชุดใหม่ให้ตรวจค่าพิกเซลก่อนนำตัวเลขกลับมาใช้
