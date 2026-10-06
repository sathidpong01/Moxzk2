# หน้าเครื่องมือสี: popup ติดกับช่องสี

สถานะ: ลงมือทำในแอปแล้ว และตรวจด้วย Qt tests

## ขอบเขตและหน้าตา

กดปุ่มสีข้อความหรือสีเส้นขอบเดิมเพื่อเปิด popup ขนาดกว้าง 340 logical pixels ใต้ปุ่ม ถ้าพื้นที่ไม่พอจะย้ายเหนือปุ่มและจำกัดตำแหน่งให้อยู่ในจอ ไม่มี title bar หรือหน้าต่าง dialog แยก และไม่จัด sidebar ใหม่

popup นี้ประกอบด้วย:

1. ชื่อเป้าหมาย สีข้อความ / สีเส้นขอบ
2. พื้นที่ saturation/value และ hue slider
3. สีเดิม → สีใหม่ พร้อม HEX
4. RGB 0–255
5. ดูดสีจากหน้าการ์ตูน
6. สีล่าสุดไม่เกิน 8 สี และสีพื้นฐาน
7. ยกเลิก / ใช้สี

เปิดด้วยสีจริงที่ปุ่มใช้อยู่ รองรับ Dark/Light และข้อความ EN/TH มี keyboard focus และลูกศรสำหรับผสมสี ค่าสีทั้งหมดใช้ QColor เดียวกัน

## ขั้นตอนดูดสีที่ใช้งานจริง

1. กด “ดูดสีจากหน้าการ์ตูน” ภายใน popup
2. popup หลบชั่วคราวเพื่อให้คลิกภาพได้ cursor เปลี่ยนเป็นกากบาท และแสดง HEX ตามตำแหน่ง pointer
3. คลิกภาพหรือพื้นซ่อมเพื่อเลือกสี popup กลับมาที่ช่องสีเดิม พร้อมสีที่ดูดได้
4. กด “ใช้สี” เพื่อส่ง QColor กลับไปใช้กับข้อความหรือเส้นขอบผ่าน caller และ undo เดิม

การดูดสีอ่านจากภาพและ pixmap patches ไม่รวมตัวอักษร selection border หรือ mask overlay รวมสี patch โปร่งใสกับภาพด้านล่าง และรองรับตำแหน่ง/rotation/scale/offset/device pixel ratio ของ pixmap

ขณะดูดสี ระบบรับ mouse press/release เอง ไม่สร้าง stroke ไม่เปลี่ยน selection ไม่แก้ repair_color และไม่สลับ active tool เมื่อเสร็จจะคืน cursor และ mouse tracking ที่ใช้ก่อนเริ่ม

Esc ระหว่างดูดสี = กลับ popup โดยไม่เลือกสีใหม่; คลิกนอกภาพยังดูดต่อได้; คลิกขวาหรือคลิกส่วนอื่นของแอป = กลับ popup โดยไม่ส่งคลิกนั้นไปเปิดเครื่องมืออื่น

Esc/ยกเลิก/คลิกนอก popup = ปิดโดยไม่เปลี่ยนสีข้อความ; ปิดหน้าต่างหลักหรือสลับออกจากแอประหว่างดูดสี = ยกเลิกและคืน cursor

## การลองสีและการบันทึก

preview อยู่ใน popup เท่านั้น ยังไม่แก้ text objects หรือ canvas จนกดใช้สี จึงไม่ต้องเปลี่ยน autosave, project dirty state หรือรูปแบบ `.mxpr`

HEX รับ 6 หลัก มีหรือไม่มี # ก็ได้ สีผิดหรือ RGB ยังไม่ครบยืนยันไม่ได้ สีเดิมกดเพื่อกลับไปเริ่มใหม่ได้ Recent colors เก็บใน QSettings หลังยืนยันสีที่ต่างจากสีตั้งต้นเท่านั้น การลาก/ดูดสี/ยกเลิกไม่เพิ่มประวัติ

รอบนี้ยังไม่มีสีที่เก็บถาวรแยกจาก recent, alpha, gradients, palette ประจำเรื่อง, คู่สี หรือการเปลี่ยนหลาย objects แบบใหม่ คงขอบเขตการ apply และ selection ของ caller เดิม

## จุด implementation

- `app/ui/color_picker.py`: popup, SV/hue/HEX/RGB, validate, draft/accept/cancel และ event filter ระหว่างดูดสี
- `app/ui/main_window/tools.py`: เปิด popup ติดกับปุ่มเดิมพร้อมสีตั้งต้นและชื่อเป้าหมาย
- `app/controllers/text.py`: caller ข้อความและเส้นขอบส่งปุ่ม/ชื่อเข้ามา แล้วใช้ QColor ผลลัพธ์ผ่านโค้ดเดิม
- `app/ui/canvas/drawing_manager.py`: sample_image_color อ่านสีอย่างเดียว ใช้ร่วมกับ Alt+click ของ Repair
- `README.md`, `mx_th.ts`, `mx_th.qm`: วิธีใช้และข้อความไทย

## การตรวจ

`python -m pytest tests/test_color_picker.py tests/test_repair_brush.py tests/test_dayu_theme_rendering.py -q`

ผ่าน 17 tests ครอบคลุม input validation, recent/cancel/apply, eyedropper press/release, selection/cursor/tool restoration, popup ที่ซ่อนระหว่าง sampling, transformed HiDPI/transparent patches และ flow ผ่าน Moxzk จริงที่ apply → undo → redo ได้หนึ่ง command

Qt tests ใช้ offscreen platform; ยังต้องลองตำแหน่ง popup และ focus บน desktop จริงที่ DPI 100/150/200% การเปิด webtoon แบบ lazy loading ใช้ทางอ่าน scene pixmaps เดียวกัน แต่ยังไม่มีการตรวจ UI บน webtoon เต็มเรื่องในรอบนี้
