# การเชื่อมต่อ Moxzk กับ Antigravity ผ่าน MCP

เอกสารนี้อธิบายสถาปัตยกรรมระบบแปลคู่ขนาน (**MCP ช่องทางหลัก + Google Gemini API ช่องทางรอง**), วิธีติดตั้งกับ Antigravity, ขั้นตอนใช้งานทั้ง 2 รูปแบบ และการแก้ปัญหาเบื้องต้น

---

## 1. สถาปัตยกรรมระบบ (Architecture)

```text
Antigravity (AI Client)
   │  MCP JSON-RPC 2.0 over stdio (stdin/stdout)
   ▼
Moxzk.Mcp.exe  (%LOCALAPPDATA%\Moxzk\mcp\Moxzk.Mcp.exe)
   │  Windows Named Pipe: moxzk-mcp-v1-{pid}-{windowId}
   │  (CurrentUserOnly, 4-byte LE length prefix + UTF-8 JSON)
   ▼
Moxzk.Desktop  (McpPipeHost → McpWorkspaceBridge → EditorDocument)
```

- **Window Registry:** หน้าต่าง Moxzk Desktop ที่เปิด MCP จะบันทึกไฟล์สถานะไว้ที่ `%LOCALAPPDATA%\Moxzk\mcp-windows\{pid}-{windowId}.json` (เปลี่ยนโฟลเดอร์ได้ด้วยตัวแปรสภาพแวดล้อม `MOXZK_MCP_REGISTRY_DIR`) และลบไฟล์ออกเมื่อปิดแอปหรือปิด MCP
- **การเลือกหน้าต่างเป้าหมาย:** หากคำสั่งระบุ `documentId` หรือ `windowId` ระบบจะส่งไปยังหน้าต่างนั้นโดยตรง หากไม่ระบุจะส่งไปยังหน้าต่างล่าสุดที่ใช้งานอยู่
- **สำเนา Proxy แยกจากโฟลเดอร์บิลด์:** การติดตั้งจะคัดลอก `Moxzk.Mcp.exe` ไปยัง `%LOCALAPPDATA%\Moxzk\mcp\Moxzk.Mcp.exe` เพื่อไม่ให้ Windows ล็อกไฟล์ในโฟลเดอร์บิลด์/ติดตั้งระหว่างใช้งาน
- **ความปลอดภัยและการแก้ไขสด (Live-Edit Guard & Undo):**
  - การจัดวางข้อความและวัดฟอนต์ (`AutomaticLettering` / `TextFitting`) ทำนอก UI thread แล้วนำผลลงเอกสารเป็น **1 Undo step ต่อหน้า**
  - การลงคำแปลในหน้าที่ไม่ได้เลือกอยู่จะ **ไม่แย่งโฟกัสหรือสลับหน้า** ของผู้ใช้
  - หากผู้ใช้กำลังพิมพ์หรือลากกรอบบนหน้าที่เลือกอยู่ ระบบจะปฏิเสธการเขียนหน้านั้นชั่วคราวเพื่อไม่ให้เคอร์เซอร์หลุด
  - ไม่มีคำสั่งทำลายข้อมูล (ไม่มีการลบหน้า หรือเขียนทับไฟล์ `.moxzk` โดยตรง)

---

## 2. ระบบคู่ขนานและการสลับช่องทาง (Dual-System Toggles)

Moxzk รองรับการเปิด/ปิด **MCP** และ **Google Gemini API** แยกกันอย่างอิสระ และสลับได้ทันทีขณะทำงาน (**Hot Toggle**) โดยไม่ต้องรีสตาร์ทแอป:

- **บนแถบด้านบนของหน้าต่างหลัก (Top Bar):** มีปุ่มสถานะ `MCP` และ `Google API` กดเปิด/ปิดได้ใน 1 คลิก
- **ในหน้า Settings:**
  - หมวด **MCP · Antigravity:** สวิตช์ **เปิดใช้ระบบ MCP (ช่องทางหลัก)**, สถานะการเชื่อมต่อ, ปุ่ม **ติดตั้งเข้า Antigravity อัตโนมัติ**, และปุ่ม **คัดลอกค่าตั้งต้น JSON**
  - หมวด **Google AI:** สวิตช์ **เปิดใช้ Google Gemini API (ช่องทางรอง)** — การปิดสวิตช์จะไม่ลบ API key ที่เก็บไว้ใน Windows Credential Manager

