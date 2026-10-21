# P0 retained native OCR evidence

13 October 2026. This is a decoded RGB8 → crop → native preprocessing → ONNX
encoder/autoregressive decoder → final-text proof, not full G3/G4/G7 acceptance.
Implementation: [ocr spike](../../rust/spikes/ocr/README.md). The subsequent Paddle
checkpoint proves supplied rectangle-line recognition for all six retained CPU
routes. The14 October native DB/quad follow-up below extends those routes while
retaining models and exact behavior; complete corpus/application/device gates
remain open.

## Actual factory and runtime contract

`modules/ocr/factory.py` defaults to ONNX and selects `MangaOCRMobileONNXEngine`
for Default/Japanese and Auto's Japanese bucket. The older Manga base/int8 and
Pororo paths are not silently substituted. The mobile engine is CPU-only even
when the settings request GPU. Its cached encoder/init/step/vocab were present
before this work, and all four hashes matched `ModelDownloader.registry`.

| Artifact | Bytes | SHA256 |
|---|---:|---|
| encoder.onnx | 17,070,003 | `d1fb455a07c1508cc56a4f4e15e2ed74aca9a4d78fd220ecc0ff39625d67e1b3` |
| decoder_init.onnx | 24,875,052 | `612f97e22848620fb36fcac611467689cb4213d91f2d84f6a19042ad57d475f1` |
| decoder_step.onnx | 22,776,797 | `a244b814a3a669190f9eae737960997633597cfa055fa186347e872bee834bc9` |
| vocab.txt | 37,193 | `879d9a69df070dbdf143f64bb3daf73d367741980f18a2f6d08a12e68a598a11` |

Installed model input/output metadata was inspected directly. Encoder input is
f32 `[1,3,224,224]`, hidden output `[1,196,256]`. Init inputs are hidden plus i64
`[1,1]` token, outputs logits `[1,9415]`, self K/V slices `[4,1,4,1,64]` and cross
K/V `[4,1,4,196,64]`. Step adds position IDs, fixed self caches
`[4,1,4,256,64]` and cross caches; output is logits plus one self K/V slice.
Native code validates names/shapes and finite values using pinned ort rc.10 APIs.

Start token is 2, end 3, IDs below 5 are skipped in vocabulary decoding. Argmax
ties pick the first index. Position is `min(cache_len+1,127)`; each generated token
updates its correct layer/head/cache slot, and generation caps at 256 tokens.
Postprocessing matches installed jaconv h2z and current source filters, including
existing mojibake patterns and first-kana-run semantics. An independent 20-case
Python golden covers these rules. Native runtime is ONNX Runtime 1.30.0, release
build commit `f2c39fe2f`; native and oracle build-info strings match exactly.

Stable caller block IDs and crop boxes return unchanged in request order. The
existing mobile engine uses valid `xyxy` directly (bubble fallback is chosen by
the caller); no expansion or clipping is invented. Invalid bounds return explicit
empty/invalid-crop records. Project/page state is not mutated. Errors fail rather
than reproduce Python's swallowed exception and successful-looking empty text.

## Executed parity and limits

`build/native-manga-03/report.json` passed after final production changes, repeating
run 02. **7 cases / 11 block records / 7 valid crops / 4 invalid crops** matched
f32 preprocessing exactly, every generated token ID, end/limit state, final text,
crop geometry and stable IDs. There are no numeric tolerances in this oracle.

| Case | Token count including start | End reached | Result |
|---|---:|---|---|
| Japanese wide synthetic | 10 | yes | exact |
| Japanese vertical synthetic | 4 | yes | exact |
| Colored ASCII synthetic | 19 | yes | exact |
| Blank 1×2 crop | 4 | yes | exact |
| High-contrast offset crop | 256 | no, capped | exact |
| Midnight-00 bounded top crop | 256 | no, capped | exact |
| Midnight-01 bounded top crop | 4 | yes | exact |

