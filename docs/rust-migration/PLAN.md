# แผนย้าย Moxzk จาก Python/Qt ไป Rust

> **PAUSED — 21 ตุลาคม 2026:** เจ้าของหยุด migration และเก็บไว้เพื่ออาจสานต่อภายหลัง สถานะล่าสุด ปัญหาที่เปิดค้าง และโค้ดที่ยังเชื่อมไม่ครบอยู่ใน [STATUS.md](STATUS.md) ห้ามเริ่มงานตาม execution queue ด้านล่างโดยอัตโนมัติ ข้อความลำดับงานเดิมเก็บเป็นประวัติ ไม่ใช่คำสั่งให้ทำต่อ

อัปเดตแผนปฏิบัติงาน: **19 ตุลาคม 2026** (§0) • ประวัติแผนฐาน: **16 ตุลาคม 2026** • Baseline หลัง merge: **2.8.14 / `a566f0683d5bba16b75e64f925c1aa3fddc03277`** • Branch: **`codex/rust-migration-plan`**. รายงานสำรวจเดิมเริ่มจาก `c1701f1`; ผลตรวจ head ปัจจุบันอยู่ใน [BASELINE.md](BASELINE.md).

## 0. แผนปิดงาน Rust Migration — execution overlay ณ 19 ตุลาคม 2026

> **สถานะเอกสาร:** หัวข้อนี้เป็น **แผนปฏิบัติงานล่าสุด** สำหรับงานที่เหลือ และมีลำดับเหนือคำสั่ง “งานถัดไป” แบบประวัติใน §1.2, §2, §7–§8 และท้ายเอกสารเมื่อขัดกัน ไม่ได้ลบผลทดลองหรือหลักฐานเดิม. ขอบเขตผลิตภัณฑ์ยังยึด `USAGE_SCOPE.md` ล่าสุด; รายละเอียด schema/v3, story และ UI ให้ยึดเอกสารเฉพาะเรื่องใน repository. ห้ามใช้แผนนี้เป็นเหตุเปลี่ยน scope หรือลบ acceptance ที่ผู้ใช้กำหนด.
>
> **ความน่าเชื่อถือของ snapshot:** สถานะและเปอร์เซ็นต์โดยประมาณข้างล่างอ้างอิง *รายงานสรุปจาก Codex ที่เจ้าของส่งเมื่อ 18 ต.ค. 2026* ประกอบกับข้อความ checkpoint เดิมใน PLAN; **ยังไม่ได้ audit Git HEAD, source จริง, PROGRESS.md หรือรันชุดทดสอบล่าสุดในรอบปรับแผนนี้**. ดังนั้น 75–80% เป็นตัวเลขประเมิน ไม่ใช่ release readiness และไม่ใช่หลักฐานผ่าน Gate. เมื่อเริ่มทำงาน Codex ต้อง reconcile กับ repository จริงก่อน.

### 0.1 ขอบเขต/ลำดับอำนาจและกติกากันทำซ้ำ

1. `USAGE_SCOPE.md` เป็น authority เรื่องความสามารถที่ต้องใช้จริงและสิ่งที่ตัดออก; `PLAN.md` §0 เป็น **งานถัดไป/ลำดับการส่งมอบ**, ส่วนข้อกำหนดเชิงลึกจาก `PROJECT_SAVE_V3_PLAN.md`, `STORY_INCREMENTAL.md`, `NATIVE_LAYOUT_PARITY.md` และเอกสาร contract เฉพาะระบบเป็น authority ของรายละเอียด implementation **เมื่อไม่ขัด scope**. `AGENTS.md` กำกับวิธีทำงานทั่วไป; `PROGRESS.md` เป็น ledger ของหลักฐาน/ข้อผิดพลาด ไม่ใช่สิทธิ์ override ขอบเขต.
2. ก่อนแก้ source ใด ๆ ให้ตรวจ `git status`, HEAD, branch, working changes, `PROGRESS.md` ตอนล่าสุด และ code/tests จริง. จัดทุกงานเป็น `VERIFIED DONE` (มีผลทดสอบ), `IMPLEMENTED NOT VERIFIED`, `PARTIAL`, `TODO`, `BLOCKED`, `OUT OF SCOPE` เท่านั้น. อย่าให้ตัวเลขเปอร์เซ็นต์หรือข้อความบรรยายเป็นเครื่องหมาย DONE.
3. **ไม่เริ่มใหม่** งาน Detect/OCR/Clean/Translate/Text/Undo/Search/Story/Export ที่ผ่านแล้ว. รัน regression ที่จำเป็นก่อนแตะ path นั้น; แก้เฉพาะ gap ที่ยังไม่ผ่าน. ไม่ refactor ที่ไม่เกี่ยวข้องเพียงเพื่อให้โค้ดดูสวย.
4. เมื่อ requirement ตัดกัน: หยุดเฉพาะงานที่ขัดแย้ง บันทึกคำถาม/ทางเลือก/ผลกระทบใน `PROGRESS.md` และทำงานอิสระอื่นต่อ; ห้ามเดา override ประเด็นที่ต้องตัดสินใจโดยเจ้าของ.
5. จำกัด Live AI Test เฉพาะ Ollama โมเดล **`gemma4:31b-cloud`** ตามสิทธิ์ที่มี; Gemini/Custom/โมเดลอื่นใช้ local stub/offline response fixtures เท่านั้น. ห้าม silently pull/delete/swap โมเดลหรือใช้ real API ของผู้ให้บริการอื่น. `image tester` ใช้ **read-only**; output/temp/test copies ลง `build/` ที่ ignored, ไม่ overwrite `.mxpr` หรือรูปต้นฉบับ.
6. Final Rust executable/installer ไม่พึ่ง Python, PySide, embedded interpreter หรือ Python worker. Python ใช้เฉพาะ development oracle/fixture generation ก่อน release. ยังคง **PNG/JPEG/WebP, `.mxpr` v1/v2 reader → v3 writer, selected edited images/ZIP, regular-page workflow**; PDF/PSD/CBZ/CBR/RAR/7z/TAR/EPUB/Webtoon runtime ไม่ใช่ Rust v1 release requirement (legacy Webtoon *conversion* เป็น conditional data compatibility เท่านั้น).
7. UI ใช้ PhotoCraft เป็น **code/design reference** ที่ตรวจ license แล้ว, เปลี่ยนสีและ visual detail ได้ แต่ **layout และตำแหน่งกลุ่มเครื่องมือของ Moxzk เดิมต้องคงเดิม** ตาม source UI และ `NATIVE_LAYOUT_PARITY.md`; อย่ารื้อ Qt text bridge หรือ renderer ที่พิสูจน์แล้วเพียงเพื่อย้าย toolkit.

### 0.2 Snapshot ปัจจุบัน (ต้องยืนยันจากหลักฐานอีกครั้ง)

| Package | ประเมินจากรายงานเจ้าของ | หลักฐาน/งานสำคัญที่บอกว่าทำแล้ว | เปิดค้าง — ไม่ถือ Done |
|---|---:|---|---|
| P0 native feasibility | ~92% | CPU detection/OCR/inpainting และ Qt text bridge มี exact regression checkpoints | Device matrix, retained-model completeness, distro rights และ full G3/G4 |
| P1 document/storage | ~85% | `.mxpr` legacy reader, editable document, 256-step undo และ native save-copy proofs | **v3 sniffer/writer, conversion, failure recovery**, G5 |
| P2 shell/canvas | ~80% | Layout relocation, page/editor shell, import, save/undo | physical Windows IME/direct caret, native tool interactions, G1 |
| P3 text/typography | ~85% | Thai NewMM, vertical CJK, rich styles/search and render parity | font import, physical selection/composition/caret |
| P4 translation/story | ~80% | Ollama, context, image-input translation, Rebuild/Clear, Remember Correction | **incremental memory in progress**, retrospective/OCR review, whole-story tail flush |
| P5 integrated pipeline | ~68% | Detect/OCR/Clean GUI slices (and related manual translate) | full Run All/batch, heuristics, robust cancellation/device fallback |
| P6 image/ZIP export | ~90% | owner 88-page compositor and selected image/ZIP exact proofs | batch export progress/cancel/UI integration |
| P7 release/settings | ~35% | partial Settings/LLM/WinCred | remaining Settings, packaging, clean-machine gate, owner acceptance |

**สำคัญ:** โค้ด native ที่ build ผ่าน / exact regression ใน isolated fixture **ไม่เท่ากับ** physical IME, full chapter integration, GPU, clean machine, หรือ owner sign-off. ไม่ปิด G1/G3/G4/G5/G7/G8 จากตัวเลขข้างต้น. การย้ายไม่สำเร็จแม้ครบ P0–P6 หาก G7 และ owner acceptance ยังเปิด.

**Reconciled checkpoint 19 ต.ค. 2026:** W0 ยัง **PARTIAL**: ย้าย Clipper จาก ignored `build/` มา `rust/vendor/clipper-sys-0.8.0` แล้ว; locked offline metadata สาม root และ merged release fmt/tests/strict Clippy ผ่าน (vision22, storage28, document49, app50 หลังเพิ่มOneOCR). OneOCR ตามคำตอบเจ้าของเชื่อม native isolated worker แล้ว และ synthetic English GUI + independent legacy Python oracle ผ่าน (รวม cancel/stale/manual/undo/v3/export); ยังไม่ใช่ multilingual/whole-chapter/clean-machine acceptance. Manga/Paddle ได้ explicit session provider policy และมี actualCPU/GPU kernel profiles สำหรับ selected fixtures; same-provider OCR quality matrix ยังเปิด. W3 แก้การสูญหายของ orphan/history blobs, metadata และ native-v3 extension fields, backup collision และ Windows in-place Save แล้ว พร้อม regression ที่อ่าน owner88 จริง; ยังรอ flow บน artifact สุดท้าย ไม่ปิด G5 จาก unit checks. W1 incremental/memory/correction/search GUI-oracle รอบก่อนผ่าน canonical v3. W7 ยัง **PARTIAL**: ตามคำตอบเจ้าของ19ต.ค. detector เทียบกับ Python **provider เดียวกันและ options เดียวกัน**; CPU/CUDA/DirectML tensors และ accepted boxes ผ่านบน fixture เดียวพร้อม executed-kernel profiles. DirectML ใช้ known-model hash-guarded native compatibility transform; runtime hashes/build identity ผูกกับ oracle. ผล exact CPU/GPU เดิมยัง **FAIL diagnostic**, quality corpus/ภาพจริงยัง **MANUAL REQUIRED**. Cleaners คงเกณฑ์เดิม; LaMa CUDA/DirectML cancellation3ครั้งต่อproviderและsame-session recovery exactกับPythonproviderเดียวกันผ่าน พร้อมactualprofiles; cancellationของโมเดลอื่น/VRAMboundsยังเปิด. W8 **PARTIAL**: CPU offline Candidate พร้อม18 model assets, ownedOneOCRworker และ signedVC prerequisite ผ่าน10 installed-native flows พร้อมถอนติดตั้งบนเครื่องพัฒนาแล้ว (kit04). DirectML kit05FAILที่Paddle: independentPythonDMLยืนยันblankบนภาพไม่มีอักษร และภาพอังกฤษจริงเปิดเผย2048-axis guardsผิดภายใน64MiB budget. แก้ครบทั้งpreprocess/output/postprocessแล้ว OCR22tests/app50tests/fmt/strictClippyผ่าน, wideEnglishDMLsame-provider sourceoracle exact, CPU/DMLGUIผ่าน; DirectMLkit06 installed10flows/uninstallผ่านบนเครื่องพัฒนา (exit2 MANUAL REQUIRED). FreshCPUstage04/DMLstage03เพิ่ม323source notice texts/180normal dependency candidatesรวมIJG/ringแล้ว; installerใหม่จากstageที่เพิ่มnoticesยังรอสร้าง โดยเก็บfailedkit05ครบ; clean Windows10/11 รอรันภายหลังตามคำตอบเจ้าของ ไม่มีการยกเว้น G7. W9 **TODO**, physical IME/retained-engine rights/owner acceptance ยังเปิด. คำสั่ง, hashes และ failure history อยู่ท้าย `PROGRESS.md`; checkpoint นี้ไม่ปิด gate โดยอัตโนมัติ.

