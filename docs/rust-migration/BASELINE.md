# P0 baseline หลัง merge source ล่าสุด

ตรวจ 12 ตุลาคม 2026 • Python app **2.8.14** • source commit **`a566f0683d5bba16b75e64f925c1aa3fddc03277`**. ใช้ [USAGE_SCOPE.md](USAGE_SCOPE.md) เป็นขอบเขต release ล่าสุด: raster → detect/OCR/clean/translate → edit → `.mxpr` → selected edited images/ZIP; ไม่มี Webtoon runtime และไม่มี PDF/PSD/comic-format requirement.

เอกสารนี้แยก **source defaults**, **saved settings ของเครื่องนี้**, **artifact ที่มีจริง**, และ **ผล runtime ที่ยังขาด**. Saved settings เป็นหลักฐานการตั้งค่าปัจจุบัน ไม่ได้ยืนยันว่าเจ้าของเลิกใช้ engine อื่นหรือใช้ engine เดียวตลอดสองสัปดาห์. ยังไม่ตัด Default OCR/AOT/local/online provider ออกจาก retained matrix.

## Source inventory ปัจจุบัน

รัน `.venv/Scripts/python.exe docs/rust-migration/tools/build_inventory.py` หลัง merge โดยไม่ import/launch แอป: **377/377 tracked Python files**, **4,058 named definitions**, **3,567 production**, **469 test/helper**, **22 audit**, parse errors **0**. เทียบ inventory ก่อน merge: เพิ่ม 4 files และ 66 definitions; production เพิ่ม 16, tests/helpers เพิ่ม 50. Production รวม vendor code ไม่ใช่จำนวนฟีเจอร์ที่ต้องเขียน Rust.

Webtoon-specific files ยังมี **251 definitions**, mixed Webtoon/spanning symbols **20**. ตรวจทุก tracked source รวม tests/vendor เพื่อ accountability; การปรากฏใน inventory ไม่เพิ่ม release scope. `planned_disposition` จาก generator ยังเป็น routing เบื้องต้นของรายงานสำรวจเดิม โดยเฉพาะ import/export ที่มี PDF/PSD/archives. ต้องอ่าน scope ล่าสุดร่วมด้วย ไม่ตีความทุก row ว่าต้องพอร์ต. Source hashes/line locations ใน [JSON](function-inventory.json), [CSV](function-inventory.csv) และ [ดัชนี](FUNCTION_INDEX.md) เปลี่ยนให้ตรง merged source แล้ว; ไม่มี runtime parity claim หรือ completed Rust symbol ใน ledger.

## Catalog, defaults และ saved selections

อ่านเฉพาะ allowlisted tool/backend settings ผ่าน `QSettings("Moxzk", "Moxzk")`; ไม่อ่าน credentials, keyring, endpoint URLs, prompts, story memory หรือชื่อโมเดลส่วนตัว. ไม่เปลี่ยน settings.

| Capability | Source-confirmed default / exposed choices | Saved selection บนเครื่องนี้ |
|---|---|---|
| Detector | RT-DETR-v2; default backend ONNX | RT-DETR-v2 |
| OCR | Default; Windows OneOCR (Experimental) บน Windows | Windows OneOCR |
| Inpainter | LaMa / AOT; default AOT; default backend ONNX | LaMa |
| Translation | Ollama / Custom / Gemini IDs ใน bundled catalog; default Ollama | Ollama; mode local |
| Device | checkbox selection กับ detected runtime capability เป็นคนละเรื่อง | `tools/use_gpu=false` |
| HD clean policy | Resize / Original / Crop; default Resize 960 | Resize, limit 960 |

Source: [catalog](../../app/catalog.py), [settings choices](../../app/ui/settings/settings_ui.py), [load settings](../../app/ui/settings/settings_page.py), [detector factory](../../modules/detection/factory.py), [backend](../../modules/detection/backend.py), [inpainter policy](../../modules/utils/pipeline_config.py).

