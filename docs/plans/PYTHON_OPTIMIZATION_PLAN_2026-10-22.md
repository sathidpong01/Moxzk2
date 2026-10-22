# แผนแก้ความถูกต้องและลดเวลารอของ Python — 22 ตุลาคม 2026

**สถานะ: SOURCE ACCEPTANCE COMPLETE — S0–S7; Python/PySide เท่านั้น**

## Implementation checkpoint

Completed implementation and measured source-runtime acceptance are recorded in [final results](../performance/PYTHON_OPTIMIZATION_RESULTS_2026-10-22.md). The [Ollama research](../research/OLLAMA_GEMMA4_2026-10-22.md) informed metadata, cloud schema/context handling, usage counters and active per-request cancellation. Installed versions/model and the 8192 app context budget remain unchanged; cloud output still requires strict local validation. Installer/frozen-worker and human translation-quality acceptance are outside this completion claim.

- S0: reproduced B01–B03 red against the planning baseline; added executable regressions.
- S1/S2: ordered save tickets, generation guards, stable text binding and cancellation fixes are green in focused tests.
- B04 confirmed from H01: an in-flight translation published new blocks beside the old layout. Keep work local and publish blocks/layout together; protect short publication/snapshot sections, never inference/network waits.
- B05 confirmed: error and finished advanced the task queue twice. One failed worker could start two waiting workers. Fixed in `d5c26dd` with a red/green queue regression.
- S3: bounded retained models, deferred release, provisional 120-second idle policy (`2d888ce`); whole chapter and ten repeated one-page desktop batches retain two ONNX sessions. Peak RSS 1.91 GiB and total device VRAM 2720 MiB in the measured run. Local release/reload parity and timings pass.
- S4: automatic review fingerprints actual context/settings/drafts/bindings; successful post-apply markers avoid self-invalidating requests. Explicit review bypasses markers.
- S5: diagnosed CJK fragments and malformed JSON delimiters separately. First-request language/schema/syntax instructions retain strict validation and four attempts. Final run accepted 94/95 translation/review chunks on the first attempt, one on the second, no exhausted failures.
- S6: measured reused isolated OneOCR worker: 1.213 s one-shot median → 0.333 s warm; 30 actual calls preserve ordered text hashes. Frozen builds keep one-shot fallback (`a37bfe5`).
- B06: Kiwi GUI acceptance found old selection cleanup queued an empty edit that could apply to the same object ID after reopen. Flush pending edits and clear selection before document reset; adopt legacy block IDs only on unambiguous matches. Actual 33-page Kiwi copy lane now passes immediate sidebar/canvas edit, undo/redo, Save/Save As/reopen and selected ZIP (`build/python-workflow/optimization-kiwi-05`). Owner input and preferences hashes unchanged.
- B07: production OneOCR response reader can encounter a transient Windows sharing lock after atomic publication. Retry only native errors 32/33 within the existing deadline; held-lock regressions and 2,000 real-worker calls pass.
- S7: visible raw chapter (26 nonblank complete plus two pure-white expected skips), ten repeats, 4K copied input, actual cancel/retry, editor/Undo/Redo/Save/Save As/reopen/ZIP and data/resource audits pass. Final raw Save/Save As/reopened data have zero canonical differences and all 191 blobs match. Failed runs remain in `build/`; no FAIL is counted as PASS. Final regression count is in the linked report.

The sections below preserve the original acceptance requirements and historical baseline findings. OPEN/pending descriptions there describe the planning baseline; current completion and limitations are recorded above and in the final results.

ฐานโค้ดตอนวางแผน `a03b03dd` บน `codex/python-return`; Python/PySide เท่านั้น Rust ยังพักอยู่ แผนนี้เป็นงานเฉพาะรอบจากผลวัด ไม่ใช่ roadmap ถาวร

## เป้าหมายและสิ่งที่คงไว้