**Reconciliation 20 October 2026:** W4/W5 full-workstream DONE labels are corrected to PARTIAL. Prior synthetic canvas/IME and batch fixture proofs remain valid within their recorded scope. Physical Windows Thai/Japanese/Chinese composition/caret acceptance is MANUAL REQUIRED; initial review found no failed-job GPU-to-CPU retry; the latest guarded worker/UI implementation below supersedes that source gap, while physical GPU-fault evidence remains open. W6 retains its earlier scoped proofs; tool selection restart regression was found and fixed, with a fresh OneOCR/AOT settings GUI plus independent OCR/v3/render/ZIP oracle passing on 20 October. Full-chapter live execution and process-bound resource acceptance are not established by the owner's pasted analysis. See append-only PROGRESS evidence; no gate is closed by this checkpoint.

**Verified developer checkpoint 20 October 2026:** selected CPU Manga/Paddle in-flight cancellation now measures actual ProcessingJob completion including session teardown and fresh-worker recovery (3 attempts per route, exact independent legacy semantics). Windows atomic-save lock/read-only regressions and full storage31 tests pass. Merged app50 tests plus separate real-worker probes and strict Clippy pass; fresh production save/settings stage passes Settings/WinCred and OneOCR/v3/render/selected ZIP oracles. The narrow GPU failure classifier is now connected to guarded one-attempt batch CPU retry using the original owned input; app54tests and ordinary2page GUI batch regression pass, while physical GPU-fault and wholechapter proof remain open; W5 remains PARTIAL and GPU OCR/resource/full-chapter/physical IME/final installer/clean-host/owner gates remain open. Commands and failed first attempts are retained in PROGRESS.

### 0.3 Priority queue ที่ต้องทำต่อ (Workstream W0–W9)

**Owner decision 20 October 2026:** colour-only compositor differences are OWNER ACCEPTED and exact colour parity is diagnostic; stop this root-cause investigation. Historical exact FAIL remains recorded, not relabeled PASS. New-import lettering is implemented with scoped one-page native edit/undo/v3/reopen/export passes; legacy missing-ID adoption has 51 domain tests passing. Next: multi-page and whole-chapter progression, Story checkpoints/tail, manual/data preservation and actual export membership. W5 remains PARTIAL until that evidence exists. This decision does not waive unrelated image/data failures or existing cleaner/device criteria.

**Owner fixture change 20 October 2026:** current saved-project acceptance uses `image tester/Kiwi bubble tea.mxpr` (33pages), replacing the removed Passing love input. New raw-import acceptance uses `image tester/img eng test` (28images), a separate chapter lane. Historical88page reports are retained without relabeling them as Kiwi evidence. Fresh Kiwi storage31tests and strictClippy PASS; raw-folder preparation10tests/hash bindings PASS. The new-import missing-lettering failure was reproduced independently of the old save, then fixed. Default-feature frozenstage03 has actual offline6-page import/processing/render/manual undo/v3/reopen/export assertions passing, plus independent Story4+1 coverage over5meaningful pages. Colour-only exact parity is diagnostic under the latest owner decision. Frozenstage04 full28raw live flow now passes native assertions and independent non-colour data/ZIP/actual-draft checks:181returned drafts/181rendered items,26edited ZIP members; independent Story4+4+4+4+4+4+2 PASS. Saved33-page Kiwi GUI/owner acceptance and final release gates remain pending. Workstream W5 remains PARTIAL.

**Integration checkpoint 20 October 2026 (chapter work in progress):** selected actual Manga and supplied-line Paddle-en workers now have independent same-provider semantics, executed CUDA/DirectML profiles, three full-worker in-flight cancellations and fresh-worker recovery per route. This does not close initialization/DB-lifetime/resource/full-chapter/quality acceptance. Story terminal-tail/deferred-stage fixes and actual-pixel edited-only ZIP filtering are implemented; app57tests pass with2explicit ignored hardware probes, Qt9tests pass including progress/cancel-before-decode filtering. Merged lint/build and offline6page functional/Story proofs have passed on the replacement raw fixtures; full28-image live flow on frozenstage04 now passes native and independent scoped checks (33actual Ollama calls, no fixtures). The33-page Kiwi saved-project lane remains separate; historical88-page proofs are not new fixture acceptance. Independent final compositor/manual/Story/actual-ZIP checks are required beyond native booleans. W1/W5/W7 remain PARTIAL; physical IME, release rights/reproducible checkout, final packaging/clean hosts and owner acceptance remain open. Exact commands/failures/scopes are appended to PROGRESS.

ให้ใช้ Workstream เป็นงานปิดจริง; P0–P7 เดิมยังเป็นหมวดอ้างอิง ไม่บังคับให้รอทีละ P. งานที่ Codex ทำค้างอยู่ต้องตรวจ commit/test diff ก่อนเปลี่ยนมือ.

| ID/ลำดับ | Workstream / ส่งมอบ | Depends on | Acceptance ที่ **ต้องพิสูจน์** |
|---|---|---|---|
| **W0 / เริ่มทันที** | **Reconcile/reproducible build**: ตรวจ HEAD/ledger, map gaps→files/tests/owners; ตรวจ portability ของ `rust/app/Cargo.toml` patch `clipper-sys` ที่อ้าง `../../build/ocr-reuse-clipper-sys`; pin/recreate dependency แบบ clean checkout | none | `cargo metadata` + native build/test/lint บน reproducible checkout; มี evidence matrix ที่ผูก commit + command + fixture + output, หรือระบุ blocker จริง |
| **W1 / ต่อจากงานที่ทำค้าง** | **Incremental Story Memory** auto checkpoint ทุก 4 หน้าที่แปลสำเร็จ; flush tail ที่จบงาน (เช่น 4+4+1); fail/cancel/stale/partial retry และ memory version guards | existing Story/Rebuild/translation contract | ความจำได้จาก source-backed facts ไม่ overwrite manual Story data; undo/redo, save/reopen, cancel ระหว่างชุดไม่ทำคำแปลเดิมหาย; GUI test, partial/failure tests, 88-page regression ที่เกี่ยวข้อง |
| **W2 / หลัง contract Story นิ่ง** | **Retrospective Translation Review + OCR Review + Whole-story tail-flushing**: revision-safe proposals, approve/reject per block; missing OCR regions; selective retranslation | W1 shared Story/job contract; existing P4 | review ไม่แก้ source/translation โดยไม่อนุมัติ, manual protection, location/selection/undo; cancel/stale and partial response; end-of-story non-multiple-of-4 and save/reopen |
| **W3 / เริ่มแยก lane ได้** | **Project v3**: sniffer v1 ZIP/v2 interim/v2 current/v3; v3 layered/content-addressed writer + integrity/atomic replace; read back; migration from Python files | frozen P1 schema, `PROJECT_SAVE_V3_PLAN.md`, baseline fixture | `Kiwi bubble tea.mxpr` 33 หน้า (fixture ล่าสุด20ต.ค.) semantic/IDs/styles/source/translation/patches/history/metadata/unknown payload preserved; immutable originals; interrupted/disk-full/temp/rename/reopen no-clobber; v3 is Rust canonical for Save/Save As |
| **W4 / PARTIAL** | **Direct canvas editing/Windows IME**: hit-test, caret/selection, composition TH/JA/ZH, undo; repair/erase/eyedropper tool behaviors; font import picker | P2/P3 Qt renderer and owner layout contract | Scoped synthetic proof 18 Oct 2026 (physical IME still MANUAL REQUIRED): Proxy hit-test, double-click focus, direct drag with single undo/redo, synthetic IME for Thai/Japanese/Chinese, inpainting brush/repair/eraser tools, font import, v3 save/reopen pixel parity, proof-01 passed |
| **W5 / PARTIAL** | **Native Run All / Batch pipeline**: per-page orchestration Detect/OCR/Clean/Translate/Render by source-verified correct sequencing; heuristics/script routing; progress/cancel/retry/checkpoint; CPU/GPU fallback | G8 job contract, P0/P4/P5 native engines, W3 project persistence integration as needed | Scoped proof18Oct plus guarded CPU-retry implementation/tests20Oct (actual GPU-fault evidence open): multi-page batch pipeline (Detect->OCR->Translate->Clean->Render), interactive cancellation and restart, page row reset, v3 project persistence, proof-01 passed |
| **W6 / VERIFIED DONE** | **Remaining Settings + export progress dialog**: General, shortcuts, display settings, save policy, user feedback/progress/cancel; preserve existing provider settings | P2/P6/P7, shared job progress API | Verified done 18 Oct 2026: restart persistence, legacy settings compatibility, cancel export no corruption or false success, edited-images-only ZIP and selected page naming/order regression; proof-06 and proof-07 passed |
| **W7 / required hardware** | **Device matrix & quality/perf**: CPU/NVIDIA CUDA/DirectML as configured; ORT provider detection, fallback, resource/cancel/shutdown, bounded RAM/VRAM, multilingual image quality | W5, engine packaging assumptions | actual executed-kernel logs with runtime/model/input hashes; detector เทียบ legacy Python provider/options เดียวกันตาม USAGE_SCOPE19ต.ค. พร้อม quality image review; CPU/GPU exact differences เป็น diagnostics; cleaners คง CPU tolerances; record unsupported hardware explicitly, no silent alternate engine or claim verified when device unavailable |
| **W8 / final packaging** | **Windows release installer** (Inno Setup), DLL/model/runtime staging, licenses, WinCred/fonts/settings/associations, upgrade/rollback; no-Python gate G7 | W0,W3–W7 core gates | installed on **clean Windows 10 and Windows 11** without Python; process/DLL/file audit; OCR/Clean/UI/Save/reopen/export full smoke; documented legal distributions |
| **W9 / terminal acceptance** | **Owner whole-chapter flow**, data compatibility and final quality audit; doc/README/help truthfulness; compare benchmark and release artifact | W1–W8, all mandatory gates | owner image/chapter workflow from import to edited ZIP and v3 reopen, real graphical interaction and acceptance; every retained requirement with evidence; open issues recorded, no known blocker hidden |

**Top-priority critical path:** W0 → finish W1 → W2; W3 + W4 + W5 can progress in parallel **only with isolated files/worktrees and stable interfaces**; W5 should integrate W3 checkpoint/reopen contracts after v3 API stabilizes. W6 can progress independently where its UI files are disjoint. W7/W8 are late gates, but read-only device/installer audits should begin early to discover blockers. W9 strictly last. Priority for overlapping edits: correctness and data safety > throughput > visual polish.

### 0.4 Task slicing, Subagents และ ownership (บังคับตรวจความเป็นไปได้ทุกรอบ)

- Main agent อ่าน HEAD และแตก task เป็น **bounded vertical slices** ก่อนเริ่ม Milestone; ตรวจ dependency, API seam, fileset, fixture, acceptance และ resource contention. เมื่อมีอิสระจริงตั้งแต่ 2 งานขึ้นไป **ต้องพยายาม spawn Subagents เชิงรุก** (เป้าหมาย 2–4 ตัวที่มีงานมีสาระ; ไม่ใช่ spawn เพื่อให้ครบ quota). ห้ามประหยัด token จนเสีย wall-clock speed/quality; ห้ามให้จำนวน agent มากกว่าทรัพยากรทดสอบรองรับ.
- ตัวอย่าง lane: **A Story/translation** → W1–W2, **B Storage** → W3, **C Canvas/UI** → W4, **D Pipeline/device** → W5/W7; **E QA/read-only** ทดสอบ/ตรวจ consistency โดยไม่แก้ไฟล์ ownership ของผู้อื่น. W6 และ W8 assign แยกเมื่อ filesets ไม่ชน. บริหาร slot ตามความเป็นอิสระ ไม่ล็อก persona ตายตัว.
- ก่อน Spawn ระบุ `task`, `owned file globs`, `read-only dependencies`, `API contract`, `tests to run`, `stop condition`, `handoff format` โดย Main agent เป็นผู้รักษา **shared contracts**: document schema/IDs, job coordinator/commands, common UI state, root Cargo manifests, `AGENTS.md`, `PLAN.md`, `PROGRESS.md`.
- ห้าม Agent หลายตัว write ไฟล์เดียวกันใน shared working tree. ใช้ isolated Git worktrees/branches สำหรับงาน implementation ที่แยกได้ แล้ว Main agent review/cherry-pick/merge ทีละชุด; ถ้าไม่มี isolation ให้ single writer ต่อ path และทำ read-only audit ที่เหลือ. ห้าม subagents แก้ PROGRESS.md/PLAN.md พร้อมกัน; ส่งผลให้ Main agent บันทึก.
- **Shared resource lock:** Ollama real model, Windows GUI/IME, real GPU hardware, persisted owner save files, global settings/WinCred, installer staging และ exclusive native test workers ต้อง serialize หรือใช้ isolated temp profile/fixture. Parallel CPU compiles ให้ budget RAM/CPU เพื่อลด OOM/linker contention.
- ทุกรอบก่อน merge: diff review, unit/focused tests, integration contract checks, git status, no accidental source image modification; จากนั้น Main agent ทำ merged regression. งานเปลี่ยน shared public interface ต้องหยุด consumers ที่อิง interface เก่าจน version/fixtures ตรงกัน.
- หากไม่มีงานอิสระให้ spawn ให้ Main agent บอกเหตุผลสั้น ๆ ใน ledger แล้วทำงานลำดับถัดไปทันที; ไม่ต้องรออนุมัติสำหรับงานที่อยู่ใน scope และ reversible.

