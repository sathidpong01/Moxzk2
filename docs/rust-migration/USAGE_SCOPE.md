# ขอบเขต Rust จาก workflow ที่ใช้งานจริง

อัปเดต fixture ล่าสุด **20 ตุลาคม 2026**: เจ้าของเปลี่ยน save หลักเป็น `image tester/Kiwi bubble tea.mxpr` และนำ `Passing love.mxpr` ออกแล้ว ให้ใช้ภาพดิบจาก `image tester/img eng test` สำหรับ flow นำเข้าใหม่ เอกสารนี้กำหนด **scope ล่าสุด**; รายงานสำรวจทั้งหมดกับ function inventory ยังเป็น source catalog ไม่ใช่คำสั่งให้ย้ายทุก format

Save ปัจจุบันเป็น SQLite v2 จำนวน33หน้า,411TextBlocks,367text objects; SHA256 `446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285` (28,950,528bytes). ภาพดิบภาษาอังกฤษมี28ภาพและเป็น acceptance lane แยกจาก save33หน้า อย่าอนุมานว่าทั้งสองชุดเป็นบทเดียวกันหรือมีจำนวนหน้าเท่ากัน ผลทดสอบก่อนวันที่เปลี่ยน fixture ยังคงเป็นหลักฐานประวัติของไฟล์เก่า ไม่ใช้ยืนยันว่าไฟล์ใหม่ผ่านแล้ว การสงสัยว่า save เก่ามีบัคยังไม่ใช่ข้อสรุปสาเหตุของ FAIL.

**ขอบเขตการทดสอบ API จริงที่เจ้าของอนุญาตเพิ่มเติม:** ผ่าน **Ollama เท่านั้น**
และตามคำสั่งล่าสุด15ตุลาคมใช้เฉพาะ **`gemma4:31b-cloud`** สำหรับทดสอบ flow จริง.
การทดสอบ P0 ใช้ข้อความตัวอย่างและ `gemma4:31b-cloud`
ที่มีใน Ollama ของเครื่องนี้ (`localhost` ส่งต่อไป Ollama Cloud). ไม่ใช้สิทธิ์นี้
เรียก Gemini, Custom หรือโมเดลอื่น; ข้อนี้กำหนดการทดสอบ ไม่ใช่คำสั่งตัด provider
ออกจากแอปปลายทาง. ดูผลและขอบเขตหลักฐานใน [P0](P0_NATIVE_VISION.md).

## 1. สิ่งที่เจ้าของยืนยัน

**คำตอบเจ้าของ 20 ตุลาคม 2026 — ความต่างสีของภาพส่งออก:** เจ้าของไม่ถือความต่างสีระหว่างผล renderer เป็นปัญหาที่ต้องแก้ และให้ข้ามการสืบหาสาเหตุเพื่อไปตรวจปัญหาอื่นต่อ กรณีที่นำมาตัดสินใจคือ 3 พิกเซลจาก 1,150,076 พิกเซล (ค่าสีต่างสูงสุด 10/255). การเทียบค่าสีแบบ exact เป็น diagnostics ไม่ใช่ blocker ของงานวางข้อความ/ส่งออก เก็บผล FAIL เดิมตามจริงและไม่อ้างว่าแก้สาเหตุแล้ว ยังต้องตรวจข้อความ/รูปทรง/ตำแหน่ง/ขนาดภาพ ข้อมูลที่บันทึก original assets และรายการไฟล์ส่งออก ไม่ใช้การยอมรับสีเป็นเหตุข้ามข้อมูลสูญหายหรือข้อความตกหล่น การตัดสินใจนี้ไม่เปลี่ยน model/provider หรือเกณฑ์ cleaner/device ที่กำหนดไว้เดิม

**คำตอบเจ้าของ 19 ตุลาคม 2026 — device quality และ clean-machine:**
คง detector GPU โดยเทียบกับ Python เดิมบน **provider เดียวกัน** พร้อมเกณฑ์คุณภาพ
แยกและทบทวนภาพ. ความต่าง CPU/GPU ต้องรายงานตามจริง; ไม่ลด threshold หรือเปลี่ยน
golden เพื่อให้ exact cross-device test ผ่าน และไม่สลับไป CPU แล้วอ้างว่าใช้ GPU.
Provider options, model/runtime/input hashes และ executed-kernel profile ต้องผูกกับ
oracle เดียวกัน. Cleaners ยังคงเกณฑ์ภาพที่กำหนดไว้. เจ้าของยังไม่มี VM/เครื่อง
Windows 10/11 สะอาด จึงให้เตรียมชุดทดสอบ offline พร้อมรันภายหลัง; G7 ยังคง
NOT RUN / MANUAL REQUIRED จนมีผลจากเครื่องสะอาดจริง ไม่ถือว่าผ่านจากเครื่องพัฒนา.