ลดเวลารอระหว่าง batch/การแก้หน้าเดิม โดยไม่ทำคำแปลผิดกรอบ ไม่ให้ Save เก่าเขียนทับข้อมูลใหม่ และไม่ส่งงาน AI เพิ่มหลังยกเลิก คง `.mxpr` v2, renderer/layout เดิม, Undo, คำแปลที่แก้มือ, history, unknown page data และ asset เดิม ไม่เพิ่ม format/provider/toolkit หรือรื้อทั้ง pipeline

หลักฐานฐานอยู่ใน [รายงานวัด Python](../performance/PYTHON_WORKFLOW_2026-10-22.md):

- LaMa ภาพ/mask เดิม: CUDA 13.47 s ครั้งแรก → 1.33 s เมื่อใช้ cache → 14.72 s หลังเรียกปล่อย cache จริงแล้วเริ่มใหม่; ผลภาพตรงกันภายใน provider เดียวกัน
- แอปเรียก `release_model_caches()` ทุกครั้งที่จบ batch จึงเสียค่า init ซ้ำได้
- รอบหลักมี Ollama จริง 16 คำขอ รวม 27.39 s; มี structured-output retries 2 ครั้ง การทบทวน Story ซ้ำแยกอีกครั้งใช้ 3 คำขอ / 2.76 s
- OneOCR ประมาณ 1.3–1.4 s ต่อหน้า ยังไม่แยก startup กับ recognition
- Save 3 หน้า: 70 ms ครั้งแรก / 8 ms ครั้งซ้ำ; ZIP 3 หน้า 283 ms จึงไม่รื้อ Save เพื่อความเร็วในรอบนี้ แต่ต้องแก้ความถูกต้องของลำดับ Save ตาม B03 ก่อน
- ตัวเลขเหล่านี้เป็น sample ไม่ใช่ SLA; warm-repeat ในเครื่องมือเก็บ cache ต่างจาก lifecycle จบ batch ปกติของ desktop

## บัคที่พบเพิ่มขณะวางแผน

ทดสอบ offline ด้วย production methods และข้อมูลจำลอง ไม่เรียกโมเดลจริง ไม่เปิดหน้าต่าง และไม่เขียน preferences ผลที่ต้องการยังไม่ผ่าน; รหัส exit 1 ของ probe ตั้งใจบอกว่าความถูกต้องยัง FAIL ดู [ผล JSON](python-optimization-2026-10-22/bug-probes.json)

| ID / ความสำคัญ | สิ่งที่ยืนยันได้ | ผลกระทบและตำแหน่ง |
|---|---|---|
| **B03 / P0 — Save snapshot เก่าเขียนทีหลัง snapshot ใหม่** | จับงาน batch autosave revision 5 และ manual Save revision 6 แล้วควบคุมให้ revision 6 เขียนก่อน ผลไฟล์กลับเป็น **revision 5 แต่ UI ยัง clean** | `app/controllers/projects.py` และ writer ใน `app/projects/project_state_v2.py` มี single-writer lock แต่ไม่มีการกัน snapshot ล้าสมัย lock กันการเขียนพร้อมกัน ไม่รับประกันลำดับงานจากสองคิว นี่เป็นช่องโหว่ที่ยังเหลือหลังงาน snapshot รอบก่อน ความถี่บน desktop จริงยังไม่ได้วัด |
| **B01 / P0 — Story review แก้ข้อความผิดกรอบ** | สอง block มี object ID ต่างกันและ draft เดิมเหมือนกัน; สลับลำดับ rendered items แต่ไม่เปลี่ยน IDs แล้วให้ review แก้เฉพาะ block A ผลไปเปลี่ยน item B | `pipeline/batch_processor.py::review_memory_translations` ใช้ `zip(rendered, items)` จับคู่ตามลำดับ แทน stable ID การเทียบ draft อย่างเดียวแยกข้อความที่เหมือนกันไม่ได้ |
| **B02 / P1 — ยกเลิกแล้ว checkpoint ยังเริ่ม AI request** | ตั้ง worker ว่า cancelled **ก่อน** เข้า retrospective review แล้ว engine mock ถูกเรียก extract facts 1 ครั้ง แทน 0 | retrospective path เรียก `checkpoint()` โดยไม่ส่ง `is_cancelled` และเช็กยกเลิกช้า เส้นทาง `update_story_memory` มี callback อยู่แล้ว ควรใช้กติกาเดียวกัน |

