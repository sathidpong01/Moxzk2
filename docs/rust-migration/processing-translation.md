#
> Scope ล่าสุดอยู่ใน [USAGE_SCOPE.md](USAGE_SCOPE.md): PDF/PSD/formats อื่นไม่เป็น requirement ของ Rust รุ่นแรก; เก็บภาพ/ZIP, AI translation และ mxpr. รายงานนี้เป็น source catalog ของแอปเดิม ใช้ retained rows ตาม scope ล่าสุด.
 แผนย้าย processing, OCR, inpainting และ translation ไป Rust

ตรวจ source วันที่ 12 ตุลาคม 2026; เป็นเอกสารวางแผน ไม่มีการเรียก AI จริง ดาวน์โหลดโมเดล หรือแก้ implementation ในรอบนี้ ขอบเขตปลายทางคือ **ไม่มี Python runtime ในแอปที่ส่งมอบ** และ **เลิก Webtoon mode ตามคำสั่งเจ้าของ** การใช้ Python worker ชั่วคราวทำได้เฉพาะช่วงเทียบผลและต้องมี exit gate ก่อน release ไม่ใช่คำตอบสุดท้าย

## 1. ข้อสรุปที่มีผลต่อการตัดสินใจ

งานส่วนใหญ่มีเส้นทางไป Rust แต่การเปลี่ยนภาษาไม่ได้ลดขนาดโมเดล, ONNX Runtime, CUDA/cuDNN หรือหน่วยความจำของภาพโดยอัตโนมัติ ส่วนที่เสี่ยงมากกว่าการแปล syntax คือ OneOCR DLL binding, decoder ของ Manga OCR Mobile, geometry/mask parity, ผลต่างของ text shaping เมื่อออกจาก Qt และ transaction ของผล AI ที่ต้องไม่ทับข้อความแก้มือ

แนะนำให้ย้าย orchestration และข้อมูลไป Rust โดยยังใช้โมเดล ONNX **ไฟล์เดิมและ checksum เดิม** ก่อนเปลี่ยนโมเดลใด ๆ ใช้ ONNX Runtime C API ผ่าน Rust binding หรือ shim ขนาดเล็ก ไม่เปลี่ยน runtime inference พร้อมกับ UI ในขั้นเดียว ใช้ HTTP ไป Ollama เดิมได้โดยไม่ฝัง Python และไม่ต้องเขียน LLM inference ขึ้นใหม่

`PipelineEngine` ที่มีอยู่ยังไม่ใช่ baseline ครบของแอป: มี INPAINT ที่ปฏิเสธอย่างชัดเจน และ interface mismatch ใน Detection/OCR ดังนั้นต้องยึด desktop regular-page handlers + `BatchProcessor` เป็น behavior reference ส่วน headless types เป็นแนวทางของ interface ที่ควรปรับให้ถูกต้องก่อนย้าย

## 2. เส้นทางปัจจุบันและ architectural seam ที่ควรย้าย

```text
ManualWorkflow / automatic controls
  → MoxzkPipeline
    → BlockDetectionHandler → TextBlockDetector → DetectionEngineFactory → RT-DETR
    → OCRHandler → OCRProcessor → OCRFactory → local/remote OCR
    → TranslationHandler → TranslationService → TranslationFactory → provider
    → BatchProcessor → Translator → TranslationFactory → provider
    → InpaintingHandler → fast bubble fill / mask → LaMa | AOT | MI-GAN
    → rendering + per-page state + undo + export
```

ข้อสังเกต: batch ใช้ `Translator` แต่ manual ใช้ `TranslationService` (`pipeline/batch_processor.py:182`, `pipeline/translation_handler.py:53`, `modules/translation/processor.py:87`) จึงห้ามย้ายเพียง service แล้วถือว่าครบทุก flow ต้องรวม policy เรื่อง empty source, ownership, emotion, cache, context และ story facts ใน translation use case เดียว ขณะที่ Qt scene/undo/result application เป็นส่วน UI

Rust architectural seam ที่เสนอ:

- `PageTask` รับ `PageId`, immutable page snapshot/revision, image reference, block IDs, requested stages, typed config และ cancellation token
- `PageResult` คืน completed stages, changes เป็น plain data, warnings/error และ resource timing; UI ตรวจ revision ก่อน apply
- `VisionEngine` ดูแล detection/OCR/cleaning โดยไม่รับ widget หรือ localized labels
- `TranslationService` ดูแล context, glossary, request chunking, response validation, cache, draft ownership และ memory checkpoint
- `ProviderAdapter` รับ plain request และคืน validated draft; credentials เป็น typed secret references ที่ไม่ serialize ไปเอกสารโปรเจกต์หรือ log
- `ModelRuntime` ดูแล manifest, downloads, sessions, capability probe, CPU fallback และ unload อยู่แห่งเดียว

ใช้ domain terms ใน `GLOSSARY.md`: `TextBlock`, `PageId`, `InpaintPatch`, `StoryMemoryCheckpoint`, `TranslationConfig`, `TranslationRequest` ไม่สร้าง live `ProjectSession` ซ้ำกับ UI document อีกชุด

## 3. ตารางฟังก์ชันตามพฤติกรรมที่ต้องคงไว้

สถานะ “wired” หมายถึงมี call path ใน source ไม่ใช่รับรองว่า model/provider ผ่านการรันทดสอบจริงในรอบนี้ ทุกแถวที่ใช้โมเดลต้องผ่าน fixture และ hardware gate ก่อน release

| กลุ่ม / พฤติกรรม | แหล่งหลัก `file:function:line` | สิ่งที่ต้องคง | เส้นทาง Rust / acceptance |
|---|---|---|---|
| ตรวจ text + bubble | `modules/detection/rtdetr_v2_onnx.py:RTDetrV2ONNXDetection.detect:58`, `_detect_single_image:64`; `modules/detection/base.py:DetectionEngine.create_text_blocks:48` | RGB uint8 → PIL resize 640² → NCHW float32/255; orig size เป็น [w,h] int64; confidence 0.3; label 0 bubble, 1/2 text; clamp/merge/match bubble | ใช้โมเดล int8 เดิมผ่าน ORT; เทียบ tensor และ boxes ก่อนเทียบภาพรวม; ห้ามสลับ RGB/BGR ตาม docstring เก่า |
| แบ่งภาพสูงสำหรับ detection | `modules/detection/utils/slicer.py:ImageSlicer`; detector constructor `rtdetr_v2_onnx.py:32` | threshold H/W 3.5, target slice 3.0, overlap 0.2, min slice 0.7; merge detections ในพิกัด original | **คง slicing สำหรับภาพหน้าสูงทั่วไป** แม้เลิก Webtoon; ไม่ผูกกับ virtual pages หรือ stitched chapter |
| เส้นข้อความ, reading direction, foreground color | `modules/detection/base.py:create_text_blocks:48`; `modules/detection/heuristic_lines/core.py:annotate_blocks_with_heuristic_lines:39`; `modules/detection/font/engine.py:extract_foreground_color:5` | heuristic lines เป็น default ที่ถูกเรียกจริง; vertical/horizontal/skew, line grouping, small component filtering และสีต้นฉบับ | ย้าย pure geometry + image kernels ก่อน neural detector; fixture ญี่ปุ่นแนวตั้ง/แนวนอน, อักษรขาวขอบดำ, balloon สี, text_free |
| Script Auto | `modules/detection/script_detection.py:ScriptDetector.detect_block_script:186`, `annotate_blocks:211`; `modules/ocr/processor.py:_process_auto:70` | วิเคราะห์ crop/line เพื่อแจก script bucket; unsupported/unknown ใช้ dominant page script; เติม `source_lang` ต่อ block | ORT script detector + Rust routing; fixture mixed script ไม่ใช้ language ของหน้าแทนทุก block |
| OCR manual ทั้งหน้า/กล่อง | `pipeline/ocr_handler.py:OCRHandler.OCR_image:19`; `modules/ocr/processor.py:initialize:33`, `process:50` | ใช้ selected region, cache เฉพาะผลที่ตรง block; OCR changes source ไม่ใช่ translation; preserve Undo และ invalidate facts ตาม source | UI ส่ง snapshot/BlockId; engine คืน readings; ฝั่ง document apply และ cache หลัง validation |
| Manga OCR Mobile | `modules/ocr/manga_ocr/mobile/onnx_engine.py:MangaOCRMobileONNXEngine.process_image:55`; `MangaOCRMobileONNX.process_single:129`, `_preprocess_into:186`, `_decode:203`, `_postprocess:212` | crop validity, encoder+decoder_init+decoder_step+KV buffers, BOS/EOS/special IDs, punctuation/kana-loop sanitizing, Japanese normalization | Rust decode loop + ONNX ไฟล์ 3 ชุด + vocab; เริ่ม **CPU only ตามของเดิม** ไม่สัญญา GPU acceleration; เทียบ output token IDs ทุก step และ final text |
| PP-OCR multilingual | `modules/ocr/ppocr/engine.py:PPOCRv5Engine.initialize:66`; `preprocessing.py`; `postprocessing.py:DBPostProcessor`, `CTCLabelDecoder` | ch/ja ใช้ PPOCR v6 small, en/ko/latin/ru/eslav ใช้ v5 ตาม manifest; lazy det, quad crop, CTC collapse/repeats/confidence; latin batch 1 กับ lang-specific threads | Rust ORT + preprocessing/postprocessing; ต้อง port polygon unclip ไม่ถือ ONNX file ว่ามี postprocess ในตัว |
| Japanese large free text override | `modules/ocr/processor.py:_should_override_to_ppocr:12`, `_dispatch_with_override:97` | เฉพาะ `text_free` ที่ H>30% หรือ W>50% ของภาพ เปลี่ยนจาก Manga OCR เป็น PP-OCR ja; block อื่นใช้ Manga | Rust routing invariant + test สอง engine ในหน้าเดียว + threshold architectural seam |
| Windows OneOCR experimental | `modules/ocr/oneocr_engine.py:initialize:23`, `process_image:28`; `oneocr_worker.py:_crop_with_minimum:10`, `_reading_order_text:23`, `main:47`; `oneocr_runtime.py` | ติดตั้งจาก Snipping Tool ที่พบในเครื่อง; helper process ซ่อนหน้าต่าง; pad crop ขั้นต่ำ 50²; sort line y/x และ reverse ASCII กรณีพิเศษ; timeout 120s; result count เท่ากับ blocks ก่อน mutate | Rust native DLL helper/FFI **ต้อง prove ABI/runtime first**; เก็บ process isolation เพราะ oneocr มี ORT DLL ของตนเอง; Python helper ใช้ได้เฉพาะชั่วคราวและต้องถอดก่อน final release |
| Ollama OCR review | `modules/ocr/ollama_review.py:read_with_ollama:50`, `_parse_review:26`; wired ที่ `app/controllers/ocr_review.py:117` | ต้อง vision model; ส่งภาพจริง + current boxes/current OCR; ส่งคืน suggestions และ unmatched โดยไม่แก้ source ทันที; selected crop unmatched=[]; retry 2 ครั้ง | Rust HTTP + schema validation; apply แยกเป็น accept selected/all พร้อม undo; translation updated เฉพาะ accepted blocks |
| Translation manual / single block | `pipeline/translation_handler.py:translate_image:53`; `modules/translation/service.py:translate_blocks:114` | single block ขอ page source dialogue เป็น reference แต่ไม่แก้ neighbor; force retranslate ข้าม cache/current text; image optional, model capabilities, uppercase | unified service รับ selected BlockIds, all-page context, ownership; exact output field set + stage commit atomic |
| Translation automatic batch | `pipeline/batch_processor.py:batch_process:182`; `modules/translation/processor.py:Translator.translate:87` | selected pages, skip user-skipped/no regions; use existing regions ไม่ detect หน้าเดิม แต่ยัง OCR ตาม flow นี้; completed pages เก็บได้เมื่อ fail/cancel; logs/export/progress; empty source ไม่มีบทสนทนาจากภาพ | orchestrator เดียวกับ manual; page commit เป็น unit; แยก “reuse OCR/retranslate” กับ “use existing regions” ให้เป็นคนละ task option |
| Context/glossary/rules | `modules/translation/project_context.py:parse_glossary:17`, `matching_glossary:43`, `user_translation_context:57`, `build_request_context:72`; `service.py:build_continuity_context:32` | source->target/#note หรือ tabs; duplicate casefold/incomplete แจ้ง; ส่ง matching terms เท่านั้น; story rules > notes > auto memory/general; notes มี scope/uncertainty | pure Rust domain function เดียว; freeze prompt templates/version + snapshot tests |
| Previous/next source context | `modules/translation/story_context.py:build_story_continuity_context:53`, `_meaningful_blocks:14` | nearby meaningful pages, previous source+translation, next source only, options skip empty/likely SFX, budget cap และ nearest-page preference | preserve behavior ก่อนปรับ heuristic; ทดสอบ skipped pages, bounds, unknown page, limit ตัดเป็นบรรทัด |
| Source-backed story facts | `modules/translation/story_facts.py:checkpoint:144`, `validate_extraction:62`, `memory_text:90`, `memory_context:112`, `rebuild_checkpoints:182` | ทุก 4 nonempty source pages, end flush; exact quote ที่ normalize whitespace/casefold แล้วอยู่ใน source; max 12 facts; digest invalidate; failure ไม่ commit group; rebuild transactional ไม่ทับ memory เก่าขณะ fail | Rust fact records ต่อ PageId + source digest, preserve complete evidence, request เลือก quotes; mock providerfixtures ก่อน real quota test |
| Earlier translation review | `modules/translation/story_facts.py:review_page:197`, `nearby_review_sources:228`; `pipeline/batch_processor.py:review_memory_translations:89` | review เฉพาะ current text ยังตรง generated draft, no ownership หรือ manual edit ไม่ overwrite; text-only requests; existing font/position/inline format preserve; keep previous draft | Rust review คืน proposed changes แล้ว UI apply eligible revisions; test changed source/user edits while request running |
| Remember correction | `modules/translation/correction_rules.py:correction_prompt:9`, `decode_suggestion:35`, `validate_suggestion:26`; provider `suggest_correction_rule` | AI เสนอ note/glossary แค่เมื่อ user click; validate kind/text; review/edit/accept ก่อน save; cancel ไม่เพิ่มข้อมูล; ไม่แก้ translations ย้อนหลัง | pure request/validation ใน service + command ใน UI; no automatic learning on ordinary text edit |
| Emotion output / font signal | `modules/translation/emotion_response.py:decode_response:25`, `apply_response:56`; `modules/rendering/emotion_fonts.py` | string response และ structured {text,emotion} compatibility; recognized emotions; block identity/count; non-LLM normal | Rust enum/schema; font configuration เป็น explicit input ไม่อ่าน global settings จาก provider |
| OCR/translation cache | `pipeline/cache_manager.py:CacheManager` โดยเฉพาะ `_get_translation_cache_key`, `_get_block_id:46`; factory cache keys | image, language, selected provider/model/device, source text, prompt version/image-context changes; manual clear; force bypass; coordinate tolerance เดิมต้องเห็นผลบน block จริง | cache typed service; move toward stable BlockId + image/source revision/hash; cache ไม่ใช่ source of truth |
| Segmentation/mask | `modules/utils/image_utils.py:build_bubble_clip_mask:11`, `clip_mask_to_bubble:193`, `clip_mask_components_to_bubble:214`, `build_block_mask_data:438`, `generate_mask:538` | masks ไม่เกิน balloon, exclusion of outline/artwork, component selection, stroke widths image pixels, alpha conventions | Rust raster/morphology geometry; golden masks bit-exact + visual cases; Qt path rasterization เป็น UI adapter ที่ต้องแทน |
| Manual cleaning/saved strokes | `pipeline/inpainting.py:manual_inpaint:63`, `_generate_mask_from_saved_strokes:94`, `inpaint_page_from_saved_strokes:908` | mask/repair semantics; human stroke halo dilation 1 px; segmentation path ไม่ widen; draw width ที่บันทึกไม่ใช้ current toolbar width; apply patches undoable | plain StrokeData rasterizer + replacement renderer; compare masks บริเวณ round caps/joins/antialiasing |
| Fast bubble clean + neural fallback | `pipeline/inpainting.py:_apply_fast_bubble_cleanup:545`, `_fast_fill_block:690`, `inpaint_image:815` | uniform bubble threshold coverage .94, tolerance12, inset7; artwork ไม่ข้าม balloon; residual masks ไป NN; full vs patches cost; zero-mask return image copy | native image kernels ก่อน model call; keep output unchanged นอก mask และรักษา residual; exact mask/patch bbox + inference tolerance |
| HD inpainting strategies | `modules/inpainting/base.py:InpaintModel.__call__:78`, `_pad_forward:55`, `_crop_box:144`; `schema.py:Config:37`; `pipeline/inpainting_boxes.py` | Original/Resize/Crop, model min size/modulo/padding, crop margin, paste only mask, merge padded overlap boxes | Rust independent image patch policy; model-specific adapter small; fixture partial edge crops, overlapping masks, huge images |
| LaMa / AOT / MI-GAN | `modules/inpainting/lama.py:init_model:26`, `forward:50`; `aot.py:init_model:39`, `forward:69`; `mi_gan.py:init_model:31`, `__call__:50`, `forward:92` | ดู model blockers ด้านล่าง; normalize และ mask polarity ต่างกันต่อโมเดล; RGB output แม้ comments บอก BGR; rounding/clipping/resampling | ORT โมเดลเดิม; compare tensors ก่อน inference; pixel/artwork invariants บังคับก่อนผ่าน stage |
| Model/session lifecycle | `modules/utils/download.py:ModelDownloader`; `modules/utils/device.py:resolve_device:128`, `get_providers:220`; `modules/utils/onnx.py:make_session:38`; `pipeline/main_pipeline.py:release_model_caches:49` | lazy load, existing user model cache, verified manifests, progress/cancel, actual device availability, CPU fallback, unload after batch | Rust owned resources/session pool; one job per DML session; measure peak RSS/VRAM; ไม่ใช้ class-global immortal cache |
| imkit replacement kernels | `imkit/__init__.py`; `io.py`, `transforms.py`, `analysis.py`, `morphology.py` | RGB convention, image codecs, threshold/morphology, contours/connectivity4/8, min rectangle/perspective transform, LUT/arithmetic rounding | image-rs + small tested kernels / established native libs ตามต้องการ; จะใช้ OpenCV C++ ผ่าน FFI ก็ไม่มี Python แต่ยังมี DLL/ขนาด; ต้องวัดก่อนเลือก |

