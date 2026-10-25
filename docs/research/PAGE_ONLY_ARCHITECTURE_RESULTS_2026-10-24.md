# ผลปรับโครงสร้าง Moxzk สำหรับมังงะแยกหน้า

เริ่ม 24 ตุลาคม 2026 อัปเดต 25 ตุลาคม 2026 ตาม [แผนที่เจ้าของอนุญาต](../plans/PAGE_ONLY_ARCHITECTURE_PLAN_2026-10-24.md)

อัปเดตถัดมา 25 ตุลาคม: เจ้าของจำกัดชนิดภาพเป็น PNG/JPG/WebP และให้เลือกชนิดภาพภายใน ZIP ได้ ดู [ผลเพิ่มตัวเลือกชนิดภาพ](EXPORT_FORMAT_SELECTION_2026-10-25.md) รายงานด้านล่างบันทึกพฤติกรรมและหลักฐานก่อนการเพิ่มตัวเลือกนี้

## สิ่งที่เปลี่ยน

ถอด Webtoon ทั้ง UI, controller, canvas รวมหลายหน้า, virtual pages, batch processor, undo branches และ fields ที่เก็บโหมด ไม่มี manager หลอกหรือ flag false ถาวร ไม่มี migration สำหรับโปรเจกต์ Webtoon เก่าตามคำยืนยันของเจ้าของ ยังคง ImageSlicer ที่ detector ใช้กับภาพรายหน้า

Export เหลือ ZIP และรูปเต็มหน้าปัจจุบัน ปุ่ม ZIP เปิด dialog โดยตรง รูปปัจจุบันคง PNG/JPEG/WebP/BMP ส่วน CBZ/CB7/PDF/PSD และ raw/translated/cleaned auxiliary output ถูกถอด พร้อมหน้า Export settings และข้อความแปลที่เกี่ยวข้อง รูปแบบนำเข้าและ Save/Autosave/Recovery `.mxpr` ยังอยู่

ZIP เขียนตามลำดับโปรเจกต์จากรายการไฟล์ที่ render แล้ว ป้องกันชื่อซ้ำ เขียนไฟล์ชั่วคราวและแทนปลายทางเมื่อครบเท่านั้น การยกเลิกหรือเขียนล้มเหลวจึงรักษาไฟล์ปลายทางเดิม รูปปัจจุบันกับ ZIP ใช้ ImageSaveRenderer ร่วมกันเพื่อให้ข้อความ, Clean patch และ Repair ตรงกัน โดยไม่ติดกรอบเลือกหรือ editor overlays

| รายการ architecture review เดิม | ผล implementation |
|---|---|
| test-only legacy branches | ลบทางแยกตามคลาส mock ใน translation และ signature negotiation ใน inpainting ให้ tests ใช้ contract จริง |
| duplicate insertion load | แทรกหน้าโดย suppress selection signal ที่ทำให้โหลดซ้ำ แล้วใช้เส้นทางโหลดเดิมหนึ่งครั้ง |
| JSON roundtrip/no-op hooks | ลบ serialization สำหรับ auxiliary output ที่เลิกใช้และ hooks ที่ไม่ทำงาน |
| repeated model verification | ใช้ path mapping จากการเตรียมโมเดลรอบเดียวต่อ initialize คง checksum และ missing/corrupt repair |
| duplicate text delta | Editor/Search ใช้ apply_text_delta_to_document ร่วมกัน รวม newline normalization และ UTF-16 cursor offsets |
| save completion policy | Manual/Autosave/Batch ใช้ _complete_project_save ร่วมกัน คง scheduling, SaveOrder, dirty revision และ recovery |
| translation orchestration | Desktop ใช้ TranslationService ร่วมกับ headless สำหรับ context/cache/Story policy คง provider adapters และ UI scheduling |
| static catalog initialization | Settings และ workspace ใช้ catalog ที่โหลดครั้งเดียว เติม canonical IDs โดยไม่ล้างแล้วสร้าง controls ซ้ำ |
| unused immediate/CanvasContext | ลบทั้งสองส่วนที่หมด callers คง run_finish_only ซึ่งเป็น queue barrier จริง |

## หลักฐานที่ตรวจแล้ว

เก็บหลักฐานใน `build/page-only-architecture-2026-10-24/` ซึ่งเป็นไฟล์ทดสอบในเครื่อง มี baseline source snapshot, manifest, working-tree diff ก่อนงาน และ decision trail ไม่ใช้ git HEAD แทน baseline เพราะมีงาน Text/Clean และไฟล์ของเจ้าของที่แก้ไว้ก่อนแล้ว