ค่าเริ่มต้นของระบบคือ `McpEnabled = true` และ `GoogleApiEnabled = true` โดยถือว่า **MCP เป็นช่องทางหลัก**

| สถานะ MCP | สถานะ Google API | พฤติกรรมในหน้าทำงาน (Workspace) |
|---|---|---|
| **ON** | **OFF** (หรือ ON แต่ยังไม่มี key) | รันงานในเครื่อง (`Detect → Read`) ได้ทันทีโดยไม่บังคับใส่ Google API key เมื่อมีหน้าพร้อมแปลจะแสดงสถานะ **พร้อมแปลผ่าน MCP** พร้อมปุ่ม **คัดลอกคำสั่งให้ Antigravity** หลังแปลเสร็จระบบขยับต่อไป `Clean / Fit` หรือส่งออกได้ทันที |
| **ON** | **ON** (มี key แล้ว) | ใช้ MCP เป็นช่องทางหลัก และยังกดสั่ง Google API ในแอปได้ทุกจุด (แปลเฉพาะหน้า, แปลเฉพาะกรอบ, Google OCR, หรือใช้เป็นตัวสำรองเฉพาะหน้า) |
| **OFF** | **ON** | ใช้การทำงานผ่าน Google Gemini API ตามปกติเหมือนเดิม |
| **OFF** | **OFF** | โหมดทำงานในเครื่องล้วน (`Detect`, `Local OCR`, `Clean`, `Fit`, แก้บน Canvas, Save/Export) โดยปิดเฉพาะคำสั่งที่ต้องใช้ Google API |

---

## 3. การตั้งค่าเชื่อมกับ Antigravity

### วิธีที่ 1: ติดตั้งอัตโนมัติ (แนะนำ)
1. เปิด Moxzk Desktop → **Settings** → หมวด **MCP · Antigravity**
2. เปิดสวิตช์ **เปิดใช้ระบบ MCP (ช่องทางหลัก)**
3. กด **ติดตั้งเข้า Antigravity อัตโนมัติ** — แอปจะคัดลอก `Moxzk.Mcp.exe` ไปไว้ที่ `%LOCALAPPDATA%\Moxzk\mcp\Moxzk.Mcp.exe` และเพิ่มรายการ `moxzk` เข้า `~/.gemini/config/mcp_config.json` โดยคงเซิร์ฟเวอร์ MCP อื่นที่มีอยู่เดิมไว้ทั้งหมด
4. รีโหลด/รีสตาร์ท Antigravity เพื่อให้โหลดเซิร์ฟเวอร์ `moxzk`

### วิธีที่ 2: ตั้งค่าเองใน `~/.gemini/config/mcp_config.json`
กดปุ่ม **คัดลอกค่าตั้งต้น JSON** ใน Settings หรือเพิ่มรายการนี้ภายใต้ `mcpServers`:

```json
{
  "mcpServers": {
    "moxzk": {
      "command": "C:\\Users\\<ชื่อผู้ใช้>\\AppData\\Local\\Moxzk\\mcp\\Moxzk.Mcp.exe",
      "args": []
    }
  }
}
```

เมื่อเชื่อมต่อแล้ว Antigravity จะใช้งานร่วมกับ Skill [`.agents/skills/moxzk-translator/SKILL.md`](../.agents/skills/moxzk-translator/SKILL.md) และ MCP Prompt `moxzk_translate_thai` โดยอัตโนมัติ

---

## 4. ขั้นตอนใช้งานทั้ง 2 รูปแบบ

### รูปแบบ A: เจ้าของเตรียมต้นฉบับใน Moxzk เอง (Human-Prep)
1. เพิ่มภาพใน Moxzk แล้วตรวจกรอบ (`Detect`), อ่านต้นฉบับ (`Read`) และตรวจแก้ข้อความต้นฉบับจนพอใจ
2. กดปุ่ม **คัดลอกคำสั่งให้ Antigravity** บนแถบงาน (จะได้ข้อความพร้อมชื่อโปรเจกต์, `documentId` และขอบเขตหน้า) แล้ววางสั่งใน Antigravity
3. Antigravity จะตรวจจาก `get_project_overview` พบว่าทุกหน้ามีกรอบและต้นฉบับครบแล้ว จึง **ข้าม Detect/OCR** และแปลทีละหน้าลงบน Canvas โดยไม่แตะต้องต้นฉบับที่เจ้าของแก้ไว้

