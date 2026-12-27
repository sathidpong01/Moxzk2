# Moxzk

โปรแกรมแปลและจัดข้อความมังงะบน **Windows x64** ใช้หน้าจอภาษาไทย ตั้งแต่เพิ่มภาพทั้งตอน ตรวจกรอบคำพูด อ่านต้นฉบับ (OCR) แปล ลบข้อความเดิม (Clean) ไปจนถึงจัดภาษาไทยลงบอลลูนและส่งออก

รุ่น Avalonia อยู่ระหว่างพัฒนาบน `main` ถ้ามีชุด Portable ให้แตก ZIP ทั้งชุดแล้วเปิด `Moxzk.Desktop.exe` หากมีซอร์สโค้ดให้เริ่มที่ [Run](#run)

สำหรับผู้พัฒนาที่ย้ายเครื่องหรือเริ่มเซสชันใหม่ ดู [สถานะงาน](docs/comic-translate/STATUS.md) และ [Prompt ทำงานต่อ](docs/comic-translate/PROMPTS.md)

## เริ่มแปลหนึ่งตอน

1. เพิ่มภาพเรียงตามลำดับหน้า หรือเปิดโปรเจกต์เดิม ถ้าจะลองกับหน้าเดียวก่อน ให้เลือก **หน้านี้** บนแถบงาน แล้วค่อยเปลี่ยนเป็น **ทั้งเรื่อง** หรือ **เลือกหน้า…**
2. เลือกวิธีแปลตามตารางด้านล่าง ปุ่มหลักจะเปลี่ยนตามงานที่เหลือ เช่น **เริ่มงาน** หรือ **แปลด้วยผู้ช่วย 1 หน้า** ตรวจจำนวนหน้าก่อนกด
3. ตรวจผลบน Canvas เลือกกรอบเพื่อแก้ต้นฉบับหรือคำแปลใน Inspector ถ้าอยากตรวจกรอบก่อนส่งแปล ให้เปิด **ปรับขั้นตอน** แล้วตั้งขั้น **ตรวจกรอบ** เป็น **ทำแล้วหยุดให้ตรวจ**
4. ตรวจรอยลบและการตัดบรรทัด ใช้ **จัดไทยตามบอลลูน** เมื่อต้องการจัดคำแปลเดิมใหม่ คำสั่งนี้อาจย้ายกรอบที่เคยขยับเอง กด **Ctrl+Z** เพื่อย้อนทีละหน้า
5. บันทึกโปรเจกต์ไว้แก้ต่อ แล้วส่งออก **หน้านี้** เป็น PNG หรือ WebP และส่งออก **ทุกหน้า** เป็น ZIP (PNG หรือ WebP) ถ้ามีทั้งหน้าที่พร้อมและหน้าที่ยังค้าง จะเลือกส่งออกเฉพาะหน้าที่พร้อมได้

| วิธีทำงาน | เริ่มจากตรงไหน |
| --- | --- |
| ผู้ช่วยแปลผ่าน MCP | เปิด **ผู้ช่วยแปล** แล้วกด **แปลด้วยผู้ช่วย** ตามจำนวนหน้าที่เลือก แอปใช้ Antigravity CLI (`agy`) และรับผลกลับลงหน้าเดิม ถ้ายังไม่ได้ติดตั้ง ให้ทำตามหน้าต่างตั้งค่า ดู [คู่มือ MCP และ Antigravity](docs/MCP_INTEGRATION.md) |
| Google Gemini API | ปิดผู้ช่วยแปล เปิดการตั้งค่าด้วย **Ctrl+,** ใส่ Google API key แล้วเลือกโมเดล กลับมาเริ่มงานจากแถบงาน ตรวจตัวเลือกแนบภาพต้นฉบับเต็มหน้าก่อนส่ง |
| เตรียมงานในเครื่อง | จากเมนูข้างปุ่มผู้ช่วย เลือก **ตรวจกรอบและอ่านในเครื่อง** เพื่อเตรียมต้นฉบับก่อนแปล หรือใช้ **ทำขั้นเดียว** เพื่อแก้เฉพาะขั้นที่ต้องการ |

การตรวจกรอบ, OCR แบบ Local และ Clean ใช้โมเดลในเครื่อง ตรวจความพร้อมในหน้าตั้งค่า Local ได้ ส่วน Windows OneOCR ใช้ส่วนประกอบของ Snipping Tool และ [การเร่งด้วย NVIDIA GPU](docs/verification/optional-gpu.md) เป็นตัวเลือกสำหรับ Clean และ mask

## บันทึกและเปิดงานเดิม

- **`.mzk`** เป็นนามสกุลเริ่มต้นเมื่อบันทึกใหม่ เก็บภาพ กรอบ ต้นฉบับ คำแปล และงานแก้ไขที่บันทึกแล้ว การย้ายไฟล์ไปอีกเครื่องไม่พาประวัติ Undo คิวงาน หรือร่างที่ยังไม่ยืนยันไปด้วย
- **`.moxzk`** ยังเปิดได้ในรุ่น Avalonia ปัจจุบัน ถ้าต้องสลับกลับไปใช้รุ่นเก่า ให้เก็บสำเนาก่อนบันทึก เพราะรุ่นเก่าอาจอ่านข้อมูลใหม่ไม่ได้ ดู [รูปแบบโปรเจกต์](docs/PROJECT_FORMAT.md) และ [การกู้คืนงาน](docs/verification/recovery.md)
- **`.mxpr`** ใช้กับ [Moxzk Python/PySide](https://github.com/sathidpong01/Moxzk2/tree/legacy/python) ซึ่งเก็บไว้บนสาขา `legacy/python`

## Run

ใช้ Windows x64, PowerShell 7 และ .NET SDK **10.0.403** ตาม [global.json](global.json) ซึ่งปิดการเลือก SDK รุ่นอื่นไว้ โปรเจกต์ใช้ [Avalonia 12.1.5](Directory.Build.props) รันจากโฟลเดอร์หลักของ repo

```powershell
./scripts/build.ps1
./artifacts/build/latest/Moxzk.Desktop.exe
```

เปิดโปรเจกต์โดยตรงได้ด้วย `./artifacts/build/latest/Moxzk.Desktop.exe "D:\Work\chapter 1.mzk"`

สคริปต์หา SDK ที่ `%USERPROFILE%\.dotnet` ก่อน PATH หรือระบุ `-DotnetPath` ได้ สคริปต์ตรวจผลก่อนแทนที่ชุดเดิมใน `artifacts/build/latest` และล้างผล build เก่าที่รู้จัก ใช้ `./scripts/build.ps1 -WhatIf` เพื่อดูรายการล่วงหน้า ชุดที่ได้มีทั้ง `Moxzk.Desktop.exe` และ `Moxzk.Mcp.exe` ให้เก็บไฟล์ในโฟลเดอร์ไว้ด้วยกัน

## Serena

ทีมพัฒนาใช้ [Serena](https://github.com/oraios/serena) ผ่าน Codex เพื่อค้นหาเมธอด C# และจุดเรียกใช้ด้วย Roslyn เครื่องมือนี้แยกจากผู้ช่วยแปลในแอป ผู้ใช้ Moxzk และผู้ที่ต้องการ build อย่างเดียวข้ามส่วนนี้ได้

ติดตั้ง [uv](https://docs.astral.sh/uv/) และเครื่องมือในหัวข้อ [Run](#run) แล้วรันจากโฟลเดอร์หลักของโปรเจกต์

```powershell
uv tool install serena-agent==2.1.0
serena --version
codex mcp get serena
```

เปิดโฟลเดอร์นี้เป็นโปรเจกต์ที่เชื่อถือใน Codex แล้วเริ่มเซสชันใหม่ [ค่าของ Codex](.codex/config.toml) เรียก [สคริปต์เริ่ม Serena](scripts/start-serena.ps1) เพื่อเลือก SDK ในเครื่อง เปิดโหมด tools และปิด Dashboard โดยใช้ [ค่าของโปรเจกต์](.serena/project.yml) การเปิดครั้งแรกอาจต้องดาวน์โหลด Roslyn และ restore แพ็กเกจ

ลองให้ Codex ใช้ `find_symbol` หา `HasPendingAssistantWork` แล้วใช้ `find_referencing_symbols` ตรวจจุดเรียกใน `MainWindow` และ `Moxzk.Smoke` เปิดไฟล์ AXAML โดยตรงเพื่อตรวจชื่อปุ่มและการผูก event

## Check

- **แก้เอกสาร** ตรวจข้อความกับซอร์สที่กำหนดพฤติกรรม ตรวจลิงก์ใน repo และทบทวน diff
- **แก้โค้ดหรือ UI** เพิ่มกรณีทดสอบตรงพฤติกรรมที่เปลี่ยน แล้วรัน `./scripts/build.ps1` เพื่อ restore แบบ locked, build Release โดยถือ warning เป็น error และรัน Avalonia Headless smoke ก่อน publish ดูภาพตรวจที่ `artifacts/build/checks/workspace.png` หากใช้ `-SkipTests` ให้ระบุว่าข้ามการทดสอบ
- **ตรวจงานแปล** ใช้ [ชุดทดสอบ 31 หน้า](tests/fixtures/Image%20English/README.md) เลือกบางหน้าสำหรับจุดที่แก้ และใช้ครบชุดเมื่อเทียบทั้งกระบวนการ ตรวจการแก้มือ หยุดและทำต่อ เปิดงานเดิม กู้คืน และส่งออกตามส่วนที่เกี่ยวข้อง
- **ตรวจหน้าจอ** ทดสอบบน Windows จริงเพิ่มเติมสำหรับเมาส์ คีย์บอร์ด โฟกัส ภาษาไทย และ DPI บันทึกรุ่นที่ทดสอบ สภาพแวดล้อม ผลและข้อจำกัด แยกผล Headless ออกจากสิ่งที่ตรวจบนเครื่องจริง

รันเฉพาะ smoke ได้เมื่อ `dotnet` ใน PATH ชี้ไปยัง SDK ที่กำหนด

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release
```

สำหรับวัดเวลาจากภาพทดสอบ 31 หน้าบนเครื่องเดียวกัน ใช้ `dotnet run --project tests/Moxzk.Smoke -c Release -- --benchmark-chapter artifacts/benchmark` จากโฟลเดอร์โปรเจกต์ แต่ละรอบสร้างโฟลเดอร์ใหม่เพื่อเก็บโปรเจกต์ ZIP และ PNG หน้าแรก วัดการนำเข้า Fit ข้อความไทยจำลองหนึ่งกรอบต่อหน้า บันทึก เปิด ถอดรหัสภาพตามลำดับ และส่งออก พร้อมตรวจว่า PNG หน้าแรกตรงกับใน ZIP ชุดนี้ไม่วัดเวลา OCR แปลจริง หรือความลื่นของ Canvas

ใช้ข้อมูลจำลองสำหรับการทดสอบคลาวด์ทั่วไป ใช้ Google จริงเมื่อเจ้าของขอให้ทดสอบเท่านั้น สำหรับการพัฒนา คัดลอก [.env.example](.env.example) เป็น `.env` ในเครื่อง กำหนด `GOOGLE_API_KEY` แล้วใช้ `./scripts/dev.ps1 -Check` เพื่อตรวจไฟล์โดยไม่ติดต่อ Google หรือ `./scripts/dev.ps1` เพื่อเปิดแอปด้วยโปรไฟล์ทดสอบ [รายละเอียดการใช้คีย์](docs/verification/development-key.md)

## Windows preview package

สร้าง Portable ZIP และตัวติดตั้งด้วย PowerShell 7 และ Inno Setup แยกจากการ build เพื่อใช้งานในเครื่อง

```powershell
$result = & ./packaging/build.ps1
& ./packaging/verify-package.ps1 -Manifest $result.Manifest -DriverDirectory $result.DriverDirectory
```

ดูผลใน `artifacts/packages/` และอ่าน [ข้อกำหนดการออกรุ่น](docs/VERSIONING.md) ก่อนเปลี่ยนแพ็กเกจหรือ CI

## เอกสารสำหรับพัฒนา

- [ขั้นตอนใช้งานและประเด็นที่รอตัดสินใจ](docs/APP_FLOW.md) · [แนวทาง UI](docs/UI_BASELINE.md) · [คำศัพท์และเจ้าของข้อมูล](CONTEXT.md)
- [กติกาการพัฒนา](AGENTS.md) · [ที่มาของสกิล](.agents/SOURCES.md) · [การตั้งค่า Serena](#serena)
- [บันทึกการตรวจสอบแต่ละฟีเจอร์](docs/verification/) · [ไลเซนส์](LICENSE) · [ส่วนประกอบจากภายนอก](THIRD_PARTY_NOTICES.md)