The capped cases exercise long cache updates and position saturation. Matching a
hallucinated or filtered empty reading is parity, not OCR quality approval. This
tiny corpus does not establish all manga typography, scripts or full chapters.
The natural fixtures were decoded by Python before native RGB processing; native
JPEG/PNG/WebP import is intentionally left to the shared native raster adapter.

Initial Manga checks: format, **6 Rust tests**, Clippy warnings denied, release build,
**8 Python oracle tests**. Oracle negatives reject text/tokens/IDs/boxes/end-state
and one-float preprocessing drift. Four actual malformed native requests
(overflow-sized dimensions, traversal, duplicate IDs, wrong RGB length) returned
exit 1 with no published result (`build/native-manga-errors-01/report.json`).

Explicit buffers: page RGB ≤64 MiB, dimensions ≤16384, ≤128 blocks, one crop at a
time; self caches total 2 MiB and cross caches ~1.53 MiB, fixed image/hidden/logit
buffers. ORT sessions/model weights/arenas and process RSS are not thereby bounded
or benchmarked. Timing fields exclude session startup and prove no speed claim.
This standalone executable has no production supervisor/cancellation integration;
G8 should use the established native helper ownership seam before app integration.

## Paddle rectangle-line checkpoint

Auto's non-Japanese buckets and explicit Default languages select these actual
Paddle recognition models; Japanese `text_free` blocks exceeding 30% page height
or 50% width override MangaOCR to Paddle `ja`, also v6 small. They remain in scope.

| Route | Model | Inspected output classes | Native proof here |
|---|---|---:|---|
| Chinese / Japanese override | PP-OCRv6_small_rec | 18,710 | rectangle lines, both routes |
| English | en_PP-OCRv5_rec_mobile_infer | 438 | rectangle lines; cache provenance caveat below |
| Korean | korean_PP-OCRv5_rec_mobile_infer | 11,947 | rectangle lines |
| Latin bucket | latin_PP-OCRv5_rec_mobile_infer | 504 | rectangle lines |
| Cyrillic/Russian bucket | eslav_PP-OCRv5_rec_mobile_infer | 519 | rectangle lines |

Direct installed CPU-session metadata shows dynamic batch/width, three channels,
48-high recognition inputs (v5 height metadata is symbolic), CTC output and local
dictionary files. All current hashes match the registry. Actual source additionally
requires BGR normalization, exact-width recognition buckets, line/quad cropping,
vertical rotation, Japanese small-line filtering, CTC blank/repeat/space policy,
and DB detector contours/unclip geometry for blocks without text lines. DB mobile
input/output are dynamic f32 NCHW and `[N,1,H,W]`. GPU/device support remains separate.

Native supplied rectangle lines preserve block IDs, request order and original
block/line geometry. Coordinates use Python ties-to-even rounding then page
clipping; empty crops are dropped. The actual line-mode whole-block fallback and
vertical heuristic are preserved. Tall vertical rectangle crops rotate 90 degrees
counterclockwise before recognition. Shared Pillow-compatible Lanczos resize
produces 48-high RGB crops; native converts to BGR, normalizes f32 `/255`,
`(x-.5)/.5` and zero-pads to the source's exact width buckets. Native batches the
entire bucket, matching source behavior rather than silently splitting it. CTC
preserves blank/repeat/control-token/trailing-space behavior, greedy tie order
and mean confidence. Japanese filtering records skipped-small-text metadata;
retained language joining and normalized script suffixes match source rules.

`build/native-paddle-04/report.json` contains **24 Paddle cases, 36 valid lines,
30 block records**, across explicit `paddle-ja/ch/en/ko/latin/ru`. Every comparison
requires exact preprocessing f32, raw ONNX output f32, confidence, text, IDs,
clipped geometry, rotation and target width. Cases cover colored multilingual
horizontal text, banker rounding, clipped/empty lines, vertical rotation,
Japanese small-line removal, high-contrast unequal width buckets and six bounded
natural crops. Artifact hashes and runtime build strings are checked against the
installed Python development oracle. All installed outputs were probabilities;
unverified raw-logit softmax exports fail explicitly. Matching empty or poor model
readings is parity evidence, not quality acceptance. Same CPU/runtime/cache
evidence does not establish different exports or GPU devices.