สถานะทั้งสาม: **CONFIRMED IN OFFLINE REPRO / OPEN** ไม่ได้อ้างว่าเกิดความเสียหายกับไฟล์เจ้าของจริง B03 ใช้ controlled reverse scheduling เพื่อพิสูจน์สิ่งที่โค้ดยอมให้เกิด ไม่ได้อ้างว่าเป็นลำดับที่ scheduler จะเลือกทุกครั้ง B01/B02 ใช้ผล review/engine แบบ offline เพื่อแยกบัคการ apply/control flow ออกจากคุณภาพ AI

วิธีทำซ้ำจาก repo root:

```powershell
.venv/Scripts/python.exe docs/plans/python-optimization-2026-10-22/reproduce_bugs.py
```

probe เขียนเฉพาะ fixture/output ใต้ ignored `build/python-plan/` และไม่อยู่ใน test discovery ปกติ เมื่อเริ่มแก้ ให้ย้ายแต่ละกรณีไปเป็น regression test ที่ต้องเปลี่ยนจากแดงเป็นเขียว

## ลำดับส่งมอบ

`S0 baseline → S1 Save ordering → S2 Story binding/cancel → S3 model lifetime → S4 skip unchanged review → S5 retry diagnosis → S6 OCR decision → S7 whole-flow acceptance`

S1 และ S2 เป็น gate ความถูกต้องก่อนเพิ่มอายุ cache/ลดคำขอ ไม่แก้เร็วด้วยการปิด validation หรือทิ้ง Story ทั้งระบบ หากบัคใหม่โผล่ระหว่างทำ ให้บันทึก repro, ผลกระทบ และเพิ่มงานก่อน gate ที่เกี่ยวข้อง

### S0 — ตรึง baseline และเตรียมชุดทดสอบ

**ขอบเขต:** tests/เครื่องมือ/หลักฐาน ไม่แก้ runtime

1. ตรวจ HEAD, diff และงานที่กำลังทำจริงก่อนเริ่ม เก็บ owner fixture แบบ read-only และใช้สำเนาใหม่ใต้ `build/` ทุกครั้ง
2. เปลี่ยน B01–B03 เป็น regression tests แยกกรณี พร้อมทดสอบ baseline ปัจจุบันเพื่อยืนยันว่าจับ symptom ตรงจริง
3. เก็บจำนวน AI requests แยก translation/retry/checkpoint/review, จำนวน session init, เวลาแต่ละช่วง และ RSS/VRAM ที่ 1/2/5/10 batch โดยไม่เอาเวลาซ้อนมาบวกซ้ำ
4. เก็บ settings fingerprint ก่อน/หลังทดสอบและปิด host ขณะ isolation ยังทำงาน เก็บ credentials เฉพาะในระบบเดิม ไม่ใส่ลง log/fixture

**ผ่านเมื่อ:** red tests ของสามบัคเกิดด้วยสาเหตุที่ระบุ, baseline เดิมที่เกี่ยวข้องยังผ่าน, hash ของ owner inputs และ preferences ไม่เปลี่ยน ไม่มีปัญหา harness ถูกนับเป็นบัค product

### S1 — บันทึกตามลำดับที่ถูกต้องและกัน callback ล้าสมัย (B03)

**Owned paths:** `app/controllers/projects.py`, `app/projects/project_state_v2.py` เฉพาะที่จำเป็น, save-consistency tests

**แนวทางเล็กสุดที่ต้องพิสูจน์:** รวมกติกาของ Manual Save, Save As, realtime/recovery autosave และ per-page batch autosave ที่จุดจัดส่งงานเดิม ใช้ identity ของเอกสาร + ปลายทางที่ normalize แล้ว + ลำดับ snapshot ที่จับไว้; ใช้ dirty revision สำหรับ clean-state แต่ไม่ถือว่าเป็นตัวจัดลำดับที่พอเสมอ เนื่องจาก worker บางเส้นทางแก้ state นอก Undo ได้

