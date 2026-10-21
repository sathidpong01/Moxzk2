# Further native reuse for the retained workflow

Checked **2026-10-14**, using the research skill and primary repository source,
GitHub metadata and official API documentation. This follow-up changes this
note only. No installs, clones, builds, model downloads, inference, translation
API calls or owner-file writes were performed. It follows [USAGE_SCOPE](USAGE_SCOPE.md)
and [PLAN](PLAN.md): retained models, editable `.mxpr`, Windows, no Python final
runtime, and no Webtoon/PDF/PSD first-release runtime.

The search found another substantial Rust manga translator, but **no verified
drop-in Rust port of Moxzk's remaining heuristic masks, line routing or editing
policy**. That is a bounded search result, not proof none exists. The most useful
immediate savings are using existing native runtime/Qt primitives and keeping
the adapters already proved exact. Do not restart those components because a
new repository advertises the same model names.

## Adopt, probe and skip

| Priority | Decision | Work realistically removed | Work that remains |
|---|---|---|---|
| 1 | **Adopt the existing ORT rc10 cancellation primitive** | No custom inference cancellation flag inside the runtime | Job admission, deadlines, buffer/session limits, acknowledgement, provider latency, stale-result rejection |
| 2 | **Adopt native Qt controls behind the current bridge** | Rich text selection/cursor/IME, scene hit-testing/transforms, preferences storage and undo-stack machinery | Moxzk document commands, saved style mapping, vertical layout, masks/manual tool policy, physical IME checks |
| 3 | **Probe narrowly: original mahotas kernels** if a mask primitive fails parity | Potentially avoid recreating the reference morphology/label algorithm | Remove NumPy/Python coupling, prove pixel/label/order/border behavior, maintain a small native interface |
| 4 | **Reference only: frederik-uni manga-image-translator-rust** | Existing algorithm structure can guide investigation | License clearance before copying; different masks/line grouping/models and large adapter dependencies |
| 5 | **Skip whole usls RT-DETR and alternate MangaOCR adapters** | Avoid introducing a second runtime policy and new parity work | Keep the current exact detector/Manga path, add missing Moxzk slice/block/mask policies |

“Adopt” is an implementation recommendation, not a completed acceptance gate.
“Probe” identifies inspectable source; no new candidate was executed here.

## A real Rust manga-image-translator port, with a limited reuse boundary

