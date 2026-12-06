# Baseline การประมวลผลสำหรับ Moxzk Rust

ต้นทาง `f859188d8c8d3936975ea9ae566a15ce571e5607` บน Windows ตรวจวันที่ 6 ธันวาคม 2026 เอกสารนี้ใช้เก็บค่าที่กระทบความเร็วและผลลัพธ์ก่อนเปลี่ยนตัวเรียกโมเดล อ่านคู่กับ [แผน Rust](RUST_REBUILD_PLAN.md) หากค่าที่เกี่ยวข้องเปลี่ยนใน Avalonia ให้บันทึก source SHA ใหม่พร้อมผลเทียบก่อนอัปเดต baseline

## ข้อมูลที่ตรวจได้กับข้อมูลที่ต้องจับจากรอบจริง

| แหล่ง | สิ่งที่ยืนยันได้ |
| --- | --- |
| ซอร์สปัจจุบัน | `net10.0`, SDK `10.0.403`, Avalonia `12.1.5`, RapidOcrNet `4.2.0`, Microsoft.ML.OnnxRuntime `1.29.0` และ SkiaSharp `3.119.4` ตาม props/lock ค่าจะอ่านจาก compile/test run ที่ระบุ SHA ไม่ใช้ไฟล์ build เก่ามาบอกว่าทดสอบ source ใหม่แล้ว |
| Build ก่อนหน้า | `artifacts/build/latest/build.json` บันทึก `35ffba4407bf5a7689e9f9836466a2bf5ed9162f` และ `tests: skipped` ส่วน build ของ commit ที่เลือกสร้างใหม่ในพื้นที่ชั่วคราว |
| ค่า local ที่เข้าถึงได้ | พบไฟล์เก่า `translation.json` ที่มี `Service=GoogleApi` และเลือกโมเดลไว้ แต่ไม่พบ `settings.json` ในตำแหน่ง default ของ Avalonia ที่เครื่องนี้ ตาม fallback ในซอร์ส ไฟล์นี้ให้ภาษา `th` และโมเดลที่ตั้งไว้ใช้ค่า thinking `low` ของ model family ที่รองรับ ตรวจได้จากไฟล์และซอร์ส ส่วน profile ที่ใช้งานจริง การตั้งค่ารายโปรเจกต์ และสถานะพร้อมใช้ API ให้จับจาก run อ้างอิงก่อนเปรียบเทียบ รุ่น Rust ไม่ hardcode ชื่อโมเดลจากการตั้งค่าส่วนตัว |
| โมเดลในเครื่อง | ตรวจ SHA-256 ของ detector และ LaMa ที่ติดตั้งตรงกับซอร์สพินด้านล่าง ผลตรวจนี้ครอบคลุมสองไฟล์เท่านั้น รายการ OCR assets ที่ต้องดาวน์โหลดเพิ่มเติมและ CUDA pack ใช้ manifest ต้นทางเป็นสัญญา |