### รูปแบบ B: ภาพดิบ / ให้ AI จัดการตั้งแต่ต้นจนจบ (End-to-End)
1. เปิดภาพดิบใน Moxzk แล้วสั่งใน Antigravity เช่น *"แปลตอนที่เปิดอยู่ใน Moxzk เป็นภาษาไทยตั้งแต่ต้นจนจบ"*
2. Antigravity จะสั่ง `run_local_step(detect)` และ `run_local_step(ocr)` บนเครื่องของคุณ
3. กรอบที่ OCR ว่างหรืออ่านเพี้ยน Antigravity จะเรียก `get_visual_context(regionId=...)` (ตัดเฉพาะกรอบเพื่อประหยัดโควต้าภาพ) เพื่ออ่านจากภาพแล้วเขียนต้นฉบับกลับด้วย `update_source_text`
4. แปลทีละหน้าตามลำดับโดยดูขนาดกรอบบอลลูน (`width`, `height`, `estimatedThaiChars`) เพื่อกะความยาวภาษาไทยให้พอดีตั้งแต่รอบแรก
5. สั่ง `run_local_step(clean)` และ `run_local_step(fit)` หากต้องการ แล้วปรับย่อสำนวนเฉพาะกรอบที่ยังล้นก่อนชี้จุดที่ต้องให้คนตรวจด้วย `focus_canvas_target`

---

## 5. การซิงค์ Story / Glossary / PageMemory ระหว่าง MCP และ Google API

- ทั้ง **MCP** และ **Google Gemini API** ใช้ข้อมูลชุดเดียวกันใน `EditorDocument.Story`:
  - **Owner Notes & Glossary:** ช่องบันทึกและคลังคำศัพท์ของเจ้าของ (AI จะไม่อัปเดตหรือเขียนทับเว้นแต่เจ้าของสั่งโดยตรง)
  - **Automatic PageMemory:** สรุปเหตุการณ์รายหน้า (ไม่เกิน 2,000 ตัวอักษร) และคลังศัพท์ที่พบจริงในหน้า (สูงสุด 32 คู่ คู่ละไม่เกิน 128 ตัวอักษร) พร้อม SHA-256 stamp
- เมื่อแปลผ่าน MCP ทีละหน้า `apply_page_translation` จะบันทึก `PageMemory` ลงโปรเจกต์ทันที ทำให้:
  - สลับไปใช้ **Google API** แปลต่อบางหน้าหรือแก้บางกรอบได้โดยบริบทต่อเนื่องกัน
  - ปิดแชทหรือหลุดการเชื่อมต่อแล้วเปิดแชทใหม่สั่งแปลต่อได้ทันที ระบบจะข้ามหน้าที่แปลแล้วและดึงความจำหน้าก่อนหน้ามาใช้ต่ออัตโนมัติ
- **การป้องกันคำแปลเดิม:** ค่าเริ่มต้นของ `apply_page_translation` คือ `replaceExisting: false` จึงไม่เขียนทับคำแปลที่เจ้าของแก้ไว้แล้ว เว้นแต่จะสั่งแปลใหม่หรือปรับลดข้อความล้นโดยชัดเจน

---

## 6. สรุปเครื่องมือ MCP ที่เปิดให้ใช้งาน

