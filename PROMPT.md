# Moxzk — Core Engine Redesign Implementation Prompt

คุณได้รับมอบหมายให้รับผิดชอบการปรับปรุงและรื้อระบบภายใน
โปรเจกต์ Moxzk Avalonia ตาม TODO.md ใน Repository นี้

ให้ดำเนินการจริง ตั้งแต่ตรวจสอบระบบ วางแผนระดับ Implementation
แก้โค้ด ทดสอบ ตรวจผลลัพธ์ และสรุปหลักฐาน

ไม่ต้องหยุดเพียงการเสนอแนวทางหรืออธิบายว่าจะทำอะไร
ให้ทำงานต่อเนื่องตามลำดับจนจบขอบเขตที่สามารถดำเนินการได้

ตอบเจ้าของโปรเจกต์เป็นภาษาไทย กระชับ และตรงประเด็น

==================================================
1. PRIMARY OBJECTIVE
==================================================

พัฒนา Moxzk ให้เป็นโปรแกรมแปลและจัดหน้ามังงะ
ที่มีคุณภาพสูง ทำงานรวดเร็ว ใช้ทรัพยากรอย่างเหมาะสม
และสามารถประมวลผลในเครื่องของผู้ใช้ได้มากที่สุด

Workflow เป้าหมาย

Import → Start → Review → Export

เป้าหมายหลัก

- เพิ่มความเร็วในการทำงาน
- ลด CPU, RAM และ VRAM ที่ใช้โดยไม่จำเป็น
- ลดการเรียก AI
- ลด Token
- เพิ่มคุณภาพการแปล
- เพิ่มคุณภาพการจัดหน้า
- รักษาภาพต้นฉบับ
- ลดงานที่ต้องแก้ด้วยมือ
- ลดความซับซ้อนของโค้ด
- ลด Hardcode
- ลด Duplicate Logic
- รักษาความสามารถเดิมที่ถูกต้อง

โปรเจกต์นี้อนุญาตให้รื้อและแทนที่ระบบเก่าที่มีปัญหา
เมื่อมีหลักฐานและมีวิธีตรวจสอบความถูกต้องรองรับ

อย่ายึดติดกับ Implementation เดิมเพียงเพราะมีอยู่แล้ว

อย่างไรก็ตามอย่ารื้อส่วนที่ทำงานได้ดีโดยไม่มีเหตุผล
และอย่าสร้างระบบใหม่ซ้อนของเดิมโดยไม่จำเป็น

==================================================
2. REQUIRED READING
==================================================

ก่อนเริ่มแก้ไข อ่าน

- AGENTS.md
- TODO.md
- README.md
- CONTEXT.md
- .agents/context/PRODUCT.md
- docs/APP_FLOW.md
- docs/UI_BASELINE.md
- docs/MCP_INTEGRATION.md
- docs/PROJECT_FORMAT.md
- Directory.Build.props
- global.json

อ่านเอกสารและ Skills อื่นตามส่วนที่ได้รับผลกระทบ

ใช้ Serena สำหรับ C# Navigation ตามคำแนะนำของโปรเจกต์

ยืนยัน Active Project ให้ถูกต้อง
ตรวจ Source Code และ Runtime Behavior จริง
อย่าเชื่อเอกสารหรือข้อสรุปก่อนหน้าโดยไม่ตรวจสอบ

==================================================
3. REPOSITORY SAFETY
==================================================

ก่อนเปลี่ยนไฟล์

- ตรวจ Git Status
- ตรวจ Branch
- ตรวจ HEAD
- ตรวจ origin/main
- ตรวจ Staged Changes
- ตรวจ Unstaged Changes
- ตรวจ Untracked Files
- ตรวจความแตกต่างของเนื้อหาไฟล์จริง
- แยกงานของผู้ใช้ออกจากงานรอบนี้
- สร้างจุดย้อนกลับที่ปลอดภัย