| การตรวจ | ผล | หลักฐาน |
|---|---|---|
| Baseline ก่อน implementation | 512 passed, 87 subtests | pytest-baseline.log |
| Canvas รายหน้า | 40 passed | pytest-canvas-final.log |
| Controllers รายหน้า | 46 passed, 2 subtests | pytest-controllers-final.log |
| Pipeline ที่เปลี่ยน | 20 passed, 23 subtests | pytest-pipeline-focused.log |
| Save ทั้งสาม triggers | 26 passed | pytest-save-policy-final.log |
| Translation policies | 71 passed, 29 subtests | pytest-p6-final.log |
| Provider failure หลังปรับ fixture จริง | 34 passed, 21 subtests | pytest-translation-final-fix.log |
| Cache ownership | 39 passed | pytest-cache-ownership.log |
| Models/device | 11 passed | pytest-model-preparation.log |
| โมเดล LaMa ONNX CPU จริง | checksum หนึ่งครั้งและ inference 64×64 RGB สำเร็จ | model-runtime-smoke.json |
| Renderer และ retained export หลังแก้ล่าสุด | 46 passed | pytest-render-consistency.log |
| ผู้ตรวจแยก ตรวจ export/cache/Gemini ซ้ำ | 36 passed, 21 subtests | pytest-final-fix-review.log |

ตัวเลขแต่ละแถวมี tests ซ้อนกัน ห้ามบวกเป็นจำนวน tests ทั้งหมด การถอด tests เฉพาะฟีเจอร์ที่เลิกใช้ไม่ใช่การแก้ test failure และไม่ได้วัด speedup ในงานนี้

Full suite ล่าสุด: **532 passed, 81 subtests passed, 23 warnings**, exit code 0 ใน 355.30 วินาที ดู `pytest-complete-current.log` รันหลังแก้ cache/cancellation/render รอบท้ายแล้ว ส่วน tools ที่ปรับระหว่าง full run มี focused checks เพิ่มอีก **12 passed** ใน `pytest-tooling-final.log` และ compileall ผ่าน

23 warnings เป็น QFontDatabase deprecation รอบล่าสุดไม่พบ Windows COM diagnostic แต่ยังไม่สรุปว่าสาเหตุจากรอบก่อนถูกแก้แล้ว ผลก่อนหน้านี้ 521 passed, 81 subtests เป็น source เก่า ส่วน pytest-complete.log หยุดก่อนสรุปและมี failure ที่ไม่มีรายละเอียดท้าย log จึงไม่นับว่าผ่านและไม่ระบุสาเหตุจากการเดา

## สิ่งที่พบและแก้ระหว่างตรวจ

- Provider ที่ปฏิเสธหน้าเคยทำให้คำแปลเก่าในกรอบว่างหรือเครื่องหมายหาย เลื่อนการล้างค่าไปหลัง provider สำเร็จแล้ว
- Cache ต้องรักษา story_generated_translation ตามต้นฉบับ เพื่อแยก draft AI ที่ตรวจต่อได้จากงานที่เจ้าของแก้เอง ไม่สร้างสถานะ AI ขึ้นใหม่เมื่ออ่าน cache
- ZIP ต้องตรวจ cancellation ก่อนเริ่ม ระหว่างเขียน และก่อนแทนไฟล์ปลายทาง
- Native export รอบแรกพบ live-scene render ต่างจาก ZIP 29,791 color channels จาก 6,311,250 และเสี่ยงติด selection ใช้ renderer ร่วมแทนทั้งเส้นทาง พร้อมทดสอบ pixel equality และ RGB array ที่ไม่ contiguous หลักฐานเดิมเก็บไว้ใน render-before-fix.json

ผู้ตรวจแยกใช้ model family เดียวกัน ไม่ใช่ cross-family review

## Native Windows และข้อจำกัด

ตรวจผ่าน UI จริงด้วย fixture ภาพสำเนาและ settings แยก: export current-native.png, chapter-native.zip, Save เป็น page-native.mxpr และเปิดกลับผ่าน Project File dialog ข้อความไทย, stable block IDs และ layout target กลับมาครบ หน้า Settings มีแปดรายการและไม่มี Export settings ปุ่ม ZIP มี filter ZIP เท่านั้น ไม่มี runtime errors และ hash settings ของเจ้าของไม่เปลี่ยน ดู live-after-reopen.json, live-session-ended.json และ native-*.png

ผล native ข้างต้นเกิดก่อนรวม renderer รอบท้าย จึงไม่อ้างว่ารูป native สองแบบตรงกันแบบ pixel หลังแก้ การทดสอบ renderer แบบ component ผ่านแล้ว แต่ native rerun ถูกเจ้าของหยุดด้วยปุ่ม Escape และไม่ได้ควบคุมหน้าต่างต่อในรอบนั้น

ยังไม่ได้ตรวจ native ทุกช่องใน acceptance matrix, provider ออนไลน์จริงทุกตัว, input format ทุกชนิด หรือสร้าง installer ใหม่ บาง full-suite run ก่อนหน้าพิมพ์ Windows COM diagnostic 0x8001010d ระหว่าง page-list test แล้วทำต่อจนสรุป สาเหตุยังไม่พิสูจน์ ไม่ถือว่า diagnostic นี้ถูกแก้แล้ว

งานนี้ไม่ได้ลบไฟล์ภาพ/โปรเจกต์/settings ของเจ้าของหรือโมเดลเพิ่ม ไม่กลับไปทำ Rust และไม่เปลี่ยนเวอร์ชัน save format ส่วน headless ProjectSession bridge ยังคงเลื่อนไว้ตามแผน