### 0.5 Definition of Done และหลักฐานที่ยอมรับ

**หลักฐานแต่ละ Workstream:** baseline HEAD, issue/work item, source files changed, test matrix, **command จริง + return code**, test fixture IDs, relevant screenshot/manual Windows evidence, risk/rollback notes, outstanding blockers, final commit; บันทึกต่อ `PROGRESS.md` โดยไม่ลบ failure history. สำหรับค่าคลาดเคลื่อนของภาพให้ระบุ metric/tolerance/oracle ไม่อ้าง exact pixel หากเทียบกันคนละ renderer โดยไม่มีเกณฑ์.

**Fail policy:** พบ error ให้ reproduce → root cause → minimal patch → targeted test → relevant regression; ไม่ใช้ `unwrap/expect` เพิ่ม, ไม่ disable/skip/flaky-quarantine tests, ไม่ลด assertions, ไม่สร้าง dummy output, ไม่ซ่อน stderr หรือแก้ fixtures ให้ผ่านโดยไม่มี independent oracle. แยก `PASS`, `FAIL`, `BLOCKED`, `NOT RUN`, `MANUAL REQUIRED` ชัดเจน. Pending hardware/manual acceptance ไม่เท่ากับ PASS.

**Test tiers ที่ต้องเลือกตามไฟล์ที่แตะ:**

1. Fast static: `cargo fmt --manifest-path rust/app/Cargo.toml --all -- --check`, `cargo check --manifest-path rust/app/Cargo.toml`, `cargo clippy --manifest-path rust/app/Cargo.toml --all-targets -- -D warnings` (ปรับตาม actual workspace/target/toolchain; **ไม่ถือผ่านหาก dependency path หาย**).
2. Package focused: tests ของ crates ที่แตะ โดยรัน `cargo test --manifest-path rust/app/Cargo.toml` เป็นขั้นต่ำเมื่อเกี่ยวข้อง; `rust/spikes/*` ให้เรียก crate test จริงตาม contract; ห้ามอ้างว่าครอบคลุมทุก crate เพราะ app crate ผ่าน.
3. Application integration: real native executable, headless/GUI harness, project-copy save/reopen, reference raster/ZIP, cancellation/errors, stale workers, editor/story/search/settings regressions.
4. Live permitted smoke: Ollama **`gemma4:31b-cloud`** เท่านั้นโดยใช้ test prompts/files; offline fixtures สำหรับ provider อื่น. Live call result ต้องแยกจาก deterministic acceptance.
5. Physical/release: Windows TH/JA/ZH IME, real GPU matrix, clean machine Win10/11, installer DLL/CPython audit, owner chapter. ห้ามยกระดับ test simulated/VM/one host เป็น all hardware proof.

**G5 clarification for v3:** legacy Python application ใช้เป็น oracle สำหรับ *legacy files และ rendered semantics*; ไม่กำหนดว่า Python รุ่นเก่าต้องอ่าน v3 ได้. Require `legacy v1/v2 -> Rust canonical representation -> v3 -> Rust reopen` โดยพิสูจน์ no data loss/preservation; migration เขียนไฟล์ใหม่/สำเนาก่อนเสมอและป้องกัน corruption. ข้อมูล blobs/unknown fields/history ที่ไม่เข้าใจต้อง roundtrip อย่างปลอดภัย ไม่ drop เพราะดูเหมือนไม่ใช้.

**Done ทั้งโปรเจกต์** ต่อเมื่อ workstreams ใน scope ผ่าน, mandatory G1/G3/G4/G5/G7/G8 และ G6 เฉพาะเมื่อมี legacy Webtoon ของเจ้าของผ่าน/ได้รับข้อตัดสินใจ, ไม่มี known data-loss/corruption/critical regression, native installer ปราศจาก Python, end-to-end owner acceptance ผ่าน, README/install/feature limitations ตรง artifact จริง. ถ้าทำต่อไม่ได้ ให้รายงาน blocker อย่างเจาะจงโดย **ไม่ประกาศ completion**. Goal/agent run อาจหยุดเพราะงบหรือเซสชัน; สถานะนั้นไม่ใช่ success.

### 0.6 สิ่งที่ยังต้องเปิดอ่านจาก repository ก่อนลงมือ implementation

เอกสารที่แนบมารอบนี้มีเพียง `PLAN.md`, `USAGE_SCOPE.md`, `AGENTS.md`, `README.md`, `rust/app/Cargo.toml`. รายการต่อไปนี้ **ถูกอ้างถึงแต่ยังไม่ได้รับมาเพื่อ audit**: `docs/rust-migration/PROGRESS.md` (latest tests/errors), `PROJECT_SAVE_V3_PLAN.md` (schema), `STORY_INCREMENTAL.md` (state machine/worker), `NATIVE_LAYOUT_PARITY.md` (layout constraints), `P2_NATIVE_EDITOR.md`, `SETTINGS_CONTRACT.md`, manifest/tests ของ crates ใน `rust/spikes/*`, lockfiles, packaging scripts, code and actual `image tester` fixtures. Codex ที่ทำงานอยู่ใน repo จริง **ต้องอ่านไฟล์เหล่านี้จาก HEAD** และแก้ Workstream priority/acceptance ตาม evidence โดยไม่เปลี่ยน user scope; หากไฟล์หายให้ถือ unresolved dependency.

---

## 1. ข้อสรุปและขอบเขตที่เจ้าของกำหนด

คำสั่ง UI ล่าสุด15ตุลาคม: **ใช้ Photocraft เป็นต้นแบบโค้ด UI Rust และปรับหน้าตา
ได้ แต่ layout ยังต้องเป็นแบบแอปเดิม**. ข้อนี้แทนความยืดหยุ่นเรื่อง layout ก่อนหน้า.
ตรวจตำแหน่ง/โครงสร้าง pane และเครื่องมือกับ source UI เดิมโดยตรง พร้อม workflow,
editable data, Thai/text composition และ exported images ตาม USAGE_SCOPE.
สี/รายละเอียด screenshot ไม่ต้องตรงทุก pixel; native editor slice ปัจจุบันเป็น
behavior prototype จนกว่าจะจัด layout ให้ตรงข้อกำหนด. แยก shell/widgets จาก
renderer ที่ตรวจแล้ว เพื่อใช้ผลงานที่พิสูจน์ไว้ต่อ.

Source layout map และเกณฑ์คืนตำแหน่งจริงอยู่ใน
[NATIVE_LAYOUT_PARITY.md](NATIVE_LAYOUT_PARITY.md): title/undo, rail ซ้าย,
workspace header/progress, page list → canvas → right tabs; OCR/cleaner selectors
อยู่ Settings→Tools ตามเดิม. ไม่ถือ placeholder panel เป็น implementation.

สิทธิ์ทดสอบ flow จริงล่าสุด15ตุลาคม: ผ่าน Ollama เฉพาะ **`gemma4:31b-cloud`**
เท่านั้น; providers/models อื่นใช้ offline fixtures ตาม USAGE_SCOPE.

เป้าหมายคือ **แอปปลายทางไม่มี Python runtime** โดยรักษา workflow ที่เจ้าของใช้จริง: import ภาพ → detect/OCR หลายภาษา → clean → แปล AI/local/online → แก้ข้อความและตำแหน่ง → save/reopen `.mxpr` → export ภาพที่แก้แล้วเป็น ZIP หรือเฉพาะบางภาพ. เจ้าของยืนยัน ZIP มีเฉพาะภาพที่แก้แล้ว ไม่ต้องแนบ originals. **Webtoon mode ถูกยกเลิก** และ **PDF/PSD/comic/archive formats อื่นอยู่นอกขอบเขต Rust รุ่นแรก**. ดู [ขอบเขตจากการใช้งานจริง](USAGE_SCOPE.md) ซึ่งแทน requirement ทุก format ในรายงานสำรวจเดิม

แนะนำ Rust desktop แยก executable จากแอป Python เดิม ใช้ `egui/eframe` เป็นตัวเลือกแรกสำหรับ shell, ใช้แนวทาง canvas/text/command จาก Photocraft และ `Parley` เป็น candidate สำหรับ text layout. ยังไม่ล็อก toolkit จนผ่าน Thai/IME/text placement และ `.mxpr` style preservation gates. ไม่ต้องพิสูจน์ editable PSD ก่อนเริ่มแล้ว และไม่ต้องรวม PDFium/Photoshop format adapters ใน runtime รุ่นแรก. Rust ไม่ทำให้โมเดล OCR/cleaning, native ORT/CUDA หรือ decoded pixels เล็กลงโดยอัตโนมัติ; เป้าหมาย no-Python กับเป้าหมายลด RAM/latency ต้องมี acceptance คนละรายการ

**ไม่แนะนำ rewrite ทุกไฟล์หรือ fork Photocraft ทั้งแอป.** ใช้ document model, command execution, CPU reference compositor, selective GPU acceleration และ text engine เป็นแบบอย่าง แล้วสร้างเฉพาะ module ที่ Moxzk ต้องใช้. Photoshop tools/ICC/adjustment layers/24-crate architecture ไม่ใช่ requirements ของ Moxzk

รอบวางแผนเดิมสร้างเอกสาร/ทะเบียน source และอัปเดต skills. หลัง commit/push งาน Python แล้ว merge กลับเข้า branch นี้ เริ่ม **P0 native CPU vision spike** แยก executable ที่ [rust/spikes/vision](../../rust/spikes/vision/README.md). ความคืบหน้าและหลักฐานอยู่ใน §1.2; ยังไม่ retire แอป Python หรือเขียนทับ project ของเจ้าของ.

Toolchain ของ host ที่ทำ P0 ไม่มี Rust/linker พร้อมใช้บน PATH. ติดตั้ง Rust **1.99.0 Windows GNU** และเครื่องมือ linker เฉพาะใน ignored `build/rust-tools/` โดยไม่แก้ PATH ถาวร แล้ว build/test/lint spike ได้จริง. ค่ารุ่น 1.97.1 ในบันทึกสำรวจเดิมไม่ใช่ toolchain ที่ใช้ยืนยันรอบนี้; MSVC/installer ยังต้องตรวจ G7.

### 1.1 แนวทางที่ยืนยันหลังทบทวน OCR → clean

**Rust ทั้งแอป + โมเดลเดิมผ่าน native runtime + ไม่มี Python ในเครื่องผู้ใช้** เป็นแนวทางหลัก. Rust รับผิดชอบ UI/document/storage/translation/export และโค้ดเตรียมภาพ/อ่านผลโมเดล; ใช้ ONNX Runtime หรือ native DLL ที่จำเป็นต่อ engine เดิม. No-Python ไม่ได้หมายถึงทุก dependency ต้องเขียนด้วย Rust ล้วน และไม่ใช่โครงการเขียน neural-network runtime หรือระบบฝึกโมเดลใหม่.