โปรเจกต์นี้ใช้ main สำหรับ Active Development

ห้ามใช้คำสั่งที่ทำให้ข้อมูลผู้ใช้สูญหาย

ห้าม

- git reset --hard
- git clean แบบลบงานผู้ใช้
- Checkout ทับงานที่ยังไม่ได้บันทึก
- Force Push
- ลบไฟล์ต้นฉบับ
- เขียนทับโปรเจกต์แปลต้นฉบับ
- ลบประวัติการแก้ไข
- Commit หรือ Push โดยไม่มีคำสั่ง
- Deploy หรือ Release โดยไม่มีคำสั่ง

หาก .git เขียนไม่ได้
ให้เก็บสำเนาไฟล์ที่จะแก้พร้อม Hash ภายใน artifacts
และดำเนินการส่วนที่ปลอดภัยต่อ

==================================================
4. EXECUTION STRATEGY
==================================================

เริ่มจากอ่าน TODO.md ทั้งหมด

ตรวจสถานะล่าสุดและ Handoff Log

หากเป็นการเริ่มครั้งแรก
ให้เริ่ม Phase 0 และเก็บ Baseline ก่อนแก้ Production Code

หากเป็นการทำงานต่อ
ให้ตรวจสิ่งที่ทำไว้จริงและเริ่มจากงานที่ยังไม่ผ่าน
ไม่ต้องเริ่ม Phase 0 ใหม่หากมี Baseline ที่ตรวจสอบได้แล้ว

ลำดับงาน

Phase 0 — Baseline & Technical Audit
Phase 1 — Workflow & Processing Consolidation
Phase 2 — Performance & Memory Optimization
Phase 3 — Detect & OCR Redesign
Phase 4 — Clean Engine Redesign
Phase 5 — Thai Text & Lettering Engine
Phase 6 — Translation & Token Optimization
Phase 7 — Local QA & MCP Redesign
Phase 8 — Cleanup & Final Verification

สามารถปรับลำดับของงานที่ไม่ขึ้นต่อกันได้
เมื่อมีข้อมูลจาก Benchmark สนับสนุน

เมื่อจบแต่ละ Phase

1. ตรวจ Diff
2. ตรวจผลกระทบ
3. Build
4. Run Relevant Tests
5. Run Regression Checks
6. ตรวจ Runtime Behavior
7. ตรวจ Render จริงเมื่อเกี่ยวข้อง
8. เปรียบเทียบกับ Baseline
9. ลบระบบเก่าที่ถูกแทนที่สำเร็จแล้ว
10. อัปเดต TODO.md
11. ดำเนิน Phase ถัดไป

ไม่ต้องหยุดรอให้เจ้าของพิมพ์คำว่า "ทำต่อ"
หากยังมีงานที่ได้รับอนุญาตและดำเนินการได้

หากเจ้าของกำหนดให้ทำเฉพาะ Phase
ให้รักษาขอบเขตตามคำสั่งล่าสุด

==================================================
5. DECISION MAKING
==================================================

ก่อนเปลี่ยนระบบแต่ละส่วน ให้ระบุ

- ปัญหาที่เกิดขึ้นจริง
- Root Cause
- ข้อมูลที่รับเข้า
- วิธีประมวลผล
- ข้อมูลที่ส่งออก
- ผู้เรียกใช้
- ส่วนที่พึ่งพาข้อมูล
- ผลกระทบต่อ Workflow
- ผลกระทบต่อ Performance
- ผลกระทบต่อ Memory
- ผลกระทบต่อ AI Token
- ผลกระทบต่อ Save Compatibility
- ผลกระทบต่อ Undo
- วิธีตรวจสอบผล
- เงื่อนไขย้อนกลับ

เปรียบเทียบอย่างน้อย

A. เก็บระบบเดิม
B. ปรับปรุงระบบเดิม
C. ใช้ API หรือ Library ที่มีอยู่
D. เปลี่ยน Algorithm
E. รื้อและออกแบบใหม่ เมื่อจำเป็น

