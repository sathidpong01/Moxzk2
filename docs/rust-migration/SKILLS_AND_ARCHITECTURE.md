# ผลอัปเดต skills และแผนสถาปัตยกรรม Rust ที่ปรับใหม่

วันที่: 12 ตุลาคม 2026 • Branch: `codex/rust-migration-plan` • สถานะ: **planning / ยังไม่เริ่ม rewrite**

**Scope update จากการใช้งานจริง:** [USAGE_SCOPE.md](USAGE_SCOPE.md) เป็น requirement ล่าสุด: เก็บ AI/local/online translation, `.mxpr`, raster/ZIP เฉพาะภาพที่แก้แล้ว และ selected-page export; PDF/PSD/formats อื่นไม่อยู่ใน Rust รุ่นแรก. ผลติดตั้ง skills ด้านล่างยังเหมือนเดิม แต่ G2 PSD ถูก retired แล้ว

## 1. สิ่งที่ทำเสร็จ

อัปเดต Matt Pocock skills ทั้ง 38 ชุดจาก upstream revision ที่ตรวจล่าสุด พร้อมติดตั้งสอง Rust skills ที่เจ้าของระบุ เป็น project-local installation สำหรับ Codex/Claude และสำเนา `agent/skills` ที่ repo ติดตามอยู่. ตรวจทุกไฟล์ใต้ skill directory รวม references/scripts/agent metadata; เนื้อหาตรง pinned source หลัง normalize CRLF/LF และสำเนาที่ติดตั้งทั้งสามตำแหน่งตรงกันทุก byte. ไม่ได้แก้คำแนะนำ upstream เพื่อซ่อนข้อผิดพลาดที่พบ