- เริ่มจาก detector/OCR และ LaMa/AOT ที่ workflow ต้องใช้ โดยรักษา model artifacts, language dictionaries, preprocessing/postprocessing, geometry และ mask/composition ของเดิม. Source มีเส้นทาง ONNX แล้ว แต่ยังต้องพิสูจน์ native inference; ไม่เปลี่ยนโมเดลหรือ clean algorithm เพื่อให้ port ง่ายโดยไม่มีผลเทียบและการตัดสินใจของเจ้าของ.
- Windows OneOCR ใช้ native binding/helper เมื่อเป็น engine ที่ต้องรักษา. Wrapper ที่เป็น open source ไม่ได้ให้สิทธิ์แจก DLL/model ของ Microsoft โดยอัตโนมัติ; ตรวจแหล่งที่มา รุ่น ABI และเงื่อนไขของ artifact จริงก่อน package.
- Python release เดิมใช้เป็น development oracle. Python สำหรับ export/เตรียมโมเดลอยู่เฉพาะเครื่องพัฒนา ไม่เป็น runtime dependency. Python worker/embedded interpreter ไม่เป็น architecture หลักหรือ fallback ที่ทำให้ final gate ผ่าน; หากต้องใช้ระหว่างทดลอง ให้ระบุงานและเงื่อนไขถอดออกก่อน release.
- Photocraft ใช้ศึกษา document/commands/canvas/masks/manual repair/text. Patch-based inpainting/remove ของ Photocraft เป็น candidate เพิ่มเติม ไม่แทน OCR หรือ LaMa/AOT เดิมโดยอัตโนมัติ. ตรวจ code license และ model weights แยกตาม artifact/revision ก่อนนำมาใช้; การ port ไม่ยกเลิก notice/license obligations.
- วัดความเร็ว RAM/VRAM และขนาด package จริง. รักษาโมเดล/runtime เดิมอาจไม่ได้ลด inference cost แม้ตัด Python ได้แล้ว.

**ลำดับตัดสินใจก่อนสร้างแอปเต็ม:** (1) Rust detector/OCR/clean บน CPU และ corpus เดียวกับ Python → (2) Thai/IME/vertical text/canvas prototype → (3) `.mxpr` read/save-copy/reopen พร้อมข้อมูลเดิม → (4) รวม workflow import/detect/OCR/translate/clean/edit/undo → (5) selected-image/ZIP export → (6) required GPU profiles, bounded batch, recovery และ clean-machine installer. ทั้งสามข้อแรกเป็น feasibility gates; ส่งมอบ editor/export ของไฟล์เก่าได้ก่อน vision integration แต่ไม่ข้ามการพิสูจน์โมเดลก่อนลงทุน UI เต็ม. อ่านลำดับนี้ร่วมกับ work packages P0–P7 ใน §8.

### 1.1.1 แผนพัฒนาเพิ่มเติม: สถาปัตยกรรมไฟล์ Save ใหม่ (v3) และการตรวจจับเวอร์ชัน
ตามคำสั่งเพิ่มเติม16ตุลาคม มีแผนพัฒนาส่วนขยายที่ไม่ได้อยู่ในแผนหลัก:
1. **Sniffer ตรวจจับเวอร์ชัน `.mxpr`**: ตรวจสอบว่าเป็น v1 (ZIP), v2-interim (Single-blob SQLite), v2-current (Multi-table SQLite) หรือ v3
2. **เปิดไฟล์เวอร์ชันเก่าจาก Python ได้**: คงความเข้ากันได้แบบ 100% เปิดไฟล์ Python เก่าได้ครบถ้วนโดยไม่มีข้อมูลสูญหาย
3. **พัฒนาไฟล์ save ใหม่ (v3) เหมาะกับ Rust / คล้าย Photocraft**: แยกเลเยอร์ละเอียด (Manifest, Pages, Text Layers, Clean Patches, Content-Addressed Blobs) และใช้ Atomic Write
4. **บันทึกใหม่ต้องเป็นโครงสร้างใหม่เสมอ**: ทุกคำสั่ง Save/Save As แปลงและบันทึกเป็น v3
5. **ไฟล์ save หลักต้องเป็น v3**: กำหนดให้ v3 เป็น canonical format หลักของแอป Rust

รายละเอียดสถาปัตยกรรมและ Schema ทั้งหมดบันทึกไว้ใน [PROJECT_SAVE_V3_PLAN.md](PROJECT_SAVE_V3_PLAN.md).

### 1.2 P0 ที่เริ่มลงมือแล้ว

16ตุลาคม checkpoint ล่าสุด: คืน source→target และ Set for all ใน Tools
ตาม sourceจริงแล้ว เป็น page defaults ไม่แก้ block/lettering และไม่เพิ่ม text Undo.
ผ่าน `native-editor-languages-05` ทั้งสองหน้า/pending edits/RTL-LTR/stale worker/
save/source PNG/ZIP พร้อม translation/content/manual/owner regression. แก้ fit
canvas ที่คำนวณก่อน layout จริงและมี red/green proof. Core Ollama รองรับช่วงค่า
เดิมแล้ว: timeoutถึง3600, context512..1048576, outputถึง1048576;46 translation,
27 document,12 App tests/Clippy ผ่าน. Persistent settings/credentials ยังไม่เสร็จ;
source contract สำหรับงานถัดไปอยู่ [SETTINGS_CONTRACT.md](SETTINGS_CONTRACT.md).

- Baseline 377 tracked Python files / 4,058 definitions / zero parse errors. Native storage save-copy/reopen เทียบ Python ผ่าน six real/synthetic cases รวม Passing love; hashes ต้นฉบับคงเดิม. [P0_STORAGE.md](P0_STORAGE.md): full editor/render gate G5 ยังเปิด.
- Detector/LaMa/AOT historical raster24/24 และ HD settings6/6 exact; HD Crop native ผ่านเพิ่ม8/8 cases/14 calls และ default raster regression6/6. Shared imageproc contours ผ่าน545/545 ordered-point cases. [P0_NATIVE_IMAGES.md](P0_NATIVE_IMAGES.md) แยก build/hash แต่ละรอบ; G4 ยัง partial: corpus/masks/geometry/device matrix และ cleaning quality.
- [OneOCR](P0_ONEOCR.md) exact 6 cases/14 crops/30 lines และ actual worker/supervisor termination/recovery ผ่าน; suspended job startup removes assignment gap. [MangaOCR Mobile](P0_OCR.md) 7 cases/11 blocks exact preprocessing/tokens/text/end state. Paddle rectangle-line recognition ผ่าน six routes/24 cases/36 valid lines แบบ exact; native DB/quad follow-up ผ่าน48 geometry checks,21 detector stages และ12 flow cases+4 guards แบบ exact ตาม [P0_OCR.md](P0_OCR.md). Rights/corpus/G7/G8 ยังไม่ครบ.
- [Native Qt](P0_TEXT.md) แก้ข้อจำกัด Parley/DirectWrite ด้วย bridge ไม่มี Python: primitive12/12, full persisted owner compositor88/88 pages/757 texts/724 patches/26 repairs exact. Selected image/ZIP ผ่าน9 PNG/JPEG/WebP outputs และ failure/no-clobber checks. [Document core](P1_DOCUMENT.md) หลายหน้า/undo/save-copy ผ่าน และ [native editor slice](P2_NATIVE_EDITOR.md) hidden workflow แก้ข้อความไทย/geometry→undo/redo→save-copy/export ผ่านพร้อม independent Python pixels/data checks. Rich setter38cases exact HTML/metadata/persisted pixels; live direction/selection แยกรายงาน. G1/full canvas tools/vertical/physical IME ยังเปิด.
- [Native translation](P0_TRANSLATION.md)38 tests รวม actual HTTP cancellation9 socket cases ผ่าน; offline context5 และ retained provider bodies6 exact. Historical gemma4 smoke คงหลักฐานเดิม และ API จริงยัง **Ollama/gemma4 เท่านั้น**. Editor/story review/image context/persistence/shared job lifecycle ยังทำต่อ.
- งานรันขนานตาม §8 โดย subagents ระดับ medium ตามเจ้าของ. [PROGRESS.md](PROGRESS.md) เป็น execution/error ledger. Full workflow/UI/exports/settings/installer และ owner acceptance ยังไม่ครบ; ไม่ถือ standalone spikes เป็นแอปที่ย้ายเสร็จแล้ว.
- ตามคำขอให้ลดงานพอร์ตเอง ตรวจ upstream แล้วพบ Koharu/XianScan ที่เป็นแอป Rust จริง และ Paddle/geometry/Qt bindings ที่นำมา probe ได้. [RUST_REUSE_RESEARCH.md](RUST_REUSE_RESEARCH.md) ให้ sources/license/ข้อจำกัดและลำดับทดลอง. ก่อนเพิ่ม custom Crop/DB/perspective ให้เทียบ adapter/algorithm ที่มีอยู่; Qt native เป็นตัวเลือก G1 ได้โดยไม่มี Python แต่ยังไม่เปลี่ยน toolkit จากรายงานอย่างเดียว.
- ค้นหาเพิ่มแบบขนานตามคำขอ14ตุลาคม: [RUST_REUSE_FOLLOWUP.md](RUST_REUSE_FOLLOWUP.md) ตรวจพอร์ท manga-image-translator Rust, mask/line modules และ detector/Manga adapters จาก pinned source. ใช้ ORT rc10 RunOptions::terminate สำหรับงาน inference cancellation และ native Qt controls/settings ที่มีอยู่ก่อนสร้างกลไกแทนเอง; ยังต้องพิสูจน์ completion/provider latency และ workflow จริง. พอร์ทที่ยังยืนยันไลเซนส์ไม่ได้ใช้เป็นข้อมูลอ้างอิงเท่านั้น ไม่คัดลอก; adapter ที่เปลี่ยน retained models/preprocessing ต้องผ่าน parity ก่อนนำมาแทน.
- ต่อถึง15ตุลาคม: [native import](P2_NATIVE_IMPORT.md)4ภาพ/3formats ผ่าน original bytes/Python save/native reopen/pixels/no-clobber; [vertical text](P3_NATIVE_VERTICAL.md)19cases exact pixels/bounds/UTF-16 coverage และ57format cases exact HTML/metadata/persisted pixels. แก้ bug ในตัวอ้างอิงเรื่อง lazy cache, ข้อความท้ายemoji และ font cache key แทนการเลียนแบบผลที่ผิด. Native editor font controls ผ่านพร้อม manual ownership/undo/save/export. [Vision library](VISION_LIBRARY.md) ใช้ ORT terminate จริง3ครั้งที่12–17ms พร้อม3 exact same-session recoveries; default6cases และ HD Crop8cases/14calls ผ่านหลัง extraction. Shared editor processing/content/jobs, physical IME/GPU/settings/installer ยังไม่ครบ.

## 2. วิธีอ่านเอกสารและระดับหลักฐาน

18ตุลาคม Remember correction ผ่านบน correction-stage-02/proof02 ตาม
[reviewed correction](CORRECTION_GUIDELINES.md): Applyคำแก้→text-only proposal→
editable Save/Cancel, duplicate glossary draft retention, worker cancel/stale และ
source/Story/selection/project guards. Core83/Document42/App38/Clippy ผ่าน พร้อม
Python exact metadata/provenance/reopen/PNG/ZIP และ memory/manual Story/Search/
images/Settings/owner regression. ไม่มี real model call; incremental automatic
memory กำลังทำต่อ ส่วน retrospective/OCR review, v3 และ full gates ยังเปิด.

17ตุลาคม explicit Rebuild/Clear memory ผ่านแล้วตาม [STORY_MEMORY](STORY_MEMORY.md):
source-only checkpoints `4+4+1`, facts/manifest atomic undo และ failure/cancel/stale
พร้อม Python memory/records/reopen/PNG/ZIP. Core77/Document36/App27/Clippy และ
manual Story/Search/images/Settings/owner88 regression01 ผ่านบน story-memory-stage-01.
แก้ idle runtime socket cleanup ด้วย regression red/green โดยเก็บ cache เดิม.
Incremental automatic memory และ retrospective review ยังเปิด; Remember correction
ผ่านใน checkpoint18ตุลาคมข้างต้น.

17ตุลาคม manual Story context ผ่านแล้วตาม [STORY_CONTEXT](STORY_CONTEXT.md):
rules/glossary/notes → Apply/undo → save-copy/reopen พร้อม unsaved translation
context และ stale-worker guard. Storage12/Document32/App25/Clippy,7 Python session
tests และ native proof03 พร้อม Search/images/Settings/owner88 regression02 ผ่าน
บน story-stage-02. พบและแก้ Python metadata loader กับ false IME draft โดยเก็บ
error history ใน PROGRESS. Automatic memory/review, v3 writer และ full gates ยังเปิด.

