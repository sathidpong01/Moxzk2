# Reusable Rust implementations for the migration

Checked **2026-10-13**. The **original source search** was research only: no packages, repositories, models or runtimes were installed and no inference or live translation calls were made during that search. Subsequent native experiments are recorded separately below; those experiments did fetch development source/dependencies and run local inference. This documentation update only reads local evidence and primary web sources. It does not select a toolkit or close a parity gate. It follows [USAGE_SCOPE.md](USAGE_SCOPE.md), [PLAN.md](PLAN.md) and [PROGRESS.md](PROGRESS.md): preserve retained engines/artifacts and editable projects, ship no Python runtime, and prove behavior against the existing application. Native C/C++ DLLs are allowed by that direction.

The original manifest snapshot pinned `ort=2.0.0-rc.10`, `image=0.25.10`, `turbojpeg=1.5.1`, `parley=0.11.1` with `complex-scripts`, `swash=0.2.6`, `skrifa=0.37.0`, `eframe=0.36.2`, and Windows bindings `0.62.2`. These were observations from `rust/spikes/{vision,text}/Cargo.toml`; neither manifest changed during the source search. The earlier “25-test translation checkpoint” is historical, not current status: subsequent provider/context work is recorded in [P0_TRANSLATION.md](P0_TRANSLATION.md). This research note does not aggregate separate test suites into one migration acceptance result.

## Decisions to make before further custom algorithms

| Rank | Candidate | Recommended use | Boundary |
|---|---|---|---|
| **Conditional probe** | `opencv-rust`, only `imgproc` | A boundary whose reference actually uses matching OpenCV operations | Moxzk OCR geometry uses imkit/mahotas/pyclipper/Pillow; OpenCV is not automatically its reference. Build/ABI/packaging remain unproved |
| **Borrow selected plumbing; reject direct geometry swap** | `mg-chao/paddle-ocr-rs` pinned source | PP5/PP6 configuration/CTC/runtime reference; possible individually measured geometry adaptation | ORT dependency fits, but actual DB/crop/tensor/text comparisons fail; keep retained models and current proven preprocessing |
| **Reference only for measured crop path** | `pure-onnx-ocr` | Model/dictionary/CTC and separated postprocessing source | Crop-only native experiment fails exact parity; full engine uses tract and was not imported |
| **Measured raster reuse for fixed fixtures** | Narrow native QtGui text/raster bridge; CXX/CXX-Qt available separately | Preserve actual Qt layout and painter behavior without Python | Official Qt6.11.2 MSVC C ABI bridge passes strict 12/12 pixels. Arbitrary styles/transforms/editor/physical IME and full G1 remain open |
| **Measured partial reuse** | `imageproc` contours plus small Moxzk border-selection policy | Ordered binary-mask contour bounds | Raw library 7/15; adapter 33/33 exact. This does not prove HD Crop/inference or Paddle floating quads |
| **Keep existing exact path** | Current Pillow-derived native resampler | Required bilinear/bicubic/Lanczos preprocessing | No inspected crate establishes Pillow-exact bytes across current corpus |
| **Study selected source** | Koharu and XianScan | Existing native manga application algorithms and adapter patterns | Import neither complete application nor unrelated model choices/runtime stack |

“Adopt” here means an integration recommendation subject to fixture checks. “Probe” means useful verified API/source exists, but integration/build/behavior remain unverified. “Reject” below means reject as a replacement for the retained behavior, not that the project lacks other uses.

## Actual follow-up evidence, separate from the source search

