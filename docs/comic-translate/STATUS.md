# จุดส่งต่องาน Moxzk

อัปเดต 2026-12-28 • ฐานก่อนเริ่ม cbfa4570908202ed4486a29f07797f2a75e9dab4 • upstream bafc1af7664b0466cd95f6176b4097853ef84382

ทำตามแผนถึง 3D บน main แล้ว ดู [ผลตรวจรวมและข้อจำกัด](../verification/comic-translate-final.md) งานถัดไปที่แนะนำคือวัดมุม polygon ที่ได้จริงจากตัวตรวจบนหน้าญี่ปุ่นเพิ่ม เริ่มที่ 11_11 กับ 17_17 และเทียบกรอบตั้งก่อนเปิดหมุนเอง พัก OCR ที่ 0-OCR.3 ไม่เรียกแปลสด

Phase 1D บน main ฐาน 0ee1967c commit 7ee8f2b2 [ผลตรวจคราบญี่ปุ่น](../verification/comic-translate-1d.md) และ artifacts/residue/index.html พบ 5 จาก 6 ตัวอย่างที่มีคราบ พลาด 49-1 สองกรอบสะอาดไม่เตือน แยกมาสก์ว่าง 29 กรอบออกจากผลหลังลบ

Phase 1C บน main ฐาน 0ee1967c commit 7ee8f2b2 [ผลตรวจภาพญี่ปุ่น 78 หน้า](../verification/comic-translate-1c.md) และ artifacts/outline/index.html ขยาย 1 กรอบ แจ้งตรวจ 4 กรอบ

Phase 1B บน main ฐาน 0ee1967c commit 7ee8f2b2 ดู [วิธีใช้และผลตรวจ](../verification/comic-translate-1b.md) และ artifacts/brush/index.html มีจอจริงหนึ่งจอที่ 100% ยังไม่ได้ย้ายหน้าต่างข้ามจอจริง

ระวัง worktree เดิมมีการเปลี่ยนชุด tests/fixtures/Image Japan โดยเจ้าของ อย่า stage หรือคืนค่าไฟล์เหล่านั้น

ผล OCR เปิด artifacts/comic-translate/oneocr-3/index.html (ญี่ปุ่น) ได้จากไฟล์เดียว ภาพรวม Phase 0 อยู่ที่ artifacts/comic-translate/oneocr/index.html ใช้ main ล่าสุดและ [Prompt สำหรับเครื่องใหม่](PROMPTS.md) ได้โดยตรง ไม่ต้อง apply patch ซ้ำ เก็บภาพและรายงานที่มีภาพแยกไว้ในเครื่องเจ้าของ ปุ่มดูผลจัดคอลัมน์ใน Moxzk และรายการตรวจอัตโนมัติเปลี่ยนเฉพาะ OneOCR รูปแบบ .moxzk เดิมคงเดิม

| งาน | สถานะ | หลักฐานหรือสิ่งที่ต้องเริ่ม |
|---|---|---|
| 0 | เก็บผลแล้ว | [ภาพจำลองและเวลา](../verification/comic-translate-0.md) อังกฤษ 31 และญี่ปุ่น 78 หน้า |
| 0-OCR | จบการเทียบที่รันได้ | [ผล A/C/D/E/F](../verification/comic-translate-oneocr.md) 917 กรอบ ยังขาด B เพราะไม่พบ Desktop ที่ยืนยันว่าอ่าน local |
| 0-OCR.1 | ลงมือแล้ว | [เทียบก่อนและหลัง](../verification/comic-translate-oneocr-1.md) ตรวจ 917 กรอบ เสนอคืน 10 คอลัมน์ใน 9 กรอบ คง Source เดิมจนยอมรับ |
| 0-OCR.2 | ตรวจครบสองภาษา | [อ่านซ้ำและตรวจร่าง](../verification/comic-translate-oneocr-2.md) อ่านซ้ำเพิ่ม 36 จาก 917 กรอบ เสนออังกฤษ 5 ญี่ปุ่น 1 |
| 0-OCR.3 | ตรวจครบชุดญี่ปุ่น | [จัดคอลัมน์](../verification/comic-translate-oneocr-3.md) 576 กรอบ เสนอเปลี่ยนลำดับ 2 คืนคอลัมน์ 1 รวมบรรทัด 9 อังกฤษ 341 กรอบคงเดิม |
| 1A | ตรวจแล้ว | [คืนภาพบน Canvas](../verification/comic-translate-1a.md) ชั้นเดียวหรือทุกชั้น รองรับ Undo และเก็บชั้นโปร่งใส |
| 1B | ตรวจแล้วบนจอเดียว | [แผงแปรงร่วมกับ Inspector](../verification/comic-translate-1b.md) ตรวจ 150% ด้วย Headless |
| 1C | ตรวจแล้ว | [ขอบขาว FreeText ญี่ปุ่น](../verification/comic-translate-1c.md) 208 กรอบ |
| 1D | ตรวจแล้ว | [ตรวจคราบหลังซ่อมและเปิด Review](../verification/comic-translate-1d.md) |
| 2A | ตรวจรวม | [ติดตามต้นฉบับหลังแปล](../verification/comic-translate-2a.md) |
| 2B | ตรวจรวม | [เก็บหลักฐานงานรายกรอบ](../verification/comic-translate-2b.md) |
| 2C | ตรวจรวม | [ทำงานต่อตามสถานะกรอบ](../verification/comic-translate-2c.md) |
| 2D | ตรวจรวม | [ตรวจไฟล์นำเข้าและลองใหม่เฉพาะไฟล์เสีย](../verification/comic-translate-2d.md) |
| 3A | ตรวจรวม | [หมุนข้อความไทยรอบกลางกรอบ](../verification/comic-translate-3a.md) |
| 3B | ตรวจรวม | [ตรวจพื้นที่หมึกหลังหมุนและย่ออักษร](../verification/comic-translate-3b.md) |
| 3C | แนะนำมุมเท่านั้น | [แนะนำมุมจากแนวบรรทัด FreeText](../verification/comic-translate-3c.md) |
| 3D | วัดแล้ว ปิดแคช | [วัดการใช้ข้อมูลเส้นหมึกร่วมกัน](../verification/comic-translate-3d.md) |

## แบบบันทึกเมื่อจบเซสชัน

- วันที่, branch, HEAD, งานที่ทำ, commit หรือ patch ที่ยังไม่ commit
- ไฟล์ที่แก้และพฤติกรรมที่ยืนยันได้
- คำสั่งที่รัน ผลจริง ตำแหน่งภาพ/log และสภาพแวดล้อม
- ความเข้ากันได้ของไฟล์และสิ่งที่ยังไม่ได้ลอง
- งานถัดไปหนึ่งข้อพร้อม test case แรกและข้อจำกัด

ถ้าย้ายเครื่องหลังลงมือแล้ว ให้ส่งต่อโค้ดที่เปลี่ยนด้วย Git หรือสำเนาไฟล์ที่เกี่ยวข้องรวมไฟล์ใหม่พร้อมเอกสารล่าสุด ZIP ตั้งต้นไม่มีงานที่เกิดภายหลัง