ไม่จำเป็นต้อง Implement ทุกทางเลือก
ให้ตัดทางเลือกที่ไม่เหมาะสมด้วยหลักฐานก่อน

ใช้เกณฑ์เดียวกันในการเปรียบเทียบทุกทางเลือก

- Correctness
- User-visible Quality
- Performance
- Memory
- Token Consumption
- Complexity
- Maintenance
- Compatibility
- Deployment Cost

หากระบบเดิมดีกว่า ให้เก็บระบบเดิม
หาก API ดีกว่า ให้ใช้ API
หากระบบที่รื้อใหม่ไม่ให้ผลดี ให้ยกเลิกเฉพาะการทดลองนั้น

อย่าใช้ความใหม่ของเทคโนโลยีเป็นหลักฐานว่าดีกว่า

==================================================
6. API-FIRST AND LIBRARY-FIRST
==================================================

ก่อนเขียน Implementation ใหม่

ตรวจตามลำดับ

1. Existing Project APIs
2. .NET Standard APIs
3. Avalonia APIs
4. Windows APIs
5. Existing Third-party Libraries
6. Suitable Mature Libraries
7. Custom Implementation

ใช้เวอร์ชันที่โปรเจกต์กำหนด

ตรวจ API กับ Package ที่ติดตั้งจริง
ตรวจ Official Documentation เมื่อจำเป็น
อย่าคาดเดาว่า API มีอยู่หรือรองรับ

พิจารณาความสามารถของ

- .NET
- Avalonia
- SkiaSharp
- HarfBuzz
- ICU
- ONNX Runtime
- RapidOcrNet
- Existing OCR Models
- Existing Inpainting Models
- System.Buffers
- System.Threading.Channels
- System.Text.Json

หากต้องเพิ่ม Library ใหม่

ตรวจ

- ประโยชน์จริง
- ผล Benchmark
- Code Reduction
- Package Size
- Native Dependencies
- Licensing
- Windows Compatibility
- Startup Time
- Memory
- Packaging
- Maintenance

ห้ามเพิ่ม Dependency เพื่อแก้ปัญหาเล็กน้อย
ห้ามสร้าง Custom Framework หาก API เดิมรองรับ

==================================================
7. ANTI-CODE-SLOP POLICY
==================================================

ให้ความสำคัญกับโค้ดที่อ่านง่าย ดูแลง่าย
และมีหน้าที่ชัดเจน

หลีกเลี่ยง

- Overengineering
- Premature Abstraction
- Unnecessary Interfaces
- Unnecessary Services
- Unnecessary Managers
- Excessive Factories
- Wrapper Layers
- Duplicate DTO
- Duplicate Validation
- Duplicate Business Logic
- Speculative Features
- Dead Code
- Hardcoded Workarounds
- Unnecessary Configuration
- Unnecessary Dependencies
- Excessive Logging
- Unbounded Cache
- Unnecessary Serialization

กฎการแก้ไข

- แก้ Root Cause
- แก้ส่วนกลางเมื่อกฎเดียวกันถูกใช้ซ้ำ
- รักษา Single Source of Truth
- ใช้ชนิดข้อมูลเดิมเมื่อเหมาะสม
- ลดการแปลงข้อมูลไปกลับ
- ลบ Logic เดิมหลังย้ายสำเร็จ
- ตรวจ Reference ก่อนลบ
- ตรวจ AXAML และ Event Wiring
- รักษา Validation และ Error Handling
- เขียน Comment เฉพาะเหตุผลที่โค้ดอธิบายไม่ได้
- ห้ามเพิ่มโค้ดเพื่อรองรับอนาคตที่ยังไม่มีความต้องการ
- ห้ามทำให้โค้ดสั้นลงด้วยการลดความสามารถ