The unchanged Manga corpus also passed again: seven cases, eleven blocks,
seven valid crops, four invalid crops. Final checks: **9 Rust tests**, format,
Clippy with warnings denied, release build and **13 Python oracle tests**.
Oracle negatives reject one-float logit drift, confidence, target width,
rotation and crop geometry independently. The oracle forbids downloader calls,
uses registry paths directly and never prepares native inputs through Python;
the native executable starts at decoded RGB8 and performs crop through text.

`build/native-paddle-errors-01/report.json` records six actual exit-1 runs with
no published result: missing lines/DB, quad perspective, width >2048, >128 valid
lines, conservative output-allocation budget and absent artifact. Reproducible
diagnostic checks are also included in the `--paddle` oracle.

Explicit bounds are 128 valid lines, width 2048 and 64 MiB combined prepared
tensors/raw output. Before inference, the conservative bound
`batch * target_width * (dictionary_length + 2) * 4 <= 64 MiB` can reject workloads
the current Python engine accepts. ORT model/session arenas and process RSS are
not globally bounded. Final app budget policy, cancellation, crash supervision,
revision handling and full-chapter performance remain G8 work.

Requests with no supplied lines fail because native DB contour/unclip/order is
absent; quads fail instead of rectangular approximation. Those branches depend
on source mahotas/NumPy contours, min-area rectangles, filled-polygon scoring,
pyclipper offsets, block assignment/reading order, and NumPy homography/Pillow
bicubic perspective sampling. Existing Rust library research is underway before
further custom geometry. Automatic factory/script routing and shared raster
integration are application work; explicit routes here do not complete G3/G4.
Native JPEG/PNG/WebP import is not proved by Python-decoded natural fixtures.
Artifact/device licensing, packaging and clean-machine no-Python checks remain G7.