- ใช้ import ภาพ, ระบุตำแหน่งข้อความ/OCR หลายภาษา, clean ตัวอักษร, จัดตำแหน่งข้อความ และบันทึก `.mxpr` เพื่อทำงานต่อ
- **เก็บการแปล AI/local/online ไว้ด้วย** ตามคำตอบเพิ่มเติม
- Export เป็น **ZIP ที่มีเฉพาะภาพที่แก้แล้ว** หรือ export เฉพาะบางภาพ. ไม่ต้องแนบภาพต้นฉบับเข้า ZIP
- ไม่ได้ใช้ PDF/PSD/comic formats หรือ formats อื่น. จัดไว้นอก Rust รุ่นแรก ไม่ต้องพอร์ตเพื่อให้ครบรายชื่อเดิม
- Final runtime ไม่มี Python; Webtoon mode ยกเลิก. `.mxpr` เดิมและข้อมูลที่บันทึกไว้ยังต้องอ่าน/แก้ต่อได้
- คำสั่ง UI ล่าสุด15ตุลาคมแก้ความยืดหยุ่นก่อนหน้า: ใช้ Photocraft เป็นต้นแบบโค้ด UI Rust และปรับหน้าตาได้ **แต่ layout ต้องเป็นแบบแอปเดิม**. รักษาโครงสร้างและตำแหน่งของพื้นที่หน้า/canvas/เครื่องมือ/ข้อความ/การตั้งค่าจาก source UI เดิม พร้อม workflow, editable data, ภาษาไทย และผลภาพ/export. ไม่บังคับสี/รายละเอียด screenshot ทุก pixel ตรงกัน แต่ต้องตรวจ layout เทียบของเดิมโดยตรง. Native editor slice ปัจจุบันเป็นต้นแบบด้านพฤติกรรมจนกว่าจะจัด layout ตามข้อกำหนดนี้. ประเมิน shell/widgets แยกจาก text renderer ที่พิสูจน์แล้ว; ไม่ต้องรื้อ renderer เพียงเพราะปรับหน้าตา.
- เจ้าของอนุญาตให้ใช้ภาพตัวอย่างใน `image tester` ทดสอบ flow จริงได้. ผลทดสอบและโปรเจคใหม่แยกใน ignored `build/`; รักษาภาพและ `.mxpr` ต้นฉบับไว้. สิทธิ์ LLM ยังคงเฉพาะ Ollama `gemma4:31b-cloud` ตามข้างต้น.

**เจ้าของยืนยัน19ตุลาคม2026: เก็บ OneOCR และเชื่อม native worker เข้ากับแอป Rust** โดยใช้ runtime ที่ติดตั้ง/cache ในเครื่อง; ไม่ถือว่าอนุญาตแจก DLL/โมเดล Microsoft. ตัวเลือก OCR/inpainter/provider/backend อื่นยังไม่ได้ยืนยันครบ จึงไม่ตัด engines ด้วยการเดาจาก save; เลือก retained runtime matrix จาก actual settings/workflow ก่อน implementation. การไม่กล่าวถึง search/undo/fonts/settings/story memory ไม่ถือว่าอนุญาตให้ทิ้งข้อมูลหรือ policy เดิมที่ core workflow พึ่งอยู่

## 2. งานที่ลดลงและงานที่ยังต้องทำ