[SDK](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/global.json) · [Framework](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/Directory.Build.props) · [Lock](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/packages.lock.json) · [Settings store และ legacy fallback](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Translation/TranslationSettingsStore.cs#L34)

## 1. ค่าการทำงานเริ่มต้นและการ override

| ค่า | ค่า default จากซอร์ส | เกณฑ์ใน Rust |
| --- | --- | --- |
| Guided workflow | Detect/Read/Translate/Clean/Fit เป็น `Automatic` ทั้งหมด, `ByStage`, scope ทั้งเรื่องใน guided workspace, Read `Local` (Local Auto) | ให้ `ByPage`, Skip/Review, หน้านี้/บางหน้า และ step-alone ทำงานเหมือนเดิม ค่า recipe ในโปรเจกต์มีลำดับก่อนค่าชั่วคราว/ค่าเครื่อง |
| Google Translate | output language `th`, thinking `low`, model ว่างก่อนตั้งค่า, full-page images ปิด | เลือก model และ thinking ตาม settings/ความเข้ากันของ family จริง ใช้ text-only เป็นค่าเริ่มต้น การอนุญาต Google OCR แยกจากการแนบภาพตอนแปล |
| Google Read | reading model ว่างรับค่าจาก translation model, thinking `low`, overview ปิด | capture reading model/thinking แยกใน run รูปเต็มหน้า preview/overview ตามสิทธิ์เดิม |
| Google requests | timeout `300 s` (ช่วง 30–600), image budget `8 MiB` (1–16), `4 crops/request` (1–8) | รักษาลำดับ grouping, byte/JSON/base64 limits และ cancellation การตั้งค่าที่ต่างในเครื่องมีลำดับก่อนค่า default ตามต้นแบบ |
| Recovery | เปิด, ทุก `30 s` (15–300) | snapshot + lease แยกจาก project Save และ workflow cache |
| GPU | ปิดเป็นค่าเริ่มต้น ใช้เฉพาะ Clean/mask เมื่อพร้อม | CPU สำหรับ Detect/OCR และ worker NVIDIA optional ตามเงื่อนไข `5` |

หมายเหตุ ค่าระดับเครื่องอาจเปลี่ยนหลังเปิดแอป แต่ run ที่เริ่มแล้วใช้ recipe/scope/preferences/profile ที่ capture ไว้ ระหว่าง open/reopen ห้ามเริ่ม cloud งานใหม่ขึ้นเอง ใช้สถานะ `Automatic` ของ source ปัจจุบันแทนตัวอย่าง checkpoint เก่าที่เคย default ไป Google สำหรับ Read. [ค่า machine](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Settings/AppPreferences.cs) · [Recipe](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/WorkflowRecipe.cs) · [Recipe precedence และ scope](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.GuidedWorkflow.cs) · [Run capture](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/MainWindow.Automation.cs)

## 2. Detect และ OCR

### Detect

- โมเดล `detector-v4-s_int8.onnx`, publisher revision `16e8a622f91fabc6b5b65c96d32d1183f8843546`, `11,120,765 bytes`, SHA-256 `5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79`
- ใช้ original artwork, จำกัดสัดส่วนไม่เกิน 3.5:1 ตามซอร์ส, resize linear ไป `640 × 640`, รักษาการจัด RGB tensor NCHW, ชื่อ inputs/size mapping, parsing และ clipping ตาม `DetectArea` CPU session: intra-op 4, inter-op 1, sequential, cache ตาม model identity, ตรวจ hash ก่อนรับผล
- label 0 ให้กรอบบอลลูนเพื่อเป็น context/containment, label 1/2 ให้ text candidates, confidence gate `.30`, ตรวจรูปทรง/ค่าจำกัดและตัดซ้ำตามกติกา `Overlaps` เลือกบอลลูนที่ครอบขนาดเล็กสุด ข้ามกรอบเดิมหรือกรอบซ้ำ จำกัด `256` แล้วเรียง `Y, X` ให้ผู้ใช้ตรวจการอ่าน CPU path ทำ detached-text pass ด้วยตัว detector จากชุด OCR สูงสุด `1536` และ min score `.48` ใช้ polygon/overlap guard ตามซอร์ส
- ตารางเปรียบเทียบขั้นต่ำมี raw labels/count/box mapping, consistent bounds/IDs, ordered candidates ก่อน publish, ภาพเปล่า, ซ้ำกรอบเดิม, เบี่ยง/เสียงเอฟเฟกต์นอกบอลลูน, user toggled inclusion/order, stop และเปลี่ยน geometry ระหว่างคิว

[Detect source และ constants](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Detection/LocalDetection.cs) · [Detection contract](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/DETECTION.md) · [Detached effect verification](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/detached-text-clean.md)

### Local OCR

- Base publish จาก RapidOcrNet `4.2.0` คัดลอก PP-OCRv5 detect, orientation, Latin recognition และ Latin dictionary ไป `models/v5` ตารางด้านล่างใช้ SHA-256 ที่อ่านจาก NuGet package ที่ติดตั้ง Package metadata ระบุ upstream commit `708cae2fcb88720e1d891a81b5ee3e8b2bcc139e`
- Catalog [ModelCatalog.json](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/ModelCatalog.json) เป็นแหล่งจริงของชื่อ asset, URL ที่ pin, size และ SHA-256 สำหรับ classifier/labels, multilingual recognition/dictionary และ Japan assets อย่ายึดจำนวนและขนาดรวมจากบันทึกเก่าที่เขียนก่อนเพิ่มชุดญี่ปุ่นหรือภาษาอื่น
- [LocalOcr](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/LocalOcr.cs) crop จาก original artwork ด้วย floor/ceil/clamp, composite บนพื้นขาว, preview ไม่เกิน `320 × 180` และ inference ใช้ crop ของตัวเอง อังกฤษใช้ Latin, ระบบ Auto ประเมิน script ต่อกรอบและ route ไปชุดที่เหมาะ เก็บการหมุน การลอง Latin fragments, conservative short-line fallback, invert outside effect, polygon isolate และ vertical/heading/OneOCR fallback ตามซอร์ส ทั้ง `allowEmpty` ใน workflow และคำสั่งรายกรอบที่ต้องรายงานอ่านไม่ได้
- Latin/PP-OCR cache ตาม recognizer bucket ใช้ `RapidOcrOptions.Default with { DoAngle = false }` ที่ Moxzk ตั้งสำหรับเส้นทางนี้ แล้วพึ่ง script/rotation logic ของ Moxzk ค่า default ที่สำคัญจาก package คือ padding 50, ImgResize 1024, BoxScoreThresh .50, BoxThresh .30, UnClipRatio 1.60, TextScore .50, ClsThresh .90 และ preserve aspect สำหรับ classifier ค่า `GetDefaultSessionOptions(4)` ของ RapidOcrNet ใช้ intra-op 4/inter-op 4 และ `ORT_ENABLE_EXTENDED` แยกจากค่าของ comic detector ที่ใช้ 4/1 sequential การเรียก ONNX ต้องรักษา preprocessing, polygon/rectification, scores, CTC decode, ordering และ postprocessing แยกเทียบ tensor และ block outputs ของ detector, classification, recognizer ทีละชั้น พร้อมดูค่าที่แต่ละ caller override
- [OcrScriptClassifier](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/OcrScriptClassifier.cs) ยังใช้การตัด sampled text line และ grayscale/resize ตามเดิม [JapaneseOcr](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/JapaneseOcr.cs) ใช้ Manga OCR Mobile encoder/decoder-start/decoder-step, vocab และ cache เดิม, ความละเอียด input `224`, `1/1 sequential`, เก็บ token limits/rotation/normalization/confidence ตามผู้เรียก [ChineseVerticalOcr](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/ChineseVerticalOcr.cs) ใช้คอลัมน์และ candidate selection ตามเดิม รักษาคุณภาพโดยเทียบทั้งข้อความและลำดับคอลัมน์บนชุดจริง
- [OneOcr](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/OneOcr.cs) และ [OneOcrNative](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/OneOcrNative.cs) ใช้ Windows runtime จาก Snipping Tool ที่ติดตั้งในเครื่อง แยก worker/OS failure และคง limit `32 MiB` ของ encoded request ตาม protocol ฝั่งเดิม ขั้น packaging ตรวจแหล่งที่มาของ binary และการคืน error เมื่อ OS ไม่มี runtime นี้ เก็บทางเลือก Local Auto และ Google แบบที่ผู้ใช้เลือกเอง
- ทั้งชุดไม่ต้องแปลง weights หรือฝึกโมเดลใหม่ การนำเข้า ort C API ใช้ versions/tensor metadata ที่ตรวจแล้ว เปรียบเทียบผล OCR แบบ exact ด้วย fixture ที่ match engine/provider รุ่นเดิม ส่วนคุณภาพ OCR ตรวจจากข้อความอ้างอิงและหน้าจริงแยกต่างหาก

| ไฟล์ใน RapidOcrNet 4.2.0 | Bytes | SHA-256 จาก package |
| --- | ---: | --- |
| `ch_PP-OCRv5_mobile_det.onnx` | 4,819,576 | `4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae` |
| `ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx` | 1,018,508 | `54379ae5174d026780215fc748a7f31910dee36818e63d49e17dc598ecc82df7` |
| `latin_PP-OCRv5_rec_mobile_infer.onnx` | 7,904,513 | `b20bd37c168a570f583afbc8cd7925603890efbcdc000a59e22c269d160b5f5a` |
| `ppocrv5_latin_dict.txt` | 2,136 | `7629ffd77277fd4093b556769752ee9f7c881754a8544c79a7c438cd9a93d1e6` |

[OCR catalog loader](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Ocr/AutoOcrModels.cs) · [Package default options](https://github.com/BobLd/RapidOcrNet/blob/708cae2fcb88720e1d891a81b5ee3e8b2bcc139e/RapidOcrNet/RapidOcrOptions.cs#L10-L29) · [Package session options](https://github.com/BobLd/RapidOcrNet/blob/708cae2fcb88720e1d891a81b5ee3e8b2bcc139e/RapidOcrNet/RapidOcr.cs#L584-L589) · [Monolingual Japanese gate](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/japanese-ocr.md) · [Multilingual & final review](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/auto-multilingual-and-final-review.md) · [Notices](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/THIRD_PARTY_NOTICES.md)

## 3. Clean และ Mask

| ขั้น | ค่า/พฤติกรรมที่ต้องรักษา | หลักฐานที่ให้เก็บ |
| --- | --- | --- |
| Prepare area | มาจาก original page, ขยายรอบกรอบ `96 px`, จำกัด crop ภายในขอบภาพและ `1024 × 1024` | Source hash, integer crop bounds, resolution, input RGBA/PNG |
| Suggested mask | ใช้ PP-OCR detector จาก bundled model set เช่นเดียวกับต้นแบบ `RapidOcr.GetDefaultSessionOptions(4)`, mask detector max side `1024`, BoxScore/BoxThresh/UnClipRatio จาก `4.2.0` รักษา effect polygon, mask dilation และ detached tails | เปรียบเทียบ binary mask, area, total mask pixels, boundary hits, high/low-signal effect และกรณีผู้ใช้วาด/ลบ mask เอง |
| Flat fill | branch เร็วสำหรับบอลลูนที่ผ่านเงื่อนไขสีและขอบครบตามซอร์ส ใช้ support margin `6` และ color tolerance `10` ก่อนเรียก LaMa ใน `GenerateForDetectedTextAsync` | Actual backend `FlatFill`, pixel values ใน/นอก mask, reject gradients, texture, spill และ overlaps |
| Adaptive context | crop เฉพาะบอลลูนตาม bbox ของ mask, สัดส่วน/containment, quiet edges, margin `56–88`, align grid 8 และต้องลด padded area ให้เหลือไม่เกิน 80% ของพื้นที่ก่อนลด เทียบตำแหน่งกลับ full area ถ้าล้มเหลวใช้ full crop ตามกติกา | Original area, adapted bounds, mask hash, expansion, actual provider และกรณีที่เลือก full context |
| LaMa | `lama-manga-dynamic.onnx` revision `ee4ed4a8447b6730fc41d34f90876b6c48af925a`, `206,291,843 bytes`, SHA-256 `de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9` CPU intra-op 4, edge replication/padded dimensions ขั้นต่ำ 64 แล้วปัดขึ้น 8, RGB `[1,3,H,W]` / 255 และ binary mask `[1,1,H,W]` | ตรวจ `image/mask` input names, shape และผล finite; tile/patch RGBA ต้องโปร่งใสนอก mask ขนาดผลและ crop origin ต้องตรง |
| Session reuse | CPU มี cached native resource แยกตาม processor, serialize access ตาม `SerializedModel`, warm reuse ตาม identity, check model bytes/hash และ reload เมื่อเปลี่ยน, cancellation ของ waiter แยกจากงานที่รัน, failed init คืนสิทธิ์ Retry | First/second call รวมถึง same/different identity, canceled waiter, hash mismatch, dispose/shutdown, model residency เทียบ baseline |
| Acceptance | preview/temporary mask คนละอย่างกับ accepted patch แก้/ยอมรับบนหน้าเป้าหมาย; Undo และลบ region จะยังแยกจาก patch ตามสัญญา แยกเส้นทาง selected/batch/guided/overlap review | stale page/edit/removed target, nonempty accepted region/valid patch, invariants ก่อน Save/Export, source bytes คงเดิม |

[LocalClean](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Cleaning/LocalClean.cs) · [Mask suggestion](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Cleaning/CleanMaskSuggestion.cs) · [Flat fill](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Cleaning/FlatBalloonFill.cs) · [Adaptive crop](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Cleaning/CleanInferenceCrop.cs) · [Session lifetime](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Cleaning/SerializedModel.cs)

## 4. Google และ Context

- Google Gemini Developer API `v1beta/interactions` ใช้ `stream=false`, `background=false`, `store=false` ใน payload ที่ตรวจ เก็บ authentication, no redirect, response/body limits และ error sanitization ตาม source ตรวจ exact IDs, duplicates/missing result, scope สำหรับเขียน, field/length rules, bounded summaries/terms และผลของ thinking ตาม model family ใช้ OCR vision และ coverage ตาม branch และสิทธิ์ของต้นแบบ
- ภาพตอนแปล full-page mode ส่งหน้าเดียวตามที่อนุญาตและ bounded layout ใน context `ImageInputMode 1` เป็นค่า legacy ที่ไม่ควรเปิด full-page upload ให้เอง ส่วน OCR ใช้ crop geometry + padding 8 px และ optional overview จำกัด batch แล้วรวมค่า base64/JSON budget ใช้รหัสภาพ/กรอบ ลำดับ และ image stamp เดิมตาม source
- `PageTranslation` ชุดละ `64 frames` / `20,000 characters`, total output `200,000 characters` และ memory budget `6,000 characters` ตามเจ้าของกติกา ให้ capture actual run defaults แยกจากอัตรา request จริง การแบ่ง request ของหน้าใหญ่ต้อง apply เป็นชุดเดียว ไม่เผยแพร่ผลบาง chunk ก่อนความสำเร็จของหน้า
- คง story notes/glossary ของผู้ใช้ (8,000 UTF-16 code units ต่อ field), chronological automatic memory, source/prefix/owner stamps, การจัดระเบียบ reference-only/translation IDs และกรณี missing memory ที่เก็บ source-context fallback ตรวจ การเปลี่ยน order/context/manual text, แปลใหม่เฉพาะหน้าที่อนุญาต และ Undo ต่อหน้า
- ใช้ replay prompt/response fixture ที่เหมือนกันกับทั้งสองรุ่นเพื่อทดสอบ deterministic state และ request schema เอกสารจริงหรือ key ของเจ้าของไม่เข้า RepoBrain และ mock fixtures ภายนอก ทดสอบ live เมื่อเจ้าของสั่งให้ใช้บัญชีจริง

[Google client](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Translation/GoogleApiClient.cs) · [Vision](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Translation/GoogleApiClient.Vision.cs) · [Coverage](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Translation/GoogleApiClient.Coverage.cs) · [Image inputs](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Imaging/GoogleImageInput.cs) · [Page translation policy](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Editing/PageTranslation.cs) · [Story](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Editing/StoryContext.cs) · [Google Interactions API](https://ai.google.dev/gemini-api/docs/interactions)

## 5. Optional CUDA และการควบคุมทรัพยากร

- Keep CPU parent แยก process กับ GPU worker และแยกจาก OneOCR worker ตัว optional pack `ort1.29-cuda13-cudnn9.16-1` pin ONNX Runtime GPU `1.29.0`, CUDA runtime `13.0.96`, cuBLAS `13.1.0.3`, cuDNN `9.16.0.29` จาก manifest `GpuAddon` ตรวจ archive hashes, named Windows x64 DLLs, receipt ตอนติดตั้ง/เปิดใช้, staging และ atomic replacement รักษา notices และการโหลด library จากตำแหน่งที่กำหนด
- Hardware gate ในรุ่นพินนี้ compute capability ≥ 7.5, driver major ≥ 580, total VRAM ≥ 2 GiB และผ่าน readiness convolution probe ผูก CUDA/NVML กับ PCI adapter ที่เลือก การเปิด Setting เป็น preference ส่วน actual readiness ตัดสินตอน probe
- Free VRAM ใช้ `reserve = clamp(free/10, 128 MiB, 384 MiB)` จากนั้น `min(5 GiB, (free - reserve) * 85%)` ปัดลง 32 MiB และต้องได้อย่างน้อย 256 MiB ส่วนก่อนลบใช้ clamp เป็นศูนย์ คำนวณ estimate ของ LaMa `256 MiB + paddedWidth * paddedHeight * 1536`, mask `192 MiB` ใช้ร่วมกันแบบ serial ไม่จองแยกสองโมเดล Worker วัด memory ก่อนแต่ละ crop และคำนึงถึงการจองของโมเดลที่ยัง resident เมื่อผูก session เดิม
- Provider arguments ที่ต้องทำ parity คือ `device_id`, `gpu_mem_limit`, `arena_extend_strategy=kSameAsRequested`, `cudnn_conv_algo_search=HEURISTIC`, `cudnn_conv_use_max_workspace=0`, `do_copy_in_default_stream=1` ให้บททดสอบ print version/actual EP และพิสูจน์ว่า configure options ผ่านจริง `ort` เป็น Rust binding ที่มี dynamic load แต่ต้อง verify API/feature version กับ DLL `1.29.0` และคืนค่าที่ใช้จาก provider ตรวจตัวเลือก C API ถ้าติด binding
- Worker เก็บได้หนึ่งชนิดโมเดลในเวลาเดียวกัน โดย unload เมื่อสลับ clean/mask หรือ OOM ให้ subset ที่ memory ไม่พอกลับ CPU ที่ขนาด crop เดิมและกลับมาใช้ GPU ได้กับงานเล็กถัดไป Probe timeout `45 s` และ request timeout `3 นาที` Fresh runtime DLL failure, malformed reply, worker crash หรือ timeout ให้คง CPU fallback/session recovery ตามต้นแบบ ส่วน user Stop ฆ่างาน worker และไม่เปิดรอบใหม่อัตโนมัติ bounded length protocol `32 MiB` และตรวจ alpha/size/mask/dimensions ก่อน apply

[GpuMemoryPlan](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/Gpu/GpuMemoryPlan.cs) · [GPU install manifest](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/Gpu/GpuAddon.cs) · [Worker/provider config](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/Gpu/GpuWorker.cs) · [Controller](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/Gpu/GpuAcceleration.cs) · [Protocol](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Processing/Gpu/GpuProtocol.cs) · [ort API](https://docs.rs/ort/latest/ort/) · [ONNX Runtime C API](https://onnxruntime.ai/docs/api/c/)

## 6. ค่าประมวลผลภาพและสัญญา Save ที่งานโมเดลต้องเคารพ

รุ่น Rust ใช้ `.mzk` แบบ SQLite v1 และแยก thumbnail จากภาพเต็ม ส่วนเพดานและพฤติกรรมด้านล่างอ้างอิง Avalonia เพื่อวาง validation และกรณีทดสอบ [สเปกและหลักฐาน .mzk](RUST_MZK_FORMAT.md)

- เก็บ source orientation/geometry และ pixel bytes ของ archive แยกจากภาพ decode ที่นำไปสเกล/วาด รูป Paint tile 256 source px ทางขวาและด้านล่างเก็บ extent จริง ใช้ current image/patch/tile cache ไม่ decode ทุกครั้งที่ลากหรือหยดสี
- ต้นแบบ color picker เก็บ immutable decoded artwork และ sample พื้นที่ 3×3 จาก artwork + Clean + Paint (`Compare` ตาม state) ข้าม lettering รักษา premultiplied pixel handling และแปลงสีตาม source หากเปลี่ยน codec/renderer ให้เปรียบเทียบ sampling, cache reuse และค่าจริงด้วย synthetic fixtures
- เพดานของ Avalonia สำหรับใช้ตั้งกรณีเทียบ ได้แก่ 16 MiB manifest, ≤64 MiB ต่อ original image, 32 ล้าน decoded pixels, ≤512 MiB รวม original/Clean/Paint, 1,000 pages, Paint PNG tile limit 1 MiB และ patch PNG ≤4 MiB และ ≤1024×1024 ส่วน `.mzk` ให้ระบุเพดานของตัวเองและตรวจ link/ID ก่อนรับข้อมูล
- โหลด archive และ validate เนื้อหาก่อนแทน document ที่เปิดอยู่ Save ใช้ immutable snapshot และ sibling temp ที่ flush ก่อน replace ข้อมูลที่เพิ่งถูกเปลี่ยนหลัง snapshot ยังคง dirty Windows close, Stop, cancellation และ recovery leases ทดสอบด้วย process จริงจาก tests ที่มีอยู่

[PageColorSampler](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Imaging/PageColorSampler.cs) · [Paint](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Imaging/PaintStroke.cs) · [ProjectFile](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Persistence/ProjectFile.cs) · [AtomicFile](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/src/Moxzk.Desktop/Persistence/AtomicFile.cs) · [Project format](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/PROJECT_FORMAT.md)

## 7. หลักฐานย้อนหลังและสิ่งที่เก็บในแต่ละ run

- CPU Clean พฤศจิกายน ก่อนมี flat/adaptive paths รอบอุ่นบน 4 crop `352 × 352` จาก `8.15–8.31 s` เหลือ `1.35–1.42 s` หลัง reuse session รอบแรกหลังปรับประมาณ `8.38 s` และ sample masks/patches ตรงกันจาก hash หลักฐานนี้ช่วยรักษา session reuse และแยก cold/warm เป็นมาตรฐานการวัด [รายงาน CPU](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/clean-performance.md)
- Optional GPU report อ้าง GTX 1650 4 GiB: มีกรณี Clean ฐาน `512 × 512` ~`9.07 s` รวม startup / `0.87 s` warm และกรณี 1024 × 1024 ที่ต้อง CPU fallback ใน adaptive VRAM trial ตรวจขนาดผลเดิมและ GPU กลับมาใช้ได้กับ crop เล็ก ตัวเลขเหล่านี้ต่าง workload กับ CPU ข้างต้น [Integration](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/optional-gpu.md) · [Adaptive VRAM](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/reading-and-adaptive-vram.md)
- Eyedropper มี baseline p95 warm และ cold จากภาพขนาดจริง ส่วนสี live update มี headless timed captures วิธีวัดแยกกัน [Color picker](https://github.com/sathidpong01/Moxzk2/blob/f859188d8c8d3936975ea9ae566a15ce571e5607/docs/verification/color-picker.md)
- บันทึกต่อ run อย่างน้อย `source_sha, artifact_hash, fixture_hashes/order, font/version, provider/version, installed_assets, effective_preferences, project_recipe, run_scope, actual_route, stage_times, p50/p95 sample_count, peak_RAM/VRAM, warnings, raw/comparable_outputs, verdict` ถ้าข้อมูลคนละเครื่องคนละ provider หรือขนาด crop ต่าง ให้เก็บเป็นคนละ run evidence
- ค่าที่ขึ้นกับ library เช่น resize kernel, antialias, pad, crop rounding, OCR score, glyph fallback และ hash/stamps ให้บันทึกชื่อ function กับ signature/หน่วย และรัน fixture เทียบก่อนเลือกค่าทดแทน ถ้าเอกสารงานเก่าขัดกับ source ให้ตรวจผลรันแทนการยกตัวเลขจากเอกสาร

## 8. การตรวจ baseline รอบนี้

- สร้าง Release ของ `main` ด้วย locked restore และ warnings-as-errors สำเร็จ `0 warnings / 0 errors` ในพื้นที่ชั่วคราว SHA-256 ของ `Moxzk.Desktop.dll` คือ `70f6fa0ce065170243ee7dfad015fbf168a74470644d3f772ac4945ae54a97c6`
- ตรวจ SHA-256 ของ Detect และ LaMa ก่อนใช้ รอบแรกเลือกภาพ raw หน้าเดียวซึ่งให้กรอบน้อยกว่า precondition ของ `DetectionBatchChecks` จึงรันใหม่ด้วย `processing.png` จาก `--prepare-fixtures` ที่ detector พบสี่ candidates SHA-256 ของ fixture คือ `46a44b5b628e6c668c5d6c2824c9f7d5a438f4749d78dcbca69d7de5131d6ca8`
- Full headless smoke รอบเทียบ exit `0` มี `54` บรรทัด `PASS:`, `0` บรรทัด `SKIP:` และเขียน `overview.png` สำเร็จ ครอบคลุม real CPU Detect, Latin OCR, Clean/Mask, Thai glyph layout, Save/Recovery และ guided workflow โดยใช้ controlled Google responses ส่วน GPU cases ในคำสั่งนี้เป็นการตรวจ policy, protocol, failure และ fallback
- หลักฐานรอบนี้อยู่ที่ `%TEMP%/moxzk-rust-baseline-4b3f98d9e8524d5c901e6963e663f4b9/` ชื่อ `build.log`, `prepare.log`, `smoke-canonical.log`, `fixtures/processing.png` และ `smoke-canonical/overview.png` SHA-256 ของ `smoke-canonical.log` คือ `0df04b238d6d088a0946d487162ac8d3c1d42749a072b012daf09a20a56945d8`

ตัวอย่างคำสั่งรันซ้ำจาก root ของ Avalonia ฐานข้อมูลโมเดลต้องมีไฟล์ที่ตรวจ SHA-256 แล้วตาม `2` และ `3` หาก SDK ไม่อยู่ใน PATH ให้เรียก `dotnet.exe` ของ SDK ที่ตรง `global.json` โดยตรง ใช้ PowerShell process ใหม่เพื่อไม่เปลี่ยน environment ของโปรแกรมที่เปิดอยู่

```powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ('moxzk-baseline-' + [Guid]::NewGuid().ToString('N'))
dotnet build Moxzk.slnx -c Release -p:RestoreLockedMode=true -warnaserror --artifacts-path "$run/build"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$smoke = "$run/build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll"
Remove-Item Env:MOXZK_DEV_GOOGLE_API_KEY,Env:MOXZK_TRANSLATION_TEST_IMAGE,Env:MOXZK_DETECTION_TEST_MODEL -ErrorAction SilentlyContinue
dotnet $smoke --prepare-fixtures "$run/fixtures"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$env:MOXZK_PROCESSING_TEST_IMAGE = "$run/fixtures/processing.png"
$env:MOXZK_CLEAN_TEST_MODEL = '1'
New-Item -ItemType Directory "$run/smoke" | Out-Null
dotnet $smoke "$run/smoke/overview.png"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
```

รอบนี้ยังไม่ทดสอบการพิมพ์ไทยผ่าน Windows ด้วยมือ, full-chapter Google จริง, ตัวติดตั้งบนเครื่องใหม่ หรือ actual CUDA/OneOCR บนเครื่องจริง ใช้เส้นทางใน [แผนการยืนยัน](RUST_REBUILD_PLAN.md#6-หลักฐานสำหรับเปรียบเทียบสองเวอร์ชัน) สำหรับหลักฐานคนละชุดกับ smoke รอบนี้
