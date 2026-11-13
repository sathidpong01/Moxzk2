# แผนย้ายการแปลไป Google Gemini API

สถานะ: **ย้าย runtime แล้ว รอเจ้าของยืนยันด้วย Google key/project จริง** — ตรวจเอกสารทางการและลงมือวันที่ 13 พฤศจิกายน 2026 เจ้าของเลือก Google API เป็นช่องทางเดียวแทน Ollama ด้วยข้อจำกัดค่าใช้จ่ายที่พบในการใช้งานของตน ไม่ใช่ข้อสรุปว่าทุกบัญชี Ollama มีเงื่อนไขเหมือนกัน ดู [หลักฐาน Google](verification/google-api.md) แยก build/controlled tests จาก live acceptance

โค้ดปัจจุบันเป็น `Translation/GoogleApiClient.cs` และ credential `Moxzk.Avalonia.GoogleApi` เส้นทาง Ollama client ถูกลบและย้าย caller ทั้งหมดแล้ว ไม่อ่าน/ลบ credential Ollama เดิม หลักฐาน Ollama เก่าพิสูจน์เฉพาะ implementation เดิม ไม่ยืนยันสิทธิ์/คุณภาพของ Google เอกสารนี้บันทึกขอบเขตย้ายที่แทนข้อกำหนด Ollama-only ดู [แผนงานหลัก](APP_FLOW.md)

## 1. API และโมเดลที่จะเริ่มตรวจ

