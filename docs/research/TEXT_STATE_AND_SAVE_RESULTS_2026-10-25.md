# ผลปรับ Text State และ Save

วันที่ 25 ตุลาคม 2026 ตาม [แผนที่เจ้าของอนุญาต](../plans/TEXT_STATE_AND_SAVE_PLAN_2026-10-25.md)

## พฤติกรรมที่แก้

- Pending typing เก็บหน้าต้นทางและ Undo stack ของหน้านั้น การ commit หลังสลับหน้าไม่ส่งคำสั่งไป stack ของหน้าที่เปิดใหม่ และปฏิเสธหน้าที่ถูกลบหรือแทนที่ Undo/Redo ของข้อความที่ไม่แสดงคืน blocks และ rich HTML ของหน้าต้นทาง
- SetImageCommand ผูก history กับหน้าที่สร้างคำสั่ง แสดงภาพเฉพาะเมื่อหน้านั้นเปิดอยู่ อ่าน lazy history ที่ยังเป็น None ได้ และไม่สร้าง history คืนให้หน้าที่ถูกลบ
- Save, Save As, ZIP และรูปปัจจุบัน commit pending typing ก่อน capture รวมทั้ง consumer ที่เปลี่ยนหน้า/โครงสร้างและเริ่มประมวลผล โดยไม่เติม flush ใน capture-only method ทุกครั้ง
- Search Replace ทั้งรายการปัจจุบันและ Replace All commit การพิมพ์ที่ยังค้างก่อนสร้าง Undo command จึง Undo การแทนที่กลับเป็นข้อความที่เพิ่งพิมพ์ได้ แล้ว Undo อีกครั้งกลับเป็นข้อความก่อนพิมพ์
- นำเข้า exact normalized path ซ้ำไม่ reset state หรือ Undo stack ส่วนชื่อไฟล์เหมือนกันคนละโฟลเดอร์ยังแยกกัน ลบหน้าแล้ว retire lifetime และ navigation request; การลบเป็นการเอาหน้าออกจากโปรเจกต์ ไม่ลบต้นฉบับ
- Task runner ไม่เผยแพร่ result/error/finished ของ document generation เก่า และข้าม queued work ของเอกสารเก่า โดยยังเดินคิวต่อได้
- Detect/OCR/Translate รับ inputs ที่แยกจาก saved blocks แล้วตรวจ PageTarget ก่อน publication Selected translation เก็บหน้าที่สำเร็จแล้วเมื่อหน้าถัดไปผิดพลาด ไม่ส่งผลเก่าไปหน้าที่ลบแล้วนำ path เดิมกลับมา
- Clean/segmentation ตรวจ origin ก่อนใช้ผล ไม่เปิด Undo macro ของ stack ปัจจุบันค้างข้าม worker และ queued Batch patches ส่ง target ไปถึง Qt consumer ด้วย
- การจัดข้อความที่กลับมาหลัง Undo หรือ manual translation ไม่ทับข้อความใหม่ OCR review ผูก lifetime กับคำแนะนำ และตรวจ content อีกครั้งก่อนใช้คำแปลของ source ที่ยอมรับ

PageTarget ใช้ document generation + runtime lifetime พร้อม optional content fingerprint ของ saved page/live blocks, image history, patch references และ per-page Undo revision ซึ่งอัปเดตจาก stack ของหน้านั้น การเปลี่ยนฟอนต์/format จึง invalidate งานที่คำนวณจาก input เก่าได้ด้วย

Fingerprint ไม่นับ viewport transform, center และ scene_rect การซูมหรือเลื่อนภาพจึงไม่ทำให้ผลประมวลผลที่ยังตรงกับเนื้อหาถูกทิ้ง มี regression test ครอบคลุมกรณีนี้

ข้อแตกต่างจาก sketch: ใช้ fingerprint ของข้อมูลจริงร่วมกับ monotonic Undo revision แทนการเพิ่ม content counter ที่ทุก writer ต้องจำ bump ตั้งแต่รอบแรก ช่วยตรวจ plain-state mutations ที่มีอยู่โดยไม่สร้าง state owner ใหม่ Fingerprint เป็น runtime admission token ไม่ได้เก็บลง `.mxpr` และไม่ได้ใช้เป็น page ID หรือแทนการติดตาม dirty pages สำหรับ partial save

## Save ยังคงเป็น full snapshot