| Source | Pinned revision | ผล |
|---|---|---|
| [Matt Pocock skills](https://github.com/mattpocock/skills/tree/49dd158d1076134a641b33efb035946536778336) | `49dd158d1076134a641b33efb035946536778336` | 38 skills; upstream package changelog 1.3.1 ไม่ใช่ version ของทุก skill |
| [Apollo rust-best-practices](https://github.com/apollographql/skills/tree/5f02fcfcebec678e2e55777b639e32346622a963/skills/rust-best-practices) | `5f02fcfcebec678e2e55777b639e32346622a963` | skill metadata 1.1.2 พร้อม reference chapters 1–9 |
| [wshobson rust-async-patterns](https://github.com/wshobson/agents/tree/46891e7e60da0e52baf1050b7b6391b64e84c6d9/plugins/systems-programming/skills/rust-async-patterns) | `46891e7e60da0e52baf1050b7b6391b64e84c6d9` | entry point และ detailed patterns |

Installer: `skills@1.7.2` ผ่าน pinned GitHub tree URLs, `--agent codex claude-code --copy --yes`; sync repository mirror หลังติดตั้ง. การลอง Python helper ของ skill-installer เจอ local CA verification error จึงใช้ Git-backed official skills CLI ที่สำเร็จ โดยไม่ปิด TLS verification

ก่อนเขียนทับ สำรอง skill directories ทั้งสามและ lock ไว้ที่ `C:\Users\COM I5 13400\.codex\skill-backups\Moxzk2\25691012-140031`. `chief-of-staff` เป็น skill ใหม่ในชุด Matt; `resolving-merge-conflicts` ไม่อยู่ใน upstream แล้ว จึงถอน active SKILL/agent metadata จากทั้งสามตำแหน่งและ lock; สำเนาเก่ากู้ได้จาก backup. `graphify` ไม่ใช่ชุด Matt และตรวจว่าไม่เปลี่ยน

ผลตรวจ machine-readable: [skill-installation.json](skill-installation.json). ตัวตรวจ: [verify_skills.ps1](tools/verify_skills.ps1). `skills-lock.json` มี 40 entries = Matt 38 + Rust 2; `.agents/skills` มี graphify เพิ่มอีก 1 skill. hash จาก installer ไม่ใช่ Git SHA; manifest แยก revision, installer hash และ hash ของ directory ที่ตรวจเองอย่างชัดเจน

ตามคำขอเจ้าของ ย้าย `CONTEXT.md` ไป root [GLOSSARY.md](../../GLOSSARY.md) โดยรักษาเนื้อหาเดิมทุก byte และแก้ AGENTS/README/รายงานที่อ้างชื่อเก่า. ไม่มี glossary สำเนาซ้ำ และยังไม่ใส่สถาปัตยกรรม Rust ที่เป็นข้อเสนอเข้า glossary ของแอปปัจจุบัน

Skill catalog ของ session ที่เริ่มก่อนติดตั้งอาจยังแสดงรายการเก่า; เริ่ม turn/chat ใหม่เพื่อให้ discovery โหลดใหม่ตาม harness. รอบนี้อ่านไฟล์ที่ติดตั้งแล้วโดยตรง รวม supporting references และใช้ subagents ช่วยตรวจ Matt workflow กับ Rust async/native jobs

## 2. Skill ไหนใช้กับการย้ายนี้ได้จริง

ตารางนี้เป็นการประเมินและเลือกหลักคิด ไม่ได้ invoke ทุก orchestration workflow หรือประกาศว่า implementation ผ่านแล้ว. Phase P0–P7 อ้าง [PLAN.md](PLAN.md)

| Skill | ใช้เมื่อ / phase | ผลที่ต้องได้สำหรับ Moxzk |
|---|---|---|
| [ask-matt](../../.agents/skills/ask-matt/SKILL.md) | เลือก workflow | Router ชี้ว่า migration ใหญ่ต้องคลาย uncertainty ก่อนแปลงเป็น spec/tasks; อ่าน skill ที่เสนอจริง ไม่ตัดสินจากชื่อ |
| [wayfinder](../../.agents/skills/wayfinder/SKILL.md) | P0 และก่อนล็อก architecture | Decision map ของ text toolkit, native OCR, retained model artifacts, mxpr compatibility และ lifecycle; แยกสิ่งที่ยืนยันแล้วจากคำถามที่ยังไม่มีผลทดลอง |
| [graphify](../../.agents/skills/graphify/SKILL.md) + [research](../../.agents/skills/research/SKILL.md) | P0 / ก่อนเปลี่ยน adapter | ไล่ flow ผ่าน UI→state→pipeline→persistence; research source/official docs พร้อม commit, source pointers และข้อจำกัด; graph ไม่แทนการอ่าน source |
| [improve-codebase-architecture](../../.agents/skills/improve-codebase-architecture/SKILL.md) | P0–P1 คัด module | Deepening candidates พร้อม before/after: document/storage, text layout, batch/manual translation, job result application; ลด knowledge ที่ caller ต้องรู้ |
| [codebase-design](../../.agents/skills/codebase-design/SKILL.md) | ทุก phase ที่เลือก interface | Small interface + invariants/errors/ordering ที่ซ่อน complexity จริง. เมื่อเลือก candidate แล้วใช้ DESIGN-IT-TWICE ให้ 3+ agents เสนอ interface ต่างจริง เปรียบเทียบ depth/locality/seam |
| [domain-modeling](../../.agents/skills/domain-modeling/SKILL.md) | เมื่อมี domain decision จริง | รักษาความหมาย PageId/TextBlock/AI draft/manual ownership. เพิ่มหรือปรับศัพท์เมื่อมีข้อสรุป ไม่เปลี่ยน headless ProjectSession ปัจจุบันให้กลายเป็น live model เพียงเพราะแผน Rust เสนอเช่นนั้น |
| [prototype](../../.agents/skills/prototype/SKILL.md) | P0 และ decision ที่ต้องลอง | ใช้รูปแบบ question→small experiment→outcome. Stock HTML/browser prototype ตอบ state/workflow ได้; Rust IME/DLL/ORT compatibility ต้อง native spike เพิ่มต่างหาก |
| [to-spec](../../.agents/skills/to-spec/SKILL.md) + [to-tickets](../../.agents/skills/to-tickets/SKILL.md) | หลัง P0 มีผลทดลอง / ก่อน build | Draft spec และ vertical slices ที่ demo ได้ พร้อม blocker edges. Full workflow มีการทบทวน seams/breakdown และ publish tracker จึงยังไม่ invoke ในรอบนี้ |
| [rust-best-practices](../../.agents/skills/rust-best-practices/SKILL.md) | ตอนกำหนด ownership และ P1–P7 | borrowed inputs สำหรับ synchronous work; owned/Arc snapshots ข้าม task; typed Result, profiling release, Clippy และ behavioral tests โดยปรับ guidelines ตาม Moxzk |
| [rust-async-patterns](../../.agents/skills/rust-async-patterns/SKILL.md) | G8 / P4–P7 | bounded queues, task tracking, cooperative cancel, stale-result checks, shutdown, HTTP retries และ resource lifetime; แยก CPU/native blocking จาก async IO |
| [tdd](../../.agents/skills/tdd/SKILL.md) + [code-review](../../.agents/skills/code-review/SKILL.md) | ตอนเริ่ม implementation | ทดสอบ public document/job/storage/render interfaces ทีละ vertical slice. Review standards และ spec แยกกัน เพื่อให้ Rust ที่ idiomatic ต้องทำ retained workflow ครบด้วย |
| [chief-of-staff](../../.agents/skills/chief-of-staff/SKILL.md) | ทางเลือกสำหรับ execution ยาวในอนาคต | ประสาน agents ผ่าน docs/commits/schema pointers เมื่อเจ้าของเลือก workflow นี้; ไม่จำเป็นสำหรับแค่แจก research และไม่เปิด automation จากการติดตั้ง |

`codebase-design` ใช้กับ Rust ได้แม้ตัวอย่างบางส่วนเป็น TypeScript. `setup-ts-deep-modules` และ `migrate-to-shoehorn` ไม่ตรงงาน Rust. `implement`/`implement-spec` เหมาะเมื่อเริ่มลงมือหลัง planning; `grilling` ไม่จำเป็นต้องเปิด interview ใหม่ เพราะเจ้าของระบุ no-Python และ drop Webtoon แล้ว

Updated Matt workflow ใช้ `GLOSSARY.md` แทนชื่อเดิม. `wayfinder` ปรับ decision labels/cross-references และ research branch flow; `to-tickets` แยก parent relationship กับ blocking dependencies. ไม่มีเหตุให้ Moxzk เพิ่ม TypeScript tooling หรือ publish issues เพียงเพื่อให้ครบ skill set. ยังไม่ได้เรียก full setup-matt workflow หรือตั้ง issue tracker ใหม่

## 3. สรุปสถาปัตยกรรมหลังอ่าน skills ใหม่

ข้อเสนอเดิมยังเหมาะ: native Rust desktop, egui/eframe + Parley เป็น candidate, CPU reference compositor, selective wgpu, native model/Windows adapters และ portable `.mxpr` reader. Skills ใหม่ช่วยทำ contract ให้ชัดขึ้น แต่ไม่ได้พิสูจน์ว่า toolkit ทำ Thai/IME/OneOCR ครบแล้ว. PSD ไม่เป็น retained capability ของ scope ล่าสุด

```mermaid
flowchart LR
    UI[App thread] --> CM[Document command module]
    CM --> D[Authoritative document]
    D --> SN[Immutable PageTask snapshots]
    SN --> Q[Bounded job coordinator]
    Q --> NET[Async provider and download tasks]
    Q --> NAT[Bounded native and CPU workers]
    NET --> R[PageResult plus terminal outcome]
    NAT --> R
    R --> CHECK[Validate identity revision and generation]
    CHECK --> CM
    D --> SW[Ordered snapshot save writer]
    SW --> ACK[Durable revision acknowledgement]
    ACK --> CM
```

### เจ้าของข้อมูลและ undo

- App thread เป็นเจ้าของ document mutation; undo/redo กับผล worker ผ่าน command module เดียวกัน. Workers ไม่มีสิทธิ์แก้ live PageState โดยตรง
- ใช้ `&str`/`&[T]`/`&T` เมื่องานอ่านข้อมูลแล้วจบใน caller lifetime. ข้าม spawned tasks ส่ง owned snapshots หรือ `Arc` ของ immutable pixels/config; อย่า borrow UI state เพื่อหลบ clone แล้วฝืน `'static`
- Snapshot/history เก็บ delta หรือ shared immutable buffers ตามผล profiling; ไม่ clone decoded pages ทั้ง chapter ทุกครั้ง และยังไม่ import tile engine ของ Photocraft จน benchmark/undo correctness ผ่าน
- Preserve explicit page/object identities. Legacy spanning objects อาจใช้ object_id ซ้ำคนละหน้า ต้องรักษา fragment provenance. ปิด Webtoon runtime ได้โดยไม่ทิ้ง converter
- Relevant revisions แยกตามสิ่งที่งานอ่าน เช่น source text/style/geometry/project context. Global revision อาจเป็น conservative guard แรกแต่จะ invalidate งานเพราะเปลี่ยนหน้าที่ไม่เกี่ยวข้อง; ออกแบบ granularity จากกรณีจริง ไม่ใช้ field count เป็นเกณฑ์

### Jobs และผลที่ย้อนกลับมา

เสนอ envelope ของ PageTask/PageResult ให้ระบุ project epoch, JobId, PageId, object identities, input/context revision, source digest, config/model digest และ attempt/generation. Project epoch เปลี่ยนเมื่อ reload/เปิดโปรเจกต์ใหม่เพื่อกันผลเก่าที่บังเอิญมี PageId เดียวกัน. ตอน apply ตรวจว่ายังเป็น input version เดิมและ generation ที่ใช้ได้ แล้วแก้ document เป็น command เดียวโดยไม่มี await คั่น. Undo เพิ่ม revision ต่อเนื่อง ไม่หมุน counter ย้อน. Reorder หน้าไม่ทำให้ result ไปลง page index เดิม; delete/edit/cancel/retry ปฏิเสธผลเก่าพร้อม terminal outcome ที่อธิบายได้

Snapshots ต้องรวม AI draft provenance ทั้ง `story_generated_translation` และ `story_previous_translation`; masks/ROI/tensors ที่แก้ระหว่างประมวลผลเป็นของ worker เฉพาะงาน. Detection/OCR อาจทำขนานล่วงหน้าได้ แต่ translation/story context ที่อาศัยหน้าก่อนหน้าต้องมีลำดับ deterministic ตาม snapshot page order และ policy เมื่อหน้าหนึ่งล้มเหลว

`CancelRequested` กับ `Cancelled` ต้องสื่อคนละเหตุการณ์: คำขอ cancel ไม่รับประกันว่า native call หยุดแล้ว. งาน queued ถอนก่อนเริ่ม; async network ยกเลิกตาม cancellation-safe flow; CPU work มี checkpoints; native OCR/inference ใช้ capability ที่ adapter พิสูจน์จริง. งานที่หยุดไม่ได้ต้องไม่ apply ผลหลัง cancel และยังถือ memory/session permit จนจบ

| งาน | Execution candidate | ข้อจำกัดที่ coordinator ต้องคุม |
|---|---|---|
| Ollama/Gemini/Custom HTTP, model downloads | Tokio async IO | concurrency ต่อ endpoint, timeout, 429/backoff, bounded response buffers, cancel cleanup |
| Image decode/render/CPU cleaning, bounded raster/ZIP codec work | Bounded blocking calls หรือ CPU executor | memory budget และจำนวนงานจริง; ไม่ block async executor |
| Persistent SQLite writer / model session worker | Dedicated worker ที่เป็นเจ้าของ resource | ordered requests, durable ack, native thread affinity/session safety ที่ตรวจแล้ว |
| OneOCR native helper | Native process ถ้า G3 ต้อง isolation | ABI/image layout, crash/timeout/restart; kill ใช้กับ helper ที่ไม่มีสิทธิ์เขียน project โดยตรง |
| UI, text editor, GPU resource interaction | App/render thread ตาม toolkit contract | ไม่ส่ง GUI/GPU handle ข้าม thread เพราะห่อ Arc ได้; callbacks คืน plain results |

Tokio ระบุว่า `spawn_blocking` ที่เริ่มแล้ว abort ไม่หยุด และ default blocking-thread limit สูง; จำกัด CPU work เองหรือเลือก dedicated worker เมื่อเป็นงานระยะยาว ([official spawn_blocking](https://docs.rs/tokio/latest/tokio/task/fn.spawn_blocking.html)). ไม่กำหนดตัวเลข worker/RAM budget โดยเดาจาก skill; วัด owner hardware/runtime profiles ก่อน

### Channels, resource limits และ shutdown

ใช้ bounded `mpsc` สำหรับ requests/completion ที่ต้องรักษาครบ, `oneshot` สำหรับ acknowledgement ของคำขอเดียว และ `watch` สำหรับ progress/latest preview ที่รวมค่ากลางได้. UI enqueue ต้องไม่ block event loop; queue เต็มให้มี pending/busy state ที่ชัดเจน. Result send ที่ receiver ปิดต้องบันทึกเป็น discarded/closed outcome ตาม policy ไม่ panic. `broadcast` สูญเสียค่าที่ consumer ช้าได้ จึงไม่ใช้เป็น authoritative command/result ledger ([Tokio broadcast lagging](https://docs.rs/tokio/latest/tokio/sync/broadcast/index.html))

Semaphore permit ต้องครอบ resource/work lifetime จริง: เมื่อ cancel future ที่รอ blocking job ห้ามปล่อย permit แล้วเปิด inference ใหม่ทั้งที่ของเก่ายังทำงาน. คืน pooled resource ก่อนเปิด capacity ให้ผู้ขอถัดไป; ไม่มี async spawn ที่จับ borrowed pool จาก Drop. เลือก worker-owned resources หากง่ายกว่า generic pool

Shutdown: ปิด admission → ขอ cancel → drain/record queued work → join/track tasks ที่เหลือ → settle save acknowledgement → release resources. Native work ที่ timeout ใช้ helper supervision หรือ adapter cancellation ตามหลักฐาน; runtime shutdown timeout ไม่เท่ากับหยุด blocking call. UI ต้องยังแสดง closing/saving state ได้. การรอเวลาเฉย ๆ ไม่ใช่หลักฐานว่า cleanup เสร็จ ([Tokio graceful shutdown](https://tokio.rs/tokio/topics/shutdown))

### Save, error และ logging

ProjectStorage ซ่อน SQLite transactions/legacy tags/blob lifetime/backup และไม่ expose widget state. Save ส่ง immutable snapshot revision R ไป ordered writer; เมื่อ durable ack กลับมา ให้บันทึก saved revision R โดยการแก้ไข R+1 ยัง dirty อยู่. Cancelled waiter ไม่ถือว่า transaction ถูก rollback แล้ว; ต้องมี writer outcome ที่แน่นอน. ทดลอง failure injection ก่อน commit/หลัง commit/ก่อน ack และ reopen last good save

Errors ที่ caller ต้องตัดสินใจ เช่น InvalidProject/UnavailableModel/ProviderFailure/NativeCrash/Cancelled/StaleResult เป็น typed results; binary อาจเติม anyhow context. ไม่ stringify ทุกชั้นจนหาย page/stage/retryability และไม่ log error แล้วส่ง batch success แบบเงียบ. Batch outcome มี completed/failed/cancelled/stale ต่อหน้า; output บางส่วนแสดงเป็น partial พร้อมรายการที่เหลือ

Tracing ผูก job/page/stage/revision/config identity แต่ไม่บันทึก API keys, credential payloads หรือข้อความการ์ตูนทั้งหน้าโดย default. ข้อมูล runtime diagnostics ช่วยจับงานซ้ำ/permit leak/late apply มากกว่าการมี logger wrapper ทุก module

## 4. สิ่งใน Rust skills ที่ต้องปรับหรือแก้ความเข้าใจ

สอง skills เป็นแนวทาง ไม่ใช่ source ที่ถูกทุกบรรทัด. ตรวจ supporting chapters และตัวอย่างจริงแล้วพบรายการต่อไปนี้; เก็บ upstream installation ตรง pinned source ส่วนข้อแก้ไขอยู่ในแผนนี้

| Source ใน skill | ปัญหา / ข้อจำกัด | วิธีใช้กับ Moxzk |
|---|---|---|
| Apollo chapter 09 §9.1 | ตารางเขียน `&mut T` ไม่ Send และ Arc Send/Sync แบบไม่มีเงื่อนไข | ตาม Rust official: `&mut T` Send เมื่อ T: Send, `&T` Send เมื่อ T: Sync และ Arc<T> ต้อง T: Send+Sync. Arc ไม่ทำให้ native handle ที่ไม่ thread-safe ปลอดภัย |
| async details Pattern 1 | concurrent example log errors แล้ว return Ok เฉพาะ successes | คืน per-page outcomes และ truthful partial failure; ไม่สูญหาย pages/JoinError |
| async details Pattern 4 | shutdown example sleep 5 วินาทีแทน await completion | Track/join tasks และ settle persistence; fixed delay ไม่ใช่ cleanup protocol |
| async details Pattern 2 mpsc | original sender ยังอยู่ขณะ recv loop รอจน channel ปิด | กำหนด close/drop ของ sender clones และ completion owner ให้ชัดเพื่อไม่รอ shutdown ค้าง |
| async details Pattern 7 Drop | borrowed `&Pool` ถูกจับไป spawn ที่ต้อง `'static`; async resource return กับ permit release มี ordering risk | ไม่คัดลอกตัวอย่าง; ใช้ owned worker หรือ return-resource-then-release protocol และตรวจ shutdown behavior |
| async Quick Start | `tokio full`, futures, async-trait ทุกตัว | เปิด features/dependencies เท่าที่ใช้จริง. `async-trait` ใช้เมื่อเลือก object-safe async provider interface แล้ว ไม่ติดตั้งเพราะ template มี |
| async lock guideline | เหมารวมว่าห้าม hold locks ข้าม await ทั้งหมด | ไม่ถือ document/std mutex ขณะ await; Tokio async mutex ใช้ได้เมื่อ native/IO contract ต้อง serialize จริง แต่พิจารณา worker ownership ก่อน |
| Apollo Clippy command | all-features อาจชน native backend feature combinations | ตรวจ CPU/CUDA/DML ตาม feature matrix ที่ถูกต้อง; all-features ใช้ได้เมื่อ combinations รองรับจริง |
| Apollo typestate | มีประโยชน์กับ invariant เล็ก แต่ยิ่งใหญ่ไม่เท่ากับดีกว่า | PageTask runtime status ใช้ enum ได้; typestate เฉพาะ resource/config transition ที่ลด invalid operations จริง |
| Apollo testing/docs | one assertion, snapshots, missing_docs เป็น guidelines | ทดสอบ invariant เดียวที่อาจมีหลาย assertions. Semantic snapshots ต้องมาจาก known-good oracle; raster/editability/checkpoint tests แยกกัน |

แหล่งแก้ตาราง pointers: [Rust Sync](https://doc.rust-lang.org/std/marker/trait.Sync.html), [Rust Arc thread safety](https://doc.rust-lang.org/std/sync/struct.Arc.html#thread-safety). Contract ของ spawned tasks ต้อง `Send + 'static` ([Tokio spawn](https://docs.rs/tokio/latest/tokio/task/fn.spawn.html)). ห้ามใช้ unsafe impl Send/Sync เพียงเพื่อให้ DLL wrapper compile; ต้องพิสูจน์ ABI, resource lifetime, thread affinity และ native contract แยกใน G3/G4

เรื่อง async mutex ตรวจ [Tokio Mutex](https://docs.rs/tokio/latest/tokio/sync/struct.Mutex.html). ข้อสังเกตตัวอย่าง lifetime/resource race เป็นผลอ่าน source เทียบ contract; ยังไม่ได้ compile/run snippets เพื่อ reproduce

Rust skill metadata compatibility 1.70+ ไม่ได้แปลว่าตัวอย่าง/reference ปัจจุบันทุกบรรทัดใช้กับ 1.70 ได้ เช่น newer syntax/lints/macros. กำหนด Rust toolchain/MSRV ของ workspace จริงและให้ compiler/official docs เป็นตัวตรวจ. ยังไม่ได้เพิ่ม Cargo dependencies หรือ lint policy เข้า app เพราะยังไม่มี Rust workspace

## 5. Decision map และลำดับทำงานถัดไป

**ตัดสินแล้วโดยเจ้าของ:** final app ไม่มี Python runtime; Webtoon mode ยกเลิก; workflow รายหน้าและข้อมูลเดิมต้องอยู่; ใช้ Photocraft เป็นแบบอย่าง; glossary ใช้ชื่อ GLOSSARY.md. **ข้อเสนอที่ยังไม่ล็อก:** egui/Parley, compositor/native bindings, document/worker interfaces และ feature matrix

| Decision | หลักฐานที่ต้องเพิ่ม | Blocker ของ |
|---|---|---|
| D1 Text toolkit/rendering | G1 Thai/IME/style/offset/vertical corpus | UI/text implementation P2/P3 และ output layout |
| D2 Editable PSD — retired | ไม่ต้องทดลองใน Rust รุ่นแรกตาม workflow ล่าสุด | ไม่มี blocker edge ต่อ P3/P6 แล้ว |
| D3 OneOCR native lifecycle | G3 DLL ABI, no-Python, crash/cancel | worker architecture และ P5 Windows OCR |
| D4 Model runtime | G4 tensor/pre/postprocess CPU→CUDA/DML | P5 local vision และ final runtime matrix |
| D5 Project data/legacy conversion | G5/G6 current/interim/ZIP + spanning fixtures | P1 storage/document และ parity |
| D6 Job ownership/cancellation | G8 stale apply, backpressure, save/close cases | P4/P5 parallel jobs และ P7 release |
| D7 Windows dependencies/package | G7 clean-machine DLL loading | ทุก native choice และ final no-Python release |

เริ่ม P0 ด้วย save จริง Passing love.mxpr และ small native spikes ของ G1/G3/G5/G8 ก่อน rewrite UI เต็ม; G6 เมื่อมี legacy Webtoon data. G4 retained model reproduction กับ G7 packaging สำรวจขนานเมื่อ native candidates พร้อมได้; ไม่ทำ G2 PSD แล้ว และไม่ถือว่ารุ่น Python reference ที่ยังไม่ได้รันเป็น runtime proof

Future build slices ควรเดินผ่าน owner workflow เช่น **เปิด mxpr เดิมหนึ่งหน้า → แก้ text → undo → save-copy → reopen → raster export**; ต่อด้วย **OCR หนึ่งหน้า → ตรวจผล → apply/undo → save**, และ **แปลหนึ่งหน้า → แก้มือระหว่างรอ → late result ไม่ทับมือแก้**. แต่ละ slice ผูก retained function inventory rows, acceptance fixtures และ blockers. ไม่แบ่งเป็น rewrite widget directory ทั้งหมดก่อนมี flow ที่ใช้ได้

เพิ่ม G8 และ A9 cases: cancel ขณะ queue เต็ม; retry ใหม่ก่อนงานเก่าจบ; reorder/delete page ขณะ provider รอ; native crash; permit lifetime หลัง cancel; close ขณะ save; commit สำเร็จแต่ ack ล่าช้า. เทียบ observable document/job/storage behavior ไม่ mock private internals. เมื่อ invoke TDD จริงต้องตกลง test seams ตาม skill ก่อนเขียน tests; รอบนี้เป็นข้อเสนอสำหรับแผนเท่านั้น

## 6. ขอบเขต verification

เสร็จ: skill source/metadata/file-tree verification, mirror comparison, graphify preservation, glossary content preservation, documentation/source review และ subagent assessment. ยังไม่ได้รัน original GUI/tests/models, Rust native spikes, Cargo builds, benchmarks หรือ clean-machine installer. ยังไม่ลบ Webtoon ในแอปปัจจุบัน ไม่มี commit/push หรือ issue publication

การเลือก skills ช่วยให้การย้ายมีเกณฑ์และลำดับชัดขึ้น; retained functional parity ต้องผ่าน active gates (G2 retired, G6 conditional) กับ acceptance corpus และ scoped function ledger ตาม PLAN/USAGE_SCOPE ก่อนประกาศว่าแทน workflow เดิมได้