Default OCR ยัง route ตามภาษา/script: Japanese → Manga OCR Mobile; Korean/Latin/Cyrillic/English → PPOCR language recognizers; Chinese → PP-OCRv6 small. Auto ใช้ script/dominant-page fallback ของแต่ละ block. Japanese oversized `text_free` ยัง override ไป PPOCR `ja` (PP-OCRv6 small). ไม่แทน routing นี้ด้วย OneOCR โดยอัตโนมัติ. Source: [OCR factory](../../modules/ocr/factory.py), [processor](../../modules/ocr/processor.py), [recognizer mapping](../../modules/ocr/ppocr/engine.py).

Current regular detector uses RT-DETR INT8 แล้วสร้าง heuristic text lines ใน [DetectionEngine.create_text_blocks](../../modules/detection/base.py). `PPOCRLineDetector` มี source แต่ไม่ใช่หลักฐานว่า detector flow ปัจจุบันต้องเรียก PP-OCR detector ทุกครั้ง. OSD script model ยังเป็น artifact ของ script identification. ต้องรักษา block association, reading order, heuristic line geometry, color inference และ slice/reassembly เมื่อเทียบ full detection; raw ONNX output parity อย่างเดียวไม่ผ่าน G4.

## Runtime ที่ตรวจได้จาก development environment

`.venv` ใช้งานได้บน Windows ปัจจุบัน ต่างจาก checkout ที่บันทึกในแผนสำรวจเดิม. ตารางนี้เป็นผลตรวจ import/version; การทดลอง inference/API ที่ทำเพิ่มเติมอยู่ในส่วน P0 experiments ด้านล่าง. ยังไม่ launch GUI.

| Dependency | Observed |
|---|---|
| ONNX Runtime | `onnxruntime-gpu 1.30.0`; import `onnxruntime` ได้ |
| Advertised ORT providers | TensorRT, CUDA, CPU; ไม่ใช่หลักฐานว่า CUDA/TensorRT DLL หรือ session ใช้งานได้ |
| Qt bindings | `PySide6_Essentials 6.11.2`; import PySide6 และ QtCore ได้ แม้ไม่มี umbrella distribution ชื่อ PySide6 |
| NumPy / Pillow / MessagePack | 2.5.3 / 12.3.0 / 1.2.2 |
| ONNX Python package | ไม่ติดตั้ง; ORT import ไม่ต้องใช้ package นี้ |
| OneOCR | active metadata version `11.2607.23.0`, architecture X64; required file trio มีอยู่ |

OneOCR ปัจจุบันใช้ Python child worker + `oneocr` binding ใน [engine](../../modules/ocr/oneocr_engine.py) และ [worker](../../modules/ocr/oneocr_worker.py). มี DLL/model อยู่แล้วช่วยเริ่ม native spike ได้ แต่ final no-Python gate ต้องแทน worker/binding ด้วย native code และตรวจ crop padding/reading order/error behavior. รอบนี้ไม่ได้ load OneOCR DLL, ทดสอบ ABI, ตรวจ Authenticode ใหม่ หรือสรุปสิทธิ์แจก artifacts ของ Microsoft.

## Local model artifacts

Root: `%LOCALAPPDATA%/Moxzk/models` ตาม [paths](../../modules/utils/paths.py). อ่านและ hash files เดิม ไม่ดาวน์โหลดหรือเขียน model cache. **17 registry files ใน 9 ModelIDs ที่มีจริงตรง SHA256 ใน source registry ทุกไฟล์**. Model name/URL/hash มาจาก [download registry](../../modules/utils/download.py); cache presence ไม่ใช่การยืนยัน license หรือ accuracy. ตารางนี้ระบุ candidates สำหรับ CPU spikes; ไม่ใช่ final package manifest.

