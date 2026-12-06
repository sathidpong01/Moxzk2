# Moxzk Rust

Moxzk สำหรับ Windows เขียนใหม่ด้วย Rust โดยใช้งานจาก [Moxzk Avalonia ที่ commit f859188d](https://github.com/sathidpong01/Moxzk2/tree/f859188d8c8d3936975ea9ae566a15ce571e5607) เป็นเกณฑ์เปรียบเทียบ

## ทดลองบน Windows

ใช้ Rust stable แบบ MSVC และ Visual Studio Build Tools ที่มี Desktop development with C++

```powershell
cargo run --locked
cargo test --locked
```

1. กด Ctrl+O แล้วเลือก PNG, JPEG หรือ WebP
2. กด T แล้วคลิกบนภาพเพื่อสร้างกล่องข้อความ พิมพ์หรือวางคำแปลใน Inspector แล้วปรับสีข้อความ สีและความหนาเส้นขอบ หรือขีดเส้นใต้ กดจัดให้พอดีเพื่อย่ออัตโนมัติลงถึง 12 px ถ้าข้อความยังล้น ให้ขยายกรอบหรือเลือกขนาดเอง
3. ใช้ล้อเมาส์ซูม กดปุ่มกลางหรือกด Space ค้างแล้วลากเพื่อแพน กด Ctrl+0 เพื่อพอดีหน้า
4. กดส่งออก PNG เพื่อเก็บภาพเต็มความละเอียดลงไฟล์ใหม่

ดับเบิลคลิกกรอบข้อความหรือกด Enter เมื่อ Canvas รับคีย์เพื่อเลือกข้อความใน Inspector การทดลองรอบนี้ใช้ภาพและกล่องข้อความอย่างละหนึ่งรายการ เปิดภาพเพื่อทดลองได้ถึง 32 ล้านพิกเซลและ 64 MiB การวาดข้อความใช้ Segoe UI และฟอนต์สำรองของ Windows ร่วมกับตัวแบ่งบรรทัด ICU4X และ HarfRust ผ่าน cosmic-text

```powershell
cargo run --locked -- --probe 'D:/Project/Moxzk Avalonia/tests/fixtures/Image English/10.png' './phase1-probe'
```

Probe เปิดหน้าต่าง Windows แล้วสร้าง `workspace.png` และ `export.png` ในโฟลเดอร์ใหม่ที่กำหนด กรณีนี้ใส่ข้อความผ่านโปรแกรมเพื่อทดสอบการแสดงผลและส่งออก

## แผนและเกณฑ์ตรวจรับ

- [แผนเขียนใหม่](docs/RUST_REBUILD_PLAN.md)
- [รายการตรวจรับเทียบ Avalonia](docs/RUST_CLONE_ACCEPTANCE.md)
- [สเปกเซฟ .mzk](docs/RUST_MZK_FORMAT.md)
- [ค่าพื้นฐานของโมเดลและ pipeline](docs/RUST_PROCESSING_BASELINE.md)
- [แหล่งอ้างอิงจาก Storytold และ KhianKrub](docs/research/STORYTOLD_RUST_REFERENCES.md)

ไอคอนนำเข้าภาพและเพิ่มข้อความมาจาก PhotoCraft ของ Storytold และปรับสีเส้นสำหรับพื้นหลังเข้ม [ต้นฉบับ PhotoCraft](https://github.com/storytold/photocraft/tree/1ca26a08e2291610dc44abf6f87eed2ecf8572ee) · [สิทธิ์ Lucide และ Feather](assets/LICENSE-lucide.txt)