17ตุลาคมต่อ Search/Replace ตาม [SEARCH_REPLACE](SEARCH_REPLACE.md): ค้นแต่ละ
occurrence ใน canonical source/translation ของหน้าปัจจุบันหรือทั้งเรื่อง รวม unsaved
snapshots. Replace All เป็น atomic undo เดียวข้ามหน้า; rich HTML, UTF16 หลัง emoji,
outline tags, manual/AI baselines และ unknown data คงอยู่. Document30/App24/Qt5 และ
strict Clippy รวม final Document check ผ่าน;23 native cases และ independent
two-page reader/save/PNG/ZIP proof04 ผ่านบน search-stage-04 พร้อม current-page,
both-field และ post-emoji navigation; image/Settings/owner88 regressions02 ผ่าน.
ไม่มี real model call เพิ่มในส่วนนี้.
ยังไม่ปิด Story/OCR review, release/performance/physical input หรือ full migration.

17ตุลาคมต่อ current-page image translation ตาม
[TRANSLATION_IMAGES](TRANSLATION_IMAGES.md): Settings image checkbox, selected
Ollama vision capability/text fallback, JPEG75 + detail crops และ Gemini/Custom
request shape เชื่อมแล้ว. Translation67/App24/strict Clippy/native build ผ่าน;
images-stage-04 ผ่าน image HTTP/pixels, Settings และ owner88-page regressions.
Live04 ส่ง2ภาพผ่าน Ollama `gemma4:31b-cloud` จริง ผ่าน save/reopen/PNG/ZIP หลังแก้
complete JSON Markdown fence ที่ live01/03 พบ; เก็บ failure history ไว้ใน PROGRESS.
ยังไม่ปิด story/review, multi-page image, retained tools/settings, physical/GPU/
recovery/installer หรือ full migration gates. ข้อความ image pending ใน checkpoint
เก่าด้านล่างเป็นสถานะประวัติ ก่อน checkpoint นี้.

16ตุลาคมต่อ model controls ตาม [OLLAMA_MODELS](OLLAMA_MODELS.md): คืนช่อง
AI Model ใน workspace header และ sync/persist model-only ตาม controller เดิม.
Settings refresh/show/pull/numeric progress/cancel ใช้ Rust transport/owned worker;
รอ worker จบก่อนเปิดงานใหม่, ปฏิเสธผลเก่า, digest แยก translation cache.
Translation57/App19/Clippy/native build ผ่าน. Models02, Settings/language/owner88
regressions ผ่าน และ live01 ผ่านจริงหนึ่ง synthetic request เฉพาะ gemma4:31b-cloud
พร้อม native/capture exit และ source save/reopen/PNG/ZIP. ไม่มี real pull/download.
Real model-management acceptance, image/story, connection tests, หมวด Settings/
tools อื่น และ release/physical-owner gates ยังเปิด; ไม่ถือ migration เสร็จ.

16ตุลาคม persistent translation Settings เชื่อมแล้ว: Tools เลือก translator,
LLMs เก็บ global rules/continuity/Ollama, Credentials/Save Keys ใช้ QSettings และ
Windows Credential Manager ที่เข้ากับ keyring เดิม. Translate อ่านค่าที่โหลดไว้;
project continuity ที่ระบุ false/0 ยังมีลำดับเหนือ globals. App15/Clippy/native
build ผ่าน, settings02 ผ่าน Save/reopen/isolated WinCred/loopback/source export,
language2-page และ owner88-page regressions ผ่าน. ไม่มี live model call เพิ่ม.
ดู SETTINGS_CONTRACT/PROGRESS. Model discovery/pull/toolbar, image/story,
connection tests และ settings หมวดอื่นยังเปิด; ยังไม่ปิด full settings/migration gate.

16ตุลาคม first layout relocation ผ่าน actual GUI/source regression แล้ว:
title/Undo, rail, workspace header, Tools/Text layers และ Settings Tools.
Clean LaMa/AOT, Detect/OCR, manual text และ save จริงยังผ่านหลังย้าย controls;
ดู [NATIVE_LAYOUT_PARITY](NATIVE_LAYOUT_PARITY.md) และ P2_NATIVE_EDITOR.
คู่ source/translation เชื่อมข้อมูลจริงแล้วใน checkpoint ถัดไปของ16ตุลาคม:
source-only exact preservation, combined one undo, orphan region editing และ
source IME pending ผ่าน `native-editor-paired-content-03` พร้อม source codec/
style/save/export checks. ยังเหลือ language controls และ retained panels/tools/settings อื่น จึงไม่ปิด
G1/full-layout หรือ full migration gate จาก checkpoint นี้.

16ตุลาคมค้นหาเพิ่มเฉพาะ translation integration ด้วย subagent medium อีกตัว:
ส่วน Thai wrapping พบ port ที่ตรงงานย่อยจริงแล้ว: ใช้ native nlpo3 จาก pinned
source พร้อม compatibility patch ของ NONTHAI/TCC และ dictionary เดิม CC0.
319 exact token/cluster cases ผ่าน; ดู rust/vendor/nlpo3/UPSTREAM.md และ
PROGRESS. Worker/context/atomic lettering เชื่อมแล้วและผ่าน unit/Clippy;
GUI fixture ผ่าน cache/failure/cancel/stale, source/save/reopen/PNG/ZIP. ทดสอบจริง
Ollama `gemma4:31b-cloud` หนึ่ง request ด้วยข้อความสังเคราะห์และตรวจผลที่บันทึกแล้ว
ตรง source; outer runner ค้างจาก Windows auto-start handle inheritance ซึ่งติดตามแยกใน PROGRESS.
Layout oracle25กรณีตรงทั้ง wrap/metrics/HTML/outlines/overflow/pixels หลังแก้
QString/QChar space metrics ที่ทำให้ต่าง48พิกเซล. Full migration gates ยังเปิด.
Final stage แก้ Windows launcher แล้วและผ่าน offline red/green/Python capture;
App12/document24/translation41/Qt3 กับ Clippy ผ่าน. GUI08, normal CLI25,
format57/vertical19, paired content/manual และ owner88-page copy/source export
ผ่าน. Live01 ผูกกับ executable เก่าตาม execution-note; ไม่เรียกโมเดลซ้ำหลังแก้ launcher.

[RUST_REUSE_TRANSLATION_2026_10_16.md](RUST_REUSE_TRANSLATION_2026_10_16.md).
ตรวจ pinned source ของ Hoshi2Star, MarkdownTranslator และ Glossa เพิ่มจากรายงานเดิม.
พบ Rust implementation จริง แต่ไม่มี API ที่ลดงาน document/context/ownership/undo
ได้กว่าการใช้ translation service ที่มีแล้ว; ยังไม่เพิ่ม dependency จาก upstream
เหล่านี้และไม่ถือ source inspection เป็น Windows runtime หรือ parity proof.

ค้นหาเฉพาะ clean/text-layout/editor ที่กำลังเชื่อมด้วย subagent medium อีกตัว:
[RUST_REUSE_CLEAN_LAYOUT_2026_10_15.md](RUST_REUSE_CLEAN_LAYOUT_2026_10_15.md).
พบ Efude native Rust engine เพิ่ม และตรวจ fitting module ของ Koharu เพิ่มจาก
การสำรวจแอปเดิม. API/model/history และ text fitting ต่างจากสัญญาปัจจุบัน;
ยังไม่มีตัวใหม่ที่ adapter เล็กกว่าการใช้ Qt/masks/ORT ที่พิสูจน์แล้ว.
เก็บ source/license/pins สำหรับงานที่ตรงจริงในอนาคต ไม่เพิ่ม dependency จากชื่อ
feature อย่างเดียว. เป็น source review ไม่ใช่ผล build หรือ parity.

ค้นหารอบเจาะจงตามคำขอเจ้าของด้วย subagent medium อีกตัว:
[RUST_REUSE_TARGETED_2026_10_15.md](RUST_REUSE_TARGETED_2026_10_15.md).
Rust GTK GUI ที่พบเพิ่มยังเรียก Python backend จึงใช้กับปลายทางนี้ไม่ได้;
Tesseract normalization source ใช้อ้างอิง primitive ได้ แต่ทั้ง engine เปลี่ยน
artifact/preprocessing contract จาก retained ONNX OSD. ไม่พบตัวแทน policy
ที่เหลือโดยตรงและไม่เพิ่ม dependency; ใช้ OCR/worker/masks ที่พิสูจน์แล้วต่อ.

Native editor มี background Detect regions แล้ว: synthetic5 regions และ
Midnight-03 จากภาพที่เจ้าของอนุญาต11 regions ผ่าน actual GUI apply/undo/dedup/
cancel/stale และ source-codec/export checks9ข้อแต่ละภาพ. ต่อ OCR เข้า worker เดียวกันแล้ว:
Manga synthetic/Midnight และ Paddle English Midnight ผ่าน actual GUI, undo,
cancel/stale/IME และ source/save/export checks10ข้อแต่ละ fixture; เติมเฉพาะต้นฉบับ
ว่างตาม flow เดิม. แก้ parser binary64 ในหลักฐานโดยเปิด float_roundtrip แล้วเทียบ
exact ใหม่ทั้งหมด. Clean/translate, OneOCR/heuristic lines/script/batch และ
lifecycle/device/installer gates ยังเปิด. ดู P2_NATIVE_EDITOR/OCR_LIBRARY/PROGRESS.

งานต่อ15ตุลาคม: [native editor](P2_NATIVE_EDITOR.md) เริ่มหน้าว่าง/import ได้แล้ว
และเชื่อม legacy TextBlock ก่อนย้าย/หมุน จากนั้น content/translation ใช้ undo เดียวกัน;
ตรวจกับ source helper และ save จริงแล้ว. [Native pipeline](P5_NATIVE_PIPELINE.md)
ผ่าน detector/block/colour56cases รวม4cached-model inputs และ masks/fast-clean47cases
แบบ exact. ยังไม่ใช่ editor processing ที่เชื่อมครบ; heuristic lines, job/apply,
manual tools/settings/installer/physical Windows acceptance ยังเปิด.

ค้นหาเพิ่ม15ตุลาคมตามคำขอให้มี subagent อีกตัว: [RUST_REUSE_SEARCH_2026_10_15.md](RUST_REUSE_SEARCH_2026_10_15.md)
ตรวจ Rust Telea port, visioncortex, OxiMedia และ Scumble จาก source/license/API.
ยังไม่พบตัวแทน heuristic lines/anchored bubble masks/fast clean ที่ใช้ได้ตรง ๆ;
ยังไม่เพิ่ม dependency จากการค้นหานี้. งาน search ควร probe Qt QRegularExpression
เพราะ whole-word pattern เดิมใช้ look-around ที่ Rust regex ไม่รองรับ.

ค้นหาเพิ่มเติมเฉพาะงานที่เหลือด้วย subagent ระดับ medium:
[RUST_REUSE_REMAINING_2026_10_15.md](RUST_REUSE_REMAINING_2026_10_15.md)
พบ OneOCR Rust binding จริงและ Windows credential-store candidate; คง adapter
OneOCR ที่พิสูจน์แล้ว และ probe credential แบบ explicit target เพราะค่าเริ่มต้น
Rust ต่างจาก Python keyring. ใช้ Qt fonts/settings/deployment ที่มีอยู่ต่อ;
ยังไม่พบตัวแทนตรงของ heuristic lines/image script classifier และไม่เพิ่ม dependency
จากงานค้นหา. ผลนี้ไม่ปิด gate หรือแทนการทดสอบบน Windows.