นำรูปแบบ project-identity/revision guard ที่มีใน `controller.py` ตอน rebuild memory มาพิจารณาใช้ซ้ำ ถ้าครอบคลุม open/new/reopen ที่ใช้ชื่อเดิมไม่พอจึงเพิ่ม generation counter ภายใน controller ไม่สร้าง job framework ใหม่หรือเขียน token ลง schema v2

- snapshot เก่าต้องไม่เขียนทับ snapshot ใหม่ที่สำเร็จแล้วในเอกสาร/ปลายทางเดียวกัน ตรวจตอนงานเข้าถึงผู้เขียนจริง ไม่ตรวจเฉพาะตอน enqueue
- แยกผล `saved / superseded / failed` ให้ callback ไม่ถือว่า superseded คือ “บันทึก state ปัจจุบันสำเร็จ”
- callback จากเอกสารเดิมต้องไม่ทำเอกสารใหม่ clean, ล้าง recovery ใหม่, เปลี่ยน path/title กลับ หรือเรียก post-save action ผิดงาน
- Save As ไปปลายทางอื่นที่ผู้ใช้สั่งยังต้องทำได้ การ coalesce ใช้เฉพาะ autosave ที่ซ้ำกัน ห้ามเงียบ ๆ ทิ้ง explicit manual save
- single-writer/transaction/rollback ที่ผ่านแล้วต้องคงอยู่

**Acceptance:** B03 เขียวทั้งลำดับเก่า→ใหม่และใหม่→เก่า; manual/autosave ผสมกัน; same filename หลังเปลี่ยนเอกสาร; Save As คนละชื่อ; เก่า fail หลังใหม่สำเร็จ; ใหม่ fail แต่เก่าสำเร็จต้องไม่แสดงว่าข้อมูลใหม่บันทึกแล้ว; recovery/dirty state และไฟล์ reopened ตรงกับงานล่าสุดที่สำเร็จอย่างถูกต้อง เก็บประวัติ/unknown values/blob เดิมครบ

**Rollback:** revert การจัดส่งและ token/callback guard เป็นชุดเดียว พร้อมคง red test/บันทึกข้อจำกัดไว้ ไม่มีการย้อนไฟล์ข้อมูลผู้ใช้หรือ format migration

### S2 — จับคู่ Story ด้วย identity และยกเลิกให้ถูกจุด (B01/B02)

**Owned paths:** `pipeline/batch_processor.py`, `modules/translation/story_facts.py`, `modules/translation/story_memory.py` ถ้าจำเป็น, matching/Story tests

**B01:** ใช้ object ID เป็นหลักในการผูก TextBlock ↔ rendered item; อย่าใช้ `zip` หรือข้อความอย่างเดียว ตรวจการใช้ matcher เดิมใน `app/controllers/text.py` ก่อนเขียนใหม่ หากต้องใช้ร่วมกันให้ย้ายเฉพาะ logic ข้อมูลไปไว้ที่จุดร่วมเล็ก ๆ ไม่ดึง Qt widget/controller เข้า core และไม่ขยายเป็น matching framework

Legacy ที่ไม่มี ID ต้องใช้ fallback ที่จับคู่ได้หนึ่งเดียวอย่างปลอดภัย; duplicate/ambiguous ให้ข้ามอย่างมีสถานะ แทนเดาหรือสลับกรอบ ห้ามทิ้งทั้งหน้าเพียงเพราะมี manual text เพิ่มมาหนึ่งกรอบถ้ารายการอื่นยังจับคู่ได้แน่นอน

**B02:** เช็ก cancellation ก่อน checkpoint และส่ง callback เดียวกับเส้นทาง update memory; เช็กก่อนเริ่ม request ถัดไปและก่อน apply ผลที่กลับมา จัด `InterruptedError` เป็นการยกเลิก ไม่รายงานเป็น AI failure ทั่วไป เก็บ checkpoint ที่ commit ไปแล้วไว้ และห้ามผลกลับไปใช้กับเอกสาร/หน้าอื่นหลัง open/new/reorder