## 4. Engine/provider compatibility และ blockers แบบรายตัว

ยืนยันตัวเลือกปัจจุบันจาก `app/catalog.py:ClientCatalog.fallback:23` และ `app/ui/settings/settings_ui.py:58`: Translator คือ Ollama, Custom และ Gemini-3.8-Flash / 3.5-Flash-Lite / 3.1-Flash-Lite; OCR คือ Default และ Windows OneOCR บน Windows; detector คือ RT-DETR-v2; inpainter คือ LaMa และ AOT. MI-GAN, Pororo, Torch backends, GPT/Claude/Deepseek/DeepL/Microsoft/Yandex และ remote OCR มี implementation/registry แต่ไม่ได้อยู่ใน bundled selectors ปัจจุบัน จึงจัดเป็น legacy/optional compatibility inventory ที่ต้อง preserve reading/config diagnostics ก่อนจะตัดสินใจเปิดกลับ ไม่ใช้สิ่งเหล่านี้เพิ่ม scope ฟีเจอร์ใหม่โดยปริยาย.

| Engine | ที่ถูกเลือกจริง/สถานะ | ปลายทางไม่มี Python | blocker/หลักฐานที่ต้องปิด |
|---|---|---|---|
| RT-DETR-v2 int8 ONNX | factory default ONNX; `RTDETR_INT8_ONNX` model | Rust ORT; resize/filter/slicer/postprocess เป็น Rust | Dynamic original sizes, int8 kernels บน CUDA/DML, heuristic line parity, confidence-architectural seam boxes; ไม่รับรองทุก GPU จากชื่อ provider อย่างเดียว |
| RT-DETR Torch | optional branch ใน factory เมื่อมี Torch | ถ้ายังต้องรองรับ exact model backend ใช้ C++ libtorch shim หรือ validated exported model ที่เทียบคุณภาพ; ไม่คง Python worker ใน release | requirement profiles หลักไม่มี torch; optional runtime กับ ONNX อาจใช้คนละ weights; ต้องตกลงว่า preserve ผู้ใช้ flow หรือชื่อ backend ทั้งหมด; ห้ามลบเงียบ |
| Script detector ONNX | Auto source language, `OSD_SCRIPT_DETECTOR_ONNX` | Rust ORT + preprocessing | grayscale/BW statistics/rotation/largest-line crop + unknown-script fallback |
| Manga OCR Mobile ONNX | Default Japanese ใน factory | CPU ORT 3 sessions + Rust autoregressive loop | KV layout, max position 128 vs max sequence 256, argmax/EOS/special tokens, jaconv normalization; source hardcodes CPU จึงอย่าสัญญาว่า enabled GPU เร่งโมเดลนี้ |
| Manga OCR base Torch / legacy int8 ONNX | implementations/model manifest มี; Default เลือก mobile ยกเว้น explicit Torch | port existing exported model decoder/tokenizer หรือ libtorch C++ adapter หากต้อง retainTorch model | transformer generate behavior ไม่ใช่แค่ ONNX run; exact tokenizer vocab/config/generation rules; legacy model ไม่ถือ active feature จน trace call/config ครบ |
| PP-OCR v5/v6 | Default English/Korean/Chinese/Russian/Latin; Japanese override | Rust ORT + DB geometry + CTC decode | shapely/pyclipper polygon unclip replacement, dictionaries และ Unicode order, resize/rotation, line rejection thresholds; factory มี `.ppocr.torch.engine` import แต่ไฟล์ดังกล่าวไม่อยู่ใน checkout นี้ |
| Pororo ONNX | `_create_pororo_ocr` มี แต่ Default Korean เปลี่ยนไป PPOCR; vendored helpers อยู่ | port CRAFT/BrainOCR pre/post/CTC/paragraph grouping ถ้าต้องเปิด legacy selector | ไม่ต้องย้าย training architectures ทุก class เพื่อทำ inference; แต่ถ้าจะตัด legacy backend ต้อง explicit product decision; extraction of shared helpers จาก vendored package เพื่อตัด Torch imports baggage |
| Windows OneOCR | standalone experimental/local, worker wired | separate **Rust executable** loads oneocr.dll + oneocr.onemodel + its ORT DLL | upstream Python wrapper เป็น thin native binding แต่ต้องตรวจ calling convention/struct layout/error cleanup/ABI/version จริง; Snipping Tool redistributable/model license เป็น gate; ไม่แทนด้วย Windows.Media.Ocr แล้วเรียก parity เพราะเป็นคนละ OCR engine |
| Microsoft OCR | factory implementation; standalone UI validation comment ระบุ local-only | Rust HTTP preserve request/response/crop mapping | credentials endpoint/region, polling/timeout ถ้ามี, API response word/line order; ต้อง verify availability ของ UI/config ก่อน declare current user feature |
| Google Cloud Vision OCR | factory implementation/legacy | Rust HTTP multipart/base64/JSON | credentials key, response annotations/Unicode order, request size; old saved selection ต้องแจ้ง unsupported อย่างชัดเจนจน adapter พร้อม |
| GPT OCR | factory `GPT-4.1-mini`; remote optional/legacy | Rust HTTP multimodal + response parser | provider/model capability, exact number/key contract, quotas; unrelated กับ Ollama OCR review |
| Gemini OCR | factory `Gemini-2.5-Flash-Lite`; remote optional/legacy | Rust HTTP multimodal | model ID/API version, invalid/blocked output, field count; verify endpoint จาก official docs ตอน implementation |
| LaMa ONNX | inpaint_map มี, ONNX เลือกตาม class preferred/default | Rust ORT same dynamic model + image/mask float [0,1] | FFT/operator support on GPU, dynamic shape, pad8/compose; `is_downloaded` checks JIT แทน ONNX ใน source เป็นความไม่สอดคล้องที่ไม่ควรคัดลอก |
| AOT ONNX | default UI; ONNX model พร้อมใน registry | Rust ORT normalize[-1,1], binary mask≥.5, zero masked image, pad8/min128/max1024 | precise rounding, resize mask interpolation, return dimensions, DML kernels; retain Original/Resize/Crop options แม้ internal max 1024 |
| MI-GAN ONNX | legacy/optional; inpaint_map มี แต่ไม่อยู่ใน UI; defaults original export rather than pipeline | Rust ORT 4-channel input `[0.5-mask, erasedRGB]`, pad512/square,crop margin 128 | `MIGAN.__call__` imports Torch แม้ ONNX; pipeline boolean `use_pipeline_for_onnx` กับ `use_pipeline` คนละ field; 512-pixel model geometry; `is_downloaded` checks JIT; ต้อง prove no Torch ONNX path ก่อนเทียบ migration |
| LaMa/AOT/MI-GAN Torch/JIT | optional backend code | C++ libtorch shim หรือ validated ONNX artifact หลัง model parity | native DLL/runtime size อาจหนัก; optional precision/autocast และ LaMa FFT/XPU constraint; ไม่บอกว่า Rust ล้วนแปลว่า native dependency ล้วน Rust |
| Ollama local | factory wired; model discovery, auto-start service | Rust HTTP `/api` โดย Ollama แยกโปรแกรมเดิม | list/show/chat payload, structured format/schema, think=false, context chunks, keep_alive, hidden launch mutex, timeout; Ollama installation แยกเหมือนเดิม |
| Ollama cloud | `OllamaConfig.from_mapping` mode=cloud host=ollama.com | Rust HTTP + bearer secret | same block schema/retries/show capabilities; redacted credential errors; provider may send wrapped/repeated JSON ต้อง parse exact matching object |
| Ollama remote | normalized custom host trims /api,/v1 | Rust HTTP without silent localhost fallback | host TLS/optional key, no remote auto-start, capabilities, timeouts |
| Custom OpenAI compatible | `CustomTranslation` inherits GPT adapter; custom URL/model/key optional | Rust typed HTTP adapter | servers may not support `max_completion_tokens`, typed content/image; capability probe and explicit compatibility mode; preserve user URL/model |
| GPT | legacy/optional; direct REST `/v1/chat/completions` | Rust HTTP + provider payload | constructor uses `settings.ui.tr` so current headless TranslationConfig alone ไม่ครบ; missing mapped model ต้อง typed error; strict response validation ก่อน mutate |
| Claude | legacy/optional; direct REST `/v1/messages` | Rust HTTP provider-specific payload/image parts | Anthropic headers/version, content blocks, finish reason, credentials; preserved model mapping แต่ verify current model availability during implementation |
| Gemini | direct REST `generateContent`; test connection + diagnosis | Rust HTTP with structured response, retry/backoff/Retry-After, finish reason/safety diagnostics | preserve image disabled for memory/review, output truncation no partial apply, redacted logs/request hash, blocked request artifact policy; quota 429 and transient 5xx fixtures |
| Deepseek | legacy/optional; GPT-compatible adapter, mapped model | Rust HTTP shared wire format แต่ specific capability/model policy | text-only capability, unknown model, timeout/rate-limit; no forced image |
| Microsoft Translator | legacy/optional; traditional factory implementation | Rust HTTP language batch + regional headers | provider-specific language normalization, no LLM story memory, preserve empty handling |
| DeepL | implementation requires Python `deepl` that requirements-base ไม่ได้ declare | Rust HTTP established API; does not require a Python SDK | runtime availability ปัจจุบันยังไม่ prove; ต้องรักษาการ normalize language code (ZH-HANS/ZH-HANT/EN-US/PT-PT และ fallback uppercase); test supported language codes ก่อน port |
| Yandex | legacy/optional; traditional REST implementation | Rust HTTP preserve Api-Key/folder/language payload | permissions/response count/errors; model does not require local Rust model inference |

โมเดลที่มี manifest แต่ไม่ได้ถูก factory/UI เลือกในปัจจุบันต้องติดป้าย **legacy/optional** ไม่เอาจำนวนไฟล์มาตีความว่าต้อง rewrite ทุก training function เป็น Rust อย่างไรก็ตาม old project/settings ค่าที่เคยใช้ต้องอ่านได้และเกิด diagnostic ที่ชัดเจนถ้า engine ไม่พร้อม

## 5. CPU / NVIDIA / AMD และการลดความหนัก

| Runtime profile | พฤติกรรมปัจจุบัน | Release gate Rust |
|---|---|---|
| CPU | requirements.txt ONNX Runtime≥1.22.1; Manga Mobile always CPU; model thread tuning ต่อ session | installer ไม่มี Python/Qt, run ทุก local engine ด้วย CPU, ไม่โหลด model ตอน startup, compare latency/RSS cold/warm กับ Python release เดียวกัน |
| NVIDIA | requirements-gpu.txt ORT GPU 1.30.0; native CUDA device probe + verified optional CUDA 13/cuDNN 9 wheels (`gpu_runtime.py:21-40`) | Rust adapter pins ORT ABI/runtime DLL versions ที่ทดสอบจริง; detect actual GPU+DLL load; download cancellation/checksum/atomic install; fallback CPU พร้อม message; CUDA/cuDNN size รายงานแยกจาก base installer |
| AMD / Intel DirectML | requirements-amd.txt ORT DML 1.24.4; selected DML+CPU; `make_session` disable memory patterns/sequential | probe adapter จริง, sequential and disable memory patterns, prohibit concurrent Run calls on the same session; failure fallback CPU โดยไม่เปลี่ยน source/model; operator coverage รายโมเดล |

[Official DirectML documentation](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html) ระบุว่าใช้ DirectX 12 hardware, ต้อง disable memory patterns และ parallel Run ใน session เดียว และ DirectML อยู่ใน sustained engineering โดยการพัฒนาฟีเจอร์ใหม่ย้ายไป WinML ข้อเสนอคือรักษา DML parity ก่อน และเปิด WinML evaluation เป็นงานทดลองแยก ไม่เปลี่ยน Windows 10 support โดยปริยาย