| เอกสาร | ใช้ทำอะไร |
|---|---|
| [PLAN.md](PLAN.md) | ขอบเขต, architecture direction, phases, dependencies, gates และจุดตัดสินใจ |
| [USAGE_SCOPE.md](USAGE_SCOPE.md) | ขอบเขตล่าสุดจากการใช้งานจริง 2 สัปดาห์, formats ที่ไม่ย้าย และผลตรวจ save จริง |
| [BASELINE.md](BASELINE.md) | source หลัง merge, saved settings, model artifacts และ corpus ที่มีจริง |
| [P0_NATIVE_VISION.md](P0_NATIVE_VISION.md) | native CPU experiment ที่รันแล้ว, ผลเทียบ, วิธีรันและ gates ที่ยังไม่ผ่าน |
| [RUST_REUSE_RESEARCH.md](RUST_REUSE_RESEARCH.md) | upstream Rust apps/OCR/geometry/Qt candidates, primary sources, licenses และ probes ก่อนเขียน algorithms เพิ่ม |
| [RUST_REUSE_FOLLOWUP.md](RUST_REUSE_FOLLOWUP.md) | งานค้นหาเพิ่มเติมสำหรับ mask/line/detector/editor/jobs และ pinned API ที่นำมาใช้ลดงานส่วนที่เหลือ |
| [RUST_REUSE_REMAINING_2026_10_15.md](RUST_REUSE_REMAINING_2026_10_15.md) | ผลค้นหาเฉพาะงานที่เหลือ, OneOCR Rust, credential compatibility และ Qt fonts/settings/deployment |
| [passing-love-structure.json](fixtures/passing-love-structure.json) | Read-only audit ของ Passing love.mxpr: counts/schema/blob integrity โดยไม่เผยข้อความหรือ embedded paths |
| [SKILLS_AND_ARCHITECTURE.md](SKILLS_AND_ARCHITECTURE.md) | ผลอัปเดต skills, วิธีใช้แต่ละ skill และแผน ownership/async/verification ที่ปรับใหม่ |
| [skill-installation.json](skill-installation.json) | pinned source revisions และผลตรวจเนื้อหา skills ทั้งสามสำเนา |
| [ui-canvas.md](ui-canvas.md) | รายฟังก์ชัน UI/tools/text/search/undo/settings และ Webtoon removal |
| [processing-translation.md](processing-translation.md) | detection, OCR, cleaning, providers, story memory, CPU/CUDA/DML และ model blockers |
| [storage-import-export.md](storage-import-export.md) | `.mxpr`, import/archive/PDF/PSD/export, autosave/recovery/settings/Windows install |
| [photocraft-and-stack.md](photocraft-and-stack.md) | source Photocraft ที่ควรศึกษา, pinned commit, crate choices, licenses/current skill comparison |
| [FUNCTION_INDEX.md](FUNCTION_INDEX.md) | ดัชนีครบทุก tracked Python file และจำนวน named functions |
| [function-inventory.csv](function-inventory.csv) | ทะเบียนทีละ function/method เปิดใน Excel/filter ตามกลุ่ม/phase ได้ |
| [function-inventory.json](function-inventory.json) | source hash, line ranges, exact signature, docstring และ lexical call hints |
| [tools/build_inventory.py](tools/build_inventory.py) | สร้างทะเบียนซ้ำโดยไม่ import/launch แอป; analysis tool ไม่ใช่ Rust runtime |

ใช้ `graphify` เดิมเพื่อหา module ที่เกี่ยวข้อง (7,263 nodes / 14,099 links) แล้วตรวจ source ปัจจุบัน; กราฟไม่ใช่เครื่องยืนยัน behavior. แบ่ง subagent 3 งาน: UI/canvas, processing/translation และ Photocraft/stack/skills; root ตรวจ storage/import/export และรวมแผน

ทะเบียน AST ของ baseline หลัง merge parse สำเร็จ **377/377 tracked Python files, 4,058 named definitions**: **3,567 production definitions** รวม vendor widget/model helpers, **469 test/helper definitions**, **22 audit definitions**. ใน production มี **251 definitions ใน Webtoon-specific files** และ **20 symbols ที่ชื่อเกี่ยวกับ Webtoon/spanning ในไฟล์ผสม**. จำนวนนี้ไม่ใช่จำนวน user features หรือจำนวน functions ที่ต้องเขียน Rust เท่ากัน: 817 definitions เป็น Qt/Dayu widgets และหลายรายการเป็น nested callbacks/third-party helpers. Native spike/oracle tests ที่เพิ่มภายหลัง baseline แยกบันทึกใน P0; ไม่ถือ source row ว่าพอร์ตเสร็จเพียงเพราะ inference replay ผ่าน.

ทุก row มี source location, grouping และ disposition เบื้องต้น. รายงานประกอบวิเคราะห์ flow และ invariants ที่ใช้จริง; **ไม่ได้อ้างว่าทดสอบทุก callable แบบ runtime แล้ว**. ไม่มี parse errors; ไม่รวม lambdas, methods generated โดย runtime, `.spec`, PowerShell/Inno scripts หรือ resource files ในจำนวน Python. Packaging/resources ตรวจแยกในรายงาน IO

คำจำกัดความหลักฐาน:

- **Source-confirmed:** อ่าน implementation/registration/call site แล้ว; ไม่เท่ากับพิสูจน์ runtime สำเร็จ
- **Candidate:** library/pattern รองรับแนวทาง แต่ต้องมี reproduction/corpus ของ Moxzk
- **Gate/blocker:** ยังทำให้ final no-Python parity ผ่านไม่ได้จนพิสูจน์หรือแก้
- **Removed:** Webtoon ตามคำสั่งเจ้าของ; legacy reader ไม่ใช่การ support mode กลับมา

## 3. “เหมือนเดิม” วัดที่ไหน

1. **Task behavior:** import → detect/OCR/clean/translate → correct → save/reopen → export ได้เหมือน flow เดิม, defaults/shortcuts/error/cancel มีเหตุผลเดียวกัน
2. **Document semantics:** page order/IDs, source and translation, manual edits vs AI draft ownership, rich-text styles, patches/strokes, glossary/notes/facts, settings และ group names ไม่ตกหล่น
3. **Appearance:** หน้า export และข้อความบน canvas ต้องผ่าน corpus; pixels ของ background/patches ควร exact ถ้า algorithm เดิม, glyph rasterization ใช้ tolerance ที่กำหนดและ visual review ไม่สัญญา pixel-identical ข้าม Qt/renderer โดยไม่มีการพิสูจน์
4. **Editable project:** เปิด `.mxpr` เดิมแล้วแก้/save ต่อได้; ZIP/raster เป็นภาพที่ render แล้ว ส่วนข้อความ/ตำแหน่ง/styles ที่แก้ต่อได้อยู่ใน `.mxpr`. ไม่ต้องรองรับ editable PSD
5. **Operational behavior:** offline startup, local Ollama, model downloads/retries, CPU/NVIDIA/AMD fallback, autosave/recovery และ Windows association
6. **No Python:** เครื่องทดสอบสะอาดไม่มี Python ยังผ่านทุก required flow; package/process/dependency audit ไม่พบ CPython/PySide/Python worker. Ollama และ native runtime DLL ที่ไม่ใช้ Python ยังใช้ได้

การรักษา behavior ไม่หมายถึงคัดลอก defect ของ headless engine หรือทำฟังก์ชัน stub ให้เป็น requirement. ถ้าจะเปลี่ยนผลที่เจ้าของเห็น เช่น text wrapping, clean quality หรือ fallback engine ต้องแยกเป็น improvement และบันทึกผลก่อน/หลัง ไม่ซ่อนการเปลี่ยนไว้ใน migration

Catalog ปัจจุบันเปิดให้ใช้ Ollama, Custom และ Gemini; OCR เลือก Default/Windows OneOCR; inpainter UI มี LaMa/AOT. Source ของ GPT/Claude/DeepL/Yandex/Pororo/MI-GAN/Torch และ helpers อื่นยังมีใน repo แต่ต้องแยก active path, optional backend และ legacy/unwired capability ในทะเบียนก่อนกำหนด release matrix. ไม่ใช้จำนวน factory entries เป็นหลักฐานว่าทุก engine ใช้ได้แล้ว และไม่ลบ legacy capability โดยสันนิษฐานแทนเจ้าของ

## 4. Architecture direction ที่เสนอ

```mermaid
flowchart TD
    UI[Windows desktop shell: egui candidate] --> CMD[Document commands and job coordinator]
    CMD --> DOC[ProjectSession: authoritative PageState and stable IDs]
    CMD --> TRANS[TranslationService: providers, context, ownership]
    CMD --> VISION[PipelineEngine: regular-page vision stages]
    DOC --> STORE[ProjectStorage: legacy and current mxpr]
    DOC --> TEXT[Text layout and render module]
    TEXT --> CPU[CPU reference compositor]
    TEXT --> GPU[Selective wgpu canvas acceleration]
    STORE --> IO[Raster and ZIP codecs]
    TRANS --> HTTP[Local Ollama and online provider adapters]
    VISION --> ORT[Native ONNX Runtime adapters]
    VISION --> OCR[Native Windows OCR helper]
```

นี่คือ responsibility map ไม่ใช่ final Rust type signatures. เริ่มด้วย workspace เล็ก เช่น document/core, desktop, io, vision; translation/text แยก crate เมื่อ build dependencies/testing ให้ประโยชน์จริง ไม่แยกหนึ่ง crate ต่อ Python module และไม่เพิ่ม interfaces ที่มี adapter สมมุติตัวเดียว

### Document module

ProjectSession/Dirty Revision เป็นเจ้าของ state เดียว. PageId และ text `object_id` คงที่ผ่าน reorder/temporary extraction/save/load. คำสั่งแก้เอกสารสร้าง change + inverse/delta ให้ undo; UI ไม่เป็นเจ้าของ copy ของ text styles/masks. Immutable job snapshot มี PageId+revision ป้องกัน AI result จากหน้า/งานเก่ามาทับมือแก้ปัจจุบัน

### Text/layout module

Shared canonical text+style runs+paragraphs+outlines+geometry. Editor และ raster export ใช้ layout contract เดียวกัน พร้อม transient selection/search overlays แยก. ต้อง map text/style records ที่อยู่ใน `.mxpr`, Qt rich HTML เมื่อพบ, UTF-16 cursor offsets, grapheme clusters, Thai marks, wrapping/font fallback และ vertical CJK. ไม่ต้องทำ PSD-specific layer/style records. **Vertical text บนหน้าปกติยังต้องรักษา**, ไม่เกี่ยวกับการยกเลิก Webtoon

### Processing module

ใช้ actual desktop regular-page flow เป็น baseline; `PipelineEngine` ปัจจุบันยังมี constructor/method/argument mismatch และ unsupported INPAINT (ดู report). รวม batch/manual translation policy ให้มี locality แทนคงสอง orchestration paths. provider/model adapters รับ plain data/config, ไม่ต้องสร้าง SettingsPage shim

### IO module

ProjectStorage ซ่อน schema/tags/blobs/paths/transactions. Decode legacy โดย native libraries ไม่ใช้ Python. Save snapshot และ export pipeline reuse render module; source labels/chapter identity แยก temporary paths. bounded image/session caches และ lazy loading สำคัญกว่าการโหลดทุกภาพเข้าหน่วยความจำเร็วขึ้น

### Windows runtime module

Native settings/credential migration, file dialogs/clipboard/Explorer drop/IPC/window behavior, model download/catalog, DLL loading และ installer. Native C/C++ libraries บางตัว เช่น ORT/OneOCR helper ยังอาจจำเป็น; **no-Python ไม่ได้แปลว่าทุก dependency เป็น Rust ล้วน**. PDF/PSD libraries ไม่เป็น runtime requirement ของ scope ล่าสุด

### Ownership และงานเบื้องหลัง — ปรับหลังอัปเดต skills

Document มีเจ้าของการแก้ไขเพียงรายเดียวบน app thread; worker รับ immutable snapshot ที่เป็น owned data หรือ `Arc` ของ immutable buffers และคืนผลสำหรับ command module ตรวจแล้ว apply. หลีกเลี่ยง global `Arc<Mutex<ProjectSession>>` ที่ให้ทุก worker เขียนเอกสาร. จัด project epoch, `PageId`, object identity, relevant revision/context revision, source digest, provider/model config digest และ job generation ไปกับงาน เพื่อปฏิเสธผลที่ล้าสมัยหลังแก้มือ/reorder/delete/retry/reload. ตรวจและ apply เป็น command เดียวโดยไม่มี await คั่น; undo ไม่ย้อน revision counter

Tokio เป็น candidate สำหรับ HTTP/Ollama/download/timers; CPU image processing, synchronous ORT/SQLite และ DLL calls ต้องอยู่ใน bounded blocking work หรือ dedicated worker. OneOCR helper ต้องเป็น native process หาก G3 ยืนยันว่าต้องแยก crash/timeout. จำกัดทั้งจำนวนงาน, buffers ที่รอ และ model/session memory ไม่ใช้ async เป็นเหตุให้ spawn ทุกหน้าพร้อมกัน