คง SQLite/MessagePack v2, independent snapshots, SaveOrder, serialized writer และ rollback เพิ่มการตรวจ duplicate active paths, invalid history cursor และ referenced blobs ภายใน transaction Optional None refs และ retained orphan metadata ยังใช้ได้ ไม่ลบ unknown fields หรือ orphan assets เพื่อประหยัดพื้นที่

จุดที่พบเป็นข้อผิดพลาดที่ reproduce แล้ว ไม่ใช่เหตุการณ์ภาพห้าหน้าปะปนที่เจ้าของเคยพบ:

| กรณีก่อนแก้ | หลักฐาน |
|---|---|
| Pending A พิมพ์แล้วสลับ B ก่อน commit ไปเข้า stack B | test_text_commit_identity.py; ผู้แก้ตรวจ baseline ล้มสามกรณี |
| Image history Undo อิงหน้าปัจจุบันหรือ same-path replacement | test_text_commit_identity.py |
| Import path เดิมเพิ่ม list ซ้ำและ reset state/stack | pytest-identity-before.log: สองกรณีล้ม |
| Callback/queued work ของเอกสารเก่ายังทำงาน | pytest-identity-before.log: อีกหนึ่งกรณีล้ม |
| Selected OCR แก้ blocks ก่อน admission และรับผลเก่าหลัง reinsert | test_page_result_admission.py; baseline ล้มสองกรณี |
| Writer ยอมรับ path ซ้ำและ history cursor ที่ผิด | pytest-reference-before.log: สามกรณีล้ม |

## ผลตรวจ

หลักฐานอยู่ใต้ `build/text-save-implementation-2026-10-25/` Source baseline ถูกเก็บก่อนลง implementation รอบนี้ เพื่อแยกจากงาน Text/Clean/architecture/export ที่มีอยู่ก่อน ไม่ใช้ git HEAD เป็น baseline ของงานทั้งหมด

- Integrated checks ระหว่างทำ: 72 passed ใน pytest-joined.log; save/reference checks ล่าสุด 34 passed; manual retranslation flow 10 passed, 19 subtests ใน pytest-final-manual.log ตัวเลขเหล่านี้ซ้อนกัน ไม่บวกเป็นจำนวนทั้งชุด
- tests/test_text_save_page_flow.py ใช้ Moxzk และ Qt controls จริงใน settings แยก พิมพ์ไทย/emoji แล้ว Save ขณะที่ pending command ยังไม่ครบ 400 ms จากนั้นลบ C, reorder E/A/D/B, Save และ reopen ตรวจ text/object_id/pixels ของทุกหน้า พร้อมยืนยันไฟล์ต้นฉบับ C ยังอยู่ การเปลี่ยน format invalidate pending page target ได้
- Flow test เดียวกันตรวจ Search Replace current/all หลังมี pending typing และตรวจ Undo สองขั้น โดยคำนวณ matches ก่อนพิมพ์ เพื่อครอบคลุมกรณีแผงค้นหายังเปิดอยู่ระหว่างแก้ข้อความ
- Native Windows: เปิด fixture สังเคราะห์ห้าหน้า แก้ A ผ่าน sidebar และ Ctrl+S ได้ identity-native.mxpr จากนั้นเลือก D เห็นข้อความ D เดิม Production reader เปิดไฟล์ตรวจครบ A–E, ID และ pixels ตรงกัน ไม่มี runtime errors และ settings hash ไม่เปลี่ยน ดู native-acceptance-results.json และ live-session-ended.json
- Native timing ไม่ยืนยันช่วงต่ำกว่า 400 ms และไม่ได้กดลบ/reorder ผ่าน OS input ในรอบนี้ พฤติกรรมดังกล่าวตรวจผ่าน Qt controller integration ข้างต้น
- compileall และ git diff --check ผ่าน

Full suite ของ runtime สุดท้ายใน pytest-complete.log ได้ **581 passed, 81 subtests passed, 1 failed, 25 warnings** ใน 377.34 s เคสที่ล้มคือ test_replace_moves_word_highlight_to_next_hit: fixture สร้าง TextController จำลองใหม่โดยไม่เก็บ `_commit_pending_text_command` ที่ consumer ต้องใช้ แก้เฉพาะ fixture ให้เพิ่ม apply method ลง controller จำลองเดิม แล้วรัน Search highlights/navigation และ flow Save/delete/reorder/reopen ทั้งสองแบบ Replace ซ้ำ ได้ **27 passed, 2 warnings**, exit 0 ใน 4.76 s ดู pytest-search-final.log