Rust binding `ort` มีเส้นทางใช้ ONNX Runtime native โดยไม่ต้อง Python และ license MIT/Apache2: [pykeio/ort](https://github.com/pykeio/ort) แต่ต้อง lock crate/native ORT version หลัง vertical slice; ไม่ใช้ความสามารถที่โฆษณาเป็นหลักฐานว่าทุก model ผ่านแล้ว

งานลด memory ที่คาดว่ามีผลจริง: lazy initialize แต่ละ engine, จำกัด session พร้อมกัน, reuse image buffers, crop/patch processing, ปล่อย encoder/decoder/session หลัง job ตาม policy, bounded queue ของ page images, ส่ง image handle/shared buffer ข้าม UI worker แทน base64 ซ้ำ, แยก GPU runtime เป็น optional download และวัด retained cache ส่วน Python removal ช่วย base footprint แต่ยังไม่มีตัวเลข benchmark ในรอบนี้

## 6. จุดไม่สมเหตุสมผลและข้อปรับปรุงที่มีหลักฐาน

1. **Headless interface ยังไม่ตรง implementation**: `engine.py:145` สร้าง `TextBlockDetector()` โดยไม่ส่ง settings แต่ constructor `processor.py:12` บังคับ parameter; `engine.py:194` เรียก OCR `.ocr()` แต่ `OCRProcessor` มี `.process()` ที่ต้อง initialize; `engine.py:155` เรียก `sort_blk_list(..., rtl=)` แต่ `textblock.py:127` รับ `right_to_left` ข้อเสนอ: injected typed engines/config และ contract tests ที่ใช้ actual adapter ไม่ใช่ MagicMock อย่างเดียว ไม่ port bug เป็น Rust behavior
2. **Immutable เป็น docstring แต่ยัง mutable**: Pipeline/Translation dataclasses ไม่มี frozen=True และถือ mutable list/ndarray; Rust ให้ owned task/config snapshot จริง ไม่เปิด references กลับไป UI worker
3. **Headless ยังลาก Qt ผ่าน transitive imports**: `pipeline/engine.py:11` imports rendering; `modules/rendering/render.py` ใช้ Qt; legacy provider initialization หลายตัวเรียก `settings.ui.tr`; `TranslationConfig` ไม่มี ui ข้อเสนอ: provider enum/config ด้วย canonical keys ไม่ widget shim; render area geometry แยกจาก UI font metrics
4. **Document clone สูญเสีย AI ownership**: `TextBlock.deep_copy:88-125` ไม่ copy `story_generated_translation` และ `story_previous_translation` ที่ constructor มี(`:35-36`) ข้อเสนอ: Rust-derived Clone ครอบคลุมทุก field; regression: clone→batch→save/load→review ต้อง manual edits ไม่ overwrite
5. **แปลมีสอง policy path**: `Translator.translate:87` กรอง has_translatable_content / reset empty/emotion/mark generated/memory; `TranslationService.translate_blocks:114` มี cache/force/single block แต่ policy ต่างกัน ข้อเสนอ: unified translation use case สำหรับ manual,batch,retranslate/review; ไม่ duplicate prompt/context/cache ตาม entrypoint
6. **Context ถูก build สอง implementation**: `project_context.build_request_context:72` และ `service.build_continuity_context:32` ใกล้เคียงกันแต่ service จับ glossary error แล้ว log ขณะที่อีกทาง raise ข้อเสนอ: pure typed context builder เดียวคืน validation errors ให้ UI เลือกแก้ ไม่บาง flow เงียบ ignore glossary
7. **Page records มี adapter สองรูปแบบที่ต้องตามให้ครบ**: `service.py:249` ส่ง `PageState` สำหรับ headless ProjectSession แต่ desktop ส่ง dict; ตรวจเพิ่มแล้ว `app/projects/page.py:41` สืบทอด `MutableMapping` และมี `get`/`__setitem__` จึงไม่ใช่ interface bug ของ checkpoint. ข้อเสนอ Rust: ใช้ canonical page record และ explicit compatibility adapter ที่ขอบอ่านไฟล์เดิมเพื่อลด duck typing; ห้ามสร้าง live state สำเนาอีกชุดเพียงเพื่อป้อน engine และต้องเทียบทั้ง headless กับ desktop fact records ก่อนรวม path
8. **Cache identity ไม่ stable**: image hash sample ทุก 10pixel(`cache_manager.py:26`) อาจ miss edits ระหว่าง sample; block ID จาก integer coordinates/angle และ fuzzy match5px(`:46,:55,:101`) อาจชน overlapping text ข้อเสนอ: BlockId+image revision/content hash+OCR source hash+request prompt/config hash; keep near match เป็น explicit heuristic ไม่ identity; credentials fingerprint ไม่นำ secret เข้า logs
9. **Global model cache กับ temporary provider mutation**: factory class `_engines`; `BaseLLMTranslation.summarize_story/extract_story_facts/suggest_correction_rule` เปลี่ยน img/temperature/max_tokens ชั่วคราว ข้อเสนอ: immutable options per request กับ owned runtime pool; mutex/queue เมื่อ provider/session state ไม่ thread-safe
10. **MI-GAN ONNX ยัง requires Torch ใน call path**: `mi_gan.py:56` unconditional import และ no_grad; requirements-base ไม่มี torch; class pipeline flag mismatch และ download status checks JIT ข้อเสนอ: normalize adapter backend manifest, get download status ตาม selected artifact, no_grad เฉพาะ Torch. นี่เป็น source finding ไม่เรียก model จริง
11. **ความหมาย color ใน comment ผิดจาก code**: inpainting หลายตัวบอก BGR แต่ returns RGB; BaseLLM.encode_image comment ยังพูด cv2 แม้ใช้ imkit ข้อเสนอ: typed RgbImage/GrayMask/MaskPolarity, document tensor contract ต่อ model; ไม่ทำ color conversion ตาม comment
12. **SFX heuristic ตัด text_free ทั้งหมด**: `story_context.py:26` ยอมรับว่า text_free เป็น likely SFX เมื่อ filter เปิด แต่ narration/credits/floating dialogue ก็ text_free ข้อเสนอ: retain setting และ diagnostic ก่อน; ต่อไปเพิ่ม classification / confidence หรือ user exclusion โดยไม่ถือ free text เป็น SFX แน่นอน
13. **Cost heuristic: full image versus patches ยังไม่ใช่ benchmark**: `inpainting.py:879` คิด overhead 50,000 pixels ต่อ patch ข้อเสนอ: preserve behavior ก่อนและ measure per model/device; จากนั้น threshold profiles ที่อธิบายได้แทน magic cost ถ้าตัวเลขจริงสนับสนุน

การปรับปรุงเหล่านี้เป็นงานที่เสนอตอน migration ไม่ได้แก้ในรอบวางแผน และต้องมี regression fixture เพื่อแยก intentional fix ออกจาก parity regression

## 7. Webtoon ที่เลิกตามขอบเขตใหม่

วางแผนถอด `pipeline/webtoon_batch/processor.py`, `flow.py`, `chunk.py`, `render.py`, `pipeline/virtual_page.py`, `pipeline/webtoon_utils.py`, `SegmentationHandler.segment_webtoon_visible_area`, `OCRHandler.OCR_webtoon_visible_area`, `TranslationHandler.translate_webtoon_visible_area` และ Webtoon branches ของ detection/inpainting/main pipeline. ไม่สร้าง Rust parity ของ visible-area mapping, stitched seam OCR/inpaint, virtual pages, seam jobs, cross-page objects หรือ Webtoon display

ส่วนที่ต้องเก็บแม้ชื่อคล้าย Webtoon: general tall image slicing ของ detector, regular page crop inference, long-page image import/export, source page order/story continuity/memory และ page IDs ส่วน old project ต้องอ่าน saved page images/blocks/patches/styles ได้: convert global Webtoon coordinates กลับ local page coordinates แบบ one-time reader หรือ compatibility adapter ตาม document report; object ที่ข้ามหลายหน้าต้องแยก/render หรือเก็บ original extended record ไม่ drop data โดยเงียบ. เก็บ original.mxpr และ save as file ใหม่ก่อน format migration

## 8. Parity test plan และลำดับส่งมอบ

ไม่ใช้คำแปลจริงเป็นผลอ้างอิงที่ต้องตรงทุกตัวอักษรสำหรับ LLM เพราะผลมีความแปรผัน ให้ตรึง request/response fixtures, การจับคู่ BlockId, ความเป็น atomic ของผล, draft ownership, context budgets และ error behavior ก่อน แล้วจึงทดสอบกับบริการจริงโดยเจ้าของเลือกโมเดลและโควต้า

1. **เก็บ baseline และ contracts**: ใช้หน้าญี่ปุ่นแนวตั้ง, การ์ตูนอังกฤษ, หน้าผสม script, ผลแปลไทย, ภาพมืด/balloon สี, ภาพขนาดใหญ่, หน้าแก้ region/stroke ด้วยมือ, หน้าแทรกที่ยังไม่แปล และ `.mxpr` เก่า พร้อม model manifest, tensor config และ checksum แยกต้นฉบับ, cleaned artwork และ rendered text ให้ชัด Python เป็น reference runner ชั่วคราวและไม่อยู่ใน final installer
2. **ทดสอบ image kernels ก่อน inference**: เทียบ imkit I/O, สี, morphology, contours, components, quad warp, masks และ box merge แบบ bit-exact สำหรับ binary masks/geometry กำหนด tolerance ของ resampling/rounding เป็นราย operation พร้อมดูภาพต่าง ทดสอบภาพ 0/1 pixel, holes, diagonal connectivity 4/8, saturated channels, non-contiguous arrays, transparent PNG และ Unicode filepath
3. **ทำ vertical slice แรก**: image → RT-DETR → Manga Mobile หรือ PP-OCR → Ollama/Custom → mask + AOT → plain PageResult รันผ่าน native CLI ที่ไม่มี GUI/Python วัด base RSS, cold/warm latency และ dependencies ต้องผ่าน decoder ของโมเดลจริงก่อนเรียก slice ว่าสำเร็จ
4. **ปิดแต่ละ local model**: เพิ่ม script detector, PP-OCR ทุก language bucket, LaMa และ legacy artifact compatibility ตามขอบเขตที่ยืนยัน เทียบ preprocessing tensor, inference output และ final text/mask ก่อนย้ายเข้า UI CPU เป็น gate บังคับ; CUDA/DML เป็น model × provider gates แยกพร้อม forced failure → CPU fallback MI-GAN/Pororo/Torch มี spike เมื่อเจ้าของยังต้องการเปิด compatibility backend เหล่านี้
5. **พิสูจน์ OneOCR แบบไม่มี Python**: ตรวจ native ABI, calling convention และ Snipping Tool runtime สร้าง Rust helper แยก process ทดสอบ crop ขั้นต่ำ 50², reading order ตามตำแหน่ง, timeout/crash, result count, cleanup/exit และการอยู่ร่วมกับ ORT อีกเวอร์ชัน ถ้ายังไม่ผ่านถือเป็น blocker ของ final no-Python parity
6. **ทดสอบ translation adapters**: ตรึง request/auth header names ด้วย fake credentials; ตรวจ host normalization, text/vision capabilities, output fields/count, timeout และ HTTP 401/403/404/429/5xx ทดสอบ Gemini safety/truncation diagnostics, Ollama retry สูงสุด 4 ครั้ง และ chunk สุดท้ายล้มเหลวแล้วไม่มี block ใดถูกเปลี่ยน ใช้ immutable response drafts กับทุก provider ก่อน commit ทั้งหน้า Legacy providers มี contract tests ก่อนประกาศว่าเปิดใช้งานได้
7. **ทดสอบ context และ memory**: เรื่องที่มี 0/1/3/4/5/8 หน้าที่มี source text; skip empty/SFX; checkpoint ทุก 4 หน้าและ end flush; เก็บ facts เก่า; invalidate เมื่อ OCR เปลี่ยน; exact source quotes; user notes priority; next-page context มี source เท่านั้น; เก็บ memory เต็มใน project แต่จำกัด quotes ใน request; rebuild fail/cancel ไม่ทับ records เก่า; correction accept/cancel; manual edit ระหว่าง review ต้องไม่ถูก overwrite
8. **ทดสอบผ่าน UI และ project จริง**: manual one block/whole page, automatic selected pages, use existing regions, explicit retranslation ที่ reuse OCR/artwork, cancel หลัง N หน้า, fail ที่หน้า N, save/reopen/export, per-page Undo และการรักษา styles หาก result revision เก่ากว่าหน้าใน document ต้องไม่ apply เงียบ Regular-page flow เท่านั้น; legacy Webtoon project conversion มี compatibility gate แยก
9. **ผ่าน Python elimination gate**: final bundle ไม่มี python.exe/python DLL/PySide/pyc/embedded Python/venv; ทุก selected engine ใช้ได้เมื่อไม่มี Python บน PATH; OneOCR helper เป็น native; เปิด `.mxpr` เก่าและ export fixtures ได้; ทดสอบ clean CPU installation และ NVIDIA/AMD profiles รายงานขนาด base installer, model assets, optional GPU runtime และ RSS แยกกัน Source history/reference scripts เก็บได้ แต่ final execution ไม่พึ่ง Python

Existing tests ที่ใช้เป็น specification seeds (อ่าน source เท่านั้นในรอบนี้): `test_pipeline_engine.py`, `test_translation_service.py`, `test_ollama_translation.py`, `test_ollama_provider.py`, `test_ollama_ocr_review.py`, `test_gemini_translation.py`, `test_translation_rules.py`, `test_story_facts.py`, `test_story_context.py`, `test_story_memory_rebuild.py`, `test_device.py`, `test_gpu_runtime.py`, `test_oneocr_runtime.py`, `test_inpainting_device.py`, `test_retranslation*.py`, `test_thai_rendering.py`, `test_emotion_fonts.py`. Engine tests หลายตัวใช้ mocks/empty images จึงยังไม่ยืนยัน actual Detection/OCR adapters หรือ model/device parity

## 9. แหล่งอ้างอิงภายนอกที่ตรวจ

- [ONNX Runtime DirectML provider](https://onnxruntime.ai/docs/execution-providers/DirectML-ExecutionProvider.html): hardware/session constraints, WinML direction; ตรวจเมื่อ 12 ตุลาคม 2026
- [Rust ort official repository](https://github.com/pykeio/ort): native ORT wrapper + license; API/version เลือกหลัง proof ไม่ pin latest ตาม marketing
- [oneocr package publisher](https://pypi.org/project/oneocr/): wrapper ใช้ Snipping Toolnative DLL/model/ORT; Python package MIT ไม่ได้พิสูจน์ license ของ Microsoft model DLL ที่นำมาติดตั้ง
- [image-rs/image official repository](https://github.com/image-rs/image): Rust image I/O candidate; verify codec/options/license และ quality กับ fixtures ก่อนเลือกแทน Pillow
- [Hugging Face tokenizers official repository](https://github.com/huggingface/tokenizers): Rust implementation candidate สำหรับ legacy tokenizers; release v1 transition มี API/features เปลี่ยน จึงใช้ exact artifact/tokenizer fixture และ lock version ไม่สมมติ API เดิม

## 10. ขอบเขตหลักฐานและช่องว่าง

ตรวจ source call paths, engines, model registry และ existing test specifications; ไม่ได้รัน inference, GPU, OneOCR DLL, remote API, end-to-end GUI หรือ benchmark ในรอบวางแผน รายชื่อ callable ด้านท้ายเป็น AST inventory สำหรับตาม port/delete/adapter ทีละ function ไม่ใช่รับรองว่า every vendored function เป็น active product feature. Rendering รายละเอียด/UI/persistence อยู่รายงานอีกส่วน; ตารางนี้ครอบคลุม processing seam และ runtime invariants ที่เกี่ยวข้อง

ทุก feature ที่ยังไม่ผ่าน model/native/provider acceptance ต้องแสดงสถานะ **ยังไม่ได้ทดสอบ**; งานสำเร็จเมื่อ owner workflow เดิมที่ยังอยู่ใน scope ผ่าน ทั้ง feature และ project data โดยไม่ต้อง Python



การปิดช่องว่าง headless ต้องเพิ่ม real-adapter contract check โดยไม่โหลด model: `tests/test_pipeline_engine.py:test_detect_blocks_pure_empty_image:118` ตรวจแค่ภาพว่างจึง return ก่อน constructor; `test_manual_multi_page_detection_applies_engine_results:147` ใช้ mock stream_batch; `test_pipeline_engine_stream_batch_and_cancellation:87` ขอ stages=NONE; `test_failed_translation_is_not_reported_as_success:73` mock service. ไม่มี test เหล่านี้เรียก nonempty detection หรือ actual OCR processor จึงไม่เห็น constructor/method/keyword mismatch ที่พบจาก source. การเพิ่ม test ที่ตรวจการสร้าง adapter และเรียก process ด้วย fake native session จึงมีเหตุผลมากกว่าเพิ่ม enum assertions ซ้ำ.

## 11. ดัชนี callable จาก AST: ตามย้ายทีละฟังก์ชัน

เก็บ 977 definitions ใน 126 ไฟล์ของ scope นี้ รวม methods, properties และ nested helpers; ไม่รวม lambdas และ implicit dataclass methods. แต่ละรายการสืบทอดเส้นทางจากแถวไฟล์ด้านล่าง โดยชื่อมี Webtoon/visible-area ให้ถอดตาม scope ใหม่. จำนวนนี้เป็น source inventory ไม่ใช่จำนวนฟีเจอร์ของผลิตภัณฑ์.


### `imkit/analysis.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_as_mask` | 12 |  |
| `_trace_border_fast` | 19 |  |
| `find_contours` | 114 | findContours-style border tracing that matches OpenCV ordering (Suzuki-style start tests + tracing). |
| `bounding_rect` | 164 | OpenCV-style boundingRect replacement. |
| `contour_area` | 185 | Calculates the area of a polygon defined by a contour using the Shoelace formula. |
| `draw_contours` | 208 | Emulates cv2.drawContours using Pillow and Numpy. |
| `get_perspective_transform` | 261 | Calculates the 3x3 perspective transform matrix using a vectorized |
| `warp_perspective` | 305 | Performs a perspective warp using PIL/Pillow. |
| `mean` | 338 | Compute mean value similar to cv2.mean(), returning a 4-element tuple. |

### `imkit/io.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `read_image` | 11 | Read an image file and return as RGB numpy array. |
| `write_image` | 20 | Write a numpy array as an image file. |
| `encode_image` | 36 | Encode a numpy array as image bytes. |
| `decode_image` | 60 | Decode image bytes to numpy array. |

### `imkit/morphology.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `dilate` | 19 | Apply dilation morphological operation to a mask. |
| `erode` | 34 | Apply erosion morphological operation to a mask. |
| `morphology_ex` | 49 |  |
| `get_structuring_element` | 67 | OpenCV-like getStructuringElement using Mahotas. |
| `close_holes` | 110 | Fill holes in a binary mask using Mahotas. |

### `imkit/transforms.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `to_gray` | 11 | Grayscale conversion using Pillow. |
| `gaussian_blur` | 24 | Apply Gaussian blur to an image array. |
| `resize` | 30 | Resize an image array to the specified size. |
| `lut` | 42 | Apply lookup table transformation. |
| `merge_channels` | 57 | Merge separate channels into a multi-channel image. |
| `_monotone_chain` | 71 | Andrew's monotone chain convex hull.  |
| `_monotone_chain<local>.cross` | 83 |  |
| `min_area_rect` | 99 | Compute minimum-area bounding rectangle for a set of 2D points. |
| `box_points` | 243 | Get corner points of a rotated rectangle. |
| `fill_poly` | 294 | Fills a polygon on an image using mahotas, after converting the polygon |
| `connected_components` | 343 | Connected components with mahotas. |
| `connected_components_with_stats` | 367 | Connected components with statistics using a vectorized mahotas implementation. |
| `line` | 438 | Draw a line on an image using PIL. |
| `convert_scale_abs` | 467 | Convert array to absolute values with scaling. |
| `threshold` | 494 | Apply threshold to an array. |
| `otsu_threshold` | 522 | Apply Otsu's automatic threshold using mahotas. |
| `rectangle` | 542 | Mimics cv2.rectangle() using PIL.ImageDraw.Draw.rectangle(). |
| `add_weighted` | 609 | Implements cv2.addWeighted() using NumPy. |

### `imkit/utils.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `ensure_uint8` | 7 | Ensure array is uint8 RGB format for PIL compatibility. |

### `modules/detection/backend.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `resolve_detection_backend` | 7 |  |

### `modules/detection/base.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DetectionEngine.__init__` | 21 |  |
| `DetectionEngine.initialize` | 26 | Initialize the detection model with necessary parameters. |
| `DetectionEngine.detect` | 36 | Detect text blocks in an image. |
| `DetectionEngine.create_text_blocks` | 48 |  |

### `modules/detection/factory.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DetectionEngineFactory.create_engine` | 14 | Create or retrieve an appropriate detection engine. |
| `DetectionEngineFactory._resolve_backend` | 56 |  |
| `DetectionEngineFactory._create_rtdetr_v2` | 60 | Create and initialize RT-DETR-v2 detection engine. |

### `modules/detection/font/engine.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `extract_foreground_color` | 5 | Extract the foreground (text) color from a text bounding box crop. |
| `snap_extreme_neutrals` | 112 | Snap achromatic colours to pure black or white. |

### `modules/detection/heuristic_lines/clustering.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_detect_lines_from_mask` | 8 |  |
| `_find_horizontal_valley_splits` | 62 |  |
| `_find_compact_horizontal_valley_splits` | 118 |  |
| `_is_soft_horizontal_valley` | 162 |  |
| `_split_horizontal_span` | 180 |  |
| `_trim_marginal_vertical_noise_from_horizontal_lines` | 241 |  |
| `_has_intervening_text_ink` | 338 |  |
| `_merge_small_horizontal_fragments` | 373 |  |
| `_filter_marginal_horizontal_artifacts` | 456 |  |
| `_refine_box_in_range` | 512 |  |
| `_split_tall_horizontal_span` | 528 |  |
| `_component_row_bands` | 567 |  |
| `_component_boxes` | 582 |  |
| `_cluster_components_by_y` | 605 |  |
| `_split_component_row_by_x` | 628 |  |
| `_is_trailing_punctuation_component_box` | 665 |  |
| `_is_trailing_punctuation_component` | 687 |  |
| `_is_marginal_component_split` | 713 |  |
| `_components_to_box` | 739 |  |
| `_components_to_band_box` | 749 |  |
| `_merge_left_marginal_boxes` | 773 |  |
| `_refine_subspan_box` | 811 |  |

### `modules/detection/heuristic_lines/column_routing.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_should_use_component_vertical_columns` | 7 |  |
| `_has_skinny_raw_vertical_artifacts` | 59 |  |
| `_should_add_one_component_vertical_column` | 71 |  |
| `_component_columns_have_strong_overlap` | 90 |  |
| `_looks_like_single_component_vertical_column` | 104 |  |
| `_structured_columns_should_override_horizontal` | 137 |  |

### `modules/detection/heuristic_lines/core.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `annotate_blocks_with_heuristic_lines` | 39 |  |
| `_detect_lines_in_crop` | 68 |  |
| `_detect_lines_and_direction_in_crop` | 79 |  |

### `modules/detection/heuristic_lines/direction.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_infer_direction` | 6 |  |
| `_sort_lines` | 24 |  |
| `_projection_hint` | 29 |  |
| `_fallback_direction` | 44 |  |
| `_normalize_source_language` | 56 |  |

### `modules/detection/heuristic_lines/geometry.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_is_polygon_line` | 5 |  |
| `_line_axis_box` | 19 |  |
| `_offset_line` | 30 |  |
| `_to_box` | 35 |  |
| `_clamp_box` | 38 |  |
| `_expand_box` | 45 |  |
| `_union_box` | 52 |  |
| `_normalize_line` | 62 |  |
| `_pad_polygon_line` | 67 |  |
| `_pad_line_boxes` | 92 |  |

### `modules/detection/heuristic_lines/horizontal.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_collapse_edge_spanning_horizontal_fragments` | 9 |  |
| `_collapse_edge_spanning_horizontal_fragments<local>.is_wide_top_edge` | 27 |  |
| `_collapse_edge_spanning_horizontal_fragments<local>.is_wide_bottom_edge` | 30 |  |
| `_replace_low_density_line_with_inverse_mask` | 73 |  |
| `_large_inverse_component_title_line` | 127 |  |
| `_line_box_density` | 177 |  |

### `modules/detection/heuristic_lines/mask.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_compute_integral_image` | 28 |  |
| `_sum_box_pixels` | 31 |  |
| `_mask_bounds` | 55 |  |
| `_component_boxes_from_cc` | 68 |  |
| `_compute_connected_components` | 91 |  |
| `_component_medians` | 105 |  |
| `_compute_mask_stats` | 111 |  |
| `_prepare_text_mask` | 129 |  |
| `_prepare_inverse_text_mask` | 135 |  |
| `_text_mask` | 141 |  |
| `_inverse_text_mask` | 151 |  |
| `_remove_edge_components` | 161 |  |
| `_has_enough_text_after_edge_cleanup` | 231 |  |
| `_restore_leading_text_from_edge_components` | 248 |  |
| `_band_text_min_x` | 292 |  |
| `_horizontal_ink_spans` | 302 |  |
| `_remove_long_edge_strokes` | 319 |  |
| `_leading_text_candidate` | 332 |  |
| `_select_rightmost_leading_text_cluster` | 377 |  |
| `_remove_non_text_components` | 449 |  |
| `_filter_vertical_columns_in_horizontal_block` | 467 |  |
| `_check_alignment` | 510 |  |
| `_split_mask_by_tall_vertical_columns` | 556 |  |

### `modules/detection/heuristic_lines/scoring.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_score_line_candidate` | 10 |  |
| `_line_coverage_metrics` | 48 |  |
| `_is_large_glyph_horizontal` | 97 |  |
| `_union_box_local` | 145 |  |
| `_is_multiline_horizontal_text` | 155 |  |
| `_is_fragmented_rotated_horizontal_text` | 190 |  |
| `_is_sparse_horizontal_overfit` | 245 |  |
| `_detect_sparse_vertical_component_columns` | 269 |  |
| `_vertical_column_seed_components` | 321 |  |
| `_merge_adjacent_vertical_column_boxes` | 371 |  |
| `_filter_vertical_column_artifacts` | 404 |  |
| `_drop_nested_vertical_columns` | 447 |  |
| `_looks_like_structured_vertical_columns` | 469 |  |

### `modules/detection/heuristic_lines/skew.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_filter_noise_lines` | 9 |  |
| `_detect_horizontal_lines_skew_aware` | 38 |  |
| `_recover_multiline_base_rows` | 136 |  |
| `_merge_aligned_horizontal_fragments` | 201 |  |
| `_union_axis_boxes` | 256 |  |
| `_detect_horizontal_lines_at_angle` | 266 |  |
| `_quad_from_rotated_rect` | 329 |  |
| `_is_line_like_horizontal_quad_set` | 352 |  |
| `_has_reasonable_reduced_skew_thickness` | 363 |  |
| `_looks_like_distinct_horizontal_rows` | 381 |  |

### `modules/detection/heuristic_lines/vertical.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_align_vertical_lines_to_detector_block` | 8 |  |
| `_trim_disconnected_vertical_line_tails` | 28 |  |
| `_drop_nested_vertical_line_duplicates` | 119 |  |
| `_widen_skinny_vertical_lines_by_spacing` | 148 |  |
| `_split_tall_vertical_lines_on_valleys` | 204 |  |
| `_merge_fragmented_top_edge_vertical_lines` | 310 |  |
| `_repair_fragmented_vertical_blocks_with_raw_support` | 353 |  |
| `_lower_dominant_vertical_group_box` | 431 |  |
| `_aligned_raw_vertical_support_boxes` | 459 |  |
| `_row_groups_in_vertical_box` | 474 |  |
| `_merge_top_aligned_vertical_pair` | 498 |  |
| `_merge_top_edge_fragment_into_neighbor` | 522 |  |
| `_merged_vertical_pair_bounds` | 548 |  |

### `modules/detection/ppocr_lines.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PPOCRLineDetector.__init__` | 18 |  |
| `PPOCRLineDetector.initialize` | 30 |  |
| `PPOCRLineDetector.detect_lines` | 55 |  |
| `annotate_blocks_with_ppocr_lines` | 76 |  |
| `_axis_box` | 111 |  |
| `_merge_line_boxes` | 125 |  |
| `_should_merge` | 148 |  |
| `_best_block_for_line` | 179 |  |
| `_infer_direction` | 198 |  |
| `_sort_lines` | 218 |  |
| `_is_usable_line` | 224 |  |
| `_clamp_box` | 230 |  |
| `_expand_box` | 238 |  |
| `_box_area` | 246 |  |
| `_intersection_area` | 250 |  |
| `_point_in_box` | 254 |  |

### `modules/detection/processor.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TextBlockDetector.__init__` | 12 |  |
| `TextBlockDetector.detect` | 16 |  |

### `modules/detection/rtdetr_v2.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `RTDetrV2Detection.__init__` | 19 |  |
| `RTDetrV2Detection.initialize` | 36 |  |
| `RTDetrV2Detection.detect` | 59 |  |
| `RTDetrV2Detection._detect_single_image` | 67 | Performs detection on a single image and returns raw bounding boxes. |

### `modules/detection/rtdetr_v2_onnx.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_make_rtdetr_session_options` | 14 |  |
| `RTDetrV2ONNXDetection.__init__` | 32 |  |
| `RTDetrV2ONNXDetection.initialize` | 46 |  |
| `RTDetrV2ONNXDetection.detect` | 58 |  |
| `RTDetrV2ONNXDetection._detect_single_image` | 64 |  |

### `modules/detection/script_detection.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_stats_ile` | 20 | Port of tesseract STATS::ile (statistic.cpp). buckets covers values 0..255. |
| `_black_white` | 37 | Black/white point estimation matching tesseract networkio.cpp ComputeBlackWhite. |
| `_preprocess` | 63 | crop (H, W[, C]) uint8 -> (1, 1, 48, W) float32 normalized to ~[-1, 1]. |
| `_dominant_script` | 96 | CTC best-path collapse, then return the most frequent non-blank label. |
| `_make_session_options` | 114 |  |
| `_line_area` | 126 |  |
| `_largest_line_crop` | 131 |  |
| `ScriptDetector.__init__` | 168 |  |
| `ScriptDetector.initialize` | 172 |  |
| `ScriptDetector.detect_block_script` | 186 | Run the OSD LSTM script-detection model on a TextBlock's largest text line. |
| `ScriptDetector.annotate_blocks` | 211 | Populate blk.script for every block using the OSD script-detection model. |

### `modules/detection/utils/bubbles.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `adjust_contrast_brightness` | 11 | Adjusts contrast and brightness of an uint8 image. |
| `make_bubble_mask` | 27 | Create a mask for speech bubbles. |

### `modules/detection/utils/content.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `filter_and_fix_bboxes` | 11 | Filter out or fix bounding boxes that don't make sense. |
| `get_inpaint_mask` | 67 | Get a pixel-accurate inpaint mask for a text region in full-image coordinates. |
| `_process_stats_vectorized` | 86 | Helper to filter stats using NumPy vectorization, with a border margin. |
| `detect_content_in_bbox` | 156 | Detects content using mahotas stats and fast NumPy vectorized filtering. |
| `detect_content_mask_in_bbox` | 204 | Detect text-like content as a binary component mask instead of box unions. |
| `_mask_from_component_stats` | 230 |  |

### `modules/detection/utils/geometry.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `calculate_iou` | 11 | Calculate the Intersection over Union (IoU) of two rectangles. |
| `do_rectangles_overlap` | 39 | Check if two rectangles overlap based on IoU threshold. |
| `does_rectangle_fit` | 59 | Check if smaller_rect fits entirely inside bigger_rect. |
| `is_mostly_contained` | 84 | Check if inner_box is mostly contained within outer_box. |
| `merge_boxes` | 118 | Merge two bounding boxes. |
| `merge_overlapping_boxes` | 137 | Merge boxes that are mostly contained within each other, and |
| `calculate_polygon_angle` | 190 | Calculate the angle of a polygon by finding the dominant edge direction. |
| `find_polygons_in_textblock` | 229 | Find detection polygons that belong to a specific text block. |
| `shrink_bbox` | 284 | Finds an interior bounding box by shrinking the given bounding box uniformly from the center. |

### `modules/detection/utils/orientation.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_vote_spread_ratio` | 4 | Vote based on overall spread ratio of text distribution. |
| `_vote_aspect_ratio` | 17 | Vote based on median aspect ratio of text boxes or polygons. |
| `_vote_projection_profile` | 44 | Vote based on projection profile anisotropy from occupancy grid. |
| `_vote_alignment_jitter` | 90 | Vote based on alignment jitter - measures how well-aligned text is in each direction. |
| `_vote_projection_profile_poly` | 155 |  |
| `_vote_text_flow_continuity_sizes` | 198 |  |
| `_prepare_items` | 230 | Prepare centers, median sizes, and canonical bboxes/polys from either bboxes or polygons. |
| `_orientation_votes` | 285 | Unified orientation voting entry point. |
| `infer_orientation` | 347 | Infer orientation only: returns 'horizontal' or 'vertical'. |
| `infer_reading_order` | 355 | Determine reading order 'ltr' or 'rtl'. |
| `infer_text_direction` | 363 | Backward-compatible combined direction string. |

### `modules/detection/utils/slicer.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `ImageSlicer.__init__` | 12 | Initialize the image slicer with configuration parameters. |
| `ImageSlicer.should_slice` | 45 |  |
| `ImageSlicer.calculate_slice_params` | 50 |  |
| `ImageSlicer.get_slice` | 71 | Extract a slice from the image. |
| `ImageSlicer.adjust_box_coordinates` | 101 | Adjust box coordinates to match original image. |
| `ImageSlicer.box_contained` | 120 | Check if one box is contained within another box. |
| `ImageSlicer.merge_overlapping_boxes` | 160 | Merge boxes that are likely part of the same object across slices and |
| `ImageSlicer.process_slices_for_detection` | 296 | Process an image by slicing it and running detection on each slice. |
| `ImageSlicer._process_box_tuple_results` | 338 | Process slices for detectors that return a tuple of (bubble_boxes, text_boxes). |
| `ImageSlicer._process_single_box_array_results` | 396 | Process slices for detectors that return a single array of boxes. |

### `modules/detection/utils/text_lines.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_is_box` | 10 |  |
| `_bbox_from_item` | 17 |  |
| `_center_from_item` | 26 |  |
| `group_items_into_lines` | 35 | Group detections (either boxes [x1,y1,x2,y2] or polygons [[x,y],...]) into reading lines. |
| `group_items_into_lines<local>.in_same_line` | 60 |  |
| `group_items_into_lines<local>.find` | 69 |  |
| `group_items_into_lines<local>.union` | 74 |  |
| `group_items_into_lines<local>.min_x_of` | 92 |  |
| `group_items_into_lines<local>.min_y_of` | 96 |  |
| `group_items_into_lines_auto` | 121 | Auto infer combined direction and group lines for boxes or polygons. |
| `group_items_into_lines_separated` | 129 | Group items returning (lines, orientation, reading_order). |
| `merge_items_in_line` | 161 | Merge items (boxes or polygons) in a line into a single rotated rectangle polygon (4 points). |
| `merge_line_groups` | 183 | Convert list of oriented lines (boxes/polys) into one rotated bbox (polygon) per line. |
| `visualize_text_lines` | 193 | Draws the grouped text lines on an image and saves it to a file. |
| `visualize_text_lines<local>._is_box` | 236 |  |
| `visualize_text_lines<local>._is_point` | 247 |  |
| `visualize_text_lines<local>._is_polygon` | 254 |  |

### `modules/inpainting/aot.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_make_aot_session_options` | 21 |  |
| `AOT.init_model` | 39 |  |
| `AOT.is_downloaded` | 58 |  |
| `AOT._ensure_2d_mask` | 62 |  |
| `AOT.forward` | 69 | Input image and output image have same size |
| `resize_keep_aspect` | 132 |  |

### `modules/inpainting/base.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `InpaintModel.__init__` | 27 | Args: |
| `InpaintModel.init_model` | 38 |  |
| `InpaintModel.is_downloaded` | 43 |  |
| `InpaintModel.forward` | 47 | Input images and output images have same size |
| `InpaintModel._pad_forward` | 55 |  |
| `InpaintModel.forward_post_process` | 75 |  |
| `InpaintModel.__call__` | 78 | images: [H, W, C] RGB, not normalized |
| `InpaintModel._crop_box` | 144 | Args: |
| `InpaintModel._calculate_cdf` | 196 |  |
| `InpaintModel._calculate_lookup` | 201 |  |
| `InpaintModel._match_histograms` | 208 |  |
| `InpaintModel._apply_cropper` | 232 |  |
| `InpaintModel._run_box` | 252 | Args: |
| `DiffusionInpaintModel.__call__` | 269 | images: [H, W, C] RGB, not normalized |
| `DiffusionInpaintModel._scaled_pad_forward` | 296 |  |

### `modules/inpainting/lama.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `LaMa.should_use_autocast` | 23 |  |
| `LaMa.init_model` | 26 |  |
| `LaMa.is_downloaded` | 47 |  |
| `LaMa.forward` | 50 | Input image and output image have same size |

### `modules/inpainting/mi_gan.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MIGAN.init_model` | 31 |  |
| `MIGAN.is_downloaded` | 47 |  |
| `MIGAN.__call__` | 50 | images: [H, W, C] RGB, not normalized |
| `MIGAN.forward` | 92 | Input images and output images have same size |

### `modules/ocr/base.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `OCREngine.process_image` | 16 | Process an image with OCR and update text blocks with recognized text. |
| `OCREngine.initialize` | 30 | Initialize the OCR engine with necessary parameters. |
| `OCREngine.set_source_language` | 40 | Set source language code for all text blocks. |
| `OCREngine.encode_image` | 52 | Encode an image as base64 string. |

### `modules/ocr/factory.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `OCRFactory.create_engine` | 28 | Create or retrieve an appropriate OCR engine based on settings. |
| `OCRFactory._create_cache_key` | 68 | Build a cache key for all ocr engines. |
| `OCRFactory._resolve_backend` | 126 |  |
| `OCRFactory._create_new_engine` | 133 | Create a new OCR engine instance based on model and language. |
| `OCRFactory._create_windows_oneocr` | 199 |  |
| `OCRFactory._create_microsoft_ocr` | 205 |  |
| `OCRFactory._create_google_ocr` | 215 |  |
| `OCRFactory._create_gpt_ocr` | 222 |  |
| `OCRFactory._create_manga_ocr` | 230 |  |
| `OCRFactory._create_pororo_ocr` | 244 |  |
| `OCRFactory._create_ppocr` | 258 |  |
| `OCRFactory._create_gemini_ocr` | 272 |  |

### `modules/ocr/gemini_ocr.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `GeminiOCR.__init__` | 13 |  |
| `GeminiOCR.initialize` | 20 | Initialize the Gemini OCR with API key and parameters. |
| `GeminiOCR.process_image` | 35 | Process an image with Gemini-based OCR using block processing approach. |
| `GeminiOCR._process_by_blocks` | 48 | Process an image by processing individual text regions separately. |
| `GeminiOCR._get_gemini_block_ocr` | 83 | Get OCR result for a single block from Gemini model. |

### `modules/ocr/google_ocr.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `GoogleOCR.__init__` | 13 |  |
| `GoogleOCR.initialize` | 16 | Initialize the Google OCR with API key. |
| `GoogleOCR.process_image` | 25 |  |

### `modules/ocr/gpt_ocr.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `GPTOCR.__init__` | 13 |  |
| `GPTOCR.initialize` | 20 | Initialize the GPT OCR with API key and parameters. |
| `GPTOCR.process_image` | 34 | Process an image with GPT-based OCR by processing individual text regions. |
| `GPTOCR._get_gpt_ocr` | 68 | Get OCR result from GPT model using direct REST API call. |

### `modules/ocr/manga_ocr/engine.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MangaOCREngine.__init__` | 18 |  |
| `MangaOCREngine.initialize` | 23 | Initialize the MangaOCR engine. |
| `MangaOCREngine.process_image` | 39 |  |
| `MangaOcr.__init__` | 80 |  |
| `MangaOcr.to` | 90 |  |
| `MangaOcr.__call__` | 93 |  |
| `post_process` | 120 |  |

### `modules/ocr/manga_ocr/mobile/onnx_engine.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_create_session` | 28 |  |
| `MangaOCRMobileONNXEngine.__init__` | 44 |  |
| `MangaOCRMobileONNXEngine.initialize` | 49 |  |
| `MangaOCRMobileONNXEngine.process_image` | 55 |  |
| `MangaOCRMobileONNX.__init__` | 96 |  |
| `MangaOCRMobileONNX._load_vocab` | 119 |  |
| `MangaOCRMobileONNX.process_batch` | 123 |  |
| `MangaOCRMobileONNX.process_single` | 129 |  |
| `MangaOCRMobileONNX._preprocess_into` | 186 |  |
| `MangaOCRMobileONNX._decode` | 203 |  |
| `MangaOCRMobileONNX._postprocess` | 212 |  |
| `MangaOCRMobileONNX._is_pathological_punctuation_run` | 228 |  |
| `MangaOCRMobileONNX._is_pathological_separator_run` | 236 |  |
| `MangaOCRMobileONNX._is_pathological_kana_loop` | 241 |  |
| `MangaOCRMobileONNX._strip_pathological_separator_runs` | 250 |  |

### `modules/ocr/manga_ocr/onnx_engine.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MangaOCREngineONNX.__init__` | 19 |  |
| `MangaOCREngineONNX.initialize` | 24 | Initialize the ONNX Manga OCR engine. |
| `MangaOCREngineONNX.process_image` | 39 |  |
| `MangaOCRONNX.__init__` | 88 |  |
| `MangaOCRONNX._find_input_name` | 109 |  |
| `MangaOCRONNX._load_vocab` | 118 |  |
| `MangaOCRONNX.__call__` | 123 |  |
| `MangaOCRONNX.process_batch` | 126 |  |
| `MangaOCRONNX._preprocess` | 133 |  |
| `MangaOCRONNX._preprocess_batch` | 160 |  |
| `MangaOCRONNX._generate` | 163 |  |
| `MangaOCRONNX._generate_batch` | 166 |  |
| `MangaOCRONNX._decode` | 208 |  |
| `MangaOCRONNX._postprocess` | 217 |  |

### `modules/ocr/microsoft_ocr.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MicrosoftOCR.__init__` | 12 |  |
| `MicrosoftOCR.initialize` | 17 | Initialize the Microsoft OCR with API key and endpoint. |
| `MicrosoftOCR.process_image` | 36 |  |

### `modules/ocr/ollama_review.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_parse_review` | 26 |  |
| `read_with_ollama` | 50 | Return suggestions only; callers decide which source texts to replace. |

### `modules/ocr/oneocr_engine.py`

เส้นทาง: Rust native helper + DLL FFI; ABI/installation parity blocker

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `WindowsOneOCREngine.__init__` | 20 |  |
| `WindowsOneOCREngine.initialize` | 23 |  |
| `WindowsOneOCREngine.process_image` | 28 |  |

### `modules/ocr/oneocr_runtime.py`

เส้นทาง: Rust native helper + DLL FFI; ABI/installation parity blocker

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `runtime_root` | 17 |  |
| `active_runtime_dir` | 21 |  |
| `installed_version` | 31 |  |
| `discover_snipping_tool` | 36 |  |
| `install_from_snipping_tool` | 87 |  |
| `_has_runtime` | 110 |  |

### `modules/ocr/oneocr_worker.py`

เส้นทาง: Rust native helper + DLL FFI; ABI/installation parity blocker

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_crop_with_minimum` | 10 |  |
| `_reading_order_text` | 23 |  |
| `main` | 47 |  |

### `modules/ocr/pororo/engine.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PororoOCREngine.__init__` | 14 |  |
| `PororoOCREngine.initialize` | 20 | Initialize the PororoOCR engine. |
| `PororoOCREngine.process_image` | 45 |  |
| `_reader_from_pororo_ocr` | 91 |  |
| `_set_reader_recognition_defaults` | 96 |  |
| `_crop_line_grey` | 105 |  |

### `modules/ocr/pororo/main.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PororoOcr.__init__` | 10 |  |
| `PororoOcr.run_ocr` | 32 |  |
| `PororoOcr.get_available_langs` | 47 |  |
| `PororoOcr.get_available_models` | 51 |  |
| `PororoOcr.get_ocr_result` | 54 |  |
| `PororoOcr.get_img_path` | 57 |  |

### `modules/ocr/pororo/onnx_engine.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_make_pororo_session_options` | 31 |  |
| `PororoOCREngineONNX.__init__` | 46 |  |
| `PororoOCREngineONNX.initialize` | 53 | Initialize engine runtime options and create ONNX sessions with device hint. |
| `PororoOCREngineONNX._ensure_det_session` | 80 |  |
| `PororoOCREngineONNX._detect` | 88 |  |
| `PororoOCREngineONNX._prepare_recognition_crops` | 120 |  |
| `PororoOCREngineONNX._recognize` | 132 |  |
| `PororoOCREngineONNX._recognize<local>.normalize_pad_numpy` | 141 |  |
| `PororoOCREngineONNX._recognize<local>._resize` | 159 |  |
| `PororoOCREngineONNX.read` | 206 |  |
| `PororoOCREngineONNX.process_image` | 264 |  |
| `_crop_line_grey` | 317 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/_dataset.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `RawDataset.__init__` | 10 |  |
| `RawDataset.__len__` | 24 |  |
| `RawDataset.__getitem__` | 27 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/_modules.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `init_weights` | 13 |  |
| `Vgg16BN.__init__` | 29 |  |
| `Vgg16BN.forward` | 67 |  |
| `VGGFeatureExtractor.__init__` | 87 |  |
| `VGGFeatureExtractor.forward` | 133 |  |
| `BidirectionalLSTM.__init__` | 139 |  |
| `BidirectionalLSTM.forward` | 149 | x : visual feature [batch_size x T x input_size] |
| `ResNetFeatureExtractor.__init__` | 169 |  |
| `ResNetFeatureExtractor.forward` | 178 |  |
| `BasicBlock.__init__` | 185 |  |
| `BasicBlock._conv3x3` | 199 | 3x3 convolution with padding |
| `BasicBlock.forward` | 210 |  |
| `ResNet.__init__` | 230 | :param n_input_channels (int): The number of input channels of the feature extractor |
| `ResNet._make_layer` | 352 |  |
| `ResNet.forward` | 374 |  |
| `TpsSpatialTransformerNetwork.__init__` | 414 | Based on RARE TPS |
| `TpsSpatialTransformerNetwork.forward` | 435 |  |
| `LocalizationNetwork.__init__` | 454 |  |
| `LocalizationNetwork.forward` | 501 | :param batch_I : Batch Input Image [batch_size x I_channel_num x I_height x I_width] |
| `GridGenerator.__init__` | 516 | Generate P_hat and inv_delta_C for later  |
| `GridGenerator._build_C` | 542 | Return coordinates of fiducial points in I_r; C  |
| `GridGenerator._build_inv_delta_C` | 552 | Return inv_delta_C which is needed to calculate T  |
| `GridGenerator._build_P` | 576 |  |
| `GridGenerator._build_P_hat` | 586 |  |
| `GridGenerator.build_P_prime` | 605 | Generate Grid from batch_C_prime [batch_size x F x 2]  |

### `modules/ocr/pororo/pororo/models/brainOCR/brainocr.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `Reader.__init__` | 34 | TODO @karter: modify this such that you download the pretrained checkpoint files |
| `Reader.parse_options` | 66 |  |
| `Reader.build_vocab` | 80 | Returns vocabulary (=list of characters) |
| `Reader.detect` | 86 | :return: |
| `Reader.recognize` | 118 | Read text in the image |
| `Reader.__call__` | 173 | Detect text in the image and then recognize it. |

### `modules/ocr/pororo/pororo/models/brainOCR/craft.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DoubleConv.__init__` | 17 |  |
| `DoubleConv.forward` | 28 |  |
| `CRAFT.__init__` | 35 |  |
| `CRAFT.forward` | 66 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/craft_utils.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `warp_coord` | 12 | auxilary functions: unwarp corodinates:  |
| `get_det_boxes_core` | 18 |  |
| `get_poly_core` | 95 |  |
| `get_det_boxes` | 279 |  |
| `adjust_result_coordinates` | 303 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/detection.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `copy_state_dict` | 18 |  |
| `test_net` | 30 |  |
| `get_detector` | 88 |  |
| `get_textbox` | 105 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/imgproc.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `load_image` | 11 |  |
| `normalize_mean_variance` | 26 |  |
| `denormalize_mean_variance` | 43 |  |
| `resize_aspect_ratio` | 57 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/model.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `Model.__init__` | 20 |  |
| `Model.forward` | 96 | :param x: (batch, input_channel, height, width) |

### `modules/ocr/pororo/pororo/models/brainOCR/modules/basenet.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `init_weights` | 11 |  |
| `Vgg16BN.__init__` | 27 |  |
| `Vgg16BN.forward` | 65 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/modules/feature_extraction.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `VGGFeatureExtractor.__init__` | 7 |  |
| `VGGFeatureExtractor.forward` | 101 |  |
| `ResNetFeatureExtractor.__init__` | 111 |  |
| `ResNetFeatureExtractor.forward` | 116 |  |
| `BasicBlock.__init__` | 123 |  |
| `BasicBlock._conv3x3` | 137 | 3x3 convolution with padding |
| `BasicBlock.forward` | 146 |  |
| `ResNet.__init__` | 166 | :param n_input_channels (int): The number of input channels of the feature extractor |
| `ResNet._make_layer` | 272 |  |
| `ResNet.forward` | 294 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/modules/prediction.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `Attention.__init__` | 10 |  |
| `Attention._char_to_onehot` | 18 |  |
| `Attention.forward` | 25 | input: |
| `AttentionCell.__init__` | 75 |  |
| `AttentionCell.forward` | 84 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/modules/sequence_modeling.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `BidirectionalLSTM.__init__` | 6 |  |
| `BidirectionalLSTM.forward` | 14 | x : visual feature [batch_size x T=24 x input_size=512] |

### `modules/ocr/pororo/pororo/models/brainOCR/modules/transformation.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TpsSpatialTransformerNetwork.__init__` | 10 | Based on RARE TPS |
| `TpsSpatialTransformerNetwork.forward` | 29 |  |
| `LocalizationNetwork.__init__` | 49 |  |
| `LocalizationNetwork.forward` | 96 | :param batch_I : Batch Input Image [batch_size x I_channel_num x I_height x I_width] |
| `GridGenerator.__init__` | 111 | Generate P_hat and inv_delta_C for later  |
| `GridGenerator._build_C` | 130 | Return coordinates of fiducial points in I_r; C  |
| `GridGenerator._build_inv_delta_C` | 140 | Return inv_delta_C which is needed to calculate T  |
| `GridGenerator._build_P` | 164 |  |
| `GridGenerator._build_P_hat` | 174 |  |
| `GridGenerator.build_P_prime` | 187 | Generate Grid from batch_C_prime [batch_size x F x 2]  |

### `modules/ocr/pororo/pororo/models/brainOCR/recognition.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `contrast_grey` | 25 |  |
| `adjust_contrast_grey` | 31 |  |
| `NormalizePAD.__init__` | 49 |  |
| `NormalizePAD.__call__` | 62 |  |
| `ListDataset.__init__` | 88 |  |
| `ListDataset.__len__` | 92 |  |
| `ListDataset.__getitem__` | 95 |  |
| `ListDataset.__init__` | 101 |  |
| `ListDataset.__len__` | 105 |  |
| `ListDataset.__getitem__` | 108 |  |
| `AlignCollate.__init__` | 115 |  |
| `AlignCollate.__call__` | 121 |  |
| `recognizer_predict` | 160 |  |
| `get_recognizer` | 214 | :return: |
| `get_recognizer<local>._sync_tensor_name` | 250 |  |
| `get_text` | 264 |  |

### `modules/ocr/pororo/pororo/models/brainOCR/utils.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `consecutive` | 24 |  |
| `word_segmentation` | 35 |  |
| `BeamEntry.__init__` | 80 |  |
| `BeamState.__init__` | 92 |  |
| `BeamState.norm` | 95 | length-normalise LM score |
| `BeamState.sort` | 102 | return beam-labelings, sorted by probability |
| `BeamState.wordsearch` | 112 |  |
| `applyLM` | 142 | calculate LM score of child beam by taking score from parent beam and bigram probability of last two chars |
| `simplify_label` | 160 |  |
| `addBeam` | 181 | add beam if it does not yet exist |
| `ctcBeamSearch` | 187 |  |
| `CTCLabelConverter.__init__` | 296 |  |
| `CTCLabelConverter.encode` | 302 | Convert input texts into indices |
| `CTCLabelConverter.decode_greedy` | 320 | convert text-index into text-label. |
| `CTCLabelConverter.decode_beamsearch` | 346 |  |
| `four_point_transform` | 361 |  |
| `group_text_box` | 388 |  |
| `get_image_list` | 513 |  |
| `diff` | 570 |  |
| `get_paragraph` | 574 |  |
| `printProgressBar` | 667 |     Call in a loop to create terminal progress bar |
| `printProgressBar<local>.progress_hook` | 686 |  |
| `reformat_input` | 696 | :param image: image file path or bytes or array |

### `modules/ocr/pororo/pororo/pororo.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `Pororo.__new__` | 51 |  |
| `Pororo.available_tasks` | 89 | Returns available tasks in Pororo project |
| `Pororo.available_models` | 100 | Returns available model names correponding to the user-input task |

### `modules/ocr/pororo/pororo/tasks/optical_character_recognition.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PororoOcrFactory.__init__` | 51 |  |
| `PororoOcrFactory.get_available_langs` | 58 |  |
| `PororoOcrFactory.get_available_models` | 62 |  |
| `PororoOcrFactory.load` | 68 | Load user-selected task-specific model |
| `PororoOCR.__init__` | 116 |  |
| `PororoOCR._postprocess` | 120 | Post-process for OCR result |
| `PororoOCR.predict` | 165 | Conduct Optical Character Recognition (OCR) |

### `modules/ocr/pororo/pororo/tasks/utils/base.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PororoTaskBase.__init__` | 18 |  |
| `PororoTaskBase.n_model` | 22 |  |
| `PororoTaskBase.lang` | 26 |  |
| `PororoTaskBase.predict` | 30 |  |
| `PororoTaskBase.__call__` | 38 |  |
| `PororoTaskBase.__repr__` | 42 |  |
| `PororoTaskBase._normalize` | 45 | Unicode normalization and whitespace removal (often needed for contexts) |
| `PororoFactoryBase.__init__` | 55 |  |
| `PororoFactoryBase.get_available_langs` | 90 |  |
| `PororoFactoryBase.get_available_models` | 95 |  |
| `PororoFactoryBase.get_default_model` | 100 |  |
| `PororoFactoryBase.load` | 104 |  |
| `PororoSimpleBase.__call__` | 112 |  |
| `PororoBiencoderBase.__call__` | 119 |  |
| `PororoGenerationBase.__call__` | 143 |  |
| `PororoTaskGenerationBase.__call__` | 171 |  |

### `modules/ocr/pororo/pororo/tasks/utils/download_utils.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `get_save_dir` | 44 | Get default save directory |
| `get_download_url` | 74 | Get download url using default prefix |
| `download_or_load_bert` | 91 | Download fine-tuned BrainBert & BrainSBert model and dict |
| `download_or_load_transformer` | 122 | Download pre-trained Transformer model and corresponding dict |
| `download_or_load_misc` | 205 | Download (pre-trained) miscellaneous model |
| `download_or_load_bart` | 240 | Download BART model |
| `download_from_url` | 265 | Download specified model from Tenth |
| `download_or_load` | 301 | Download or load model based on model information |

### `modules/ocr/pororo/pororo/tasks/utils/tokenizer.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `CustomTokenizer.__init__` | 11 |  |
| `CustomTokenizer.from_file` | 57 |  |
| `CustomTokenizer.segment` | 77 | Segment text into subword list |

### `modules/ocr/pororo/pororo/utils.py`

เส้นทาง: legacy/optional: retain inference equivalent เมื่อยืนยัน active setting; ไม่ port training internals โดยอัตโนมัติ

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `postprocess_span` | 7 | Postprocess NOUN span to remove unnecessary character |
| `control_temp` | 59 | Download temporary file from web, then remove it after some context |

### `modules/ocr/ppocr/engine.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_make_ppocr_session_options` | 32 |  |
| `PPOCRv5Engine.__init__` | 48 |  |
| `PPOCRv5Engine.initialize` | 66 |  |
| `PPOCRv5Engine._det_infer` | 108 |  |
| `PPOCRv5Engine._ensure_det_session` | 118 |  |
| `PPOCRv5Engine._rec_infer` | 129 |  |
| `PPOCRv5Engine.process_image` | 160 |  |
| `_should_rotate_line_crops` | 224 |  |
| `_crop_line` | 236 |  |
| `_rec_target_width` | 256 |  |
| `_split_japanese_small_line_texts` | 263 |  |
| `_line_axis_box` | 330 |  |
| `_is_japanese_source_lang` | 342 |  |
| `_should_filter_japanese_small_lines` | 346 |  |

### `modules/ocr/ppocr/postprocessing.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DBPostProcessor.__init__` | 14 |  |
| `DBPostProcessor.__call__` | 28 |  |
| `DBPostProcessor._boxes_from_bitmap` | 40 |  |
| `DBPostProcessor._min_box` | 64 |  |
| `DBPostProcessor._score_fast` | 76 |  |
| `DBPostProcessor._score_slow` | 93 |  |
| `DBPostProcessor._unclip` | 105 |  |
| `DBPostProcessor._order_clockwise` | 116 |  |
| `DBPostProcessor._filter` | 124 |  |
| `CTCLabelDecoder.__init__` | 143 |  |
| `CTCLabelDecoder.__call__` | 152 | Greedy decode. |

### `modules/ocr/ppocr/preprocessing.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_to_bgr` | 7 | Convert the app's default RGB numpy images to BGR for PaddleOCR models. |
| `resize_keep_stride` | 14 | Resize image so that min or max side meets threshold, snapping to multiple of 32. |
| `det_preprocess` | 41 | Preprocess for DB detector: resize, normalize, CHW, NCHW float32. |
| `rec_resize_norm` | 52 | Resize and normalize for PP-OCR recognition (CTC): |
| `crop_quad` | 79 | Perspective-crop a quadrilateral region, returning ``None`` when invalid. |

### `modules/ocr/processor.py`

เส้นทาง: Rust native model adapter + pre/postprocess; actual-model parity required

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_should_override_to_ppocr` | 12 |  |
| `OCRProcessor.__init__` | 27 |  |
| `OCRProcessor.initialize` | 33 | Initialize the OCR processor with settings and language. |
| `OCRProcessor._get_english_lang` | 47 |  |
| `OCRProcessor.process` | 50 | Process image with appropriate OCR engine. |
| `OCRProcessor._process_auto` | 70 | Route each block to an OCR engine using block script plus a page-level fallback. |
| `OCRProcessor._set_source_language` | 85 |  |
| `OCRProcessor._dispatch_with_override` | 97 |  |
| `OCRProcessor._resolve_auto_script` | 118 |  |
| `OCRProcessor._get_dominant_page_script` | 124 |  |
| `OCRProcessor._get_ocr_key` | 127 |  |

### `modules/translation/base.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TranslationEngine.initialize` | 16 | Initialize the translation engine with necessary parameters. |
| `TranslationEngine.get_language_code` | 28 | Get standardized language code from language name. |
| `TranslationEngine.preprocess_text` | 41 | PreProcess text based on language: |
| `TraditionalTranslation.translate` | 70 | Translate text blocks using non-LLM translators. |
| `TraditionalTranslation.preprocess_language_code` | 82 | Preprocess language codes to match the specific translation API requirements. |
| `LLMTranslation.translate` | 103 | Translate text blocks using LLM. |
| `LLMTranslation.get_system_prompt` | 117 | Get system prompt for LLM translation. |
| `LLMTranslation.get_page_layout_context` | 149 | Associate request block keys with boxes on the actual supplied image. |
| `LLMTranslation.get_page_detail_image` | 180 | Enlarge the requested lettering without another model call. |

### `modules/translation/config.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TranslationConfig.get_llm_settings` | 51 | Duck-typed provider of LLM settings dict for legacy engines. |
| `TranslationConfig.get_ollama_settings` | 68 | Duck-typed provider of Ollama settings dict for legacy engines. |
| `TranslationConfig.get_credentials` | 79 | Duck-typed provider of engine credentials. |
| `TranslationConfig.from_settings` | 88 | Adapter method extracting translation configuration from a legacy SettingsPage. |

### `modules/translation/correction_rules.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `correction_prompt` | 9 |  |
| `validate_suggestion` | 26 |  |
| `decode_suggestion` | 35 |  |

### `modules/translation/deepl.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DeepLTranslation.__init__` | 10 |  |
| `DeepLTranslation.initialize` | 17 |  |
| `DeepLTranslation.translate` | 33 |  |
| `DeepLTranslation.preprocess_source_language_code` | 51 |  |
| `DeepLTranslation.preprocess_language_code` | 56 |  |

### `modules/translation/emotion_response.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `emotion_instruction` | 10 |  |
| `decode_response` | 25 | Validate all blocks before callers mutate any TextBlock. |
| `apply_response` | 56 |  |

### `modules/translation/factory.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TranslationFactory.create_engine` | 42 | Create or retrieve an appropriate translation engine based on settings. |
| `TranslationFactory.create_engine_from_config` | 77 | Create or retrieve engine directly from a TranslationConfig. |
| `TranslationFactory._get_engine_class` | 88 | Get the appropriate engine class based on translator key. |
| `TranslationFactory._create_cache_key` | 104 | Build a cache key for all translation engines. |

### `modules/translation/llm/base.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `BaseLLMTranslation.__init__` | 18 |  |
| `BaseLLMTranslation.initialize` | 29 | Initialize the LLM translation engine. |
| `BaseLLMTranslation.translate` | 46 | Translate text blocks using LLM. |
| `BaseLLMTranslation.summarize_story` | 70 | Condense translated page facts into a bounded, text-only memory. |
| `BaseLLMTranslation.suggest_correction_rule` | 102 |  |
| `BaseLLMTranslation.extract_story_facts` | 116 |  |
| `BaseLLMTranslation._perform_translation` | 131 | Perform translation using specific LLM. |
| `BaseLLMTranslation.encode_image` | 145 | Encode CV2/numpy image directly to base64 string using cv2.imencode. |

### `modules/translation/llm/claude.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `ClaudeTranslation.__init__` | 13 | Initialize Claude translation engine. |
| `ClaudeTranslation.initialize` | 21 | Initialize Claude translation engine. |
| `ClaudeTranslation._perform_translation` | 47 |  |

### `modules/translation/llm/custom.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `CustomTranslation.__init__` | 8 |  |
| `CustomTranslation.initialize` | 11 | Initialize custom translation engine. |

### `modules/translation/llm/deepseek.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `DeepseekTranslation.__init__` | 10 |  |
| `DeepseekTranslation.initialize` | 15 | Initialize Deepseek translation engine. |

### `modules/translation/llm/gemini.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `test_connection` | 20 | Verify that the key can generate text with the selected Gemini model. |
| `GeminiTranslation.__init__` | 33 |  |
| `GeminiTranslation.initialize` | 39 | Initialize Gemini translation engine. |
| `GeminiTranslation._perform_translation` | 58 | Perform translation using Gemini REST API. |
| `GeminiTranslation._save_blocked_request` | 236 | Keep one local diagnostic; auth headers and image bytes are never saved. |
| `GeminiTranslation._feedback_details` | 259 | Only show documented reason codes; never echo free-form response content. |
| `GeminiTranslation._retry_delay` | 277 | Honor server backoff; fall back to short, bounded exponential retries. |

### `modules/translation/llm/gpt.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `GPTTranslation.__init__` | 13 |  |
| `GPTTranslation.initialize` | 20 | Initialize GPT translation engine. |
| `GPTTranslation._perform_translation` | 37 | Perform translation using direct REST API calls to OpenAI. |
| `GPTTranslation._make_api_request` | 92 | Make API request and process response |

### `modules/translation/llm/ollama.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `OllamaTranslation.__init__` | 32 |  |
| `OllamaTranslation.initialize` | 38 |  |
| `OllamaTranslation.translate` | 64 | Translate in context-sized batches and update blocks atomically. |
| `OllamaTranslation.extract_story_facts` | 118 |  |
| `OllamaTranslation.summarize_story` | 153 |  |
| `OllamaTranslation.suggest_correction_rule` | 183 |  |
| `OllamaTranslation._perform_translation` | 206 |  |
| `OllamaTranslation._extract_valid_translation` | 307 | Extract the last complete JSON object from a possibly chatty model. |
| `OllamaTranslation._validate_target_language` | 342 | Reject obvious untranslated CJK fragments in Thai output so retry can recover. |

### `modules/translation/llm/ollama_provider.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `OllamaConfig.from_mapping` | 37 |  |
| `normalize_host` | 63 |  |
| `create_client` | 73 |  |
| `_value` | 85 |  |
| `_is_connection_error` | 91 |  |
| `start_local_ollama` | 95 | Start the local Ollama API without opening a terminal window. |
| `_request_with_local_start` | 121 |  |
| `list_models` | 151 |  |
| `show_model` | 170 |  |
| `map_error` | 187 |  |

### `modules/translation/microsoft.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MicrosoftTranslation.__init__` | 12 |  |
| `MicrosoftTranslation.initialize` | 18 |  |
| `MicrosoftTranslation.translate` | 29 |  |
| `MicrosoftTranslation.preprocess_language_code` | 95 | Preprocess language codes to match Microsoft Translator API supported formats. |

### `modules/translation/processor.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `Translator.__init__` | 18 | Initialize translator with settings and languages. |
| `Translator._get_translator_key` | 48 | Map localized translator names to standard keys. |
| `Translator._get_english_lang` | 74 | Get English language name from localized language name. |
| `Translator.translate` | 87 | Translate text in text blocks using the configured translation engine. |

### `modules/translation/project_context.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `parse_glossary` | 17 | Parse tab-separated or source -> target # note entries. |
| `matching_glossary` | 43 |  |
| `user_translation_context` | 57 |  |
| `build_request_context` | 72 | Build the LLM prompt context for any page translation entry point. |

### `modules/translation/service.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TranslationService.__init__` | 29 |  |
| `TranslationService.build_continuity_context` | 32 | Build LLM prompt context using ProjectSession or legacy page states, |
| `TranslationService.translate_blocks` | 114 | Execute translation for requested blocks with caching and cancellation. |
| `TranslationService.update_story_memory_if_enabled` | 213 | Update story memory through a state with story_memory and summarized_story_pages. |
| `TranslationService.update_story_memory_if_enabled<local>.committed` | 251 |  |

### `modules/translation/story_context.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_blocks` | 10 |  |
| `_meaningful_blocks` | 14 |  |
| `_format_page` | 35 |  |
| `build_story_continuity_context` | 52 | Return previous meaningful pages and next-page previews within a cap. |
| `combine_context` | 139 |  |

### `modules/translation/story_facts.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `source_lines` | 26 |  |
| `normalized` | 31 |  |
| `digest` | 35 |  |
| `extraction_prompt` | 39 |  |
| `validate_extraction` | 62 |  |
| `memory_text` | 90 |  |
| `memory_context` | 112 | Bound a request while retaining the complete evidence in project state. |
| `memory_context<local>.priority` | 132 |  |
| `checkpoint` | 144 |  |
| `mark_generated` | 177 |  |
| `rebuild_checkpoints` | 182 |  |
| `review_page` | 197 |  |
| `nearby_review_sources` | 228 |  |

### `modules/translation/story_memory.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `translated_page_lines` | 11 | Snapshot dialogue that has both source text and an existing translation. |
| `_summarize` | 21 |  |
| `rebuild_story_memory` | 34 | Recompute memory in page order without changing saved translations. |
| `update_story_memory` | 59 |  |
| `update_story_memory<local>.status` | 62 |  |
| `update_story_memory<local>.committed` | 81 |  |

### `modules/translation/yandex.py`

เส้นทาง: Rust TranslationService/context/provider adapter; no Python final runtime

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `YandexTranslation.__init__` | 11 |  |
| `YandexTranslation.initialize` | 17 |  |
| `YandexTranslation.translate` | 26 |  |
| `YandexTranslation.preprocess_language_code` | 79 |  |

### `modules/utils/device.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_cuda_device_available` | 20 | Check for an actual NVIDIA device, not just CUDA DLLs in the wheel. |
| `_usable_onnx_providers` | 34 | Return providers whose native runtime dependencies can actually load. |
| `torch_available` | 89 | Check if torch is available without raising import errors. |
| `_get_available_torch_accelerators` | 98 | Return supported non-CPU torch accelerator names that are currently usable. |
| `resolve_device` | 128 | Return the best available device string for the specified backend. |
| `_resolve_torch_device` | 147 | Resolve the best available PyTorch device. |
| `_resolve_onnx_device` | 163 | Resolve the best available ONNX device. |
| `tensors_to_device` | 191 | Move tensors in nested containers to device; returns the same structure. |
| `get_providers` | 220 | Return a providers list for ONNXRuntime (optionally with provider options). |
| `is_gpu_available` | 286 | Check if either ONNX or torch can use a supported non-CPU accelerator. |
| `can_install_nvidia_runtime` | 299 | Show the GPU option before its optional runtime has been downloaded. |

### `modules/utils/download.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `set_download_callback` | 17 | Register a global callback to be notified of model download events. |
| `notify_download_event` | 26 | Notify subscribers about a download event without hard dependency on UI. |
| `calculate_sha256_checksum` | 36 |  |
| `calculate_md5_checksum` | 43 |  |
| `ModelSpec.as_legacy_dict` | 109 | Return a dict shaped like the old module-level *_data objects. |
| `ModelDownloader.register` | 125 |  |
| `ModelDownloader.get` | 129 |  |
| `ModelDownloader.ensure` | 134 |  |
| `ModelDownloader.file_paths` | 140 | Ensure model is present then return absolute paths to all its files. |
| `ModelDownloader.primary_path` | 151 | Return the first file path for a model (common for single-file specs). |
| `ModelDownloader.get_file_path` | 156 | Ensure model is present then return the absolute path for the requested file_name. |
| `ModelDownloader.file_path_map` | 189 | Return a dict mapping each declared filename to its absolute path (ensures download). |
| `ModelDownloader.is_downloaded` | 200 | Return True if all files for the model exist and match provided checksums (when present). |
| `_download_single_file` | 227 |  |
| `_download_spec` | 267 |  |
| `_register_defaults` | 321 |  |
| `ensure_mandatory_models` | 653 |  |

### `modules/utils/download_file.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `_certifi_context` | 31 | Return a bundled public-CA context without changing process-wide trust. |
| `_open_url` | 42 |  |
| `_format_size` | 67 |  |
| `download_url_to_file` | 77 | Download a URL to a local file with optional retries and resume. |
| `download_url_to_file<local>.is_retryable` | 115 |  |

### `modules/utils/gpu_runtime.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `runtime_dir` | 41 |  |
| `installed_runtime_dir` | 45 |  |
| `runtime_bin_dirs` | 56 |  |
| `_wheel_metadata` | 60 |  |
| `install_nvidia_runtime` | 79 | Download verified PyPI wheels into the user's data directory atomically. |

### `modules/utils/image_utils.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `build_bubble_clip_mask` | 11 |  |
| `clip_mask_to_bubble` | 193 |  |
| `clip_mask_components_to_bubble` | 214 | Clips a mask to a speech bubble by filtering connected components. |
| `rgba2hex` | 266 |  |
| `encode_image_array` | 270 |  |
| `get_smart_text_color` | 274 | Determines the best text color to use based on the detected color from the image |
| `_resolve_block_crop_bounds` | 305 |  |
| `_select_text_like_components` | 328 | Keep text-connected components while rejecting sparse bubble outlines. |
| `_select_text_like_components<local>.is_probable_outline` | 372 |  |
| `build_block_mask_data` | 438 |  |
| `collect_block_mask_data` | 516 |  |
| `generate_mask` | 538 | Generate a text-removal mask from filtered connected components and |

### `modules/utils/inpainting.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `md5sum` | 20 |  |
| `get_cache_path_by_url` | 36 |  |
| `download_model` | 46 |  |
| `ceil_modulo` | 83 |  |
| `handle_error` | 89 |  |
| `load_jit_model` | 107 | Load a TorchScript model from an existing local path. |
| `load_model` | 119 |  |
| `numpy_to_bytes` | 137 |  |
| `pil_to_bytes` | 141 |  |
| `load_img` | 166 |  |
| `norm_img` | 197 |  |
| `resize_max_size` | 205 |  |
| `pad_img_to_modulo` | 219 | Args: |
| `boxes_from_mask` | 256 | Args: |
| `only_keep_largest_contour` | 280 | Args: |

### `modules/utils/language_utils.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `register_target_language` | 37 | Register catalog-provided target-language behavior for this session. |
| `get_layout_direction` | 47 |  |
| `get_language_code` | 53 |  |
| `to_canonical_language_name` | 58 | Convert a localized UI language label to its stable English identifier. |
| `to_ui_language_label` | 65 | Convert a canonical language name back to the current UI label. |
| `normalize_script` | 106 | Strip OSD '_vert'/'-dn' suffixes, returning the base script name. |
| `get_ocr_bucket_for_script` | 118 | Resolve a detected OSD script label to an OCR engine bucket, defaulting to Chinese OCR. |
| `get_lang_code_for_script` | 123 | Resolve a detected OSD script label to a language code, defaulting to 'zh'. |
| `get_source_language_for_script` | 128 | Resolve a detected OSD script label to an English source-language name. |
| `is_supported_script` | 133 | Return whether a detected script cleanly maps to an OCR routing bucket. |
| `get_dominant_page_script` | 138 | Derive a dominant page script from supported block scripts weighted by area. |
| `resolve_auto_source_language` | 164 | Resolve "Auto" to a concrete English source-language name for remote APIs. |
| `_block_area` | 176 |  |
| `is_no_space_lang` | 184 | Check if the language usually does not use spaces between words. |
| `is_vertical_language_code` | 200 |  |

### `modules/utils/onnx.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `make_session_options` | 10 | Create ONNXRuntime SessionOptions with optional low-memory toggles. |
| `make_session` | 38 | Create an ONNXRuntime InferenceSession honoring MOXZK_ORT_* toggles. |

### `modules/utils/pipeline_config.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `get_inpainter_backend` | 22 |  |
| `get_config` | 26 |  |
| `validate_ocr` | 38 | Validate the selected OCR engine. |
| `validate_translator` | 63 | Validate the selected standalone/BYOK translation provider. |
| `font_selected` | 98 |  |
| `validate_settings` | 104 |  |

### `modules/utils/runtime.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `configure_runtime` | 9 | Configure executable lookup before archive readers are imported. |

### `modules/utils/textblock.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TextBlock.__init__` | 14 |  |
| `TextBlock.xywh` | 72 |  |
| `TextBlock.center` | 77 |  |
| `TextBlock.source_lang_direction` | 82 |  |
| `TextBlock.deep_copy` | 88 | Create a deep copy of this TextBlock instance. |
| `sort_blk_list` | 127 |  |
| `sort_textblock_rectangles` | 151 | Sort a list of (bbox, text) tuples into reading order using the |
| `visualize_textblocks` | 199 | Visualize text blocks using PIL. |
| `visualize_speech_bubbles` | 240 | Visualize speech bubbles using PIL. |
| `adjust_text_line_coordinates` | 275 |  |
| `adjust_blks_size` | 293 |  |
| `lists_to_blk_list` | 299 |  |

### `modules/utils/torch_autocast.py`

เส้นทาง: Rust ModelRuntime/config/resource adapter; delete Python-only runtime mechanics after parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `configure_torch_autocast` | 7 |  |
| `autocast_context` | 16 |  |
| `run_with_optional_autocast` | 22 |  |
| `TorchAutocastMixin.setup_torch_autocast` | 52 |  |
| `TorchAutocastMixin.run_with_torch_autocast` | 59 |  |

### `modules/utils/translator_utils.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `encode_image_array` | 23 |  |
| `get_raw_text` | 27 |  |
| `get_raw_translation` | 37 |  |
| `set_texts_from_json` | 47 |  |
| `set_upper_case` | 63 |  |
| `is_there_text` | 75 |  |
| `has_translatable_content` | 78 | True when source text contains a letter or number worth translating. |
| `is_renderable_translation` | 84 | True if the render stage should draw this translation. |

### `pipeline/batch_processor.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `BatchProcessor.__init__` | 45 |  |
| `BatchProcessor.skip_save` | 62 |  |
| `BatchProcessor.emit_progress` | 65 | Wrapper around main_page.progress_update.emit that logs a human-readable stage. |
| `BatchProcessor.log_skipped_image` | 81 |  |
| `BatchProcessor._is_cancelled` | 85 |  |
| `BatchProcessor.review_memory_translations` | 89 | Correct AI drafts after later source evidence, preserving page formatting. |
| `BatchProcessor.batch_process` | 182 |  |

### `pipeline/block_detection.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `BlockDetectionHandler.__init__` | 18 |  |
| `BlockDetectionHandler.load_box_coords` | 23 |  |
| `BlockDetectionHandler._sync_current_page_blocks` | 53 |  |
| `BlockDetectionHandler._source_lang_english` | 64 |  |
| `BlockDetectionHandler.get_script_detector` | 68 |  |
| `BlockDetectionHandler.annotate_language_if_auto` | 73 |  |
| `BlockDetectionHandler._maybe_annotate_language` | 77 |  |
| `BlockDetectionHandler.detect_blocks` | 80 |  |
| `BlockDetectionHandler.on_blk_detect_complete` | 150 |  |

### `pipeline/cache_manager.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `CacheManager.__init__` | 12 |  |
| `CacheManager.clear_ocr_cache` | 16 | Clear the OCR cache. Note: Cache now persists across image and model changes automatically. |
| `CacheManager.clear_translation_cache` | 21 | Clear the translation cache. Note: Cache now persists across image and model changes automatically. |
| `CacheManager._generate_image_hash` | 26 | Generate a hash for the image to use as cache key |
| `CacheManager._get_ocr_cache_key` | 39 | Generate cache key for OCR results |
| `CacheManager._get_block_id` | 46 | Generate a unique identifier for a text block based on its position |
| `CacheManager._find_matching_block_id` | 55 | Find a matching block ID in cache, allowing for small coordinate differences |
| `CacheManager._find_matching_translation_block_id` | 101 | Find a matching block ID in translation cache, allowing for small coordinate differences |
| `CacheManager._is_ocr_cached` | 147 | Check if OCR results are cached for this image/model/language combination |
| `CacheManager._cache_ocr_results` | 151 | Cache OCR results for all blocks |
| `CacheManager.update_ocr_cache_for_block` | 182 | Update or add a single block's OCR result to the cache. |
| `CacheManager._get_cached_text_for_block` | 199 | Retrieve cached text for a specific block |
| `CacheManager._get_translation_cache_key` | 214 | Generate cache key for translation results |
| `CacheManager._is_translation_cached` | 242 | Check if translation results are cached for this image/translator/language combination |
| `CacheManager._cache_translation_results` | 246 | Cache translation results for all blocks |
| `CacheManager.update_translation_cache_for_block` | 287 | Update or add a single block's translation result to the cache. |
| `CacheManager._get_cached_translation_for_block` | 309 | Retrieve cached translation for a specific block, validating source text matches |
| `CacheManager._can_serve_all_blocks_from_ocr_cache` | 336 | Check if all blocks in the list can be served from OCR cache |
| `CacheManager._can_serve_all_blocks_from_translation_cache` | 348 | Check if all blocks in the list can be served from translation cache with matching source text |
| `CacheManager._apply_cached_ocr_to_blocks` | 365 | Apply cached OCR results to all blocks in the list |
| `CacheManager._apply_cached_translations_to_blocks` | 372 | Apply cached translation results to all blocks in the list |

### `pipeline/engine.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `PipelineEngine.__init__` | 77 |  |
| `PipelineEngine.__enter__` | 83 |  |
| `PipelineEngine.__exit__` | 86 |  |
| `PipelineEngine.release_caches` | 89 | Best-effort release of model sessions and caches to reduce RAM/VRAM. |
| `PipelineEngine.get_translation_service` | 118 |  |
| `PipelineEngine.get_script_detector` | 124 |  |
| `PipelineEngine.detect_blocks_pure` | 129 | Pure detection method without GUI side effects or command pushing. |
| `PipelineEngine.process_page` | 157 | Process requested stages for a single page task. |
| `PipelineEngine.stream_batch` | 246 | Stream page results as they complete. |
| `PipelineEngine.process_batch` | 263 | Collect all batch results into a list with optional progress reporting. |

### `pipeline/inpainting.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `call_inpaint_image` | 24 |  |
| `InpaintingHandler.__init__` | 43 |  |
| `InpaintingHandler._ensure_inpainter` | 48 |  |
| `InpaintingHandler.manual_inpaint` | 63 |  |
| `InpaintingHandler._qimage_to_np` | 87 |  |
| `InpaintingHandler._generate_mask_from_saved_strokes` | 94 |  |
| `InpaintingHandler._get_manual_fast_fill_blocks` | 149 |  |
| `InpaintingHandler._get_regular_patches` | 173 |  |
| `InpaintingHandler._inpaint_full_image` | 189 |  |
| `InpaintingHandler._inpaint_by_patches` | 196 |  |
| `InpaintingHandler._get_fast_fill_regions` | 217 |  |
| `InpaintingHandler._get_fast_fill_bounds` | 274 |  |
| `InpaintingHandler._same_bounds` | 289 |  |
| `InpaintingHandler._format_block_debug_label` | 297 |  |
| `InpaintingHandler._summarize_mask_overlap_with_blocks` | 306 |  |
| `InpaintingHandler._estimate_fast_fill_color` | 329 |  |
| `InpaintingHandler._is_fast_fill_bubble_background_uniform` | 415 | Reject flat fills when the bubble preserves visible underlying artwork. |
| `InpaintingHandler._get_fast_fill_uniformity_mask` | 510 | Build a block-local mask so GUI stroke dilation cannot hide bubble tones. |
| `InpaintingHandler._apply_fast_bubble_cleanup` | 545 |  |
| `InpaintingHandler._fast_fill_block` | 690 |  |
| `InpaintingHandler._get_associated_residual_components` | 747 |  |
| `InpaintingHandler._drop_tiny_residual_components` | 771 |  |
| `InpaintingHandler._residual_component_summary` | 794 |  |
| `InpaintingHandler.inpaint_image` | 815 | Intelligently chooses between full-image and patch-based inpainting |
| `InpaintingHandler.inpaint_page_from_saved_strokes` | 908 |  |
| `InpaintingHandler.inpaint_complete` | 917 |  |
| `InpaintingHandler.get_inpainted_patches` | 963 |  |
| `InpaintingHandler.inpaint` | 1030 |  |

### `pipeline/inpainting_boxes.py`

เส้นทาง: Rust plain-data/image kernel; golden geometry/text/mask parity

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `merge_overlapping_padded_boxes` | 4 |  |

### `pipeline/main_pipeline.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `MoxzkPipeline.__init__` | 19 |  |
| `MoxzkPipeline.release_model_caches` | 49 | Best-effort release of cached model engines/sessions to reduce RSS. |
| `MoxzkPipeline.load_box_coords` | 94 | Load bounding box coordinates. |
| `MoxzkPipeline.detect_blocks` | 98 | Detect text blocks in the image. |
| `MoxzkPipeline.on_blk_detect_complete` | 102 | Handle completion of block detection. |
| `MoxzkPipeline.manual_inpaint` | 107 | Perform manual inpainting. |
| `MoxzkPipeline.inpaint_complete` | 111 | Handle completion of inpainting. |
| `MoxzkPipeline.get_inpainted_patches` | 115 | Get inpainted patches from mask and image. |
| `MoxzkPipeline.inpaint` | 119 | Perform inpainting and return patches. |
| `MoxzkPipeline.get_selected_block` | 123 | Get the currently selected text block. |
| `MoxzkPipeline.OCR_image` | 134 | Perform OCR on image or single block. |
| `MoxzkPipeline.OCR_webtoon_visible_area` | 138 | Perform OCR on visible area in webtoon mode.; ถอด Webtoon |
| `MoxzkPipeline.translate_image` | 143 | Translate image or single block. |
| `MoxzkPipeline.translate_webtoon_visible_area` | 147 | Translate visible area in webtoon mode.; ถอด Webtoon |
| `MoxzkPipeline.batch_process` | 154 | Regular batch processing. |
| `MoxzkPipeline.webtoon_batch_process` | 158 | Webtoon batch processing with seam-aware virtual-page streaming.; ถอด Webtoon |
| `MoxzkPipeline.segment_webtoon_visible_area` | 163 | Perform segmentation on visible area in webtoon mode.; ถอด Webtoon |

### `pipeline/ocr_handler.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `OCRHandler.__init__` | 13 |  |
| `OCRHandler.OCR_image` | 19 |  |
| `OCRHandler.OCR_webtoon_visible_area` | 96 | Perform OCR on the visible area in webtoon mode.; ถอด Webtoon |

### `pipeline/segmentation_handler.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `SegmentationHandler.__init__` | 13 |  |
| `SegmentationHandler.segment_webtoon_visible_area` | 17 | Perform segmentation on the visible area in webtoon mode.; ถอด Webtoon |

### `pipeline/translation_handler.py`

เส้นทาง: Rust use-case + UI result adapter; keep regular-page flow, remove Webtoon branch

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `TranslationHandler.__init__` | 27 |  |
| `TranslationHandler._get_translation_config` | 38 |  |
| `TranslationHandler.translate_image` | 53 |  |
| `TranslationHandler.translate_image<local>.updated` | 147 |  |
| `TranslationHandler.translate_webtoon_visible_area` | 155 | Perform translation on the visible area in webtoon mode.; ถอด Webtoon |

### `pipeline/virtual_page.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `VirtualPage.__post_init__` | 21 |  |
| `VirtualPage.is_first_virtual` | 37 |  |
| `VirtualPage.is_last_virtual` | 41 |  |
| `VirtualPage.virtual_to_physical_coords` | 44 |  |
| `VirtualPage.__str__` | 50 |  |
| `VirtualPage.__repr__` | 53 |  |

### `pipeline/webtoon_batch/chunk.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `ChunkMixin._union_xyxy` | 29 |  |
| `ChunkMixin._shift_xyxy` | 38 |  |
| `ChunkMixin._is_cancelled` | 46 |  |
| `ChunkMixin._get_page_scene_offset` | 50 |  |
| `ChunkMixin._ensure_detector` | 61 |  |
| `ChunkMixin._ensure_inpainter` | 67 |  |
| `ChunkMixin._detect_blocks_for_page` | 80 |  |
| `ChunkMixin._extract_error_message` | 87 |  |
| `ChunkMixin._run_ocr_on_blocks` | 108 |  |
| `ChunkMixin._run_translation_on_blocks` | 137 |  |
| `ChunkMixin._inpaint_image_with_blocks` | 161 |  |
| `ChunkMixin._extract_page_patches_from_mask` | 211 |  |
| `ChunkMixin._match_split_blocks` | 242 |  |
| `ChunkMixin._build_stitched_pair` | 319 |  |
| `ChunkMixin._compute_union_crop` | 330 |  |
| `ChunkMixin._localize_blocks_to_crop` | 348 |  |
| `ChunkMixin._extract_seam_patches_from_mask` | 363 |  |
| `ChunkMixin._process_seam_job_ocr_and_inpaint` | 448 |  |

### `pipeline/webtoon_batch/flow.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `FlowMixin._report_image_load_failure` | 24 |  |
| `FlowMixin._emit_progress` | 33 |  |
| `FlowMixin._create_virtual_pages_for_physical` | 42 |  |
| `FlowMixin._select_virtual_chunk_count` | 106 | Choose chunk count using three parameters: |
| `FlowMixin._select_virtual_chunk_count<local>.score` | 149 |  |
| `FlowMixin._read_virtual_image` | 160 |  |
| `FlowMixin._load_virtual_record` | 179 |  |
| `FlowMixin._can_pair_for_seam` | 220 |  |
| `FlowMixin._build_pair_split_matches` | 236 |  |
| `FlowMixin._build_extended_ocr_image_for_pair` | 294 | Build a single OCR image for current-page processing. |
| `FlowMixin._convert_blocks_to_physical` | 321 |  |
| `FlowMixin._publish_physical_page_progress` | 333 |  |
| `FlowMixin._finalize_physical_page` | 392 |  |
| `FlowMixin.webtoon_batch_process` | 458 | ; ถอด Webtoon |

### `pipeline/webtoon_batch/processor.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `WebtoonBatchProcessor.__init__` | 30 | ; ถอด Webtoon |
| `WebtoonBatchProcessor.skip_save` | 57 | ; ถอด Webtoon |
| `WebtoonBatchProcessor.log_skipped_image` | 68 | ; ถอด Webtoon |

### `pipeline/webtoon_batch/render.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `RenderMixin._prepare_page_blocks_for_render` | 29 |  |
| `RenderMixin._store_page_text_items` | 48 |  |
| `RenderMixin._save_final_rendered_page` | 201 | Handle per-page exports once page results are finalized. |

### `pipeline/webtoon_utils.py`

เส้นทาง: ถอด Webtoon; เก็บเฉพาะ reader compatibility ที่ต้องใช้

| Callable | บรรทัด source | หลักฐานคำอธิบายจากโค้ด (เมื่อมี) |
|---|---:|---|
| `find_block_page_index` | 10 | Find which page index this block belongs to based on its coordinates. |
| `find_block_intersecting_pages` | 23 | Find all page indices that this block intersects with. |
| `is_block_in_visible_portion` | 42 | Check if block intersects with the visible portion of the page. |
| `get_first_visible_block` | 57 | Get the first visible block in webtoon mode. |
| `convert_block_to_visible_coordinates` | 88 | Convert block coordinates from webtoon scene space to visible image space. |
| `filter_and_convert_visible_blocks` | 137 | Filter blocks to visible area and convert their coordinates to visible image space. |
| `restore_original_block_coordinates` | 201 | Restore original scene coordinates to blocks and clean up temporary attributes. |
| `is_text_item_in_visible_portion` | 219 | Check if text item intersects with the visible portion of the page. |
| `find_text_item_page_index` | 239 | Find which page index this text item belongs to based on its position. |
| `get_visible_text_items` | 254 | Get text items that are currently visible in webtoon mode. |
| `convert_bboxes_to_webtoon_coordinates` | 289 | Convert bounding boxes from visible image space back to webtoon scene space.; ถอด Webtoon |