**Acceptance:** B01/B02 เขียว; IDs สลับลำดับ ข้อความซ้ำ rotation/manual style และ legacy missing IDs; manual translations ไม่ถูกแก้; ยกเลิกก่อนเริ่มทำให้ request count=0; ยกเลิกระหว่างกลุ่มไม่เริ่มกลุ่มถัดไป; late response ไม่แตะเอกสารใหม่; cancelled/failed review ไม่ถูกทำเครื่องหมายว่าสำเร็จ

**ข้อจำกัด:** synchronous request ที่ออกไปแล้วอาจต้องรอ response/timeout ไม่รับปาก abort เครือข่ายทันที การยกเลิกต้องหยุดงานใหม่และไม่ apply ผลที่ไม่ควรใช้

**Rollback:** แยก revert matching และ cancel propagation ได้ ไม่ย้อนข้อมูลที่ผู้ใช้แก้ และยังไม่เปิดระบบ skip-review จนข้อกำหนดนี้ผ่าน

### S3 — เก็บโมเดลที่ใช้อยู่ข้าม batch อย่างมีขอบเขต

**ขึ้นกับ:** S1/S2 ผ่าน; ใช้ baseline/cache lifetime ที่วัดไว้แล้ว

**Owned paths:** `controller.py`, `pipeline/main_pipeline.py`, factory เฉพาะที่จำเป็น และ cache/resource tests

- เปลี่ยนจากทิ้งทุกอย่างหลัง batch สำเร็จ เป็นใช้ cache เดิมต่อระหว่างงานในโปรเจคเดียวกัน
- ปล่อยเมื่อปิด/เปลี่ยนโปรเจค, เปลี่ยน model/provider และเมื่อ idle ตามนโยบายที่วัดแล้ว โดยไม่ปล่อย session ขณะ inference ยังใช้อยู่
- แยกการปล่อยภาพชั่วคราว/ข้อมูลหน้าออกจากการทิ้ง model weights ห้ามเก็บ image history เพิ่มโดยอ้างว่าเก็บโมเดล
- ตรวจ cache ใน `PipelineEngine`, handler และ factory ด้วย ปัจจุบัน factory เป็น dict ตาม configuration key การยกเลิก teardown โดยตรงอาจเก็บหลาย session เมื่อสลับภาษา/provider/settings ต้องคงจำนวน active models อย่างมีขอบเขต
- เริ่มจากนโยบายภายในที่เรียบง่าย ไม่เพิ่มเมนูหรือทางเลือกหลายแบบ และไม่ warm-up ทุกโมเดลเมื่อเปิดแอปโดยยังไม่มีงาน

**Acceptance:** รอบที่สอง config เดิมไม่สร้าง LaMa session ใหม่; เปลี่ยน provider/model สร้างใหม่ตามจำเป็น; 10 batch ไม่สะสม engine/session ตามจำนวนรอบ; RSS/VRAM วัดและรายงานที่ 1/2/5/10 รอบ; cancel/failure/close ปลอดภัย; ภาพและ project semantics ตรงกัน เทียบเวลารอบที่สองกับ baseline โดยไม่อ้างว่าทุกหน้าจะเร็วขึ้น 11–13 s

**Memory gate:** cache ต้องอยู่ในงบที่วัดได้บน RTX 3050 8 GiB ร่วมกับ UI/ภาพจริง ไม่ใช้ RSS แทน VRAM และไม่กำหนดว่าหน่วยความจำต้องคืนเป็นศูนย์ทันทีเพราะ allocator อาจ reserve ไว้ หากยังหานโยบายที่รักษาหน่วยความจำได้ไม่ได้ ให้คง teardown เดิม

**Rollback:** คืนการปล่อยโมเดลหลัง batch ตามเดิม โดยคง fixes ความถูกต้อง S1/S2

### S4 — ข้าม automatic review เฉพาะ input ที่ไม่เปลี่ยน

**ขึ้นกับ:** S2 และ cache identity ที่ผ่านแล้ว

**Owned paths:** retrospective review/prompt construction และ Story tests