| เครื่องมือ | หน้าที่หลัก |
|---|---|
| `list_open_windows` | แสดงรายการหน้าต่าง Moxzk Desktop ที่เปิด MCP อยู่ |
| `get_project_overview` | ดูภาพรวมโปรเจกต์และสถานะรายหน้า (จำนวนกรอบ, ต้นฉบับว่าง, รอแปล, แปลแล้ว, ล้นกรอบ) |
| `get_story_context` | อ่าน `Notes`, `Glossary`, สถานะ `Accumulate` และ `PageMemory` ทั้งหมด |
| `update_story_context` | อัปเดต `Notes`, `Glossary` หรือ `Accumulate` (เฉพาะเมื่อเจ้าของสั่ง) |
| `get_page_translation_packet` | ดึงต้นฉบับทั้งหน้า, บริบทสะสม, คำแนะนำสำนวนไทย และขนาดกรอบ (`width`, `height`, `estimatedThaiChars`) |
| `get_pages_visual_context` | ขอภาพ 1–5 หน้าในครั้งเดียว ส่ง `documentId` และ `pages` แต่ละรายการมี `pageId` และเลือกส่ง `regionIds` 1–9 กรอบ ใช้ `packetStamp` ของหน้านั้นเมื่อใช้รหัสสั้น |
| `apply_visual_review` | แก้ OCR หรือเก็บภาพต้นฉบับครั้งละ 1–5 หน้า ย้อนกลับได้ทีละหน้า |
| `review_rendered_pages` | ส่ง `documentId` และ `pageIds` 1–5 หน้าหลัง Clean และ Fit เพื่อตรวจข้อความล้น การชนเส้น และหมึกตกค้าง |
| `preserve_artwork` | เก็บภาพนอกบอลลูนที่ยังไม่เชื่อมกับคำแปล ป้องกันการลบในการทำงานรอบต่อไป |
| `get_visual_context` | ส่งภาพ PNG เฉพาะกรอบ (`regionId`) หรือภาพเต็มหน้าย่อขนาด (`maxWidth`) ให้ AI ช่วยดูบริบท/แก้ OCR |
| `update_source_text` | แก้ข้อความต้นฉบับของกรอบหลังตรวจ `expectedSource` (เข้า Undo 1 ขั้น) |
| `apply_page_translation` | ลงคำแปลทั้งหน้า + `PageMemory` เป็น 1 Undo step พร้อมรายงานกรอบที่ยังล้น (`overflowingFrames`) |
| `run_local_step` | สั่งรันงานในเครื่อง (`detect`, `ocr`, `clean`, `fit`) ตามขอบเขตที่ระบุ |
| `focus_canvas_target` | สลับหน้าและชี้โฟกัสไปยังกรอบ/ข้อความบน Canvas เพื่อให้เจ้าของตรวจ |

---

### ตรวจหลายกรอบในรอบเดียว

ส่ง `apply_visual_review` พร้อม `documentId` และ `pages` แต่ละหน้ามี `pageId`, `packetStamp` จาก packet ล่าสุด และ `items` จำนวน 1–32 กรอบ ใช้ `regionId` กับ `expectedSource` ตรงตามข้อมูลที่อ่านได้ทุกครั้ง แก้ OCR ด้วย `newSource` หรือเก็บภาพด้วย `preserveArtwork: true` แนบ `bounds` ที่มี `x, y, width, height` เป็นพิกเซลของหน้าเดิมได้ทั้งสองกรณี หรือปรับขอบอย่างเดียว ตรวจ `checkColumns` และ `overlapsDialogue` ให้ครบก่อนเก็บภาพ เพื่อไม่ให้ขอบ SFX บังฟุริงานะ รวมกรอบชนิดเดียวกันด้วย `mergeRegions` ที่ระบุ ID เพิ่มอีก 1–8 กรอบพร้อม `newSource` ตามลำดับอ่าน ใช้ขอบรวมโดยไม่ส่ง `bounds` ลบกรอบซ้ำหรือตรวจผิดด้วย `deleteRegion: true` อย่างเดียว คำสั่งนี้รับเฉพาะกรอบที่ยังไม่เชื่อมกับคำแปล หากกรอบหนึ่งไม่ผ่าน ระบบจะเว้นทั้งหน้านั้นและทำหน้าที่เหลือต่อ ตรวจ `applied` และ `error` รายหน้าแล้วดึง packet ใหม่ก่อนแปล