| ModelID / role | Relative files | Local availability |
|---|---|---|
| `RTDETR_INT8_ONNX` / current detector | `detection/detector-v4-s_int8.onnx` | present, checksum match |
| `OSD_SCRIPT_DETECTOR_ONNX` / Auto scripts | `detection/script_id/osd_lstm.onnx`, `osd_labels.json` | present, checksum match |
| `LAMA_ONNX` / saved cleaning choice | `inpainting/lama-manga-dynamic.onnx` | present, checksum match |
| `AOT_ONNX` / alternative exposed cleaning choice | `inpainting/aot.onnx` | present, checksum match |
| `MANGA_OCR_MOBILE_ONNX` / Japanese Default | `ocr/manga-ocr-mobile-onnx/{encoder,decoder_init,decoder_step}.onnx`, `vocab.txt` | present, checksum match |
| `PPOCR_V6_REC_SMALL` / Chinese + Japanese override | `ocr/ppocr-v6-onnx/PP-OCRv6_small_rec.onnx`, `.txt` | present, checksum match |
| `PPOCR_V5_REC_KOREAN_MOBILE` | `ocr/ppocr-v5-onnx/korean_PP-OCRv5_rec_mobile_infer.onnx`, `ppocrv5_korean_dict.txt` | present, checksum match |
| `PPOCR_V5_REC_LATIN_MOBILE` | `ocr/ppocr-v5-onnx/latin_PP-OCRv5_rec_mobile_infer.onnx`, `ppocrv5_latin_dict.txt` | present, checksum match |
| `PPOCR_V5_REC_ESLAV_MOBILE` | `ocr/ppocr-v5-onnx/eslav_PP-OCRv5_rec_mobile_infer.onnx`, `ppocrv5_eslav_dict.txt` | present, checksum match |
| OneOCR active native trio | `ocr/oneocr/11.2607.23.0/{oneocr.dll,oneocr.onemodel,onnxruntime.dll}` | present, local hashes recorded below |

OneOCR older version `11.2605.38.0` is also cached; current adapter resolves `active.json` to `11.2607.23.0`. No cached English PPOCR recognizer/dictionary or PP-OCRv5 mobile/server detector files were found. PPOCR creates its detector lazily, so missing detector files do not prove every recognizer path fails; `use_text_lines` and actual crop path determine whether it is needed. No Pororo/MI-GAN/Torch artifacts found in this cache. These absences do not authorize removal or silent engine replacement.

### Artifact identities for reproductions

Bytes and SHA256 below were computed from local files. Microsoft files have no checksum entry in the model registry; their hashes pin this baseline only.