Google ประกาศ `gemini-4-hydrogen` เป็น GA วันที่ 12 พฤศจิกายน 2026 และมี free tier จึงเป็นโมเดลแรกที่จะทดสอบกับงานจริง ไม่รับรองล่วงหน้าว่าแปลไทยดีกว่าโมเดลเดิม `gemini-3.8-flash` อยู่ในรุ่นก่อนหน้าแล้ว อย่าใช้รายชื่อใน skill เก่าหรือ alias `latest` เป็นข้อพิสูจน์ความพร้อมของโมเดล ดู [release notes](https://aistudio.google.com/docs/changelog) และ [models](https://aistudio.google.com/docs/models)

Hydrogen รองรับทั้ง GenerateContent และ Interactions; Google แนะนำ Interactions สำหรับงานใหม่ ส่วน GenerateContent ยังรองรับ แผนนี้เลือก **Interactions แบบ stateless** ผ่าน .NET `HttpClient` โดยตรง ไม่เพิ่ม SDK ภาษาอื่นหรือสะพาน Python และไม่สร้าง framework หลาย provider ดู [Hydrogen migration guide](https://aistudio.google.com/docs/whats-new-gemini-4-hydrogen) และ [API overview](https://aistudio.google.com/docs/interactions-overview)

สัญญาที่ต้องทดสอบกับ REST fixtures ก่อนใช้จริง:

- `POST https://generativelanguage.googleapis.com/v1beta/interactions`, header `x-goog-api-key`, JSON content; ตัวอย่าง structured-output ปัจจุบันระบุ `Api-Revision: 2026-05-20` จึงต้องตรึง revision และทดสอบ payload ของ revision นั้น ไม่ผสมตัวอย่าง SDK คนละรุ่น
- ส่ง `model`, `system_instruction`, `input`, `store: false`, `background: false`, `stream: false`; ไม่ส่ง `previous_interaction_id` ให้บริบทที่แอปจับไว้เป็นแหล่งความจริงของแต่ละงาน
- ประกาศ `response_format` เป็น `{ "type": "text", "mime_type": "application/json", "schema": ... }` สำหรับ `translations` และ optional `memory` ตามสวิตช์เดิม ใช้ schema เล็ก ไม่เพิ่ม tools/function calling
- ตรวจ `status: completed` แล้วอ่านเฉพาะข้อความคำตอบจาก `steps` ที่เป็น `model_output` และ content ชนิด `text`; `output_text` ในตัวอย่าง SDK ไม่ใช่ field ที่จะสมมติว่ามีใน REST JSON ไม่เอา thought/tool content มาเป็นคำแปล

อ้างอิง [create interaction](https://aistudio.google.com/api-reference/interactions-api/create-interaction), [structured outputs และ REST examples](https://aistudio.google.com/docs/structured-output), [storage/state](https://aistudio.google.com/docs/interactions-overview#data-storage-retention) API reference มี stable v1 ด้วย แต่รอบแรกยึด v1beta ที่มีตัวอย่าง Hydrogen/structured output ข้างต้น ไม่เพิ่มการสลับ endpoint อัตโนมัติ

Hydrogen ใช้ thinking `low`, `medium`, `high`, `xhigh`; ค่าเริ่มต้นของ Google เป็น `high` และไม่รับ `minimal` เจ้าของขอเพิ่มตัวเลือกระดับภายหลังการย้าย API: settings ของแอปเริ่มที่ **Low** บันทึก `ThinkingLevel` และส่ง `generation_config.thinking_level` ตามที่เลือก **Default** ไม่ส่ง field นี้เพื่อใช้ค่าของโมเดล รายการแสดงเฉพาะระดับใน [support table](https://aistudio.google.com/docs/thinking#thinking-levels); รุ่นที่ยังไม่มีข้อมูลแสดง Default เท่านั้น คิว/retry เก็บระดับตอนเริ่มงาน ไม่เปลี่ยนตามการตั้งค่าภายหลัง ยังไม่มีผลเทียบความเร็ว/คุณภาพจริง ตั้ง `max_output_tokens` 65,536 และ `thinking_summaries: none` ไม่ส่ง sampling parameters ดู [migration checklist](https://aistudio.google.com/docs/whats-new-gemini-4-hydrogen#migrate-from-gemini-3-8-flash)

## 2. รายชื่อโมเดลและ free tier ต้องแยกกัน

ใช้ `GET https://generativelanguage.googleapis.com/v1beta/models` พร้อม pagination ตรวจ metadata/ความสามารถสร้างข้อความ และกรองรุ่นที่เข้ากับสัญญา structured output ของแอป ไม่เสนอ image/audio/embedding เป็นโมเดลแปล รายการ API ไม่ได้พิสูจน์สิทธิ์ inference หรือว่าใช้ฟรีด้วย key นี้ โมเดลที่เลือกต้องผ่านคำขอทดสอบโดยตั้งใจ ไม่มีการยิงทดสอบแอบแฝงตอนเปิด Settings ดู [list models](https://aistudio.google.com/api-reference/models/list-models) และ [model metadata](https://aistudio.google.com/api-reference/models)

free tier จำกัดตาม Google project/โมเดลและเงื่อนไขบัญชี ไม่ใช่ต่อ key; ห้าม hard-code จำนวนหน้าฟรีหรือ RPM/RPD เป็นคำรับรอง ให้เปิด [active limits ใน AI Studio](https://aistudio.google.com/rate-limit) แทน การเลือกโมเดลใน free-tier catalog ไม่ทำให้คำขอของ project ที่ผูก billing กลายเป็นฟรีอัตโนมัติ แอปไม่เปิด billing ไม่สลับไปโมเดลเสียเงิน และไม่แสดงคำว่า “รับประกันฟรี” ดู [rate limits](https://aistudio.google.com/docs/rate-limits), [pricing](https://aistudio.google.com/docs/pricing) และ [API key/project setup](https://aistudio.google.com/docs/api-key)

เอกสาร key ปัจจุบันระบุว่า key ใหม่จาก AI Studio เป็น authorization key ตั้งแต่ 28 พฤษภาคม 2026; unrestricted standard key ถูกปฏิเสธ ส่วน standard key ที่ตั้ง restrictions ยังใช้ได้ คำแนะนำใน Settings ต้องอ้างอิง [ชนิด key ปัจจุบัน](https://aistudio.google.com/docs/api-key#api-keys) ไม่บังคับ regex รูปแบบ key จากความจำ และไม่แนะนำให้ปลด restrictions เพื่อแก้ permission error

`store:false` ปิดการเก็บ Interaction เพื่อเรียกต่อ ไม่ใช่คำรับรองว่า free-tier content จะไม่ถูกใช้ปรับปรุงผลิตภัณฑ์ เงื่อนไขข้อมูลของ free/paid ต่างกัน ให้ลิงก์ [pricing/data use](https://aistudio.google.com/docs/pricing) และ [terms](https://aistudio.google.com/docs/terms) จากคำอธิบายการส่งข้อความ โดยยังไม่อัปโหลดภาพหน้า

## 3. ลำดับลงมือและเกณฑ์ปิดแต่ละช่วง

รายการนี้เป็นขอบเขตการย้ายที่ลงมือแล้ว ไม่ใช่รายการฟีเจอร์ใหม่หลังจบงาน ส่วนการรันด้วย key จริงในข้อ 5 ยังรอเจ้าของ รายงานผลตรวจอยู่ใน [verification](verification/google-api.md)

1. **ย้าย transport และ credential พร้อมกัน**: เพิ่ม Google client ที่แทน Ollama client โดยตรง ย้ายทุก caller ในหน้าตั้งค่า/toolbar/selected-frame/page queue ทดสอบ request/response ใหม่แล้วลบเส้นทาง Ollama ที่หมดหน้าที่ ไม่คง provider selector หรือ fallback เปลี่ยนชื่อ UI/ลิงก์/key help ให้ตรง Google
2. **แยกการตั้งค่าเก่าให้ชัด**: ใช้ Windows Credential Manager target ใหม่ เช่น `Moxzk.Avalonia.GoogleApi`; ไม่อ่าน/ส่ง Ollama key ไป Google และไม่ลบ credential เก่าโดยพลการ ปรับ preference schema ให้จำได้ว่า model เป็นของ Google; เก็บภาษาเดิมได้แต่ต้องไม่เอา `gemma4:31b` มาเป็น Google model ห้ามบันทึก key ใน JSON/`.moxzk`/log/error URL; ใส่ header แทน query string และไม่ตาม redirect ที่อาจพา key ไป host อื่น ดู [key authentication](https://aistudio.google.com/docs/api-key)
3. **ต่อสัญญาคำแปลและบริบทเดิม**: ย้าย strict semantic validation ออกจากความหมาย Ollama โดยไม่ลดการตรวจ exact IDs/duplicate/extra/missing/blank/ความยาว/จำนวนผล และตรวจ memory terms กับ source จริง Schema ไม่รับประกันความถูกต้องของค่า; Google ไม่ enforce string-length และ uniqueness constraints บางตัว ดู [schema limitations](https://aistudio.google.com/docs/structured-output#limitations)
4. **ปิด failure flow ก่อนทดสอบแปลจริง**: แยก credential/permission, quota `429`, model unavailable, blocked content, incomplete/truncated และ network/timeout ให้เข้าใจได้ ไม่รับข้อความปฏิเสธเป็นคำแปล ไม่ทับ output/context เมื่อคำตอบไม่ครบ ไม่มี auto-retry, JSON-repair request, continuation หรือ model/provider fallback ใช้ Stop/report/explicit retry เดิมตามงานที่ยังเข้ากันได้ ดู [API errors](https://aistudio.google.com/docs/api-errors), [safety](https://aistudio.google.com/docs/safety-settings), [retry behavior](https://aistudio.google.com/docs/troubleshooting#retry-strategy)
5. **ตรวจทั้ง flow แล้วจึงกลับไปงานลำดับถัดไป**: controlled REST tests → Release build/smoke → key จริงโดยเจ้าของกับหน้าเดียว/หลายหน้า → เปิด/ปิด context → เปลี่ยนหน้าระหว่างแปล/หยุด/แก้ต้นฉบับ → Undo/Redo → Save/Open/export ยืนยันการรันจริงแยกจาก fixtures พร้อมอัปเดต README และหลักฐาน Google ใหม่ ห้ามนำผล Ollama เก่ามาอ้างแทน

## สิ่งที่คงไว้ในงานย้าย

- หน้าโดยทั่วไปยังส่ง accepted dialogue ทั้งหน้าครั้งเดียว หน้าใหญ่ใช้ chunk bounds เดิม แยก selected-frame correction และไม่แปลทับ output เดิมในคิวปกติ
- summary/terms สะสมมากับคำแปล ไม่มีขั้นวิเคราะห์/อนุมัติเพิ่ม สวิตช์ปิดไม่อ่านหรือเขียน automatic memory; owner notes/glossary ไม่ถูก AI เขียนทับ
- บริบท/Undo ของแอปเก็บใน `.moxzk` ต่อไป ไม่ผูกประวัติกับ server conversation ID; ผลทั้งหน้าและบริบทยังเป็นหนึ่ง Undo ภายใต้ ownership/stale checks เดิม
- ไม่แก้ `.moxzk` format เพียงเพราะเปลี่ยนผู้ให้บริการ; เก็บข้อความเก่าไว้ และทดสอบว่าบริบทเดิมที่ compatible ใช้ต่อได้ การตั้งค่า API อยู่ภายนอกโปรเจกต์
- Detect/OCR/Clean ยังทำในเครื่อง ไม่มีการย้ายไป Gemini โดยปริยาย ความเร็ว Clean mask ยังคงพักไว้ตาม [known issues](KNOWN_ISSUES.md)

## ขอบเขตที่ยังไม่ตรวจ

รอบนี้พัฒนา runtime และตรวจด้วย controlled HTTP responses/isolated Windows credentials ยังไม่ใช้ Google key จริง ไม่เรียก inference และไม่วัด latency/คุณภาพภาษาไทย/ความเหมาะสมกับเนื้อหาทดสอบของเจ้าของ สิทธิ์ free tier, model access และการผ่าน safety ต้องยืนยันด้วย project จริง และอาจเปลี่ยนหลังวันที่อ้างอิง
