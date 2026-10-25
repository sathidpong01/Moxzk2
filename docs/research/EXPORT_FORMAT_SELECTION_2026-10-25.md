# เลือกชนิดภาพตอน Export

วันที่ 25 ตุลาคม 2026

รูปเดี่ยวเดิมรวมทุกนามสกุลไว้ใน Images filter ทำให้ช่อง Save as type เลือกชนิดจริงไม่ได้ ส่วน ZIP เคยคงนามสกุลภาพต้นฉบับ เจ้าของขอให้ทั้งสองแบบเลือกได้เฉพาะ PNG, JPG และ WebP โดยใช้ `.jpg` เป็นชื่อนามสกุล JPEG เพียงแบบเดียว

## พฤติกรรมที่เปลี่ยน

- รูปเดี่ยวมี `PNG (*.png)`, `JPG (*.jpg)`, `WebP (*.webp)` ใน Save as type ค่าเริ่มต้น PNG เมื่อเปิด dialog ซ้ำใช้ชนิดล่าสุดและชื่อเริ่มต้นที่ตรงกัน
- ZIP มี `ZIP with PNG images (*.zip)`, `ZIP with JPG images (*.zip)`, `ZIP with WebP images (*.zip)` ใน Save as type ไฟล์ภายนอกยังเป็น ZIP ส่วนภาพทุกหน้าภายในแปลงเป็นชนิดที่เลือกจริง
- หน้าจอแบ่งบทมี Image format inside ZIP ให้เลือกสามชนิดเดียวกัน ค่าเริ่มต้น PNG การรวมบทกลับเป็น ZIP เดียวส่งชนิดที่เลือกไปยัง dialog บันทึกด้วย
- หลังแปลงนามสกุล ชื่อภาพที่ซ้ำกันถูกแยกชื่อ โดยรักษาลำดับหน้า
- ถ้าผู้ใช้พิมพ์นามสกุลไม่ตรงกับชนิดที่เลือก ตัวบันทึกรูปปรับนามสกุลให้ตรง และยืนยันก่อนทับไฟล์ปลายทางที่ปรับแล้ว path property และ emitted path ตรงกัน

ใช้ dialog บันทึกของ Windows และหน้าจอแบ่งบทเดิม ไม่เพิ่มหน้าตั้งค่าหรือ dialog ขั้นกลาง ชนิดภาพเป็นค่า `png`, `jpg`, `webp` ที่ส่งชัดเจนจาก UI ผ่าน export controller ไปยัง worker คง renderer, ZIP ordering, cancellation และ atomic publication เดิม

## ผลตรวจ

**44 tests passed** ใน `build/export-formats-2026-10-25/pytest-export-formats.log` ครอบคลุม encoding จริงทั้งสามชนิดของรูปเดี่ยวและภาพใน ZIP, mixed source suffixes, ชื่อซ้ำหลังแปลง, การส่งค่าครบทุกทางแบ่งบท, การยืนยัน overwrite ปลายทางจริง, cancellation/atomic ZIP regressions และภาษาไทยใน Qt พร้อม compileall และ git diff --check ผ่าน

ตรวจ Windows UI จริงด้วยแอปและ controller ปัจจุบัน ใช้ภาพสำเนาและ settings แยก:

- เปิดรายการรูปเดี่ยว พบ PNG/JPG/WebP แยกกัน เลือก JPG แล้วชื่อเริ่มต้นเปลี่ยนเป็น untitled.jpg อัตโนมัติ บันทึกโดยไม่พิมพ์นามสกุล ได้ single-native.jpg เปิดตรวจเป็น JPEG ขนาด 1275×1650
- เปิดรายการ ZIP พบสามตัวเลือก เลือก WebP และบันทึก ได้ untitled.zip ที่มี P4-source.webp กับ P6-source.webp ตามลำดับ เปิดตรวจเป็น WEBP จริงทั้งคู่ ขนาด 1275×1650
- ไม่มี runtime errors และ hash settings ของเจ้าของไม่เปลี่ยน ปิดหน้าต่างทดสอบแล้ว process exit 0

หลักฐานอยู่ใน `build/export-formats-2026-10-25/native-export-results.json` และ `live-session-ended.json` ผู้ตรวจอิสระแบบ read-only ตรวจ source และรัน focused tests ซ้ำ ไม่พบข้อผิดพลาดใหม่ที่ยืนยันได้ เป็น same-family review

ไม่ได้รัน full suite ซ้ำสำหรับงานนี้ ไม่ได้สร้าง installer ใหม่ และไม่ได้เพิ่มตัวเลือก quality/compression การเขียน JPG/WebP ใช้ encoder settings เดิม หน้าจอแบ่งบทตรวจผ่าน Qt tests แต่ไม่ได้คลิกส่งออกหลายบทผ่าน native UI ในรอบนี้
