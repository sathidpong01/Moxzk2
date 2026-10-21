# P0: native CPU vision proof

**Historical prepared-tensor checkpoint, 12 October 2026.** The identities and
checks below describe that executable. Current native raster/HD evidence is in
[P0_NATIVE_IMAGES.md](P0_NATIVE_IMAGES.md); OneOCR, MangaOCR, storage and translation
progress is linked from [PROGRESS.md](PROGRESS.md). This checkpoint's source/binary
hashes must not be represented as matching later builds.

ตรวจ 12 ตุลาคม 2026 บน merged source `a566f0683d5bba16b75e64f925c1aa3fddc03277`.
ใช้ [USAGE_SCOPE.md](USAGE_SCOPE.md) เป็น scope: no-Python application ในอนาคต,
raster/edited-image ZIP, ไม่มี Webtoon/PDF/PSD runtime. **ผลรอบนี้ผ่านเฉพาะ
prepared-tensor inference บน CPU; G4 และ G7 ยังไม่ผ่านครบ.**

## สิ่งที่ลงมือและรันแล้ว

[Rust executable](../../rust/spikes/vision/src/main.rs) โหลด DLL ที่ระบุอย่างชัดเจน
แล้วรัน detector/LaMa/AOT artifacts เดิมด้วย ONNX Runtime C API ผ่าน `ort`.
ไม่มี Python worker หรือการเรียก provider ใน native binary. Manifest ตรวจ
dtype/shape/byte count/finite values/path containment และปฏิเสธ output directory
ที่มีอยู่แล้ว. ไม่มีการเขียนไฟล์ project หรือภาพต้นฉบับ.

[Development oracle](tools/verify_native_vision.py) ใช้ preprocessing และ forward
methods จริงจาก current Python: `RTDetrV2ONNXDetection._detect_single_image`,
`LaMa.forward`, `AOT.forward`. จับ inputs/raw outputs, ส่ง inputs ไป native process,
เทียบ raw outputs แล้ว replay native outputs ผ่าน Python postprocessing เดิม.
ตัวรัน Rust ใช้ CPU, intra-op 4/inter-op 1, sequential, optimization all.
LaMa oracle จำกัด threads ด้วย options เดียวกับ AOT; ไม่ใช่ benchmark เทียบกับ
default thread policy ของ LaMa release.

Corpus: asymmetric synthetic RGB 256×128 พร้อม mask สองตำแหน่ง และภาพจริง
JPEG/WebP 777×1087 อย่างละหนึ่ง. Detector ใช้ภาพเต็ม; cleaners ใช้ crop 256×128
กับ synthetic mask เดียวกัน. Full-page HD Resize 960, real text masks, slicing,
geometry/reading order และ multilingual OCR ไม่อยู่ในการทดสอบนี้.

## ผลเทียบ

ผลเต็มที่ [native-vision-cpu.json](fixtures/native-vision-cpu.json) เก็บ numeric
results, decoded-image/mask/artifact hashes, source/tool hashes และ runtime build
information โดยไม่มี pixels, OCR/source text หรือ embedded owner paths.

| Engine | Cases | Raw tensor error | ผลหลัง Python postprocessing | Native single-run inference |
|---|---:|---|---|---|
| RT-DETR INT8 | 3/3 pass | float max error 0, int64 exact | threshold/integer boxes exact | 267–271 ms |
| LaMa | 3/3 pass | float max error 0 | uint8 pixel differences 0 | 330–395 ms |
| AOT | 3/3 pass | float max error 0 | uint8 pixel differences 0 | 226–252 ms |

นโยบายเปรียบเทียบเบื้องต้นคือ float `atol=rtol=1e-5`, int64 และ detector boxes
exact, cleaner uint8 absolute difference ≤1. ผลจริงรอบนี้ error 0 ทุกกรณี.
Tolerance นี้ใช้ตรวจ runtime boundary ไม่ใช่การอนุมัติคุณภาพ clean หรือ renderer.
**ไม่อ้างว่า Rust เร็วขึ้น**: มีเพียงหนึ่ง inference ต่อ case/session, ไม่วัด warm
iterations/startup/peak memory/VRAM/export และ Python reference บางกรณีเร็วกว่า.

Host: Windows 11 Pro 10.0.26200, Ryzen 5 3500 (6 logical processors). Build:
Rust 1.99.0 `x86_64-pc-windows-gnu`, release, `ort=2.0.0-rc.10`, locked dependencies.
Native binary 2,261,461 bytes ไม่รวม runtime/model artifacts; ขนาดนี้ไม่ใช่ขนาด
installer หรือประมาณการ RAM ของแอปปลายทาง.

| Artifact | Identity |
|---|---|
| Native executable SHA256 | `e3a24ef604deb4b51be638132471c33e827da4aac85cea7256b3de0d054c612f` |
| ONNX DLL SHA256 | `a473c05fb61d5ad61f91b3df8139494af5011e0951213905f9bf3e99ecb53ff4` |
| Runtime | ONNX Runtime 1.30.0, build commit `f2c39fe2f`, Release |
| Models | เดิมทุกไฟล์; hash/byte size ใน fixture ตรง source model registry |