| Relative file | Bytes | SHA256 |
|---|---:|---|
| `detection/detector-v4-s_int8.onnx` | 11120765 | `5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79` |
| `detection/script_id/osd_lstm.onnx` | 3722314 | `b18e0c1479d9eb67394993098f7e1079c9a93ef6f7b0416ee333fccb865c6e72` |
| `detection/script_id/osd_labels.json` | 1163 | `a1888156b005065039c356e13a7bbef1ec454b45bf6aaf18c11f4a59b1ee35c5` |
| `inpainting/lama-manga-dynamic.onnx` | 206291843 | `de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9` |
| `inpainting/aot.onnx` | 23068213 | `ffd39ed8e2a275869d3b49180d030f0d8b8b9c2c20ed0e099ecd207201f0eada` |
| `ocr/manga-ocr-mobile-onnx/encoder.onnx` | 17070003 | `d1fb455a07c1508cc56a4f4e15e2ed74aca9a4d78fd220ecc0ff39625d67e1b3` |
| `ocr/manga-ocr-mobile-onnx/decoder_init.onnx` | 24875052 | `612f97e22848620fb36fcac611467689cb4213d91f2d84f6a19042ad57d475f1` |
| `ocr/manga-ocr-mobile-onnx/decoder_step.onnx` | 22776797 | `a244b814a3a669190f9eae737960997633597cfa055fa186347e872bee834bc9` |
| `ocr/manga-ocr-mobile-onnx/vocab.txt` | 37193 | `879d9a69df070dbdf143f64bb3daf73d367741980f18a2f6d08a12e68a598a11` |
| `ocr/ppocr-v6-onnx/PP-OCRv6_small_rec.onnx` | 21159378 | `5435fd747c9e0efe15a96d0b378d5bd157e9492ed8fd80edf08f30d02fa24634` |
| `ocr/ppocr-v6-onnx/PP-OCRv6_small_rec.txt` | 74947 | `b5f2bfe2bdd9448429e3e82b51c789775d9b42f2403d082b00662eb77e401c5d` |
| `ocr/ppocr-v5-onnx/korean_PP-OCRv5_rec_mobile_infer.onnx` | 13488748 | `cd6e2ea50f6943ca7271eb8c56a877a5a90720b7047fe9c41a2e541a25773c9b` |
| `ocr/ppocr-v5-onnx/ppocrv5_korean_dict.txt` | 47451 | `a88071c68c01707489baa79ebe0405b7beb5cca229f4fc94cc3ef992328802d7` |
| `ocr/ppocr-v5-onnx/latin_PP-OCRv5_rec_mobile_infer.onnx` | 7904513 | `b20bd37c168a570f583afbc8cd7925603890efbcdc000a59e22c269d160b5f5a` |
| `ocr/ppocr-v5-onnx/ppocrv5_latin_dict.txt` | 1634 | `3c0a8a79b612653c25f765271714f71281e4e955962c153e272b7b8c1d2b13ff` |
| `ocr/ppocr-v5-onnx/eslav_PP-OCRv5_rec_mobile_infer.onnx` | 7911802 | `08705d6721849b1347d26187f15a5e362c431963a2a62bfff4feac578c489aab` |
| `ocr/ppocr-v5-onnx/ppocrv5_eslav_dict.txt` | 1663 | `3e95f1581557162870cacdba5af91a4c6be2890710d395b0c3c7578e7ee5e6eb` |
| `ocr/oneocr/11.2607.23.0/oneocr.dll` | 40680288 | `4664609b6f4a7fa1c7c570009c0572ec6fce1ea926fba6abd48d950bd19d103c` |
| `ocr/oneocr/11.2607.23.0/oneocr.onemodel` | 58446000 | `f6cef38b839012cd824abf8b854ee9fa4f87d4c5265440661d66b23f4fab5155` |
| `ocr/oneocr/11.2607.23.0/onnxruntime.dll` | 15204152 | `ff08c3c2310adb16840abd9edf90b8176c8b2a6df79711a33bb91a18f19c3cfe` |

## Corpus accessible now

Read headers/counts without copying or committing owner images/project binaries. Local `image tester` contains **63 JPEG + 1 WebP**, all **777×1087**; no image in that set has height/width >3.5. `audit/ui_flow/input` contains **3 PNG**, 500×900 to 700×900. These are accessible inputs, not manually labeled multilingual ground truth or Thai text-layout/font coverage.

`image tester/Passing love.mxpr` was absent at the initial directory check but became available during P0 work. Re-ran the read-only audit: **21,712,896 bytes**, SHA256 **`88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5`**, matching the prior [structural audit](fixtures/passing-love-structure.json). Counts match: 88 pages, 801 TextBlocks, 757 positioned text items, 724 patch references, 26 brush strokes, format 2/non-Webtoon. SQLite `quick_check=ok`, invalid blob hash/size count **0**, missing checked references **0**, input SHA256 unchanged after read. The binary now supports later patch/stroke compatibility experiments; still cannot mark G5 passed without native read/save-copy/reopen and visual checks. The owner binary remains untracked and was not copied by this baseline task.

Two alternative `.mxpr` files are accessible under `audit/midnight_results`. Ran existing [read-only audit tool](tools/audit_mxpr.py) in memory against each without saving a new fixture or printing private text/embedded paths:

| Sample | Bytes / SHA256 | Structural result |
|---|---|---|
| `all_drafts_review/reviewed.mxpr` | 11296768 / `feb22c3df033d8665a96f30a1305f3af39fa2feb747b8dddd9fdda11e3aaf046` | 64 pages, 585 blocks, 543 source texts, 538 translations, 538 positioned text items |
| `previous_draft_review/reviewed.mxpr` | 10964992 / `185811e9e8a5d51660a137b41ea66b797ffd41b924ed2821ca3db822f94f6b68` | 64 pages, 585 blocks, 543 source texts, 539 translations, 8 positioned text items |

Both format 2/non-Webtoon, 64 image blobs (63 JPEG + 1 WebP), zero patches/brush strokes, 585 blocks with AI-draft provenance. SQLite `quick_check=ok`, invalid blob hash/size count **0**, missing checked references **0**, duplicate within-page text identities **0**, SHA256 unchanged after read. These samples cover draft provenance and unequal block/text-item counts, but do **not** replace Passing love for patch/stroke compatibility. Integrity checks do not prove Rust read/save or Qt/native rendering parity. No historical/legacy Webtoon fixture found in the focused sample directories.

## P0 experiments ที่ทำเพิ่มเติม

### Native prepared-tensor CPU inference

ใช้ [development oracle](tools/verify_native_vision.py) กับ Rust spike และ ORT DLL เดียวกับ Python environment. **9/9 cases ผ่าน**: detector/LaMa/AOT แต่ละตัวทดสอบ synthetic asymmetric RGB+mask 256×128, JPEG page และ WebP page. Detector รับเต็มหน้า 777×1087 ก่อน resize ของ Python; cleaner รับ top-left crop 256×128 พร้อม synthetic mask เพื่อจำกัดงาน CPU. ไม่ใช้ตำแหน่ง/ข้อความจาก save จริงในการทดลองนี้.

Raw output names/dtypes/shapes ตรงกัน, int64 outputs exact, float32 maximum absolute error **0** ทุก case. Replay native tensors ผ่าน postprocessing เดิมของ Python: detector threshold/integer boxes ตรงกัน; cleaner uint8 pixels ต่าง **0** ทุก case. Corpus ยังไม่เป็น OCR ground truth; detector พบ bubble/text counts **1/2** ใน JPEG page และ **0/0** ใน synthetic/WebP cases จึงไม่ใช้ผลนี้อ้าง detection quality.

| Engine | Python inference ms: synthetic / JPEG / WebP | Native inference ms: synthetic / JPEG / WebP |
|---|---|---|
| RT-DETR INT8 | 213.864 / 213.794 / 211.078 | 267.448 / 270.936 / 267.031 |
| LaMa | 404.509 / 307.589 / 311.293 | 394.643 / 357.217 / 329.744 |
| AOT | 126.693 / 122.230 / 123.892 | 251.218 / 226.496 / 227.165 |

ตัวเลขเป็น **one-shot diagnostic timing**, ไม่ใช่ benchmark cold/warm ≥5 runs หรือคำรับรองว่า Rust เร็วกว่า. Native child เริ่ม process/session ใหม่ ขณะที่ Python process เตรียม oracle อยู่แล้ว; ไม่รวม preprocessing/model loading/process startup ในค่า inference ที่รายงาน.

Final executable SHA256 **`e3a24ef604deb4b51be638132471c33e827da4aac85cea7256b3de0d054c612f`**, ORT DLL SHA256 **`a473c05fb61d5ad61f91b3df8139494af5011e0951213905f9bf3e99ecb53ff4`**. Native actual `GetBuildInfoString` ตรง Python `ort.get_build_info()` **ทุก case**:

```text
ORT Build Info: git-branch=HEAD, git-commit-id=f2c39fe2f, int4-kv-cache=1, fp8-kv-cache=1, fp4-qmoe=1, build type=Release
```

Initial run failed all cases because creating Rust tensors initialized the global ORT API before the explicit DLL path was configured, loading a default ORT 1.17.1. Fixed native initialization order, then reran with actual-runtime build-info comparison. [Oracle protocol tests](../../tests/test_native_vision_oracle.py) **14 passed**, including rejection of wrong-runtime evidence even when numeric outputs match. Raw tensors, reference outputs and result summaries stay under ignored `build/rust-p0-vision*`; final run is `build/rust-p0-vision-v3/summary.json`.