Read-only upstream inspection at this checkpoint confirmed
[rapid-ocr-rs exports](https://github.com/mg-chao/paddle-ocr-rs/blob/main/src/lib.rs)
include `RapidOcr`, `RunOptions`, `VisionBackend` and a float quadrilateral type.
This is a reuse candidate, not evidence its geometry matches Moxzk.
[Koharu's Manga module](https://github.com/koharu-rs/koharu/blob/main/crates/koharu-ml/src/manga_ocr/mod.rs)
loads Torch/safetensors for a different pinned Manga artifact and processor;
it cannot replace the current Mobile ONNX artifacts without a separate parity
decision. No dependencies, models or geometry were replaced following inspection.

## Geometry reuse probe: actual negative evidence

An isolated [ocr-reuse probe](../../rust/spikes/ocr-reuse/README.md) extracted the
private rapid-ocr-rs 0.7.0 DB/vision modules from commit
`8d4a04c413074fb1457b8e506d4cc005cc6d32c3`, preserving its Apache-2.0 license
and file hashes. No production algorithm was replaced. The native probe begins
at RGB8, constructs detector tensors and runs the actual cached v5 mobile model
through dynamic ORT rc10 CPU. Downloader/provider selection code is excluded.
Separate identical-map checks isolate geometry from preprocessing/inference.

`build/native-ocr-reuse-01/report.json` records the following failures; a completed
measurement run is **not a parity pass**:

| Stage | Measured difference |
|---|---|
| Integer axis quad | 5,134 RGB values differ; maximum 1 |
| Fractional axis quad | 21,138 RGB values differ; maximum 146 |
| Skew perspective quad | source 66×213 versus upstream 65×212 |
| Vertical quad | source 45×155 versus upstream 154×44 |
| DB preprocessing, real model input | 414,711 f32 values differ; maximum 0.46274513 |
| DB model output after differing preprocessing | 225,131 f32 values differ; maximum 1 |
| DB model output with identical native input in Python ORT | exact |
| DB postprocess, identical real source map | quads exact; score maximum drift 0.00498837 |
| DB postprocess, identical two-region synthetic map | quad maximum drift 2; scores also differ |

Eight actual native recognitions of reused crops (four quads × Japanese v6 and
English v5) all differ in preprocessing and raw output; two English final texts
also differ. Other matching text does not hide raw evidence. Five identical-map
fixtures cover actual detection, rectangle, hole, two regions and image boundary;
only the hole fixture matched both quads and scores exactly. Fixtures and PNG
crop comparisons are retained in the report directory. Those model artifacts
and CTC dictionaries are unchanged and pinned by the development oracle.

Source inspection explains several failures: the candidate uses OpenCV fixed
1/32 cubic sampling, coefficient -0.75, replicated borders, truncating dimensions
and an axis-crop shortcut. Moxzk uses ceil dimensions, inverse NumPy homography
and Pillow bicubic transform, then its own vertical rotation. DB candidate
OpenCV-style filled polygons and ordered contours also differ from Moxzk's
mahotas polygon fill and NumPy geometry. Scores must match even when final
rounded boxes coincide. This candidate is therefore not adopted wholesale.

The first build failed on clipper-sys's hardcoded libstdc++ versus LLVM libc++.
An ignored development-only copy fixes the C++ link recipe; the second build
passed. The executable adds `libc++.dll`, which requires a separate packaging
decision and notices if eventually shipped. Neither this C++ dependency nor
the candidate's unsafe optimizations have been accepted into production OCR.
The oracle disables `ModelDownloader.get/ensure` and uses registry paths; no
weights were downloaded in this probe. The cached detector was one of the three
earlier unintended downloads and remains **not preexisting-cache evidence**.

The next focused candidate is the crop module of pure-onnx-ocr 0.3.1, commit
`59a6c2c33c72e4dc8e7e5500f544d6674b0e6643`. Its manifest declares Apache-2.0
but the inspected checkout contains no LICENSE/NOTICE file; final distribution
verification remains open. Its crop adapter uses imageproc projection/bicubic,
truncates dimensions and rotates vertical crops. Tract inference is excluded;
`build/native-ocr-reuse-pure-01/report.json` now records the actual crop-only
comparison. Integer axis crop still differs in 5,134 values by maximum 1;
fractional crop is 50×200 versus source 51×201; skew is 65×212 versus 66×213;
vertical rotates correctly but is 44×154 versus 45×155. All eight recognition
tensor/raw-output comparisons differ and two English readings differ. Thus this
second candidate also fails direct adoption. Its DB implementation was inspected
only: imageproc contours, contour-area filtering, `>=` threshold and i_overlay
offsets differ from Moxzk; no tract or second DB backend was built.

Rapid rerun `build/native-ocr-reuse-02/report.json` retains the same stage
findings after adding crop-only candidate and input guards. Release build and
format pass, and **15 Python oracle tests** pass, including shape-versus-value
drift and one-ULP rejection. These supplement the previous verified recognition
checks; this experimental crate has no new Rust unit-test pass claim. Extracted
unsafe/FFI code and their packaging/production review remain open.
Four actual probe guard failures (zero dimensions, wrong RGB length, invalid
quad and excessive detector-resize aspect) returned exit 1 without a result in
`build/native-ocr-reuse-guards-01/report.json`. Clippy initially rejected five
constant-chunk loops and a redundant `into_iter`; equivalent array-chunk APIs
and the redundant iterator removal correct those without weakening a lint.
Final post-correction reports are `build/native-ocr-reuse-final/report.json`
(20 stage measurements plus four real guard failures) and
`build/native-ocr-reuse-pure-final/report.json` (12 stage measurements plus four
guards). Both retain the negative findings above. Format, locked/offline release,
Clippy all-targets/all-features with warnings denied and 15 Python tests passed.
This validates the experimental measurement harness; it does not promote the
rejected geometry into an OCR parity pass.

The source fill/scoring and min-area/unclip stages remain candidates for small,
measured adaptations; these negatives do not justify substituting different
models, changing tolerances or accepting different OCR readings. Full no-lines
block assignment/reading-order and quad paths were incomplete at that upstream
substitution checkpoint. The later native adaptation below is a separate proof.

## Native DB/quad adaptation —14 October

The native OCR spike now shares the proven contour adapter and retained exact
resampler. It applies Moxzk's actual float64 minimum rectangle, mahotas polygon
coverage/float32 reduction, Clipper rounded unclip, NumPy float32 crop dimensions,
Pillow perspective sampling and containment/adaptive reading-order policies.
No neural runtime/model/dictionary is substituted.

An exact small-matrix seam uses explicitly supplied, hash/version/ILP64/export-
checked OpenBLAS0.3.34.106.0 (`scipy_dgesv64_`) with one thread and bounded8x8/3x3
matrices. It does not execute NumPy/Python. The first nalgebra crop still differed
by1pixel level at integer boundaries; source NumPy DGESV floating-point residuals
explain that result. The exact native DLL seam passed5 crop,6 score and30 retained
recognizer comparisons; seven DB maps and21 actual detector stage comparisons
also passed independently. Failed upstream/nalgebra evidence remains preserved.

Final application-level CPU flow at `build/native-paddle-flow-04/report.json`:
**12/12 no-lines/quad cases across all six retained routes,4/4 actual error guards**.
Detected quads, preprocessing, raw probability/logits, final multi-block text,
reading order and stable IDs are exact. Invalid quads are skipped as the reference
does. Missing/wrong LAPACK, missing detector and a genuinely oversized output
batch publish no `result.json`. Native15 tests, strict Clippy/fmt and locked release
passed. The supplied rectangle/Manga protocol remains compatible without a
LAPACK field; DB/quad requests explicitly require that artifact.

Post-integration regression at `build/native-ocr-after-db-02/report.json` passed
five synthetic Manga cases,18 supplied-rectangle cases and six actual diagnostics.
Historical natural-image7/24-case reports retain their own scope/hashes.
The old output guard estimated one frame per input pixel; pinned retained graphs
emit at most ceil(width/8). Four320px Japanese lines fit the unchanged64MiB cap.
The strict negative fixture now uses24 lines, which exceed it. The old failure is
retained rather than restoring an incorrect arbitrary four-line restriction.
An intermediate flow oracle also failed decoding Japanese JSON with Windows'
default encoding; explicit UTF-8 corrected the oracle without changing outputs.

Native asset decoding/import and editor apply/cancel/session budgets remain
separate. ORT internal arenas, Clipper libc++ and pinned OpenBLAS CPU/runtime
packaging, wider geometry/language/quality corpus, GPU routes and clean-machine
no-Python acceptance still need their full gates. Prior downloader provenance
below remains applicable; this continuation fetched no weights or live APIs.

## Errors and scope breach recorded

During initial Paddle inspection, `ModelDownloader.file_path_map` was mistakenly
treated as read-only. It internally calls `get` and fetched three previously
missing files: `en_PP-OCRv5_rec_mobile_infer.onnx`, `ppocrv5_en_dict.txt`, and
`ch_PP-OCRv5_mobile_det.onnx`. This violated the no-weight-download constraint.
These files are **not preexisting-cache evidence** and their original absence is
a retained-artifact installation gate. The parent was informed; cache files were
not deleted. Subsequent inspection uses registry paths only. The Manga oracle
checks preexisting hashes, avoids constructor downloader calls and makes `get`/
`ensure` fail explicitly. No online OCR/translation inference was called.

Other corrected failures: String/&str runtime-info mismatch; Clippy op_ref
warnings; a missing Meiryo font caused initial oracle setup failure (run 01),
corrected to installed MS Gothic. No failure was counted as a successful run.
The Paddle crop unit test initially assumed Lanczos preserved edge pixels;
installed Pillow reproduced overshoot and supplied an independent exact golden.
Clippy found unused imports, type complexity and loop style, corrected before
final checks. Paddle oracle run 02 failed on calling `stat().st_size` as a method;
the property access was corrected and runs 03/04 passed. No downloads occurred
during this Paddle continuation.
Artifact/export redistribution rights, final dependency notices, clean-machine
no-Python validation, complete corpus and application job integration remain open.