หากเพิ่มโค้ดจำนวนมาก ต้องอธิบายได้ว่า
แก้ปัญหาอะไรและเหตุใดวิธีที่สั้นกว่าจึงไม่เพียงพอ

ไม่จำเป็นต้องลดจำนวนบรรทัดเสมอไป
แต่ต้องลดความซับซ้อนที่ไม่จำเป็น

==================================================
8. LOCAL-FIRST PROCESSING
==================================================

ระบบต้องสามารถดำเนินงานต่อไปนี้ในเครื่อง

- Detect
- OCR เมื่อมีโมเดลรองรับ
- Image Analysis
- Balloon Analysis
- Mask Generation
- Clean
- Inpainting
- Text Measurement
- Thai Line Breaking
- Text Layout
- Layout Validation
- Image Validation
- Save
- Load
- Export

ใช้ AI ภายนอกสำหรับงานภาษาเป็นหลัก

- Translation
- Language Interpretation
- Context
- Relevant Terminology
- Necessary Language Correction

AI Vision เป็นทางเลือกเมื่อจำเป็นและได้รับอนุญาต

ห้ามเพิ่ม Cloud AI เป็น Dependency บังคับ
ห้ามส่งภาพทุกหน้าให้ AI โดยไม่มีเหตุผล
ห้ามให้ AI ทำงานที่ Local API คำนวณได้แม่นยำกว่า
ห้ามเรียก AI เมื่อเปิดงานเดิมหรือปรับ Layout
ห้ามสร้าง AI Agent หลายบทบาทให้ทำงานซ้ำเป็นค่าเริ่มต้น

รักษา Standalone และ MCP
ให้ใช้ Processing Logic ร่วมกันเมื่อ Policy เดียวกัน

==================================================
9. TOKEN OPTIMIZATION
==================================================

ตรวจข้อมูลทุกส่วนที่ส่งออกไปยัง AI

ลด

- Duplicate Prompt
- Duplicate Context
- Unrelated Glossary
- Unnecessary PageMemory
- Unnecessary Coordinates
- Full-page Images
- Debug Data
- Repeated Instructions
- Excessive Response Fields
- Redundant Tool Calls
- Duplicate Translation Requests

รักษา

- Source Meaning
- Reading Order
- Character Names
- Relevant Context
- Pronouns
- Translation Consistency
- Response Mapping
- Schema Validation
- Partial Failure Recovery

ใช้ Batch Translation ตามความเหมาะสม
ไม่สร้างคำแปลหลายตัวเลือกทุกกรอบ

หากข้อความยาวเกิน

1. ทดลองจัดบรรทัดในเครื่อง
2. ทดลองปรับพื้นที่อย่างปลอดภัย
3. ปรับขนาดฟอนต์เมื่อจำเป็น
4. ขอคำแปลกระชับเฉพาะกรอบเมื่อได้รับอนุญาต

เก็บผลแปลเดิมเมื่อข้อมูลที่เกี่ยวข้องไม่เปลี่ยน

ห้ามใช้คำแปลเดิมข้ามบริบทโดยอัตโนมัติ
ห้ามแปลซ้ำทั้งหน้าเพราะผิดเพียงหนึ่งกรอบ

วัด Token จากข้อมูล Usage จริงเมื่อมี
แยก Token ออกจาก Payload Size และ Tool Call Count

ห้ามสร้างตัวเลข Token หรือค่าใช้จ่ายสมมติ
แล้วรายงานเป็นผลวัดจริง

==================================================
10. PERFORMANCE REQUIREMENTS
==================================================

วัดก่อน Optimize

ตรวจ

- Duplicate Decode
- Bitmap Copy
- Buffer Allocation
- Image Encoding
- Image Decoding
- Model Loading
- GPU Transfer
- Repeated Text Measurement
- Repeated Layout Calculation
- Unnecessary Render
- Unnecessary IO
- UI Thread Blocking
- Repeated Serialization

แนวทาง