**สิ่งที่พิสูจน์:** native CPU ORT calls on existing artifacts and exact prepared tensors + current Python forward postprocessing. **ยังไม่พิสูจน์:** Rust image resize/preprocessing, full detector slicing/block association/heuristic geometry, OCR/native OneOCR, full HD clean/mask composition, GPU, editor, `.mxpr` roundtrip or final no-Python app. Float tolerance 1e-5 and cleaner pixel tolerance 1 remain provisional despite this sample returning exact results.

### Authorized Ollama reference call

หลังเจ้าของอนุญาตให้ทดสอบ API จริงผ่าน Ollama/gemma4 ทำ **หนึ่ง translation call** ด้วย `OllamaTranslation.translate`: synthetic English two blocks + one empty block, text-only, no owner content/settings mutation. ใช้ `gemma4:31b-cloud` ผ่าน localhost Ollama ซึ่ง forward ไป cloud model; ไม่ได้พิสูจน์ offline local inference. Model digest จาก prior `/api/tags`: **`ef09f235533c96cd75e8deed88c628335cb69e2b3ce96275d0d7a67fe9887aba`**.

**ผ่าน** same list/Python objects/stable object_ids/source unchanged, Thai nonempty สำหรับสอง blocks และ empty slot ยังคงว่าง. Synthetic translations: “สวัสดี! ดีใจที่ได้เจอนะ”, “รอตรงนี้ก่อนนะ เดี๋ยวฉันกลับมา”, `""`. Response digest **`25abe7f67e5bac903603ff17dc0c57d251c495425eb3767f8da8acb1d2b37b70`**. HTTP requests **2**: `/api/show` metadata ประมาณ 2277 ms + `/api/chat` ประมาณ 2728 ms; ไม่มี retry. Translate method 2735 ms, initialization+translate 5153 ms. Script/assert self-check + sanitized summary อยู่ใต้ ignored `build/rust-migration/ollama-reference-20261012/`. นี่เป็น Python provider characterization เท่านั้น ไม่ใช่ P4 Rust proof, translation quality benchmark หรือการทดสอบ provider/model อื่น.

## Outstanding P0 evidence

- G3/G4: saved OneOCR/LaMa/RT-DETR settings nominate the first native paths; source-exposed Default/AOT paths remain candidates. Prepared-tensor detector/LaMa/AOT CPU replay passed as recorded above. Still need native image adapters and full geometry/mask/crop/postprocessing parity, multilingual OCR/native OneOCR, clean quality and errors, then required GPU profiles. Existing model hashes alone only establish artifact identity.
- G1: actual Thai/IME/vertical CJK editor and shared canvas/export experiment with installed fonts; no toolkit lock from static reading.
- G5: native SQLite/MessagePack neutral read/save-copy/reopen, originals/patches/strokes/styles/IDs/unknown fields using the accessible Passing love binary plus provenance fixtures. No writes to owner files during characterization.
- G7/G8: native dependency/installer audit, absent DLL/model handling, cancel/retry/stale-result rules and clean Windows without Python. Python OneOCR worker cannot count as final no-Python support.
- Benchmarks: no cold/warm repeated timing, process/VRAM memory, startup/pan/zoom/export latency or package measurements in this baseline. Source `.venv` imports and accessible samples do not imply the packaged release has been benchmarked.

Graph query used existing vocabulary `catalog detection factory model ocr oneocr inpainting download settings rtdetr`; traversal found 721 nodes but budget displayed 39. Graph output is a navigation aid with incomplete traversal; focused current-source reads provide the catalog/routing evidence above. No graph rebuild, model downloads, model replacement, private corpus copies, production source edits, commits or pushes were made by this baseline task. API calls were limited to the explicitly authorized synthetic Ollama/gemma4 characterization above.
