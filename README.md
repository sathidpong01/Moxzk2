# Moxzk Rust

Moxzk สำหรับ Windows เขียนใหม่ด้วย Rust โดยใช้งานจาก [Moxzk Avalonia ที่ commit f859188d](https://github.com/sathidpong01/Moxzk2/tree/f859188d8c8d3936975ea9ae566a15ce571e5607) เป็นเกณฑ์เปรียบเทียบ

## ทดลองบน Windows

ใช้ Rust stable แบบ MSVC และ Visual Studio Build Tools ที่มี Desktop development with C++

```powershell
cargo run --locked
cargo test --locked
```

1. กด Ctrl+N เพื่อเริ่มโปรเจกต์ใหม่ กด Ctrl+O แล้วเลือกภาพ PNG, JPEG หรือ WebP ได้หลายไฟล์ โปรแกรมเพิ่มภาพตามลำดับที่ตัวเลือกไฟล์ส่งกลับมา
2. กด T แล้วคลิกบนภาพเพื่อสร้างกล่องข้อความ พิมพ์หรือวางคำแปลใน Inspector แล้วปรับสีข้อความ สีและความหนาเส้นขอบ หรือขีดเส้นใต้ กดจัดให้พอดีเพื่อย่ออัตโนมัติลงถึง 12 px ถ้าข้อความยังล้น ให้ขยายกรอบหรือเลือกขนาดเอง
3. ใช้ล้อเมาส์ซูม กดปุ่มกลางหรือกด Space ค้างแล้วลากเพื่อแพน กด Ctrl+0 เพื่อพอดีหน้า
4. เปิดเมนู **ส่งออกภาพ** ในแถบคำสั่ง เลือก **หน้านี้ · PNG** หรือ **ทุกหน้า · ZIP** เพื่อส่งออกขนาดภาพต้นฉบับ

คลิกชื่อหรือรูปย่อในรายการเพื่อเปลี่ยนหน้า ปุ่มใต้รายการใช้แทรกก่อนหน้าปัจจุบัน ย้ายขึ้น ย้ายลง และนำหน้าออก โปรแกรมเก็บลำดับหน้าและข้อความแยกตามหน้า Undo/Redo ของข้อความอยู่กับหน้าที่แก้

ดับเบิลคลิกกรอบข้อความหรือกด Enter เมื่อ Canvas รับคีย์เพื่อเลือกข้อความใน Inspector ชุดนี้รองรับหนึ่งกล่องข้อความต่อหน้า ภาพแต่ละไฟล์เปิดได้ถึง 32 ล้านพิกเซลและ 64 MiB การวาดข้อความใช้ Segoe UI และฟอนต์สำรองของ Windows ร่วมกับตัวแบ่งบรรทัด ICU4X และ HarfRust ผ่าน cosmic-text

กด **Ctrl+S** เพื่อบันทึกงานเป็น `.mzk`, **Ctrl+Shift+O** เพื่อเปิดงานกลับมา หรือ **Ctrl+Shift+S** เพื่อบันทึกเป็นไฟล์ชื่อใหม่ ไฟล์โปรเจกต์เก็บ bytes ภาพที่นำเข้า ข้อความกับรูปแบบ และรูปย่อ JPEG ไว้ด้วยกัน เครื่องหมาย `*` ข้างชื่อไฟล์แสดงว่ายังมีการแก้ไขที่ต้องบันทึก

ZIP เรียงภาพตามลำดับในโปรเจกต์ เช่น `0001-หน้าแรก.png` โปรแกรมจะพาไปยังหน้าที่พบข้อความล้นกรอบก่อนส่งออก กดยกเลิกในแถบสถานะเพื่อหยุดงาน ไฟล์ปลายทางเผยแพร่เมื่อเขียนครบแล้วและใช้ชื่อใหม่ที่ยังว่างอยู่

```powershell
cargo run --locked -- --probe 'D:/Project/Moxzk Avalonia/tests/fixtures/Image English/10.png' './phase1-probe'
```

Probe รับภาพหนึ่งไฟล์ขึ้นไป ตามด้วยโฟลเดอร์ใหม่สำหรับผลทดสอบ สร้างและเปิด `roundtrip.mzk` กลับมาในหน้าต่าง Windows แล้วเขียน `workspace.png`, `export.png` ของหน้าแรก และ `all-pages.zip` กรณีนี้ใส่ข้อความผ่านโปรแกรม

## แผนและเกณฑ์ตรวจรับ

- [แผนเขียนใหม่](docs/RUST_REBUILD_PLAN.md)
- [รายการตรวจรับเทียบ Avalonia](docs/RUST_CLONE_ACCEPTANCE.md)
- [สเปกเซฟ .mzk](docs/RUST_MZK_FORMAT.md)
- [ค่าพื้นฐานของโมเดลและ pipeline](docs/RUST_PROCESSING_BASELINE.md)
- [แหล่งอ้างอิงจาก Storytold และ KhianKrub](docs/research/STORYTOLD_RUST_REFERENCES.md)

ไอคอนนำเข้าภาพและเพิ่มข้อความมาจาก PhotoCraft ของ Storytold และปรับสีเส้นสำหรับพื้นหลังเข้ม [ต้นฉบับ PhotoCraft](https://github.com/storytold/photocraft/tree/1ca26a08e2291610dc44abf6f87eed2ecf8572ee) · [สิทธิ์ Lucide และ Feather](assets/LICENSE-lucide.txt)

ไอคอนโปรเจกต์และการจัดลำดับหน้าใช้รูปเดิมของ Avalonia [ชุดไอคอนอ้างอิง](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Resources/EditorIcons.axaml)