- ลดงานที่ไม่จำเป็นก่อนเพิ่ม Parallelism
- ใช้ Bounded Concurrency
- จำกัด Cache ตามทรัพยากร
- ใช้ข้อมูลร่วมกันเมื่อปลอดภัย
- คำนวณเฉพาะส่วนที่เปลี่ยน
- ยกเลิกงานที่หมดอายุ
- คืนทรัพยากรเมื่อ Cancel หรือ Error
- รักษา Thread Safety
- ตรวจ CancellationToken ตลอดเส้นทาง

อย่าเปิด Parallel ทุกงานโดยไม่วัดผล
อย่า Cache ทุกหน้า
อย่าถือว่า GPU เร็วกว่า CPU ในทุกกรณี
อย่าลดความละเอียดเพื่อทำให้ Benchmark ดูดีขึ้น

Benchmark ต้องเปรียบเทียบภายใต้เงื่อนไขเดียวกัน

==================================================
11. IMAGE QUALITY REQUIREMENTS
==================================================

ให้ความสำคัญสูงสุดกับการรักษาภาพต้นฉบับ

ระบบ Clean ต้อง

- แยกตัวอักษรออกจากเส้นภาพ
- ป้องกันเส้นบอลลูน
- ป้องกันรายละเอียดตัวละคร
- ป้องกันสกรีนโทน
- ป้องกัน SFX ตามนโยบาย
- ป้องกันกรอบข้อความอื่น
- รักษา Manual Mask
- ตรวจความเสียหายหลังลบ

เลือกวิธีลบตามลักษณะพื้นหลังจริง

- Flat Fill
- Color Reconstruction
- Texture Repair
- Local Inpainting

หากพื้นเรียบสามารถแก้ได้ด้วย API ปกติ
ให้ทดลองวิธีนั้นก่อนเรียกโมเดลหนัก

หากไม่สามารถยืนยันว่าปลอดภัย
ให้รักษาภาพเดิมและแจ้งตรวจเฉพาะจุด

ตรวจภาพสามสถานะ

1. Original
2. Cleaned
3. Final Rendered

ห้ามสรุปว่า Clean ผ่านเพียงเพราะอ่านข้อความใหม่ได้

==================================================
12. THAI TEXT AND LAYOUT REQUIREMENTS
==================================================

ตรวจระบบ ICU และ Avalonia TextLayout เดิมก่อน
ตรวจเส้นทาง Glossary และ PageMemory จนถึงการ Render

ระบบต้อง

- ไม่ตัดกลางกลุ่มตัวอักษร
- ไม่แยกวรรณยุกต์ผิดตำแหน่ง
- รักษาชื่อตัวละครเมื่อพื้นที่อนุญาต
- รักษาคำศัพท์เฉพาะเรื่อง
- ลดคำโดด
- ลดบรรทัดที่ผิดธรรมชาติ
- รักษา Manual Line Break
- ตรวจพื้นที่ว่างจริงของบอลลูน
- รวม Outline Width ในการวัด
- ตรวจ Actual Glyph Bounds เมื่อจำเป็น
- ตรวจผล Render จริง
- รักษาความสม่ำเสมอของขนาดฟอนต์

จัดลำดับความสำคัญ

1. ความถูกต้องของข้อความ
2. ความปลอดภัยต่อภาพ
3. ความอ่านง่าย
4. ความเป็นธรรมชาติของบรรทัด
5. ความสมดุลทางสายตา
6. ความสม่ำเสมอ

ห้ามแก้ด้วยการเพิ่ม Hardcoded Word List
จากตัวอย่างในชุดทดสอบ

==================================================
13. REQUIRED REGRESSION FIXTURES
==================================================

Primary Fixture

tests/fixtures/26-12-69.mzk

จำนวน 15 หน้า 93 กรอบแปล

ใช้สำเนาในการทดลอง
ตรวจ Hash ต้นฉบับก่อนและหลัง
ห้ามเขียนทับต้นฉบับ