`ort` rc.10 ใช้ API generation 22; runtime 1.30 นี้รัน cases ได้จริง แต่ไม่ได้
ยืนยันทุก operator/API/device หรือ runtime รุ่นอื่น. ใช้
[explicit dynamic initialization](https://docs.rs/ort/2.0.0-rc.10/ort/environment/fn.init_from.html)
และ [tensor API](https://docs.rs/ort/2.0.0-rc.10/ort/value/type.Tensor.html) ตาม API
ที่ตรวจใน source ของ dependency รุ่นที่ล็อกไว้.

## ข้อผิดพลาดที่พบและแก้

รอบแรกสร้าง tensor ก่อน `ort::init_from` ทำให้ lazy global API โหลด default
ONNX DLL 1.17.1 แล้วทั้ง 9 cases ล้มเหลว. แก้ให้ตั้ง DLL ก่อน ORT call แรก;
ผลรอบสุดท้ายตรวจ actual `ort::info()` ตรงกับ `onnxruntime.get_build_info()`
ของ oracle ทั้ง 9 cases. Test ของ oracle ปฏิเสธ wrong runtime แม้ numeric outputs
เหมือนกัน เพื่อให้การเลือก DLL ผิดไม่ถูกนับเป็นผลผ่าน.

ตรวจแยกโดย copy native executable/DLL ไป ignored `build/rust-p0-standalone/`
แล้วเรียกจาก PowerShell ด้วย PATH ที่มีเฉพาะ Windows directories. LaMa synthetic
replay สำเร็จ, output bytes ตรง Python reference, actual runtime build info ตรง.
Static PE imports ของ executable มีเฉพาะ Windows DLLs; ORT โหลดแบบ dynamic.
นี่เป็นหลักฐานว่า process ทดลองไม่ต้องเรียก Python แต่ host ยังมี Python ติดตั้ง
และยังไม่ใช่ clean-machine/transitive-dependency/installer audit ของ G7.

Build tools อยู่ ignored `build/rust-tools/` โดยไม่เปลี่ยน PATH ถาวร: official
Rust GNU toolchain ใช้ bundled GCC linker และ `dlltool` จาก
[llvm-mingw release 20261006](https://github.com/mstorsjo/llvm-mingw/releases/tag/20261006).
ตรวจ SHA256 ZIP `24847b37a951c8583c3f7ec061de2eb87f6394215c8ef3fdc4565ed0835396e1`
กับ release metadata. Windows MSVC build/SDK ยังไม่ทดสอบ; ไม่ ship compiler tools.

## Ollama/gemma4 ตามสิทธิ์ทดสอบล่าสุด

ทดสอบ **Python reference เท่านั้น** ผ่าน `OllamaTranslation.translate` กับ
`gemma4:31b-cloud` ที่มีบน Ollama ของ host. Routing คือ localhost Ollama →
Ollama Cloud; ไม่มีการทดสอบ provider หรือโมเดลอื่น. ใช้ synthetic English
2 TextBlocks และ empty block, ปิด image input, ไม่ส่งภาพ/ข้อความจาก owner project.

ผล [ollama-gemma4-reference.json](fixtures/ollama-gemma4-reference.json):
Thai output 2 กรอบและ empty slot คงเดิม; source, list identity, block object/IDs
คงเดิม. HTTP requests 2 ครั้ง: `/api/show` หนึ่งครั้งและ `/api/chat` หนึ่งครั้ง,
ไม่ retry. Translation ~2.735 s; initialization + translation ~5.153 s.
นี่ไม่ใช่ P4 Rust provider/job/context/cache/manual-edit integration proof.

## Checks และงานถัดไป

- Cargo release build/locked dependencies, `fmt --check`, Clippy all targets/features
  พร้อม `-D warnings`: pass. Rust protocol/error tests **4 passed**.
- Python oracle protocol/comparison/runtime-selection และ existing Ollama unit
  tests: **27 passed** (oracle 14 + Ollama 13); unit tests ไม่เรียก API.
- Read-only Passing love integrity/checksum ผ่าน; native storage roundtrip ยังไม่ทำ.
  Inventory หลัง merge 377 files/4,058 definitions/zero parse errors ดู [BASELINE](BASELINE.md).
- วิธี build/replay และ protocol อยู่ใน [spike README](../../rust/spikes/vision/README.md).
  Captured tensors/raw images/binaries/models/toolchain อยู่เฉพาะ ignored build/cache;
  ไฟล์ owner `.mxpr` ไม่ถูกเพิ่มเข้า Git ในรอบนี้.

| Gate | สถานะหลัง P0 รอบนี้ | สิ่งที่ต้องทำต่อ |
|---|---|---|
| G4 models | partial | native resize/normalize/masks/postprocessing/geometry, actual HD clean, retained OCR, corpus/quality, required GPU profiles |
| G3 OneOCR | open | native ABI/image layout, line parity, bounded helper lifecycle/crash/cancel, artifact distribution rights |
| G1 text | open | Thai marks/IME/fonts/vertical CJK/rotation and shared canvas/export |
| G5 `.mxpr` | open | native read/save-copy/reopen preserves blobs/styles/IDs/manual provenance/unknown fields |
| G7 runtime/package | open | supported Windows build, transitive DLLs/licenses, clean machine without Python, installer |
| G8 jobs | open | bounded queues/models/pixels, cancel/late-result rejection, checkpoints/recovery/save acknowledgement |

ขั้นถัดไปตาม PLAN คือ native image adapters ของ detector/LaMa และ OneOCR proof
ก่อนลงทุน UI เต็ม. Full workflow, image export/ZIP และการถอน Python/Webtoon
จาก release ยังต้องทำตาม phases ถัดไป.