- fingerprint จาก input ของ request ที่สร้างจริง: source และ nearby evidence ที่รวมลำดับหน้า, rules/notes/glossary ที่มีผล, model/settings, eligible draft และ stable object binding ไม่ใช่ page number/boolean “เคย review แล้ว”
- cache marker เฉพาะ request ที่ผ่าน validation และ apply/ตัดสินว่า unchanged สำเร็จ; error/cancel/partial result ห้ามตีตราทั้งหน้าเสร็จ
- เมื่อ review แก้ draft สำเร็จ ต้องออกแบบ marker กับ draft หลัง apply ให้ไม่ทำ request ซ้ำวนเพราะ fingerprint เปลี่ยนจากผลของตัวเอง
- เริ่มจาก session-local state ไม่เพิ่ม save format เพื่อ optimization นี้ แยก automatic review ที่เกิดซ้ำจากการ rebuild/reset memory ที่ผู้ใช้สั่งอย่างชัดเจน

**Acceptance:** automatic review input เดิมไม่ส่ง AI ใหม่; เปลี่ยน source/บริบท/notes/rules/model/draft/object mapping แล้ว request ที่จำเป็นกลับมาทำงาน; later evidence ยังแก้ความหมายได้; manual edit ไม่ถูกย้อนไปเป็น AI draft; undo/redo/reorder/open/new/reset invalidates ถูกต้อง; หลังแก้หนึ่งหน้า ไม่ review หน้าอื่นที่ input ไม่เปลี่ยนเพียงเพราะมี batch ใหม่

**Rollback:** ปิด skip marker กลับมา review ตามเดิม ไม่ล้าง facts/คำแปลที่บันทึกไว้

### S5 — ลด structured-output retry จากเหตุจริง

**Owned paths:** `modules/translation/llm/ollama.py`, response/parser tests และข้อมูลวัดคำขอ

1. เก็บ rejection category และจำนวน expected/returned keys โดยไม่ log credentials หรือ prompt/คำแปลของเจ้าของทั้งก้อน
2. จับ shape ที่ผิดเป็น offline fixture; แยก JSON invalid / missing IDs / unexpected IDs / wrong target language / emotion payload ก่อนเลือกแก้
3. แก้ prompt/schema หรือ safe parser เฉพาะสาเหตุที่ยืนยัน ไม่เพิ่ม retry count และไม่ทำ validation ให้อ่อนลงเพื่อให้ตัวเลขดูดี

**Acceptance:** fixture ผิดเดิมยังถูกปฏิเสธเมื่อข้อมูลไม่ครบ; shape ที่รองรับโดยตั้งใจผ่าน; all-or-nothing translation, source IDs และ prior manual edits ยังปลอดภัย; ทดสอบ live หลายหน้าและรายงานทั้ง first-attempt acceptance กับจำนวนคำขอ/เวลา ไม่ใช่เลือกเฉพาะรอบเร็ว

**Rollback:** คืน prompt/parser เดิมพร้อม strict validator และข้อจำกัดเดิม

### S6 — ตัดสินใจเรื่อง OneOCR จากเวลาภายใน worker

**Owned paths:** `modules/ocr/oneocr_engine.py`, `oneocr_worker.py`, OCR tests/เครื่องมือวัด

แยก PNG encode, process/import startup, โหลด native runtime, recognition และ read response ก่อน ถ้า startup เป็นส่วนน้อยให้จบงานที่ measurement; ถ้าคุ้มจริงจึงพิจารณา worker เดียวที่ reuse ต่อใน session ไม่ย้าย native DLL เข้า GUI เพื่อหวังความเร็ว

**Acceptance ก่อนเปลี่ยน lifecycle:** OCR text/จำนวนกรอบตรงกับ baseline, mapping ต่อหน้าไม่ปน, timeout/cancel/crash กู้ worker ได้, ปิดแอปไม่มี process ค้าง, RSS ไม่เพิ่มตามหน้า ถ้าทำ worker ต่อเนื่องให้มีทางย้อนเป็น one-shot แบบเดิม

### S7 — ตรวจรับ flow ทั้งบทและสรุปผลจริง