| กลุ่ม | Scope Rust รุ่นแรก | ผลต่อการย้าย |
|---|---|---|
| Raster input/output | PNG/JPEG/WebP ที่ workflow ใช้จริง; save จริงนี้มี WebP | ยังต้อง decode/render/export ตาม dimensions/order ที่ถูกต้อง |
| ZIP | Output เฉพาะ edited images + selected-page export. ZIP image import เป็น lightweight candidate ใช้ codec เดียวกัน ไม่ใช่ข้อยืนยันว่า owner ต้องใช้ | รวม composition/selection/naming กับ raster export; ไม่ต้องสร้าง document writer อีกชุด |
| `.mxpr` | อ่าน/แก้/save/reopen, original pixels + patches + text/styles/positions + metadata; ตรวจจับ version v1/v2/v3, อ่านไฟล์ Python เก่าได้ครบถ้วน และบันทึกใหม่เป็นโครงสร้าง v3 (Rust-native layered container คล้าย Photocraft) เป็นรูปแบบหลักตาม [PROJECT_SAVE_V3_PLAN.md](PROJECT_SAVE_V3_PLAN.md) | ยังเป็น core gate; native reader รองรับไฟล์เก่าทุกรุ่น และ migration writer บันทึกเป็น v3 container ปลอดภัยด้วย atomic rename |
| Detect/OCR/clean | หลายภาษา, boxes/polygons/masks, model pre/postprocessing, quality, manual correction | งานยากส่วนนี้ยังอยู่; ไม่ได้ง่ายขึ้นเพียงเพราะ output เหลือ ZIP |
| Translation | AI/local/online, context/manual ownership, cancel/retry | เก็บไว้; ไม่เรียก remote providers จริงเพื่อทดสอบ audit รอบนี้ |
| Text/canvas | จัดตำแหน่ง/ขนาด/rotation, font/style/Thai, undo, rendering กับ export ให้ตรงกัน | ลด PSD-specific representation ได้ แต่ renderer/text editor ยังจำเป็น |
| PDF | ไม่มี importer/exporter ในรุ่นแรก | ไม่ต้อง port PDF page rendering/cache/writer หรือ ship PDFium เพราะ format นี้ |
| PSD | ไม่มี importer/exporter ในรุ่นแรก | ไม่ต้อง port editable layers, Photoshop style runs/paragraph mapping, PostScript export mapping และ PSD codec. **G2 retired** |
| CBZ/CB7/CBR/RAR/7z/TAR/EPUB และ formats อื่น | นอก scope รุ่นแรก | ไม่ต้อง ship extra container libraries/UI/tests; แม้ CBZ เป็น ZIP ก็ไม่ต้องเพิ่ม format choice ที่ owner ไม่ใช้ |
| Webtoon | ไม่มี continuous runtime | ลด cross-page canvas/job coordination; reader/converter ของข้อมูลเก่าคงเฉพาะเมื่อ fixtures แสดงว่าจำเป็น |

**ลดงานย้ายและ maintenance ได้มาก โดยเฉพาะ editable PSD และ native format integration.** ลด installer/dependency surface ได้ถ้า Cargo feature tree/staging ไม่ดึง dependencies ที่ตัดออกกลับมา. ยังไม่มี build/benchmark จึงไม่ให้ตัวเลขเปอร์เซ็นต์เวลา/RAM/ขนาดไฟล์ที่ประหยัด

การลด RAM ระหว่าง OCR/clean ยังต้อง lazy decode, bounded pixel buffers/model sessions, delta/history และ queue budget. Model weights/VRAM ไม่ลดขนาดเองเมื่อเลิก PDF/PSD และยังไม่รับรองว่า Rust จะทำ detector/OCR/inpainting เร็วขึ้นเท่าใด

## 3. Source flow ที่ตรวจแล้ว

- ZIP path: `ProjectController.save_and_make_worker` ใน `app/controllers/projects.py:934` โหลดภาพ → apply patches → render text/state → เขียนภาพ → `make` ใน `modules/utils/archives.py:496` → `make_cbz:431` เขียน ZIP. ไม่ได้แนบต้นฉบับแยกอีกชุดใน flow นี้
- Selected/current-image path: `ImageStateController.save_current_image` ใน `app/controllers/image.py:1043` ใช้ regular-page canvas `get_image_array(paint_all=True)` แล้วเขียนภาพ. Rust ควรใช้ compositor เดียวกับ ZIP ให้ผลเหมือนกัน
- Project save: `app/projects/project_state_v2.py:230` แยก manifest/page rows/blob store, มี image references/history และ patches. การทำ output เป็นภาพที่ flatten แล้ว **ไม่แทน** `.mxpr` ที่ต้องเก็บข้อความ/styles/geometry ให้แก้ต่อได้
- Source catalog ของ imports ยังมี PDF/archives ใน `modules/utils/file_handler.py:62`; ตัดจาก Rust runtime ไม่ได้หมายถึงต้องลบ legacy decoder ของ `.mxpr` ที่บังเอิญใช้ ZIP container