เมื่อคำแปลใหม่และต้นฉบับเป็นจุดไข่ปลาล้วน ระบบเก็บภาพเดิมถ้ายังไม่มีชั้น Clean ตรวจ `translationWithoutClean` คู่กับ `cleanWithoutTranslation` ทุกครั้ง โดยเฉพาะเมื่อระบบไม่รับผลที่เสี่ยงทำลายลายจุด คำแปลยังอยู่บน Canvas จึงต้องตรวจการซ้อนก่อนส่งออก ระดับ `severity` เรียงจาก high, warning ถึง info หลัง Clean และ Fit ให้เรียก `review_rendered_pages` ภาพเรียงจากซ้ายไปขวาเป็นต้นฉบับ หลัง Clean รวม Paint และภาพพร้อมคำแปล ลำดับแถวตรงกับ `rowRegionIds` สูงสุด 6 แถวต่อหน้า ถ้า `omittedCrops` มากกว่า 0 ให้ขอกรอบที่เหลือจาก `issues` ด้วย `get_pages_visual_context` และ `includeOverlay: true` จุดเตือนเป็นการประเมินจากพิกเซลกับขอบเขตรายบรรทัด จึงอาจรวมเส้นภาพหรือลายพื้นหลัง คำสั่งตรวจภาพไม่แก้เอกสาร

การจัดบรรทัดอาจเพิ่มบรรทัดใหม่ในคำแปลที่ MCP สร้างเพื่อรักษาชื่อจากคลังคำและความจำเรื่อง Fit เลื่อนข้อความหลบเส้นภาพเฉพาะบอลลูนที่ MCP สร้างในการเปิดครั้งนี้และยังไม่ได้แก้มือ เปิดงานเก่าจะไม่เลื่อนคำแปลอัตโนมัติ และ Clean จะข้ามตำแหน่งที่มีชั้นแก้ภาพเดิมแล้ว

## 7. การแก้ปัญหาเบื้องต้น (Troubleshooting)

- **ขึ้นข้อความ `"ยังไม่ได้เปิดหน้าต่าง Moxzk หรือระบบ MCP ในแอปถูกปิดอยู่"`**
  - ตรวจว่าเปิด Moxzk Desktop อยู่และปุ่ม `MCP` บนแถบด้านบนเป็นสถานะเปิด
  - ตรวจว่ามีไฟล์ `.json` ของหน้าต่างปัจจุบันใน `%LOCALAPPDATA%\Moxzk\mcp-windows`
- **Antigravity ไม่พบเครื่องมือของ `moxzk`**
  - กด **ติดตั้งเข้า Antigravity อัตโนมัติ** ใน Settings → **MCP · Antigravity** อีกครั้ง แล้วรีสตาร์ท Antigravity
  - ตรวจว่าไฟล์ `%LOCALAPPDATA%\Moxzk\mcp\Moxzk.Mcp.exe` มีอยู่จริงและพาธใน `~/.gemini/config/mcp_config.json` ถูกต้อง
- **ขึ้นข้อความ `"ผู้ใช้กำลังแก้ไขหน้านี้อยู่ กรุณารอสักครู่แล้วลองใหม่"`**
  - เกิดขึ้นเมื่อเคอร์เซอร์กำลังพิมพ์อยู่ในช่องข้อความหรือกำลังลากกรอบบน Canvas ของหน้าเป้าหมาย ให้คลิกพื้นที่ว่างเพื่อจบการแก้แล้วสั่งให้ Antigravity ส่งคำแปลหน้านั้นอีกครั้ง
- **ขึ้น error `sourceStamp` ไม่ตรง / ข้อมูลเปลี่ยนระหว่างแปล**
  - ต้นฉบับหรือคำแปลในหน้านั้นถูกแก้หลังจากดึงแพ็กเก็ตไปแล้ว ให้ Antigravity เรียก `get_page_translation_packet` ใหม่แล้วลงคำแปลอีกครั้ง
- **บางหน้าติดข้อจำกัดเนื้อหา (Content-Policy Refusal)**
  - Antigravity จะข้ามหน้านั้นและทำหน้าถัดไปให้จนจบตอน จากนั้นเจ้าของสามารถเปิดสวิตช์ `Google API` ช่องทางรองเพื่อแปลเฉพาะหน้านั้น หรือพิมพ์แก้เองบน Canvas ได้ทันที
- **ข้อความไทยล้นกรอบหลังแปล**
  - สั่งให้ Antigravity ปรับสำนวนกรอบที่ล้นให้กระชับขึ้นและรัน `fit` หรือกดปุ่ม **จัดข้อความให้พอดี (Fit)** ใน Moxzk