[frederik-uni/manga-image-translator-rust](https://github.com/frederik-uni/manga-image-translator-rust)
is a native modular implementation, not merely a Python GUI wrapper. Inspected
pin **`3edda195c75bf123a7eaecd77f8de64769967d30`**, committed **2026-09-19**;
metadata reported non-archived, 318 commits. Workspace version **0.12.2**, ORT
rc10, image0.25, ndarray0.16.1, OpenCV0.95 and imageproc0.25; its workspace also
contains optional Python bindings. No LICENSE/COPYING file or package license
declaration was found in the inspected tree/manifests. **Reference only; do not
copy source until rights are established.** The release workflow includes
Windows x86_64, but explicitly skips tests on Windows; this is build intent,
not tested Moxzk compatibility. [Manifest](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/Cargo.toml),
[release workflow](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/.github/workflows/release.yml).

The apparently relevant modules do different work from Moxzk:

| Port source | Actual operation | Moxzk boundary and assessment |
|---|---|---|
| [`mask-refinement::dispatch/expand`](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/mask-refinement/src/lib.rs) | FitText/FillMask, quadrilateral expansion, external contours, dilation and filling | `build_block_mask_data`, bubble clipping and heuristic masks need local anchored components, seed background, inset and outline rejection. Different retrieval/policy; no substitution |
| [`bubble::is_ignore`](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/mask-refinement/src/bubble.rs) | Two-pixel edge black/white ratio and color rejection | Not bubble segmentation. Source itself describes failure to distinguish solid backgrounds or connected bubbles; cannot replace Moxzk's seeded bubble clip |
| [`fill_text::complete_mask/refine_mask`](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/mask-refinement/src/fill_text.rs) | OpenCV/geometry processing plus five-step DenseCRF refinement | Adds OpenCV/DenseCRF, different mask algorithm. Not a ready implementation of fast bubble clean |
| [`textline-merge::dispatch`](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/textline-merge/src/lib.rs) | Groups OCR quadrilaterals through pairwise graph links, connected components, minimum spanning tree splitting and font/direction votes | Moxzk `heuristic_lines/core.py` builds lines from pixels before OCR, then scores horizontal/vertical candidates and repairs tails/fragments. Port runs at a different stage; no heuristic line replacement |
| [`lama_aot`](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/modules/inpainter/lama_aot/src/lib.rs) | Downloads its own ONNX file, creates a ten-session pool, feeds image/mask, converts output | Different artifacts, threshold/output conversion and session budget. Keep Moxzk's exact LaMa/AOT wrappers and HD Crop |

Its textline dependency set includes geo, petgraph, itertools and interface
crates; mask refinement pulls OpenCV imgproc, DenseCRF, ndarray, Rayon and
textline merge. These are algorithm references, not a small free-standing
crate that removes the remaining port. [Mask manifest](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/mask-refinement/Cargo.toml),
[line manifest](https://github.com/frederik-uni/manga-image-translator-rust/blob/3edda195c75bf123a7eaecd77f8de64769967d30/crates/textline-merge/Cargo.toml).

## Detector and retained models: names are insufficient

MIT [usls](https://github.com/jamjamjon/usls) pin
**`c15ad77c1879dbf1117376d34d3022a325cd9cdc`**, **2026-07-30**, version
**0.2.0-alpha.4**, supplies actual RT-DETR v1/v2/v4 source. However, its
`Model::run` constructs float32 target sizes `[model_height, model_width]`, then
postprocessing rescales/clamps boxes. Moxzk `rtdetr_v2_onnx.py` constructs int64
`[original_width, original_height]`, uses exact Pillow resizing, and truncates
returned coordinates before class0 bubbles / class1,2 text routing. **Skip its
whole adapter**: fixing that boundary buys little over the existing short exact
wrapper. Its default letterbox/COCO configuration is also different. [Implementation](https://github.com/jamjamjon/usls/blob/c15ad77c1879dbf1117376d34d3022a325cd9cdc/src/models/vision/rtdetr/impl.rs),
[configuration](https://github.com/jamjamjon/usls/blob/c15ad77c1879dbf1117376d34d3022a325cd9cdc/src/models/vision/rtdetr/config.rs).

usls requires Rust1.88, ORT **rc13**, ndarray0.17, fast_image_resize and Rayon;
defaults download ORT and select API28. It exposes dynamic loading/DirectML
features, but inspected CI is Ubuntu. Those features do not prove compatibility
with Moxzk's pinned rc10/current DLL or Windows packaging. [Manifest](https://github.com/jamjamjon/usls/blob/c15ad77c1879dbf1117376d34d3022a325cd9cdc/Cargo.toml),
[CI](https://github.com/jamjamjon/usls/blob/c15ad77c1879dbf1117376d34d3022a325cd9cdc/.github/workflows/rust-ci.yml).

Moxzk `ImageSlicer` still needs aspect3.5 / target3 / overlap0.2 / small-tail0.7
and its merge/containment/order policy when retained raster inputs invoke it.
Removing continuous Webtoon UI does not establish that tall-image detection
can be deleted. No compatible Rust slicer was verified; SAHI's primary package
is Python and would reintroduce the excluded runtime. [SAHI](https://github.com/obss/sahi).

MIT [CodeMonkeyNinja/manga-ocr-rs](https://github.com/CodeMonkeyNinja/manga-ocr-rs)
pin **`c6037ead8ac16af4396f9b71150d19b8b2ba5fc3`**, **2026-07-09**, version1.0.0,
has encoder/decoder/vocabulary ONNX inference and four-beam decoding. Source
uses ORT rc12, a default **50-step** limit and confidence-based early bailout;
the README's 300-step description is not its current default. Its build script
invokes curl to fetch mayocream's full-size model bundle unless all files already
exist, without hash validation. It does not establish the retained Mobile
encoder/decoder contract, preprocessing or token policy. **Keep the already
exact native Manga implementation; source reference only.** CI is Ubuntu only.
[Manifest](https://github.com/CodeMonkeyNinja/manga-ocr-rs/blob/c6037ead8ac16af4396f9b71150d19b8b2ba5fc3/Cargo.toml),
[source](https://github.com/CodeMonkeyNinja/manga-ocr-rs/blob/c6037ead8ac16af4396f9b71150d19b8b2ba5fc3/src/lib.rs),
[build script](https://github.com/CodeMonkeyNinja/manga-ocr-rs/blob/c6037ead8ac16af4396f9b71150d19b8b2ba5fc3/build.rs).

Other new search results do not remove required engines:

- [yurvon-screamo/japanese-ocr](https://github.com/yurvon-screamo/japanese-ocr/blob/f8929e7c34187ae2c8e279926783784d079ef42c/rs-japanese-ocr/Cargo.toml),
  pin `f8929e7c34187ae2c8e279926783784d079ef42c`, 2026-03-07, AGPL3,
  uses candle-onnx/tokenizers. Different runtime; no reason to replace proven ORT.
- [SlobCoder GUI](https://github.com/SlobCoder/manga-image-translator-gui/blob/674e0cbb365cd65708b274b6fa720a91e9e143f7/README.md),
  pin `674e0cbb365cd65708b274b6fa720a91e9e143f7`, 2026-05-15,
  is Rust GTK/libadwaita **with a Python IPC backend**. Incompatible final runtime.
- [seika](https://github.com/gearscrafter/seika/tree/db5e3d0736190c1316461a13090fd060b6eb13b1)
  exposes LaMa/MI-GAN engines but is Dart/Flutter, not a Rust port. Its advertised
  PatchMatch/feathering choices do not establish Moxzk masks/pixels.
- [official MI-GAN pipeline](https://github.com/Picsart-AI-Research/MI-GAN)
  embeds crop/resize/blend and takes uint8 RGB plus **255-known/0-hole** mask.
  Moxzk defaults to the other retained ONNX path: float32 four-channel input,
  `mask>120`, `0.5-mask` plus erased normalized RGB, then rounded output and
  per-component HD crops. A pipeline swap would change policy/artifacts.
  No extraction, conversion or replacement was attempted. Retain the current
  native OneOCR helper; extracted ONNX/Python projects do not replace its tested
  DLL behavior or settle artifact rights.

Generic rapid/pure Paddle swaps remain rejected by the earlier measurements.
Existing **imageproc545/545 contours, Qt88/88 owner page composition and HD
Crop8/8** remain valid evidence only for their tested boundaries, as recorded in
[PROGRESS](PROGRESS.md). This search supplies no contrary measurement.

## Original native kernels as a fallback, not a second image framework

Moxzk mask code uses imkit connected-components/Otsu/morphology APIs. If the
installed reference resolves an operation to mahotas, its **original C++ kernel**
is a closer investigation target than guessing equivalent OpenCV behavior.
At pin **`a3428f212218f07174b1f6201a8218f92af2ed2d`**, **2026-09-23**,
[`_morph.cpp`](https://github.com/luispedro/mahotas/blob/a3428f212218f07174b1f6201a8218f92af2ed2d/mahotas/_morph.cpp)
has MIT headers; [`_labeled.cpp`](https://github.com/luispedro/mahotas/blob/a3428f212218f07174b1f6201a8218f92af2ed2d/mahotas/_labeled.cpp)
has a BSD-style three-condition header. Preserve the actual file notices, not
just GitHub's unclassified license badge. [COPYING](https://github.com/luispedro/mahotas/blob/a3428f212218f07174b1f6201a8218f92af2ed2d/COPYING).

This is **not a linkable Python-free SDK**: kernels accept numpy::aligned_array,
include numpypp headers and coexist with PyObject wrappers. A small extraction
would need buffer/shape/stride adaptation and tests; it may cost more than a
small equivalent Rust primitive. First confirm the actual installed imkit
implementation/version, then probe only the failing primitive with binary masks,
connectivity4/8, border seeds, holes, kernel anchoring, labels/stat order and
empty/tiny inputs. This round did not resolve the installed imkit source location
and therefore makes no blanket assertion that all those APIs use mahotas.

## Reuse already available for editing, preferences and jobs

Qt **v6.11.2** source confirms `QGraphicsTextItem::setDocument`, `setHtml`,
`setTextInteractionFlags` and its input-method event/query overrides. These
provide horizontal rich-text editing/cursor/IME infrastructure through the
existing native bridge, without introducing another Rust UI toolkit. Moxzk's
vertical glyph placement, outline renderer and serialization mapping remain
application code; Qt's formatted text item is not proof of vertical editor
parity. [Pinned header](https://github.com/qt/qtbase/blob/v6.11.2/src/widgets/graphicsview/qgraphicsitem.h),
[official API](https://doc.qt.io/qt-6/qgraphicstextitem.html).

Use the existing document undo engine as the authority; `QUndoStack` can supply
UI actions/macro machinery if needed, but do not create two independently
changing histories. `QSettings` supplies the existing Windows preferences
storage with explicit sync/status and atomic-sync requirements; match current
organization/application/key names and fallback rules. Credentials remain a
separate storage boundary. These are Qt facilities under the existing native
Qt deployment/license plan, not new crates or verified installer results.
[Undo header](https://github.com/qt/qtbase/blob/v6.11.2/src/gui/util/qundostack.h),
[settings header](https://github.com/qt/qtbase/blob/v6.11.2/src/corelib/io/qsettings.h),
[settings behavior](https://doc.qt.io/qt-6/qsettings.html).

Pinned ORT **rc10** exposes `RunOptions::terminate(&self)` callable from another
thread, used with `Session::run_with_options`; it returns immediately and requests
termination as soon as graph execution can stop. `unterminate` resets the flag.
Prefer a fresh RunOptions per job; do not reset one still used by a running job.
This avoids implementing runtime interruption yourself, but cancellation
acknowledgement/provider latency and recovery still need real CPU/required-device
tests. Cancellation does not prove every native kernel can stop immediately.
[Exact rc10 source](https://github.com/pykeio/ort/blob/d1ebde95d386513fea836593815e8f86f7b96a85/src/session/run_options.rs).

The cross-thread shareable form is `Arc<RunOptions<NoSelectedOutputs>>`:
rc10 explicitly implements Sync only for that form, excluding selected or
preallocated outputs. Both `run_with_options` and `run_async` require a mutable
session and borrow run options; returned outputs/future retain that lifetime.
Keep session ownership in its worker, keep options/inputs alive, and await the
worker's completion before reusing buffers or committing another job. Async
future drop requests termination; that request is not a completion receipt.
These are source/API facts, **not a live cancellation test**. [Session signatures](https://github.com/pykeio/ort/blob/d1ebde95d386513fea836593815e8f86f7b96a85/src/session/mod.rs),
[async lifetime/drop](https://github.com/pykeio/ort/blob/d1ebde95d386513fea836593815e8f86f7b96a85/src/session/async.rs).

No candidate here handles `.mxpr` identity/unknown-field preservation, translation
ownership, atomic editor apply/save, heuristic mask routing or the owner's full
manual correction flow for Moxzk. Keep those policies local and reuse proven
libraries underneath them. No percentage of migration work saved is supported
by this source-only investigation.