ใช้ existing graph query เพื่อหา modules แล้วอ่าน source ปัจจุบัน; graph traversal ถูกตัดตาม budget จึงไม่ใช้กราฟเป็นหลักฐานว่า dependency closure ครบแล้ว. ไม่ได้รัน GUI/export เพื่อเทียบ bytes ในรอบนี้

## 4. ผลตรวจ save เดิม (ประวัติ; fixture ล่าสุดใช้ Kiwi bubble tea ตามด้านบน)

Input: `image tester/Passing love.mxpr` • 21,712,896 bytes (~20.71 MiB) • SQLite project format version **2** • `webtoon_mode=false`

| ข้อมูล | จำนวน / ผล |
|---|---|
| หน้าที่ manifest อ้าง | **88** |
| TextBlock records | **801** |
| Blocks มี source text / translation | **772 / 773** |
| Rendered/editable text object records | **757**, ทุก object มี position |
| Patches ที่ page rows อ้าง | **724** |
| Brush stroke records | **26** |
| Blob store | **89 WebP image blobs + 736 PNG patch blobs** |
| Source / target language setting | **Auto / Thai** ทั้ง 88 หน้า; ไม่ใช่หลักฐานว่า OCR language จริงทั้งหมดเป็นภาษาเดียว |
| SQLite quick_check | **ok** |
| Blob hash/size mismatches | **0** |
| Missing referenced image/patch blobs | **0** สำหรับ references ที่ audit ตรวจ |
| SHA256 ก่อน/หลังอ่าน | **ตรงกัน**, ไม่แก้ไฟล์ input |

Records เก็บ font family/size, position, rotation, width/height, outline/color, z order และ stable object_id; TextBlocks เก็บ source/translation กับ geometry. จำนวน blocks กับ text items ต่างกันได้ ห้าม converter สมมติว่า 1 block = 1 rendered object ทุกครั้ง

Patch blob count ไม่เท่าจำนวน references เพราะ blob store เก็บข้อมูลมากกว่ารายการที่ current page rows อ้าง; **ไม่สรุปว่า blobs ส่วนต่างลบได้** จนตรวจทุก reference/history/unknown field แล้ว

ไม่มี `story_generated_translation` ใน TextBlocks ของ sample นี้. Reader ต้องเก็บ translation เดิมและถือ ownership ที่ไม่ทราบว่าเป็น legacy/manual-protected ตาม policy; ห้ามตีความว่าทั้ง 773 translations เป็น AI drafts ที่ overwrite ได้. Fields/metadata ที่ไม่ใช้ใน UI ใหม่ยังต้อง preserve เพื่อไม่ทำข้อมูลตก

Audit ใช้ SQLite `mode=ro` + query_only, unpack MsgPack เป็น plain data ไม่ import แอป ไม่ instantiate Qt ไม่ extract ภาพ ไม่รัน OCR/translation และไม่มีการ save ลง input. [ผลตรวจแบบ JSON](fixtures/passing-love-structure.json) เก็บโครงสร้าง/จำนวน/hash โดยไม่เก็บข้อความการ์ตูนหรือ embedded absolute paths. [audit tool](tools/audit_mxpr.py) เป็น analysis helper เท่านั้น ไม่ใช่ dependency ของ Rust app

**ข้อจำกัด:** integrity/structure ผ่าน ไม่เท่ากับ glyph layout, clean quality หรือ Rust roundtrip ผ่าน. ยังไม่ได้ decode/render images หรือเปิด GUI; sample เดียวไม่ครอบคลุมทุก historical mxpr/schema/multilingual/font case

## 5. Architecture ที่เหมาะกับ scope นี้

```mermaid
flowchart LR
    IN[Raster import] --> DOC[Document and mxpr storage]
    DOC --> JOB[Detect OCR clean translate]
    JOB --> APPLY[Validate and apply results]
    APPLY --> DOC
    DOC --> EDIT[Text geometry and manual tools]
    EDIT --> DOC
    DOC --> R[Shared raster compositor]
    R --> IMG[Selected edited images]
    R --> ZIP[ZIP of edited images]
```