| Follow-up | Measured status | Evidence and remaining scope |
|---|---|---|
| Retained Manga/Paddle native recognition | Existing checkpoint retained | Manga seven cases; Paddle six routes, 24 cases/36 valid lines, exact tensors/text/geometry. Rectangle-line path only; no-lines DB/quad remains incomplete. [P0_OCR](P0_OCR.md) |
| rapid-ocr-rs 0.7.0 geometry | **Direct substitution rejected** | Pinned `8d4a04c413074fb1457b8e506d4cc005cc6d32c3`; 20 stage measurements and four real guard failures. [Final report](../../build/native-ocr-reuse-final/report.json), [source/notice manifest](../../rust/spikes/ocr-reuse/SOURCE_MANIFEST.json) |
| pure-onnx-ocr 0.3.1 crop module | **Direct substitution rejected** | Pinned `59a6c2c33c72e4dc8e7e5500f544d6674b0e6643`; 12 stage measurements and four guards. No tract inference imported. [Final report](../../build/native-ocr-reuse-pure-final/report.json) |
| Native MSVC Qt text bridge | **12/12 fixed fixtures strictly pixel-exact; final checkpoint confirmed** | Official Qt6.11.2 C ABI bridge, restricted-PATH run, Rust format/test/Clippy/release and four Python tests pass. [P0_TEXT](P0_TEXT.md), [native bridge](../../rust/spikes/qt-text/README.md), [Tahoma](../../build/native-qt-msvc-compare-tahoma-03/comparison.json), [Layiji](../../build/native-qt-msvc-compare-layiji-03/comparison.json), [MN Kha](../../build/native-qt-msvc-compare-mnkha-03/comparison.json). Arbitrary page styles/transform/clipping/editor/physical IME and complete G1 remain open |
| imageproc 0.27 ordered mask bounds | **33/33 exact after local policy adapter; raw 7/15** | Root's expanded report covers thin/one-pixel images, varied densities, checkerboards/stripes. Unchanged library contour tracing plus first-edge/background border selection; [mask reuse spike](../../rust/spikes/mask-reuse/README.md). HD Crop/inference/production budgets and real cleaning remain pending |

Rapid's integer axis crop changed 5,134 RGB values by at most one; fractional
crop changed 21,138 values by up to 146. Skew dimensions were 65×212 versus
source 66×213, and vertical orientation/dimensions differed. Its real cached DB
preprocessing changed 414,711 f32 values (maximum 0.46274513) and detector output
changed by up to 1. Feeding the identical native tensor through Python ORT gave
**exact detector output**, isolating the runtime from preprocessing drift.
Identical source probability maps still produced score drift up to 0.00498837
and a two-pixel quad difference on the two-region fixture. All eight Japanese/
English reused-crop recognition tensors/logits differed; two English texts
differed. These are negative measurements, not failed model-quality expectations.
[Stage evidence](../../build/native-ocr-reuse-final/report.json).

Pure's crop-only experiment also changed the integer pixels and truncated
fractional/skew/vertical dimensions. All eight recognition comparisons differed
in raw evidence; two English texts differed. Its broader DB implementation was
only inspected, including the separate Paddle-box API; the generic contour
path was not silently treated as a full Paddle implementation.
[Crop-stage evidence](../../build/native-ocr-reuse-pure-final/report.json).

The geometry harness passed format, locked/offline release, Clippy with warnings
denied and 15 Python evidence tests. Four actual malformed/budgeted requests per
final report failed without publishing results. These validate measurements,
not acceptance of rejected geometry. Licensed extraction preserves Rapid's
Apache-2.0 notice; Pure declares Apache-2.0 in its manifest but the pinned checkout
has no LICENSE/NOTICE file. The development-only clipper GNU/LLVM link fix adds
`libc++.dll`, leaving packaging work. No models were downloaded during these
follow-up probes; the detector's earlier unintended fetch and original absence
remain explicitly recorded in [P0_OCR](P0_OCR.md).

The most focused OCR reuse opportunity is to preserve working ORT, retained
artifacts and exact Lanczos preprocessing, then compare contour/min-area/unclip
individually while keeping Moxzk's mahotas fill/score reductions, ceil crop sizes,
Pillow perspective sampling and block assignment/order policy. Generic OpenCV
compatibility does not establish those behaviors. The successful mask-bounds
adapter shows how a small local policy can reuse an established algorithm;
it supplies no evidence for OCR floating geometry.

## PaddleOCR adapters and geometry