รอบรวมก่อนเข้า main ภายหลังแก้ fixture ได้ **582 passed, 81 subtests passed, 25 warnings**, exit 0 ใน 399.47 s ดู pytest-main-integration.log และ pytest-main-integration-exit.json ไม่มีการแก้ runtime เพิ่มระหว่างปิดงาน แก้เพียง trailing blank lines ใน tests/test_clean_preview_controller.py ระหว่างรัน รอบก่อนหน้านี้ที่มี fixture failures เก็บไว้เป็นประวัติ ไม่ใช้แทนผลล่าสุด

บาง test run พิมพ์ Windows COM diagnostic 0x8001010d และมีรอบที่พิมพ์ access-violation diagnostics ระหว่าง Qt tests แม้รันต่อได้ เก็บ log ไว้ ไม่สรุปว่าสาเหตุถูกแก้จากการเปลี่ยนครั้งนี้ และไม่ใช้ exit ของคำสั่งอ่าน log แทน exit ของ pytest

## ผลวัดและคำตัดสิน G1

ใช้ tools/benchmark_project_save.py ที่ปรับให้สร้าง TextBlocks, rich HTML และ Repair จริง ตรวจ decoded output หลังแต่ละรอบ และนับ errors, bytes และ page writes แยกจากช่วงจับเวลา แต่ละขนาดมี first save หนึ่งครั้งและห้าคู่สลับ unchanged/edit รวม 33 saves ที่ตรวจผ่าน

| Fixture | Snapshot median ms | Instrumented writer median ms | ขอบเขต |
|---|---|---|---|
| สังเคราะห์ 300 หน้า, 40 blocks ต่อหน้า, one-page edit | 401.3 | 270.5 | snapshot range 393.2–404.7; writer 263.2–418.9 |
| สำเนา Kiwi 33 หน้า, 411 blocks, 367 rendered items, one-page edit | 101.3 | 102.3 | snapshot 99.2–135.8; writer encoding median 71.4 |
| สำเนาเดียวกัน unchanged | 111.7 | 99.8 | snapshot 100.3–208.6; writer encoding median 73.7 |

สำเนา Kiwi มีขนาด 28,950,528 bytes และคง 463 blob rows ทั้งสิบ warm saves ตรวจสำเร็จ Owner/input SHA256 ไม่เปลี่ยน Warm saves ไม่อ่าน bytes ภาพเพิ่มและเขียน page rows เฉพาะ 0/1 หน้าที่ต่าง ชุดสังเคราะห์ 300 หน้ามี 12,000 blocks จึงไม่ใช่ตัวแทนบทปกติทุกบท เครื่องมีเกม/browser ทำงานด้วย และ instrumentation มี overhead

ตัวเลขเป็น baseline หนึ่ง implementation ไม่ใช่ before/after speedup หรือ native input latency รายงานย่อย SAVE_SAFETY_AND_PROFILE.md เป็นผล generated run ก่อน representative run ให้ใช้ kiwi-copy-profile/results.json เพิ่มเติม ผลวัดเกิดก่อนเพิ่ม closure query รอบท้าย จึงไม่ใช่ latency certification ของ final artifact

**G1: ยังไม่เปิด incremental save หรือ stable numeric allocator** มีต้นทุน metadata ที่ควรติดตาม แต่ยังไม่มี candidate ที่ทดสอบ full-vs-partial parity และไม่มีผล native input delay ที่แสดงประโยชน์เกินความแปรปรวนตาม gate ที่ตกลง การเพิ่ม mapping lineage/partial deletion ในตอนนี้จึงยังไม่ผ่านเกณฑ์ คง full writer ที่ตรวจถูกต้อง ไม่อ้างว่า Save เร็วหรือไม่มีโอกาสปรับ

## ขอบเขตที่ยังไม่ตรวจ

ไม่ได้เปิด provider จริงหรือโหลดโมเดลใหม่ ไม่สร้าง installer ไม่ทดสอบ power loss หรือ crash/recovery interaction ผ่าน UI และไม่เพิ่ม structural page deletion Undo การป้องกัน concurrency ใช้ focused deterministic cases กับ snapshot/rollback corpus ไม่ใช่การพิสูจน์ว่าไม่มี race ทุกชนิด

ผู้แก้ที่แยกงานตรวจ text/command และ save subset แล้ว ภายหลัง worker สองรายหยุดเพราะ usage limit ผู้แก้หลักจึงรวมงาน manual admission และปิด tests ต่อเอง ไม่อ้างว่า manual integration รอบท้ายผ่าน independent cross-family review