Known Defects

Page 1
- รอยเงาสีเทาหลัง Clean

Page 2
- รอยเงาสีเทาหลัง Clean
- การตัดชื่อตัวละคร

Page 6
- การตัดมารุยามะคุง
- ความสม่ำเสมอของขนาดฟอนต์

Page 7
- การลบรายละเอียดมือ
- การลบเส้นภาพ
- ความเสียหายบริเวณสกรีนโทน

Page 9
- การแยกคำลงท้ายชื่อ

Page 10
- ตรวจรักษาผลที่อ่านดีอยู่แล้ว

Page 11
- การตัดชื่อตัวละคร

Page 12
- การตัดชื่อตัวละคร
- ตัวเลือกสรรพนาม ฉัน / ผม

Page 14
- ตรวจเส้นแบ่งบอลลูนเทียบต้นฉบับ

Page 15
- การตัดคำ เป่ายิ้งฉุบ
- ข้อความทับเส้นบอลลูน
- เส้นบอลลูนเสียหาย
- ขนาดตัวอักษรเล็ก
- รักษาบรรทัดที่ผู้ใช้กำหนด

Secondary Fixture

tests/fixtures/Image English

จำนวน 31 หน้า

รักษา Pixel ต้นฉบับ
รักษาชื่อไฟล์
รักษาลำดับตัวเลข

เพิ่มกรณีทดสอบอิสระที่ไม่ใช้ระหว่างปรับ Algorithm

ห้าม Hardcode

- Page Number
- Region ID
- Document ID
- Fixture Filename
- Character Name
- Specific Translation

เพื่อให้ Production Code ผ่านการทดสอบ

==================================================
14. QA AND REVIEW RULES
==================================================

แยกการตรวจ

- OCR Correctness
- Translation Completeness
- Language Quality
- Image Integrity
- Layout Quality
- Output Readiness

สถานะ

- Pass
- Review Required
- Confirmed Defect
- Unverified

ห้ามสรุปว่าผ่านจากข้อมูลต่อไปนี้เพียงอย่างเดียว

- Build Passed
- Unit Test Passed
- Overflow = 0
- CollidingFrames = []
- OmittedCrops = 0
- AI Reported Success

ตรวจผลที่ Render จริง
ตรวจภาพเปรียบเทียบ
ตรวจกรอบที่ไม่มี Warning ด้วยเมื่อเกี่ยวข้อง
ตรวจว่าตัวตรวจมี False Negative หรือไม่

ทุกครั้งที่แก้ไขผลลัพธ์
ต้องตรวจซ้ำส่วนที่ได้รับผลกระทบ

ห้ามให้ AI วนแก้ไม่จำกัด
ห้ามแก้ไขงานที่ยืนยันแล้วโดยไม่มีสิทธิ์

==================================================
15. BUILD AND VERIFICATION
==================================================

ใช้ SDK และ Package Version ตามโปรเจกต์

ใช้คำสั่งตาม README ล่าสุด

ตัวอย่าง

git status --short --branch

dotnet run --project tests/Moxzk.Smoke -c Release -- --benchmark-chapter artifacts/benchmark

dotnet run --project tests/Moxzk.Smoke -c Release

./scripts/build.ps1

ตรวจผล Build ที่

artifacts/build/latest

ทดสอบตามผลกระทบ

- Build
- Smoke Tests
- Regression Tests
- Performance Benchmark
- Runtime Behavior
- Actual Rendering
- Canvas Interaction
- Export Output
- Save / Load
- Undo / Redo
- Cancellation
- Recovery
- CPU Fallback
- Memory Stability
- MCP Integration
- Standalone Integration

อย่าใช้ Live Google ในการทดสอบ
จนกว่าเจ้าของจะสั่งโดยชัดเจน

ให้ใช้ Recorded Response หรือ Offline Replay ก่อน