ใช้สำเนา raw English chapter เต็มและ Kiwi saved-project คนละ lane; ทดสอบ GUI จริงหลัง unit/offline tests ผ่าน: import/open → Detect/OCR/Translate/Clean → แก้มือ → รันหน้าเดิม → cancel/retry → Save/Save As/reopen → edited/selected ZIP

เก็บภาพ/ตัวอักษร/IDs/ประวัติ/unknown data/assets และคุณภาพคำแปลแยกจาก performance วัด first run กับ repeated batch, request/session-init counts, p50/p95 เมื่อมีจำนวนรอบพอ, RSS และ VRAM ทั้งบท ตรวจ settings fingerprint/hash input ก่อนหลังทุก run

**จบเมื่อ:** B01–B03 มี green regressions, ไม่มีไฟล์ใหม่ย้อนเป็น revision เก่า, Story ยังรักษาหลักฐาน/คำแปลมือ, cache ไม่สะสมไม่จำกัด, ลดเวลาหรือจำนวน request ได้ใน flow จริง และไม่มี FAIL ที่ถูกซ่อนเป็น PASS ข้อใดยังไม่ได้รันต้องระบุ NOT RUN/MANUAL REQUIRED

## ข้อสงสัยที่ต้องทดสอบ ไม่ใช่บัคที่ยืนยันแล้ว

| ID | สถานะ / สิ่งที่ต้องแยกวัด | Gate |
|---|---|---|
| H01 | snapshot อิสระหลัง capture ผ่านแล้ว แต่ background batch ยังแก้ shared state ระหว่าง capture ได้หรือไม่ ต้อง stress/reproduce ให้เห็นก่อนเลือกระบบ publish/lock; ห้ามอ้างว่ามี document-wide transaction แล้ว | S1/S7 |
| H02 | เก็บ cache นานขึ้นแล้ว factory dict สะสม configuration เก่าแค่ไหน เป็นความเสี่ยงของการเปลี่ยน lifecycle ไม่ใช่เหตุให้เก็บทุก engine ไว้ | S3 |
| H03 | OneOCR 1.3–1.4 s หมดกับ startup เท่าไร ยังห้ามสรุปว่าต้องมี persistent worker | S6 |
| H04 | visible canvas, 4K/บทใหญ่, VRAM peak และ cancel under load ยังไม่ถูกยืนยันจาก Qt offscreen 3 หน้า | S7 |

หาก H01 ยืนยันข้อมูลปน revision ให้เพิ่ม B04 และแก้ก่อน performance ไม่ใช้การเพิ่ม cache กลบปัญหา

## วิธีทำงานและสิ่งที่ไม่ทำในแผนนี้

- หนึ่งชุดเปลี่ยนแปลงต่อหนึ่งข้อ พร้อม regression/ผลวัด/rollback ก่อนรวมงาน ไม่รวมทั้งแผนเป็น refactor ใหญ่
- งานเก็บข้อมูล retry กับเครื่องมือวัดทำแยกจาก model lifecycle ได้ แต่ writer ของ `batch_processor.py` และ save contract ต้องมีเจ้าของเดียว; การวัด GPU/AI ใช้ทีละงานเพื่อไม่ปนเวลา
- AI จริงใช้ Ollama `gemma4:31b-cloud` เท่านั้น; response อื่นใช้ offline fixtures รักษา preferences ของเจ้าของเป็น GPU on, OneOCR, LaMa, English → Thai, Ollama gemma4 ตามที่เจ้าของเลือก
- ไม่ย้าย Rust กลับมา ไม่เปลี่ยน `.mxpr` v2 ไม่รื้อ renderer ไม่เพิ่ม dependency/framework ใหม่ และไม่ลบ Webtoon หรือฟีเจอร์อื่นจากงานเพิ่มความเร็วนี้
- บัคจาก probe รอบนี้ยังเปิดอยู่ จงอย่าใช้ข้อความ “ทดสอบ Save ผ่านแล้ว” จากรอบก่อนมาปิด B03 การรัน probe ครั้งแรกมี error ใน harness ที่ตรวจ Mock แทน `.emit`; แก้ harness ก่อนจึงได้ผลยืนยันทั้งสาม ไม่มี product fix ในรอบวางแผน