เริ่ม workspace เล็กตาม responsibilities; ไม่ต้อง generic exporter plugin framework หรือหนึ่ง crate ต่อ file format. ZIP writer รับผลจาก shared compositor, page selection/order และชื่อภาพ; `.mxpr` writer รับ document snapshot ไม่รับภาพ export ที่ flatten แล้ว

Source pixels ยังคงอยู่ใน document/blob storage เพื่อแก้ clean/undo/re-render แม้ไม่ได้แนบใน ZIP. เมื่อ export ให้ overlay patches/text บน image baseline ที่ document เลือกอย่างถูกต้อง. ตรวจ JPEG/WebP encoding policy กับ old output; เลือก PNG lossless เมื่อ owner ต้องการเป็นการเปลี่ยน output policy แยก ไม่เปลี่ยนโดยอัตโนมัติ

Original Qt widgets ยังไม่ต้องพอร์ตทุกตัวตามชื่อฟังก์ชัน; รักษา owner workflow และ document invariants. Models/provider adapters ยังคุม bounded jobs, cancel, progress และ truthful partial errors ตาม G8

## 6. ลำดับส่งมอบที่แนะนำใหม่

1. **พิสูจน์ native OCR/clean ก่อน:** Rust เรียก detector/OCR และ LaMa/AOT artifacts เดิมผ่าน ONNX/native runtime บน CPU; เทียบ multilingual corpus, tensors, geometry/reading order, masks และผล clean กับ Python release. ทดสอบ native OneOCR เมื่อเป็น required engine. ไม่เขียนโมเดลใหม่หรือใช้ Python worker เป็น final backend
2. **พิสูจน์ UI ข้อความก่อนล็อก toolkit:** Thai/IME/vertical text, selection/edit/undo, styles/rotation/placement และ shared canvas/export layout บน fonts/images เดียวกัน
3. **พิสูจน์ไฟล์เก่า:** Rust อ่าน Kiwi bubble tea.mxpr, render, save-copy/reopen โดยรักษา originals/patches/text/styles/positions/IDs/metadata; ยังไม่เขียนทับไฟล์ต้นฉบับ. สามข้อแรกต้องมีหลักฐานผ่านก่อนลงทุน editor เต็ม
4. **รวม workflow หลัก:** import → detect/OCR → translation → clean → manual correction/text placement → undo → save/reopen; retained local/online providers, context/cache/manual protection, cancel/retry และ per-page checkpoints. Editor ของไฟล์เดิมอาจส่งมอบก่อน vision integration ได้หลัง feasibility gates ผ่าน
5. **เพิ่ม export ที่ใช้จริง:** selected edited images และ ZIP เฉพาะภาพที่แก้แล้วจาก compositor เดียวกัน; ตรวจ names/page order/dimensions/rendered pixels และ partial failures
6. **รวม GPU/batch และ installer:** required GPU profiles, chapter-size corpus 88 หน้า, lazy loading/bounded memory, crash/recovery, clean Windows no Python และ owner acceptance

ใช้โมเดลเดิมและ native runtime เป็นหลัก; Python ใช้เป็น development oracle/เครื่องมือเตรียม artifact เท่านั้น. Photocraft เป็นตัวอย่าง canvas/commands/masks/manual repair ไม่แทน OCR หรือ LaMa/AOT โดยอัตโนมัติ. No-Python ไม่บังคับ dependency เป็น Rust ล้วน. งาน first slice ยังคงมี gate เรื่อง vision/Thai/text/`.mxpr` แต่ **ไม่มี PSD/PDF blocker**. รหัส P0–P7 เป็น work packages; ลำดับตัดสินใจล่าสุดอยู่ที่ [PLAN §1.1 และ §8](PLAN.md)

Gate ที่คง: G1 text, G3 required native OCR, G4 retained models, G5 project format, G7 package, G8 job lifecycle; G6 เฉพาะเมื่อพบ legacy Webtoon data. G2 PSD ไม่ใช่ acceptance ของรุ่นแรก. Binary save ของ owner อยู่ตำแหน่งเดิม ไม่ copy เข้า docs หรือ commit โดยอัตโนมัติ