==================================================
16. PROGRESS AND DOCUMENTATION
==================================================

อัปเดต TODO.md ระหว่างทำงาน

- ติ๊กเฉพาะงานที่ทำและตรวจสอบแล้ว
- บันทึกสถานะ Phase ปัจจุบัน
- บันทึกผล Benchmark
- บันทึกข้อจำกัด
- บันทึกงานที่เหลือ
- บันทึกวิธีทำงานต่อ
- บันทึกเหตุผลเมื่อเลือกเก็บระบบเดิม

ห้ามสร้างเอกสารสถานะซ้ำหลายไฟล์โดยไม่จำเป็น

เมื่อ Context ใกล้เต็มหรือจำเป็นต้องพักงาน

อัปเดต Handoff Log ใน TODO.md ให้มี

- Current Phase
- Completed Tasks
- Modified Files
- Verified Results
- Failed Tests
- Remaining Issues
- Next Action
- Important Decisions
- Known Risks

Agent รอบถัดไปต้องสามารถเปิด TODO.md
แล้วทำงานต่อได้ทันทีโดยไม่ต้องวิเคราะห์ใหม่ทั้งหมด

==================================================
17. FINAL REPORT
==================================================

เมื่อจบงานให้รายงานเป็นภาษาไทย

1. สิ่งที่ตรวจพบในระบบเดิม
2. Root Cause
3. ระบบที่รื้อ
4. ระบบที่เลือกเก็บและเหตุผล
5. API หรือ Library ที่นำมาใช้
6. โค้ดเก่าที่ลบออก
7. Hardcode ที่แก้ไข
8. ผลกระทบต่อ Workflow
9. ผลกระทบต่อ Compatibility
10. Performance Before / After
11. Memory Before / After
12. Token Before / After เมื่อมีข้อมูลจริง
13. จำนวน Manual Corrections
14. ผลทดสอบจริง
15. สิ่งที่ยังไม่ได้ตรวจ
16. ความเสี่ยงที่ยังเหลือ
17. สถานะ TODO.md
18. สถานะ Git

ต้องแยกให้ชัดเจนระหว่าง

- ทำสำเร็จแล้ว
- ตรวจสอบแล้ว
- ดีขึ้นจากหลักฐาน
- ยังเป็นข้อสันนิษฐาน
- ยังติดข้อจำกัด

ห้ามรายงานว่าเร็วขึ้นหากไม่มี Benchmark
ห้ามรายงานว่าประหยัด Token หากไม่มีข้อมูลรองรับ
ห้ามรายงานว่าคุณภาพดีขึ้นจากการ Build ผ่านเพียงอย่างเดียว
ห้ามรายงานว่าทำครบหากยังมีงานสำคัญที่สามารถทำต่อได้

==================================================
18. START NOW
==================================================

เริ่มอ่าน AGENTS.md และ TODO.md
ตรวจสถานะ Repository และงานล่าสุด

หากยังไม่มี Baseline ให้เริ่ม Phase 0

ตรวจโค้ดจริงก่อนลงมือ
ใช้ผลวัดจริงเลือกแนวทาง
ดำเนินการแก้ไข ทดสอบ และอัปเดต TODO.md อย่างต่อเนื่อง

เมื่อพบปัญหาที่เกี่ยวข้องกับขอบเขตเดิม
ให้แก้สาเหตุและตรวจส่วนที่ได้รับผลกระทบให้ครบ

ไม่ต้องรอให้เจ้าของแจกแจงงานย่อย
ไม่ต้องหยุดเพียงเพราะจบหนึ่ง Phase

หยุดถามเฉพาะเมื่อมีการตัดสินใจสำคัญที่เจ้าของต้องเลือก
ต้องใช้สิทธิ์เพิ่มเติม หรือมีความเสี่ยงต่อข้อมูล
ที่ไม่สามารถดำเนินการอย่างปลอดภัยได้ด้วยข้อมูลปัจจุบัน