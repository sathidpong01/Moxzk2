# รูปแบบไฟล์โปรเจกต์ .mzk

**ใช้ SQLite แบบฝังในแอปสำหรับ `.mzk` v1** หนึ่งไฟล์ต่อโปรเจกต์ ใช้ `rusqlite` กับ SQLite ที่ pin ไปกับ build และให้ SQLite ดูแล transaction/rollback ส่วนไฟล์ส่งออกยังเป็น PNG หรือ ZIP ตามคำสั่งของ Moxzk รุ่น Rust เริ่มเอกสารจากฟอร์แมตนี้ [แผน Rust](RUST_REBUILD_PLAN.md) · [SQLite Application File Format](https://www.sqlite.org/appfileformat.html) · [rusqlite](https://docs.rs/rusqlite/latest/rusqlite/)

## หลักฐานที่ใช้เลือก

ทดสอบบน Windows กับ SSD local NTFS และภาพต้นฉบับ 31 หน้าใน [ชุดภาพ Moxzk](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/tests/fixtures/Image%20English/README.md) โดยใช้ไฟล์ทดสอบชั่วคราว ข้อมูลภาพต้นฉบับรวม 68,869,715 bytes หรือ 65.68 MiB ทั้งสองแบบเก็บภาพและ thumbnail bytes ชุดเดียวกัน ส่วนข้อมูลข้อความต่อหน้าสร้างขึ้นสำหรับจับเวลา ไม่ใช้ผลแปลหรือข้อมูลผู้ใช้จริง

| งานที่วัด | SQLite ค่ากลาง (ต่ำสุด–สูงสุด) | ZIP ค่ากลาง (ต่ำสุด–สูงสุด) |
| --- | ---: | ---: |
| เซฟหลังแก้ข้อความหนึ่งหน้า | **11.27 ms** (10.48–71.13) | **336.46 ms** (216.63–453.31) |
| เปิด metadata และอ่าน/ถอด JPEG thumbnail 12 หน้า | 6.59 ms (5.81–9.01) | 7.39 ms (7.02–8.45) |
| อ่านภาพเต็ม 12 หน้าแล้วสร้าง thumbnail | — | 386.73 ms (377.73–415.10) |

วัด 12 รอบต่อแบบ สลับลำดับและมี warm-up แยก ใช้ Python 3.14.7, SQLite 3.50.4, Pillow 12.3.0 บน AMD Ryzen 5 3500 SQLite ใช้ `journal_mode=DELETE`/`synchronous=EXTRA` และ commit การเปลี่ยนแถวหน้าเดียวกับ header ZIP ใช้ `ZIP_STORED` เขียนทุก entry จาก bytes ที่เตรียมไว้ แล้ว flush/`fsync` และแทนไฟล์เดิม ช่วงเขียน ZIP ก่อน flush มีค่ากลาง 309.07 ms จากทั้งหมด 336.46 ms จึงเห็นว่าภาระหลักของเส้นทางนี้อยู่ที่การเขียน archive ทั้งก้อน ผลหลังเปิดใหม่ตรวจว่าข้อความที่แก้ถูกบันทึกจริงและ hash ของภาพต้นฉบับทุกหน้าเท่ากัน

thumbnail 12 รูปอ่าน 357,534 bytes เทียบกับ 29,632,251 bytes เมื่ออ่านภาพเต็ม การมี thumbnail ที่เก็บไว้แล้วให้ผลดีทั้งสอง container SQLite ชนะในงานเซฟหน้าเดียวเพราะแตะเฉพาะข้อมูลที่เปลี่ยน ขนาดไฟล์ของตัวทดลองคือ 69,976,064 bytes สำหรับ SQLite และ 69,801,281 bytes สำหรับ ZIP

ลองหยุด process หลังเขียนภายใน transaction และก่อน commit ตรวจพบ rollback journal แล้วเปิดไฟล์ใหม่ได้ revision เก่า ภาพต้นฉบับและ thumbnail ตรงกัน `integrity_check` ผ่าน จากนั้นบันทึกรอบใหม่ได้ ผลนี้เป็นการวัด storage แบบ warm และปิด process ระหว่าง transaction ตัวเลขยังไม่รวมหน้าต่าง Rust, เวลา decode ภาพเต็มของ Canvas, peak RAM ของแอป หรือการทดสอบตัดไฟ

ไฟล์หลักฐานภายในเครื่องอยู่ที่ `%TEMP%/moxzk-mzk-storage-f6a5779b0dc244ad93f021a889c69d41/` มี `result.json` และ `storage_probe.py` รันซ้ำด้วย `python storage_probe.py "<path-to-tests/fixtures/Image English>" "<existing-empty-output-directory>"` ต้องมี Pillow และ SQLite ใน Python ค่า SHA-256 ของการต่อ string hash ของภาพทั้ง 31 ตามเลขหน้าคือ `795f23238c1fa877e3f66c693dc42de60b0402a57a37f01a0c2f291ea9ed54dd`

## โครงสร้าง v1

ใช้ `PRAGMA application_id = 0x4D5A4B20` (รหัส `MZK `) ให้แยกจากฐานข้อมูล SQLite อื่น และ `user_version = 1` สำหรับ version ของ schema ใช้ explicit columns และ SQLite foreign keys งาน Open ต้องตรวจทั้งสองค่านี้ก่อนตีความตาราง การอ่าน file extension เป็นตัวกรองของ UI ส่วนตัวตรวจจริงอ่าน header และ schema [SQLite application_id และ user_version](https://www.sqlite.org/pragma.html#pragma_application_id)

| ตาราง | ข้อมูลที่เก็บ | สิ่งที่แก้ได้เป็นอิสระ |
| --- | --- | --- |
| `project` | หนึ่งแถว มี project ID, revision ที่ commit แล้ว, ลำดับ `PageId`, Story/glossary/automatic memory และ workflow recipe ของโปรเจกต์ | การเรียงหน้าปรับลำดับตรงนี้ โดยคง ID ของแต่ละหน้า |
| `pages` | `PageId`, ชื่อ, ความกว้าง/สูง และ JSON ของข้อมูลแก้ไขหน้านั้น ได้แก่ source regions, lettering, สไตล์, ลำดับ layer และตำแหน่ง patch/tile | พิมพ์หรือย้ายกรอบแก้เพียงข้อมูลหน้าที่เกี่ยวข้อง หน้าอื่นและ BLOB ภาพอยู่แยกกัน |
| `artwork` | หนึ่งแถวต่อหน้า มี codec, SHA-256 และ BLOB ของไฟล์ภาพนำเข้า | เก็บ bytes เดิม อ่านตอนแสดง Canvas หรือใช้เป็น input ของงานประมวลผล |
| `page_assets` | Clean patches และ Paint tiles เป็น PNG BLOB แยกจากภาพต้นฉบับ ใช้คีย์ตามหน้ากับ ID ของ patch หรือตำแหน่ง tile | การระบายหรือ Clean เขียนเฉพาะชิ้นที่เปลี่ยน กับข้อมูลอ้างอิงของหน้านั้น |
| `thumbnails` | `PageId`, hash ของ source artwork, เวอร์ชันวิธีสร้างรูปย่อ, ความกว้าง/สูง และ JPEG BLOB | รายการ Pages อ่านรูปย่อโดย query ตารางนี้ รูปย่อสร้างใหม่ได้จาก artwork |

ตรึงความสัมพันธ์ `PageId` และลำดับให้ชัด หนึ่งหน้าอ้างภาพต้นฉบับของตัวเอง แถว patch/tile อ้างกลับมาที่หน้านั้น และ JSON ของหน้าต้องอ้าง asset ที่มีอยู่และเป็นชนิดที่ถูกต้อง การลบหน้าลบแถวลูกด้วย foreign keys ภายใน transaction เดียวกัน ไฟล์เก็บ snapshot ที่ผู้ใช้รับแล้ว ส่วน Undo stack, selection/viewport, API keys, model files และผลประมวลผลที่ยังไม่รับเป็นข้อมูลคนละส่วนจาก save

ใช้ `BLOB` 16 bytes สำหรับ UUID, `BLOB` 32 bytes สำหรับ SHA-256, `TEXT` สำหรับ JSON UTF-8 และ `INTEGER` สำหรับ revision และขนาดภาพ คีย์หลักของ `pages`, `artwork` และ `thumbnails` คือ `page_id` ส่วน `page_assets` ใช้ `(page_id, asset_key)` โดย key ของ patch มาจาก ID และ key ของ Paint มาจากพิกัด tile ค่า `page_order` ใน `project` เป็นลำดับเดียวที่ใช้แสดงหน้าและ export ตรวจว่า ID ในลำดับนี้ไม่ซ้ำและตรงกับรายการหน้า

### พฤติกรรมของรุ่นที่ใช้งานได้

รุ่น Rust รองรับหลายหน้าและสูงสุด 512 กล่องข้อความต่อหน้าในอาร์เรย์ `pages.edits_json.lettering` แต่ละกล่องใช้ `id` แบบ UUID และอาร์เรย์เรียงจากกล่องล่างขึ้นไปกล่องบนตามลำดับการวาดและส่งออก ไฟล์ Rust รุ่นแรกที่บันทึกกล่องเดียวโดยไม่มี `id` จะใช้ UUID ของหน้าเป็นรหัสกล่องเมื่อเปิด ส่วน `project.page_order` เป็นอาร์เรย์ UUID แบบมีขีดใน JSON และรองรับไฟล์หน้าเดียวที่สร้างจากรุ่น Rust ก่อนหน้า ค่า Story, glossary, memory และ workflow ยังเป็นค่าเริ่มต้น และ `page_assets` ยังว่าง เปิดโปรเจกต์ที่มีข้อมูลเกินความสามารถรุ่นนี้แล้วจะแจ้งข้อผิดพลาดโดยคงงานปัจจุบันไว้

การเปิดโปรเจกต์โหลดภาพเต็มของหน้าแรกและถอด JPEG เฉพาะแถวที่เห็นด้วย worker คืน texture ของรูปย่อเมื่อแถวออกจาก viewport ถ้ารูปย่อเสีย ระบบจะสร้างใหม่เมื่อเลือกหน้านั้น ภาพที่เพิ่งนำเข้าเก็บ bytes ต้นฉบับในไฟล์ชั่วคราวจนบันทึกสำเร็จ Save เขียนเฉพาะหน้าที่เพิ่ม แก้ หรือลบใน transaction เดียว การเปลี่ยนลำดับอย่างเดียวแตะเฉพาะข้อมูลโปรเจกต์

Save As ใช้ชื่อใหม่หรือใช้ Save ปกติเมื่อเลือกชื่อไฟล์ของโปรเจกต์ปัจจุบัน ขอบเขตถัดไปรวมการแก้ข้อมูลประมวลผลและการแทนที่ไฟล์โปรเจกต์คนละไฟล์

เมนูส่งออกใช้ snapshot ของลำดับหน้าและข้อความที่กำลังแก้ ตรวจกรอบข้อความครบทุกหน้าก่อนเลือกปลายทาง ZIP แล้วค่อยโหลดภาพต้นฉบับทีละหน้าและเขียน PNG เข้า ZIP ตามลำดับ เก็บ PNG แบบ Stored เพราะข้อมูลบีบอัดแล้ว เมื่องานยกเลิกหรือเขียนไม่สำเร็จ ไฟล์ชั่วคราวถูกล้าง ส่วนไฟล์ที่เขียนสำเร็จจะเผยแพร่ในชื่อปลายทางที่ว่างอยู่ การส่งออกเฉพาะหน้าที่ผ่าน Guided ใช้สถานะของ Guided workflow ในขั้นถัดไป

## เปิดไฟล์และแสดง thumbnail

1. **เปิดเอกสาร** ตรวจประเภท เวอร์ชัน และ metadata แล้วดึงชื่อ ขนาด และลำดับหน้าสำหรับ panel Pages โหลด BLOB ภาพเต็มของหน้าปัจจุบันบน worker แยกจาก UI thread เมื่อเปลี่ยนหน้าให้แสดงผลเฉพาะ request ที่ยังเป็นของเอกสารและหน้าที่เลือกปัจจุบัน
2. **แสดงรายการหน้า** ดึง JPEG ของแถวที่เห็นก่อน แล้วทยอยดึงแถวใกล้ ๆ ถอดภาพไว้ใน cache ที่จำกัดตามจำนวนไบต์ จัด cache key ด้วย `PageId + source SHA-256 + thumbnail version` เมื่อเลื่อนออกไกลสามารถคืนรูปที่ decode แล้วได้โดยที่ BLOB ยังอยู่ในไฟล์
3. **สร้างรูปย่อ** ใช้ภาพต้นฉบับที่ decode แล้วตอนนำเข้า ลดด้านยาวให้ไม่เกิน **320 px** ตามขนาดรูปย่อของ Avalonia และไม่ขยายภาพเล็ก ใช้ JPEG quality **85** และพื้นขาวสำหรับภาพโปร่งใส ผลวัดได้ 848,657 bytes สำหรับ 31 หน้า รูปใหญ่ที่สุด 33,038 bytes หรือประมาณ 32.3 KiB รูปย่อแสดงภาพต้นฉบับเหมือน panel Pages ของ Avalonia งานแก้ lettering, Clean หรือ Paint จึงใช้ thumbnail เดิม [ImageImport ของ Avalonia](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Imaging/ImageImport.cs#L41-L52) · [ภาพในรายการ Pages](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.axaml#L306-L316)
4. **กรณีรูปย่อหาย เสีย หรือคนละเวอร์ชัน** ให้แสดง placeholder แล้วสร้างใหม่เบื้องหลังจาก artwork ที่ตรวจว่าเป็นตัวเดียวกัน แสดงผลจากหน่วยความจำทันทีเมื่อเสร็จและเก็บลงไฟล์ในการบันทึกที่ผู้ใช้สั่งต่อไป ข้อมูลรูปย่อผิดปกติยังเปิดเนื้อหาโปรเจกต์ได้เมื่อข้อมูลหลักสมบูรณ์

## Save, Save As และ Recovery

- **Save ปกติ** ให้ worker เป็นเจ้าของ SQLite connection รับ snapshot ที่ระบุ revision จาก document เขียนเฉพาะ page records และ assets ที่เพิ่ม เปลี่ยน หรือลบ รวมถึง Story/recipe/order ที่เปลี่ยน ใช้ `BEGIN IMMEDIATE` และตรวจ revision ที่บันทึกล่าสุดใน transaction เพื่อกันสองหน้าต่างเขียนทับกัน Commit แล้วจึงอัปเดต baseline หากผู้ใช้แก้ต่อระหว่างที่กำลังบันทึก การแก้ใหม่ยังแสดงเป็น unsaved หากไม่มีการเปลี่ยนแปลง Save จบได้โดยไม่เปิด write transaction
- **ฐานข้อมูล local** เปิด `foreign_keys=ON` ทุก connection ที่เขียน ตั้ง `journal_mode=DELETE` และ `synchronous=EXTRA` แล้วอ่านค่ากลับเพื่อยืนยัน เมื่อปิด transaction ปกติเหลือไฟล์ `.mzk` เดียว ขณะ Save หรือเมื่อ process ล่มอาจมี `.mzk-journal` ให้ SQLite ใช้กู้คืน ให้เปิดไฟล์เดิมพร้อม journal ที่อยู่ข้างกัน หลังปิดหรือใช้ Save As จึงคัดลอกไฟล์ที่ commit สมบูรณ์แล้ว การรับรองเริ่มที่ดิสก์ local Windows [SQLite atomic commit และ hot journals](https://www.sqlite.org/atomiccommit.html#hotjrnl) · [synchronous](https://www.sqlite.org/pragma.html#pragma_synchronous) · [ข้อควรระวังของ filesystem บนเครือข่าย](https://www.sqlite.org/useovernet.html)
- **Save As/บันทึกครั้งแรก** เขียน snapshot ทั้งฉบับลงฐานข้อมูลชั่วคราวข้างไฟล์ปลายทาง Commit, ปิด connection และตรวจว่าเปิดได้ก่อนเผยแพร่ไฟล์ปลายทาง ใช้การย้าย/แทนที่ไฟล์บน volume เดียวกันและรักษาไฟล์เดิมเมื่อยกเลิก พื้นที่ไม่พอ หรือถูกล็อก ถ้าชนชื่อให้ยืนยันแทนที่ได้เมื่อปลายทางปิดอยู่และไม่มี journal ที่ต้องกู้ ถ้าเลือก path ของเอกสารปัจจุบันให้ใช้ Save ปกติ เปลี่ยน document path หลังเผยแพร่สำเร็จ
- **Recovery** เขียน snapshot เป็น `draft.mzk` ในโฟลเดอร์ UUID ภายใต้ `%LOCALAPPDATA%\Moxzk\Rust\recovery` ใช้ค่าเริ่มต้น 30 วินาทีของ Avalonia ระหว่างการเก็บสำเนาของงานที่เปลี่ยนแปลง รอบแรกเขียนไฟล์เต็ม รอบถัดไปใช้ SQLite transaction เดียวกับ Save และอัปเดตเฉพาะข้อมูลที่เปลี่ยน หน้าต่างที่กำลังใช้งานถือ lease แยกสำหรับสำเนาของตัวเอง การเปิดรายการจะแสดงเฉพาะงานที่ไม่มี lease ถูกถืออยู่ เมื่อกู้คืน โปรแกรมใช้ไฟล์กู้คืนเป็นแหล่งภาพและเปิดเอกสารในสถานะยังไม่ได้บันทึก การ Save ครั้งแรกให้เลือกปลายทางใหม่ หลัง Save สำเร็จและงานสะอาด โปรแกรมถอนสำเนาเดิมจากรายการกู้คืน ส่วน rollback journal ใช้คืนความสอดคล้องของไฟล์ที่กำลัง Save
- **เมื่อเปิดไฟล์ผิดประเภทหรือข้อมูลเสีย** แสดงข้อผิดพลาดพร้อมรักษาเอกสารที่เปิดอยู่ ตรวจขนาดก่อนอ่าน BLOB และตรวจขนาดภาพหลัง decode ใช้เพดานข้อมูลของฟีเจอร์จาก [baseline](RUST_PROCESSING_BASELINE.md#6-ค่าประมวลผลภาพและสัญญา-save-ที่งานโมเดลต้องเคารพ) เป็นกรณีอ้างอิง ตรวจ metadata และการเชื่อมโยงก่อนเปลี่ยนเอกสาร อ่านและตรวจเนื้อหา BLOB ของหน้าอื่นเมื่อใช้งานหรือเมื่อสั่งตรวจไฟล์เต็ม

## เกณฑ์ก่อนใช้กับงานจริง

- เปิดและบันทึกครั้งแรก, แก้ข้อความหน้าเดียว, เพิ่ม/ลบ/ย้ายหน้า, กู้ Undo แล้ว Save, Clean และ Paint หลาย tiles, Save As จากงานที่ยังไม่บันทึก แล้วเปิดใหม่โดยตรวจภาพต้นฉบับ, ID/order และผล PNG ว่าตรงกับ snapshot
- ตรวจจำนวนแถวที่เขียนและการเข้าถึง BLOB จริงเมื่อเซฟหน้าเดียว ตรวจว่า Open เพื่อแสดง Pages อ่าน thumbnail แบบจำกัด และเทียบเวลาเปิดใช้งานกับการสลับหน้าบนภาระงาน 31 หน้า ทดสอบกรณีหน้าเดียวยาวและโปรเจกต์ใหญ่ พร้อมเก็บ peak RAM และ p50/p95 ของ Rust ก่อนกำหนดงบเวลา release
- ทดสอบ Windows ด้วย process สองตัว: revision conflict, lock, read-only, cancel, disk-full, หยุด process ก่อนและระหว่าง commit, หยุดตอน Save As รอเผยแพร่, และกู้คืนหลัง crash ยืนยันว่าไม่มีครึ่ง snapshot, ไม่มีการเปลี่ยนชื่อไฟล์ก่อนสำเร็จ และกด Save ใหม่ได้
- ทดสอบรายการ Pages ที่ viewport/DPI หลายขนาด รวม thumbnail หาย รูปเสีย hash ไม่ตรง และเปลี่ยนหน้าอย่างเร็ว ตรวจว่า placeholder หายเมื่อรูปใหม่พร้อม และผลจากหน้าก่อนไม่มาทับหน้าปัจจุบัน