แยก progress ที่เก็บเฉพาะค่าล่าสุดจาก terminal result/error ที่ต้องบันทึกครบ. Cancel หยุดรับงานใหม่และหยุด apply ผลของ generation เดิม; ไม่อ้างว่ากด cancel แล้ว native call ที่กำลังรันหยุดทันที. `spawn_blocking` ที่เริ่มแล้ว abort ไม่หยุดงาน จึงต้องรักษา resource permit จนงานจริงจบ และใช้ cooperative checkpoints/native cancellation ที่ adapter พิสูจน์ได้ ([Tokio spawn_blocking](https://docs.rs/tokio/latest/tokio/task/fn.spawn_blocking.html))

Save writer รับ ordered snapshots และคืน durable acknowledgement; บันทึก revision ที่ save จริงโดยไม่ล้าง dirty state ของการแก้ไขภายหลัง. ตอนปิดแอปใช้ stop-admission → cancel/drain → join workers → settle persistence → release native resources. รายละเอียด contract, ตัวอย่างที่ไม่ควรคัดลอก และเกณฑ์ทดสอบอยู่ใน [รายงาน skills ใหม่](SKILLS_AND_ARCHITECTURE.md)

## 5. Photocraft ใช้เป็นตัวอย่างอะไรได้

อ้างอิง source `storytold/photocraft` ที่ pin commit `20cb95bc272feb9691537bccb46e84e583f5a04a` ใน temporary clone. อ่าน mapping file:symbol/version/license ใน [รายงาน Photocraft](photocraft-and-stack.md). Repo ระบุสถานะ early alpha และเตือนว่า command wiring ไม่ใช่ behavior parity จึงไม่ใช้ feature list ของ README เป็น acceptance ของ Moxzk ([README](https://github.com/storytold/photocraft/blob/20cb95bc272feb9691537bccb46e84e583f5a04a/README.md))

สิ่งที่นำแนวทางมาใช้:

- pure-data document + command engine, editor/headless tests เรียก behavior เดียว
- sparse copy-on-write tiles/history สำหรับ touched regions เมื่อ benchmark พิสูจน์ว่าดีกว่า full image copies
- CPU compositor เป็น reference, GPU acceleration ตรวจ against oracle
- Parley text layout และ font fallback/Thai handling เป็นจุดเริ่มต้นศึกษาจริง ไม่ยืม screenshot มาเป็นหลักฐาน
- independent format adapters/corpus round trips, release staging ตรวจ native dependencies

สิ่งที่ Moxzk ต้องย้ายเอง: adapters และ pre/postprocessing รอบโมเดล comic text detection/OCR/inpainting เดิม, translation context/prompts/glossary/ownership/story memory, `.mxpr` compatibility, Moxzk search/text layer workflows และ settings. ใช้ artifacts เดิมผ่าน native runtime ก่อน ไม่เขียน AI algorithms หรือฝึกโมเดลใหม่ทั้งหมด. Photocraft ไม่ให้ workflow เหล่านี้โดยอัตโนมัติ

หาก copy source จริงในขั้น implementation ให้ทำ per-file provenance/license/notice inventory จาก pinned revision พร้อม dependency license review; รอบนี้ยังไม่มี source Photocraft ถูกนำเข้าแอป

## 6. Webtoon removal plan (W0)

**ยกเลิก:** toggle/menu/shortcuts ที่เกี่ยวข้อง, controller `webtoons.py`, canvas `webtoons/`, continuous layout/viewport/lazy page managers, Webtoon batch chunk/render/flow, visible-area detect/OCR/translate/clean, scene/global↔page coordinate routines ที่ใช้เฉพาะ mode และ direct Webtoon branches ใน settings/save/export/search/text controls

**คงไว้:** page list, large/tall single images, regular page navigation, vertical text, chapters/batch import/export, lazy image loading และ search across pages. ไม่ลบ function/shared module เพราะมีคำว่า Webtoon ใน branch ย่อย

**Compatibility:** เปิด legacy mode เป็น normal pages, preserve source pixels/patches/text/strokes/IDs, per-page coordinates และ story data. spanning objects ต้อง native conversion ที่มี provenance และ compare render; ไม่มี flatten/drop เงียบ ๆ. เก็บ legacy payload ใน original/copy เพื่อ rollback. กำหนด behavior เมื่อ object อยู่ข้าม 2+ หน้าและ editable text ไม่สามารถ project ได้หลัง spike

Legacy fragment ข้ามหน้าอาจใช้ `object_id` เดียวกัน: ห้าม deduplicate แบบทั้ง project ด้วย ID อย่างเดียว. อ้างอิง page+legacy object identity และสร้าง fragment IDs พร้อม provenance/clip ต่อหน้า โดยยังตรวจลำดับ z และ style runs ครบ

**Cleanup ตรวจ:** `rg webtoon` ใน runtime ที่เหลือ match ได้เฉพาะ legacy reader/migration diagnostics; ไม่มี mode runtime ที่แอบเปิดเองจาก old flag. อัปเดต README/help/translations/settings defaults/tests/resources ใน commit ถอดฟังก์ชันจริงภายหลัง ไม่ใช่รอบวางแผน

## 7. Feasibility gates ที่ต้องทำก่อน rewrite เต็ม

| Gate | การทดลองเฉพาะเรื่อง | Pass condition | ถ้าไม่ผ่าน |
|---|---|---|---|
| G1 Thai/IME/text placement | native editor/Qt C ABI ที่ผ่าน raster proof แล้ว, Thai/English/emoji/CJK/vertical, input composition, font/style/geometry จาก save จริง; egui/Parley เป็น historical probe | insert/delete/select/undo/reopen/render ตรง fixtures; no broken marks, wrong offsets or silent fallback | evaluate Windows DirectWrite/text-input adapter หรือ alternate UI toolkit; ไม่ลด feature โดยปริยาย |
| G2 editable PSD — retired | นอกขอบเขต Rust รุ่นแรกตาม workflow ล่าสุด | ไม่ใช่ release gate หรือ blocker ของ P3/P6 แล้ว | กลับมาศึกษาเมื่อเจ้าของต้องใช้จริงเท่านั้น |
| G3 Windows OneOCR | reproduce native DLL ABI + image layout + helper lifecycle with zero Python | same recognized lines/order, timeout/cancel/crash recovery, DLL distro conditions verified | ถือ no-Python release blocked สำหรับ required OneOCR; เปลี่ยน OCR ต้อง owner decision แยก |
| G4 retained vision models | detector/OCR/inpainter ที่เลือกใช้จริง พร้อม pre/postprocessing corpus on CPU then required CUDA/DML | tensors/masks/bboxes/output tolerance agreed, optional backend availability explicit; ไม่เอา unwired legacy engine ทุกตัวเป็น mandatory | native ORT binding/shim or validated conversion; ไม่ถือ `.onnx` suffix เป็น proof |
| G5 mxpr read/write | legacy ZIP/interim SQLite/current SQLite → Rust reader → canonical v3 writer → Rust reopen; Python legacy app เป็น oracle ของ input/semantics เดิม (ไม่ต้องเปิด v3) | IDs/manual edits/styles/patches/memory/unknown data preserved, atomic no-clobber, no source overwrite | fix compatibility codec/converter/backup recovery ตาม `PROJECT_SAVE_V3_PLAN.md`; ห้ามถือ old Python v3 read เป็นเงื่อนไข |
| G6 old Webtoon data — conditional | เมื่อพบในข้อมูลที่เจ้าของต้องย้าย: real saved fixtures, unequal widths, rotated spanning text/strokes/patches | normal-page appearance intact with explainable editable projections; Passing love.mxpr เป็น normal mode | preserve old file/read-only diagnostic; block เฉพาะข้อมูล legacy ที่ต้องใช้จน strategy complete |
| G7 DLL/package baseline | Cargo release sample with retained native vision, SQLite/MsgPack, PNG/JPEG/WebP, ZIP และ text on clean Windows10/11 | no Python/PySide/PDF/PSD runtime needed; native Qt/ORT/DLL dependencies staged with licenses, correct DLL loading under owner CPU/GPU profiles | packaging/runtime blocker before expansion |
| G8 job lifecycle | slow provider/native worker + edit/reorder/delete/cancel/retry/save/close under bounded queue | no stale apply, every page has terminal outcome, permits released only after work ends, last good save intact, shutdown tracked | revise job/worker ownership before parallel pipeline implementation |

แกะ OneOCR/text/`.mxpr` ก่อนสร้าง UI ทั้งหมด เพราะเป็นสิ่งที่อาจทำให้เลือก toolkit/codec/worker architecture ใหม่. ใช้ Passing love.mxpr เป็น fixture จริงและเพิ่ม small multilingual/IME fixtures; G2 PSD ไม่ต้องทำแล้ว. ตรวจ [stack research](photocraft-and-stack.md) เฉพาะ candidates ที่ยังอยู่ใน scope ไม่ใช้ข้อมูลจำจากเวอร์ชันเก่า

## 8. ลำดับ implementation

P0–P7 เป็นรหัส work packages สำหรับอ้างอิงทะเบียนเดิม ไม่ใช่ข้อกำหนดให้รอ P4 เสร็จจึงทดลอง native vision ใน P5. เริ่ม P0 ด้วย G4 detector/OCR/LaMa/AOT บน CPU (และ G3 เมื่อ OneOCR เป็น required engine), ตามด้วย G1 text/UI และ G5 storage ก่อนสร้าง editor เต็ม. หลังผ่านสามกลุ่มนี้จึงรวม P1/P2/P3/P5/P4 เป็น workflow หลัก แล้วตรวจ P6 export และ P7 package; basic P6 ใช้ไฟล์เดิมตรวจได้ล่วงหน้า. GPU parity และ batch/recovery checks ทำก่อน release ตาม G4/G7/G8. หาก gate ไม่ผ่าน ให้แก้ adapter/runtime/toolkit หรือบันทึก blocker ไม่เปลี่ยน engine เงียบ ๆ และไม่เพิ่ม Python runtime เพื่อถือว่าผ่าน.

| Phase | Deliverable ที่ตรวจได้ | Depends on | Done / gate | Effort risk |
|---|---|---|---|---|
| **P0 Characterization + spikes** | Passing love.mxpr + baseline runs, scoped function ledger, G1/G3/G4/G5/G7/G8 และ G6 เมื่อมี legacy Webtoon data | owner runtime/data samples, current Python release | เลือก UI/text/native adapters ด้วยผลจริง และระบุ blockers; ไม่ทดลอง PSD/PDF | L–XL / ยังต้องทดลอง |
| **P1 Document + ProjectStorage** | Rust CLI load/inspect/copy-save `.mxpr`; IDs/neutral types/transactions/lazy blobs; W0 converter เมื่อมีข้อมูลที่ต้องใช้ | G5; G6 เฉพาะเมื่อพบ legacy Webtoon data | Python legacy input → Rust reader → v3 save/reopen ใน Rust พร้อม semantic/render parity, atomic/no-clobber; **ไม่ต้องให้ Python เก่าเปิด v3** | L |
| **P2 Shell + regular canvas + command history** | page list/import/select/modes, viewport/region/mask/repair tools, undo/redo, transient overlays, Windows basics | G1, P1 | manual correction workflow no translation already usable | L |
| **P3 Text editing/rendering** | `.mxpr` styles, font import, Thai/vertical layout, fitting/outlines, search+replace/text object order | G1, P1/P2 | golden pages + editable style/selection offsets + save/reopen; ไม่มี PSD codec | L–XL |
| **P4 Translation/story** | local/cloud/remote Ollama and current online providers, prompts/context/cache/ownership, full/page/block retranslation, review | P1/P3, provider fixtures | deterministic fake-provider tests + selected real local smoke; manual edits never lost | L |
| **P5 Native vision/inpainting** | detection/OCR/segment/fast clean/retained model cleaning, CPU→required CUDA/DML, download/cancel/fallback, automatic batch | G3/G4/G8, P1/P2; P3/P4 สำหรับ full automatic translation flow | per-retained-model corpus + cancel/resume + per-page checkpoints | XL |
| **P6 Image/ZIP export** | raster import/export, ZIP เฉพาะภาพที่แก้แล้ว, export selected pages, pixel-safe composition | G7, P1/P2/P3; ทดสอบ existing mxpr ได้ก่อน vision port | reopen images/ZIP, names/order/dimensions/pixels, honest partial failures | M |
| **P7 Settings/install/release** | migrate preferences/credentials/fonts/catalog/recents, IPC/Explorer/window UX, Inno package, no-Python release | all previous | clean-machine Windows profiles + owner acceptance + final ledger | L |

S/M/L/XL เป็น relative scope ไม่ใช่เวลาเสร็จแน่นอน. การตัด formats ลดงาน codec/native DLL/acceptance ลงจริง แต่ยังไม่มี runtime baseline หรือ proof ของ core blockers พอจะให้กำหนดวันส่งมอบหรือเปอร์เซ็นต์เวลาที่ประหยัด. P4 และ local vision spike ทำขนานได้หลัง immutable data contract นิ่ง; P3/P6 ใช้ fixtures/text contract เดียวกันและไม่มี G2 dependency แล้ว

### วิธีแบ่ง subagents ตอนลงมือ

> **Execution 18 ต.ค.:** ใช้นโยบาย allocation/ownership ที่ §0.4 เป็นตัวกำกับจริง ข้อความต่อไปเป็นการแบ่งความรับผิดชอบเดิมสำหรับอ้างอิง.

- Document/IO owner คุม canonical schema, IDs, snapshots, fixtures และ actual data writes
- Text/UI owner คุม layout/style indices/canvas command behavior ให้ editor/export ใช้ข้อมูลเดียว
- Vision owner คุม model manifests/tensors/geometry/device matrix และ native helper
- Translation owner คุม provider validation/context/cache/manual ownership/job apply
- Parent ทำ integration/acceptance; ไม่ให้หลาย agent แก้ command/document contract โดยไม่ตกลง fixture/schema revision

จัด vertical slice ทีละ end-to-end task ไม่แบ่งให้ทุกคน rewrite directory แยกแล้วเชื่อมตอนท้าย. Old Python release เป็น oracle/development reference เท่านั้น. ไม่ต้อง ship Python worker เป็นเส้นทางหลัก; ถ้าใช้ชั่วคราวต้องมีชื่อ phase/exit criteria และไม่รวมใน final installer

## 9. Acceptance corpus และ test strategy

P0 เพิ่ม protocol/error/comparison tests และ real native model replay แยกจาก source inventory. เมื่อลงมือ document/command/jobs ใช้ tests ผ่าน public interface + real small adapters และ fixtures ไม่ใช่ mock ของ methods ที่ interface ผิด. Acceptance matrix ด้านล่างยังเป็นรายการที่ต้องพิสูจน์ ไม่ใช่ผลผ่านแล้ว.

| Test family | Fixtures/scenarios ขั้นต่ำ | สิ่งที่เทียบ |
|---|---|---|
| A1 Document | empty project, 1/100+ pages, reorder/rename/remove/skip, duplicate names, Unicode paths | IDs/order/dirty changes/source linkage |
| A2 Persistence | ZIP legacy, interim SQLite, current SQLite, missing originals, unknown fields, canceled save | canonical semantic snapshot, blob hashes, editable reopen, failure leaves last good save |
| A3 Text | Thai marks/mixed English/emoji, long bubbles, font/style/outline จาก save จริง, rotation, vertical CJK, missing fonts | grapheme/UTF-16 mapping, line breaks/geometry, editor & exported raster, save/reopen |
| A4 Manual tools | detection rectangles, move/resize/rotate, mask/repair/eraser, segment, eyedropper, Add text/layer reorder | domain changes + undo/redo, tool semantics not screenshot alone |
| A5 Search | repeated occurrences, source vs translation, replace one/all, navigation across pages, save/reload | occurrence positions, ownership/style retention, transient highlight absent from output |
| A6 Translation | fake provider invalid/truncated/reordered IDs, local Ollama, retries/rate limits, retranslate story/page/block | source references/context/accepted rules/cache invalidation/manual protection |
| A7 Story memory | notes vs automatic facts, scoped rules, source edited after checkpoint, retrospective correction | quotes/digest/scope/ownership, no hallucinated authoritative overwrite |
| A8 Vision | multilingual/skew/empty/overlap, existing regions, each OCR/inpainter, fast bubble clean, model absent | boxes/reading order/source/masks/pixels with algorithm tolerances |
| A9 Job state | cancel stage/page, edit while job running, retry failed page, restart after checkpoint | stale-result rejection, per-page completion/errors, no silent mutation after cancel |
| A10 IO outputs | PNG/JPEG/WebP ตามภาพจริง, ZIP เฉพาะ edited pages, selected-page export, filenames/order | decoded dimensions/appearance, exactly selected pages, no originals included, warnings/partial output; ไม่มี PDF/PSD/comic formats |
| A11 Legacy Webtoon | 2+ unequal-width pages, spanning rotated text/strokes/patches, already-normalized state | source preserved and per-page appearance/project editability per G6 |
| A12 Windows | 10/11 standard-user, Explorer drop, .mxpr double-click, second instance, IME/DPI, keys migration | no Python install, preferences/data preserved, clean un/upgrade |
| A13 Runtime | CPU/NVIDIA/AMD matrices, absent GPUs/DLLs/models/network, download cancel/retry | accurate status/fallback/capabilities, clean native dependencies |

เดิมมี 52 tracked test files/419 named test/helper definitions. เลือก tests ตาม retained พฤติกรรมจาก reports เช่น project_session/pipeline_engine/translation_service/retranslation/story_facts/search_replace/repair_brush/GPU/runtime/ZIP. PSD/PDF tests อยู่นอก release scope. Tests ที่ผูก Qt internals ไม่ควร port mechanics ทุก assertion; เก็บ expected semantics/fixtures และย้าย test surface ขึ้น module interface. Webtoon tests ใช้สร้าง converter characterization เมื่อมี legacy data แล้วถอด runtime tests เมื่อ support หาย

ต้องคง output raster regression separate จาก text editing semantic regression: ภาพอาจเหมือนแต่ text flatten/editability หายได้ และ struct เหมือนแต่ glyph/wrapping ผิดได้. GPU correctness เทียบ CPU reference ก่อนเอา speed เป็นเกณฑ์

## 10. Benchmark และ no-Python release gate

**Baseline เดียวกัน:** Python release 2.8.14 กับ Rust release build, เครื่อง/driver/model artifacts/fonts/project เดียวกัน, record cold/warm runs อย่างน้อย 5 ครั้งแยก first model download. ไม่มี benchmark numbers จากรอบสำรวจนี้

บันทึก installer/base native DLL/model/CUDA sizes แยก, startup until first interactive canvas, idle/one-page/100-page/after batch RSS+private bytes+peak+VRAM, pan/zoom frame timing, glyph layout/export latency, OCR/clean/translate stage time และ queue size. External Ollama memory แยกจาก Moxzk process. อย่าใช้ debug Rust เทียบ packaged Python หรือรวม network inference latency เป็น proof ภาษาเร็วกว่า

Release checklist:

1. ทุก retained feature group ตาม USAGE_SCOPE.md มี source mapping → Rust implementation → acceptance case → observed result; inventory ของ formats ที่ตัดออกไม่เป็น mandatory; no unowned blockers
2. Webtoon mode removed; native legacy conversion passes chosen corpus; original copies retained
3. `.mxpr` old/current policy tested and documented, manual edits/text styles/story data preserved
4. clean Windows no Python/PySide/Torch-Python/Python worker; inspect installed files, imported DLLs และ child processes; no hidden spawn/download of Python
5. required CPU/NVIDIA/AMD OCR/inpainting paths ผ่าน หรือข้อยกเว้นถูกเจ้าของเลือกอย่างชัดเจนก่อน release
6. installer upgrade/file associations/settings/fonts/credentials/recovery ผ่าน, rollback old Python app still launch ได้โดยไม่แก้ source projects
7. README/help/translations/runtime requirements updated ให้ตรงสิ่งที่ส่งมอบ; version bump ตาม release จริง, licenses/third-party notices พร้อม
8. owner executes real chapter flow และยอมรับ appearance/interaction ก่อน retire แอปเก่า

## 11. Architecture improvements ที่แนะนำ

| Strength | Candidate | หลักฐานและผล |
|---|---|---|
| **Strong** | Deepen ProjectSession/ProjectStorage | live dicts+shim+Qt tags กระจาย; document invariants และ compat decode มี locality ใน module เดียว |
| **Strong** | Deepen text layout/render | live canvas/save/PSD ต่าง path; shared layout implementation ให้ leverage กับ editor/export และ CPU/GPU tests |
| **Strong** | Unify actual batch/manual translation | Translator/TranslationService สอง path + mutabledraftownership; one command/job seam ลด policy drift |
| **Strong** | Remove Webtoon runtime, keep legacy adapter | เจ้าของยกเลิก mode; mixedbranches เพิ่ม coordinate assumptions, adapter เฉพาะ migration กัน data loss |
| **Worth exploring** | Patch/tile COW history | full images/history มี cost; ทดลอง allocation+undo correctness ก่อนนำ Photocrafttiles มาใช้ |
| **Strong** | Native runtime/model availability diagnostics | MI-GANpathimporttorch แม้ ONNX, engineconstructor mismatch, legacy choices บางตัวไม่ได้ defaultwire |

Deletion test: ลบ shim/pass-through ที่ทำให้ caller ยังรู้ทุก field แล้วรวม invariant ใน module; ไม่ลบ helper ที่ซ่อน algorithm จริงหรือสร้าง general plugin framework เพราะเผื่ออนาคต. มี real adapters: online/local translation, legacy/current storage, CPU/GPUrender/inference; seam เหล่านี้ได้ประโยชน์จริง

## 12. Skills และสิ่งที่ยังไม่ทราบ

ใช้ installed `improve-codebase-architecture` และ `codebase-design` สำหรับ deep modules/evidence/before-after report, `graphify` สำหรับสำรวจ existing graph. ตรวจ `impeccable` แล้ว:งานนี้เป็น architectural plan ของการเปลี่ยน UI toolkit ยังไม่มีการสร้าง/ปรับหน้าจอแอป. Context loader พบว่าไม่มี PRODUCT.md/DESIGN.md; ก่อนออกแบบหน้าจอ Rust จริงควรทำ product context/shape ตาม skill. ไม่สร้าง PRODUCT.md จาก prompt เพียงอย่างเดียวหรืออ้าง design brief ถูกอนุมัติแล้ว

หลังคำสั่งเพิ่มเติมของเจ้าของ อัปเดต Matt ทั้ง 38 upstream skills เป็น revision `49dd158d1076134a641b33efb035946536778336`, เพิ่ม `rust-best-practices` และ `rust-async-patterns`, sync `.agents/skills`, `.claude/skills` และ `agent/skills`. เก็บ backup ก่อนอัปเดต; ถอน skill เก่าที่ upstream เลิกแจก `resolving-merge-conflicts` จาก active SKILL files แต่สำเนาเดิมยังอยู่ใน backup. คง graphify เดิม. ตามคำขอเจ้าของ ย้าย canonical domain document จาก `CONTEXT.md` ไป root `GLOSSARY.md` โดยรักษาเนื้อหาทุก byte และแก้ AGENTS/README/รายงานให้ใช้ชื่อใหม่; ไม่มี domain model สำเนาที่สอง

ใช้ updated `ask-matt`/`codebase-design` และอ่าน relevant Rust chapters/patterns เพื่อปรับแผน; ให้ subagents ตรวจการใช้ Matt workflow และ async/native jobs. `wayfinder`, `prototype`, `research`, `domain-modeling`, `to-spec`/`to-tickets`, `tdd` และ `code-review` มีบทบาทตาม phase แต่ยังไม่ invoke workflow ที่สร้าง issues/push/prototype/implementation ในงาน planning นี้. ดู [ผลประเมินและลำดับใช้งาน](SKILLS_AND_ARCHITECTURE.md). Skill catalog อาจต้องเริ่ม turn/chat ใหม่เพื่อโหลดรายการใหม่; เนื้อหาที่ติดตั้งถูกอ่านโดยตรงแล้วในรอบนี้

ขอบเขต verification ของ **รอบวางแผนเดิม** คือ static source/AST/reference research/doc validation. รอบ P0 ใช้ `.venv` และโมเดลเดิมที่พบใน host, รัน Rust spike กับ Python oracle และทดสอบ Ollama/gemma4 ตาม authorization ล่าสุดแล้ว; ผลละเอียดอยู่ใน §1.2/[P0](P0_NATIVE_VISION.md). ยังไม่ได้ทดสอบ Rust GUI/installer หรือรับรอง full application parity.

> **หมายเหตุปรับแผน 18 ต.ค. 2026:** ข้อความ “prepared-tensor proof → P0” เดิมเป็น historical next step ของรอบวางแผนก่อนหน้า ไม่ใช่คำสั่งเริ่มงานปัจจุบัน. งานล่าสุดให้ทำตาม §0 Workstreams W0–W9, reconcile `PROGRESS.md`/source/HEAD จริงก่อน แล้วเดินหน้าจาก incremental memory ที่กำลังทำต่อ. G7/G8, physical IME, v3 และ owner acceptance ยังเป็น release blockers จนมีหลักฐานใหม่.