The real repository [mg-chao/paddle-ocr-rs](https://github.com/mg-chao/paddle-ocr-rs) now has a manifest named `rapid-ocr-rs` **0.7.0**, Apache-2.0, with ORT rc10, image 0.25, imageproc 0.25, geo-clipper 0.9, and optional OpenCV 0.94 `imgproc`. Windows enables DirectML; defaults enable ORT binary download/copy. This is unusually close to the current spike dependencies. Its manifest's new `mg-chao/rapid-ocr-rs` repository URL returned 404 during this audit, while the old repository/source remained readable: resolve release/source identity before depending on it. [Manifest](https://raw.githubusercontent.com/mg-chao/paddle-ocr-rs/main/Cargo.toml).

Inspected public configuration contains PP-OCRv4/v5/v6, mobile/server/tiny/small/medium, Japanese/Korean/Thai and other recognition choices, explicit local `model_path`/`rec_keys_path`, `allow_download`, BGR/RGB buffers, CPU/CUDA/DirectML/CANN preference and `fail_if_provider_unavailable`. These are actual fields, not proof that every combination works. Defaults permit downloads and unavailable-provider fallback, so the parent must set both policies explicitly. [Configuration source](https://raw.githubusercontent.com/mg-chao/paddle-ocr-rs/main/src/config.rs).

Public exports include `RapidOcr`, `RapidOcrEngine`, `RunOptions`, stage results/timings and floating `Quad`. Geometry modules are private, so selective reuse may require a small upstream change or a documented licensed extraction instead of importing private functions. [Library exports](https://raw.githubusercontent.com/mg-chao/paddle-ocr-rs/main/src/lib.rs). Its vision source dispatches between pure Rust OpenCV-style linear resizing and native OpenCV. It does not claim Pillow compatibility. [Resize backend](https://raw.githubusercontent.com/mg-chao/paddle-ocr-rs/main/src/vision/image_backend.rs).

[pure-onnx-ocr 0.3.1](https://docs.rs/pure-onnx-ocr/latest/pure_onnx_ocr/) exposes DB detection, CTC decoding/dictionaries, quad cropping, minimum-area quads, unclip and scaling stages, and Paddle `inference.yml` loading. Its repository explicitly advertises PP5 and PP6 ONNX exports and gives a **2026-10-08** revision date; that is evidence of recent development, not production maturity. [Repository](https://github.com/siska-tech/pure-onnx-ocr). Its Apache-2.0 manifest requires Rust1.91, tract-onnx/linalg0.23, ndarray0.17, i_overlay4.1.1, image0.25 and imageproc0.25; default matrix multiplication uses Rayon. No ORT DLL is needed for that engine, but adding the entire crate adds another inference engine and thread budget. Windows GNU compilation/operator support were not tested here. [Manifest](https://raw.githubusercontent.com/siska-tech/pure-onnx-ocr/develop/Cargo.toml).

Source contains both a generic contour path and a specifically named Paddle box path: do not accidentally compare the generic path to Paddle's DB boxes. Generic processing uses outer contours/area filtering, maximum-candidate sorting and `>=` threshold; default scaler rounds to two decimals and unclip uses i_overlay. The Paddle box path separately documents strict `>` threshold, minimum side, box scoring, rectangular unclip and minimum-area reconstruction. This is exactly why API-level advertised compatibility needs stage-by-stage tests. [Postprocessing source](https://raw.githubusercontent.com/siska-tech/pure-onnx-ocr/develop/src/postprocessing.rs).

`ocrs` is a genuine Rust OCR library, but its own README says recognition is **Latin alphabet only** and early preview. Reject it as replacement for Moxzk Japanese/Korean/Thai Paddle/MangaOCR; its MIT/Apache2 source remains a possible geometry/layout reference. [ocrs](https://github.com/robertknight/ocrs). `rten` supports ONNX and is end-to-end Rust, but currently CPU-only, with partial f16 support and operator limits; replacing ORT would introduce another model/kernel/device equivalence gate. [RTen source](https://raw.githubusercontent.com/robertknight/rten/main/README.md). `zibo-chen/ocr-rs` is real and advertises Paddle v4/v5/v6 plus Thai, but uses MNN model artifacts: retain as reference, reject a silent ONNX→MNN replacement. [Repository](https://github.com/zibo-chen/ocr-rs).

**Small probe:** use the exact retained detector/recognizer/dictionary files, no downloader. Compare decoded pixels → normalized tensors → score maps/logits → ordered contours/quads → perspective crop pixels → CTC token IDs/text. Include touching blobs, holes/nested contours, rotated fractional boxes, near-threshold probabilities, tiny/empty contours, repeated CTC tokens/blanks and mixed-language dictionaries. Configure existing CPU ORT/runtime explicitly first; measure provider fallback separately. A successful new PP6 sample does not establish old PP5 artifact parity.

## OpenCV versus pure Rust image operations

The maintained Rust OpenCV binding's current docs show **0.101.1** and expose `find_contours`, `min_area_rect`, `get_perspective_transform`, `warp_perspective`, morphology and polygon filling through `imgproc`. Reusing those native functions is the strongest candidate for preserving existing cv2 semantics. [API](https://docs.rs/opencv/latest/opencv/imgproc/index.html). The MIT binding supports Windows, requires OpenCV and clang/libclang, and supports OpenCV4/5 (3.4 deprecated). [Binding source/README](https://github.com/twistedfall/opencv-rust). Official installation notes cover Windows vcpkg/Chocolatey and manual paths, and require an installed native library. Static linking is explicitly tested at least on Linux; do not read that as verified Windows GNU support. [Install source](https://raw.githubusercontent.com/twistedfall/opencv-rust/master/INSTALL.md).

**Inference from the original search:** at a boundary that actually uses OpenCV, a minimal core/imgproc build with matching version may be cheaper to validate than reproducing numerical geometry. This does not establish Moxzk's imkit/mahotas/Pillow parity; the follow-up experiments above reject that blanket inference. The cost is additional native DLLs, a C++ compiler/headers, build time, ABI matching and clean-machine staging. Actual size was not measured; do not quote wheel size as Rust package cost. Python cv2's extension DLL is not a reusable stable C++ SDK. Existing LLVM-mingw/MSVCRT linkage does not prove compatibility with prebuilt MSVC or GCC OpenCV libraries.

`imageproc` **0.27.0** offers contours, connected components, morphology and projective transformations. [API](https://docs.rs/imageproc/latest/imageproc/). `Projection::from_control_points` provides the four-point projective transform API. [Projection docs](https://docs.rs/imageproc/0.27.0/imageproc/geometric_transformations/struct.Projection.html). However, inspected `min_area_rect` source floors/ceils output corners even for floating inputs, and convex-hull orientation converts points to i32. Empty inputs panic. That makes it a poor unconditional substitute for OpenCV floating quads; use validated domains or checked wrappers. [Geometry source](https://raw.githubusercontent.com/image-rs/imageproc/master/src/geometry.rs). Its MIT manifest uses image0.25 and current optional feature groups; disable unnecessary text/FFT/display features for a vision-only probe. [Manifest](https://raw.githubusercontent.com/image-rs/imageproc/master/Cargo.toml).

For HD Crop, the actual Moxzk reference is `modules/utils/inpainting.py:boxes_from_mask` → `imkit/analysis.py:find_contours`, whose documentation describes approximately `RETR_LIST`/`CHAIN_APPROX_NONE` semantics. Koharu's external-contour path is therefore not a drop-in policy. Compare observed contour bounds/order/hierarchy and overlap paste order, including holes and nested regions; do not silently choose `RETR_EXTERNAL`. Retained Paddle also uses imkit/mahotas geometry, rounded pyclipper unclip and a Pillow bicubic perspective sampler rather than a uniform cv2 pipeline. Native OpenCV remains a reuse candidate, with numeric comparisons required at each differing boundary. Binary distance-based morphology is not automatically equivalent to every kernel/border rule. Prefer established contour/clip/warp algorithms while keeping Moxzk margin/paste/ordering policy local.

## Pillow-exact resizing

The existing native `vision/src/resample.rs` explicitly references Pillow12.3.0 and already retains intermediate u8 rounding/clipping. This remains justified compatibility code. Pillow's actual source normalizes filter coefficients into fixed-point integers, rounds signed weights, and rounds/clips each separable pass. Matching filter names is insufficient. [Pillow resampling source](https://raw.githubusercontent.com/python-pillow/Pillow/main/src/libImaging/Resample.c).

`fast_image_resize` is a real SIMD library supporting RGB/gray/alpha formats and nearest/bilinear/bicubic/Lanczos, with optional Rayon and no implicit linear-color conversion. Its README supplies speed comparisons, not Pillow byte-equivalence. [Official README](https://raw.githubusercontent.com/Cykooz/fast_image_resize/master/README.md). Its inspected U8 coefficient normalizer chooses precision from the largest weight and stores i16 coefficients; this differs from Pillow's coefficient representation. That is a source-level reason to demand numeric proof, not a measured assertion that every output differs. [Normalizer source](https://raw.githubusercontent.com/Cykooz/fast_image_resize/master/src/convolution/optimisations.rs). Its repository is MIT/Apache2. [Repository](https://github.com/Cykooz/fast_image_resize).

`pic-scale` is a real pure Rust scaling library with SIMD and Apache2/BSD3 notices. It is an optimization candidate, not verified Pillow parity. [Repository](https://github.com/awxkee/pic-scale). No inspected public source establishes a drop-in exact Pillow bilinear/bicubic/Lanczos API for Moxzk's current preprocessing. Keep existing exact resampling; optional performance probe compares each RGB/gray byte on down/up/mixed scaling, prime/odd dimensions, negative-lobe high contrast and edge impulses, and all requested filters. Compare scalar and SIMD output too. Do not substitute gamma-correct resizing for the existing owner's pixel policy.

## Existing native manga apps and model ports

**Koharu is a substantial existing Rust manga translation application**, not merely a Rust GUI around Python. Current first-party README lists native OCR/inpainting/typesetting and Windows builds; MIT/Apache2 licensing applies to its code. [Repository](https://github.com/koharu-rs/koharu). Current workspace manifest is **0.83.5**, image0.25.10/imageproc0.27 with custom Torch/llama/diffusion runtime crates and Tauri/CEF frontend dependencies. Importing the complete application would add unrelated scope and major build/runtime cost. [Workspace manifest](https://raw.githubusercontent.com/koharu-rs/koharu/main/Cargo.toml).

Its current MangaOCR loads pinned safetensors plus config/vocabulary into `koharu_torch`; it is **not a ready adapter for the retained Mobile ONNX encoder/decoder**. [Model module](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/manga_ocr/mod.rs). Its Rust processor implements vocabulary validation, special-token removal, `##` cleanup, whitespace/dot normalization and halfwidth-to-fullwidth handling: useful reference to reduce custom decoding, subject to exact token fixtures and model-specific behavior. [Processor](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/manga_ocr/processor.rs).

LaMa and AOT likewise use Torch and pinned safetensors, not the retained ONNX artifacts. [LaMa module](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/lama/mod.rs), [AOT module](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/aot_inpainting/mod.rs). LaMa preprocessing contains IOPaint-referenced HD Original/Resize/Crop orchestration, external mask contours, margins, modulo padding and mask composition; it uses fast_image_resize CatmullRom. Study crop orchestration, but preserve our proven Pillow path and model artifact instead of copying the whole runtime. [LaMa processor](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/lama/processor.rs). AOT's separate processor is available for max-side/pad/composition comparison. [AOT processor](https://raw.githubusercontent.com/koharu-rs/koharu/main/crates/koharu-ml/src/aot_inpainting/processor.rs).

**XianScan** is another actual Rust+ONNX comic pipeline/server. Its first-party README claims no Python environment and shows Windows deployment. Primary-source recheck also confirms its archive includes native runtime libraries and its policy can fall back to CPU; those claims were not tested against Moxzk. [README](https://raw.githubusercontent.com/ArbenApura/xianscan-rust/main/README.md). The initial search saw **0.5.0-beta.7**; current manifest recheck shows **0.5.0-beta.8**, MIT, ORT rc9/image0.25/imageproc0.25, optional CUDA/DirectML/CoreML, Axum and SQLite. ORT binary download/copy features are enabled directly on the dependency even though package default features are empty. Useful architectural reference for native ONNX pipelines; no retained-artifact parity or build result is established here. [Manifest](https://raw.githubusercontent.com/ArbenApura/xianscan-rust/main/Cargo.toml). No verified Moxzk Rust fork was found in this focused search; that is not an exhaustive absence claim. Rust GUI projects whose own instructions still launch a Python pipeline do not meet the final requirement: [example upstream README](https://github.com/SlobCoder/manga-image-translator-gui).

MI-GAN's official implementation offers an ONNX pipeline export/pre-generated artifact and documents fixed-resolution restrictions and mask inversion conventions. Its repo includes separate code and weights licenses. This can reuse the existing ORT session pattern if retained, but it is not LaMa/AOT equivalence or a discovered maintained Rust adapter. [Official MI-GAN](https://github.com/Picsart-AI-Research/MI-GAN). No suitable drop-in retained-artifact MangaOCR ONNX crate or MI-GAN Rust crate was verified in this focused audit; keep the already tested ONNX boundary and use selective source reuse.

## G1: Parley/egui, DirectWrite, and native Qt

Parley's `complex-scripts` release feature explicitly adds dictionary-based CJK/Thai/Khmer/Lao/Myanmar segmentation; the current spike already enables it. [Official releases](https://github.com/linebender/parley/releases). Its layout architecture is documented separately. [Design source](https://github.com/linebender/parley/blob/main/doc/concept.md). This helps shaping/wrapping, but does not establish Qt line metrics, rich-document semantics or vertical placement parity. egui0.36.2 exposes preedit, commit and surrounding-delete IME events. [IME API](https://docs.rs/egui/latest/egui/enum.ImeEvent.html). Event support does not prove physical Windows Thai/IME composition in the editor; retain the actual G1 acceptance test.

DirectWrite's `CreateTextLayout` creates a fully analyzed/formatted layout from UTF16 and format/max dimensions. It is a Windows native option accessible through the existing Windows bindings. [Microsoft API](https://learn.microsoft.com/en-us/windows/win32/api/dwrite/nf-dwrite-idwritefactory-createtextlayout). **Inference:** this avoids writing Windows font/shaping internals, but Qt may choose different layout/fallback/breaking policies. Matching the same font and underlying platform does not guarantee Qt-compatible wrapping. Keep the current measured corpus to decide between this and Parley.

**CXX-Qt0.10 is the strongest verified Qt reuse candidate.** KDAB maintains it; its changelog records 0.10.0 on **2026-08-24** and multiple 2026 releases. [Changelog](https://raw.githubusercontent.com/KDAB/cxx-qt/main/CHANGELOG.md). It supports Qt6 and Windows CI, Cargo or CMake builds, QObject/QML interoperability, and MIT/Apache2 licensing. It explicitly has limited QWidget support and needs a C++ compiler/Qt installation. [README](https://raw.githubusercontent.com/KDAB/cxx-qt/main/README.md).

Current `cxx-qt-lib` API exposes QFont, QImage, QPainter, QPainterPath and GUI application types; QTextLayout/QTextDocument are not listed in the inspected public item inventory. [API](https://docs.rs/cxx-qt-lib/latest/cxx_qt_lib/). **Inference:** use CXX/CXX-Qt for a small QtGui bridge around those missing classes, rather than porting the entire PySide UI or pretending it is already wrapped. Qt's actual QTextLayout supports formats, line creation/widths, glyph runs/cursor mapping and painter output. [Qt API](https://doc.qt.io/qt-6/qtextlayout.html). Preserve the app's own vertical policy using these primitives; Qt reuse alone does not reproduce custom vertical loops.

Qt itself provides a newer official [Qt Bridge for Rust](https://github.com/qt/qtbridge-rust), currently QtQuick-oriented, Windowsx64, Rust>=1.88, Qt>=6.10, with qmake/C++ prerequisites. Its README recommends CXX-Qt for Widgets/mixed C++ APIs. [Source README](https://raw.githubusercontent.com/qt/qtbridge-rust/dev/README.md). Source manifest declares `LicenseRef-Qt-Commercial OR LGPL-3.0-only`; commercial users additionally face the README's prerelease terms. It is not the same permissive license as KDAB's binding. [Manifest](https://raw.githubusercontent.com/qt/qtbridge-rust/dev/crates/qtbridge/Cargo.toml). Treat “QtRust” as ambiguous; this audit verified these two concrete projects, not a generic fully covered Qt6 widget binding.

Qt6.12 documents Windows MSVC2022 and MinGW-w64 15.1 configurations; that does not certify the present LLVM-mingw/MSVCRT toolchain against installed PySide Qt binaries. A matching Qt SDK/compiler ABI is required. [Windows matrix](https://doc.qt.io/qt-6/windows.html). Qt modules have commercial/LGPL/GPL alternatives and third-party notices; inspect the chosen modules and distribution approach before packaging. No legal approval is implied by technical suitability. [Official licensing](https://doc.qt.io/qt-6/licensing.html). Package QtCore/Gui, platform/font plugins and any selected Widgets/Quick modules; compare measured staged size/startup/RAM against the eframe path instead of assuming one is smaller.

**Concrete G1 probe:** narrow native executable takes the same plain text/styles/width/font inputs as the current Qt oracle and returns line breaks/metrics/glyph positions and RGBA rendered output through QTextLayout/QPainter. Add a minimal physical editor for Thai combining marks, composition commit/cancel, selection/backspace, rich-style changes and saved vertical placement. Match the existing Qt version/font files/DPI settings first, then separately test any planned version upgrade. Compare that result and packaging effort with current Parley/DirectWrite evidence before choosing toolkit. An offscreen Qt raster bridge alone does not solve IME in an eframe editor.

## Work that can shrink, and what still belongs to Moxzk

**14 October integration update:** the same Qt bridge now renders the complete
saved owner project read-only:88/88 pages,757 text objects,724 ordered patches
and26 repair strokes, every RGB pixel exact against the retained full export
renderer. Baseline decoding is independently compared; the source project hash
is unchanged. This is full persisted raster composition, not native editing/IME,
ZIP/image encoding or all vertical-page behavior. [Current text evidence](P0_TEXT.md).

The shared imageproc adapter also passed545/545 full ordered-point cases, including
every binary3x3 mask, and now powers native HD Crop. The retained LaMa/AOT models
passed8/8 crop cases/14 calls with exact prepared tensors, raw outputs and final
pixels; default raster engine rerun6/6 passed. This gives concrete reuse beyond
the earlier bounds-only probe. Wider real masks/quality/device/budget gates are
still open. [Native image evidence](P0_NATIVE_IMAGES.md),
[shared contour adapter](../../rust/spikes/mask-reuse/README.md).

Reuse established contour/clip/transform algorithms where measured behavior fits, with small Moxzk policies at the boundary; the imageproc ordered-bounds adapter is a concrete example. Keep working ORT and retained artifacts instead of adding a neural-network runtime. Borrow selected Rust Paddle configuration/CTC patterns, rather than the rejected preprocessing/crop wholesale, and study native manga applications for decoding/HD orchestration. The native Qt bridge now proves raster reuse for twelve fixed fixtures; broader text/editor compatibility still needs its separate G1 checks. Koharu's Torch/safetensors MangaOCR/LaMa/AOT artifacts and XianScan's own model choices do not replace the retained Mobile/Paddle/ONNX matrix.

Moxzk still owns stable page/block identity, revisions/manual ownership, cache/context semantics, crop margin/paste order, persisted text styles, bounded job lifecycle and failure policy. Those domain rules should remain local and small even when algorithms are reused. Preserve `.mxpr` and owner workflow; adopting an entire app framework would not supply that compatibility.

The original source search measured no binary size, Windows build success, algorithm parity or model benchmark. The separate follow-up section now records specific GNU OCR experiments, MSVC Qt raster evidence and ordered mask bounds; it does not generalize them to all candidates or complete application gates. For further integration, preserve pins/artifact hashes and notices, configure downloads/providers explicitly, inspect dependency features, stage native dependencies and compare the relevant boundary fixtures. These are concrete implementation checks, not an additional mandatory user approval step. Recent release dates support activity only; they do not replace corpus, GPU, clean-machine or physical owner acceptance gates.
