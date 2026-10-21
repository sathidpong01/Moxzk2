# Targeted remaining OCR/clean reuse search — 15 October 2026

สรุป: **รอบเจาะจงนี้ไม่พบ Rust port ใหม่ที่แทน heuristic lines, image OSD,
render bounds หรือ fast bubble clean ของ Moxzk ได้ตรงพฤติกรรมเดิม**.
พบ GUI Rust ใหม่ แต่ backend ยังเป็น Python subprocess. โค้ด Tesseract ต้นทาง
ช่วยยืนยัน normalization บางส่วนได้; การเพิ่มทั้ง Tesseract ไม่ใช่ทางลัดสำหรับ
ONNX classifier เดิม. แนวทางที่ลดงานจริงตอนนี้คือใช้ OCR/ORT และ mask/fast-clean
library ที่มีแล้ว เชื่อมกับ document/worker เดิม และเก็บ policy ที่เหลือไว้เล็ก ๆ.

Research-only follow-up after reading USAGE_SCOPE, PLAN, current PROGRESS and
the four preceding reuse notes. No application changes, builds, installs, model
downloads/calls, owner image/project access, OS credential access or live API
tests occurred. Only this report was written. No subagent was spawned. The
no-Python runtime, retained models/pixels/editability and no first-release
PDF/PSD/Webtoon requirements still govern the recommendations.

## Decisions

| Operation / candidate | Inspected code and dependency/license boundary | Decision for the current integration |
|---|---|---|
| Whole manga translator: newly surfaced `SlobCoder/manga-image-translator-gui` | Rust GTK4/libadwaita frontend, Tokio, GLib/Pango/Cairo; Python backend over subprocess IPC. Manifest declares MIT; no standalone LICENSE/COPYING found in inspected repository tree | **Skip**: Windows packaging configuration does not remove Python or port its policies |
| Tesseract normalization kernels | Actual C++ `ComputeBlackWhite` and `STATS::ile`; Apache-2.0 upstream source | **Reference**: exact small algorithm source helps validate an OSD adapter; do not add a complete OCR engine for these operations |
| Native Tesseract via `leptess` | MIT Rust wrapper, tesseract-plumbing~0.11/thiserror1, native Tesseract/Leptonica + traineddata | **Skip as OSD replacement**: different artifact/API contract; wrapper CI inspected is Ubuntu, not a Windows parity result |
| Retained `osd_lstm.onnx` image classifier | Existing ONNX model + labels, existing Pillow-compatible resampler and ORT runtime; no additional Rust port surfaced | **Keep existing artifacts; implement only remaining adapter policy**. Unicode string script classifiers solve a different input problem |
| Heuristic line/orientation/order and render-area policy | Current Moxzk pixel-line candidate scoring/repair and short block ordering/Thai bounds policy; known external Rust quadrilateral merging already assessed | **Keep local policy**. No new compatible library was found; avoid importing a different panel-order/model policy |
| Bubble masks / fast cleanup | Existing `pipeline::masks` exposes bounded image/mask operations and owned clean RGB/residual output | **Use existing code** for editor integration. Do not restart with Telea/DenseCRF/another bubble model or duplicate the mask path |

These are source-based recommendations, not newly adopted dependencies, measured
time savings or closed acceptance gates.

## New search result: Rust UI is not a native pipeline port

Pin **`674e0cbb365cd65708b274b6fa720a91e9e143f7`**.
The [manifest](https://github.com/SlobCoder/manga-image-translator-gui/blob/674e0cbb365cd65708b274b6fa720a91e9e143f7/manga-translator-gtk/Cargo.toml)
declares version0.2.1, edition2024, MIT, GTK4 0.11, libadwaita0.9, GLib/GIO/Pango/
Cairo0.22, Tokio1 and async-channel2. This is additional UI/runtime surface beyond
the existing Moxzk Qt bridge, not a reusable mask/line algorithm crate.

The actual [Rust bridge](https://github.com/SlobCoder/manga-image-translator-gui/blob/674e0cbb365cd65708b274b6fa720a91e9e143f7/manga-translator-gtk/src/ipc_bridge.rs)
uses `std::process::Command` and Python environment configuration; its
[backend](https://github.com/SlobCoder/manga-image-translator-gui/blob/674e0cbb365cd65708b274b6fa720a91e9e143f7/manga-translator-gtk/backend/server.py)
implements the translator IPC server in Python. The
[Windows workflow](https://github.com/SlobCoder/manga-image-translator-gui/blob/674e0cbb365cd65708b274b6fa720a91e9e143f7/.github/workflows/build-windows.yml)
declares windows-latest/MSYS2 packaging. That is build intent; no passing run,
Windows execution or no-Python deployment was verified here. Its Rust-primary
repository language therefore supplies no evidence that Moxzk's remaining
Python policies have already been ported.

The known frederik-uni port was not re-inspected: its quadrilateral graph merging,
DenseCRF mask refinement, artifact/session choices and licensing uncertainty are
already documented in [RUST_REUSE_FOLLOWUP](RUST_REUSE_FOLLOWUP.md). Koharu,
XianScan, OneOCR, imageproc, visioncortex and the earlier repair-kernel candidates
were likewise not searched again as if new discoveries.

## OSD: reuse the small primitive, retain the actual model contract

Tesseract source pin **`b2544450ca01407259ed53c870b7e5e4c67f7789`**:
[`ComputeBlackWhite`](https://github.com/tesseract-ocr/tesseract/blob/b2544450ca01407259ed53c870b7e5e4c67f7789/src/lstm/networkio.cpp)
collects local minima/maxima from the middle row, substitutes0/255 buckets when
empty, then takes0.25/0.75 fractiles.
[`STATS::ile`](https://github.com/tesseract-ocr/tesseract/blob/b2544450ca01407259ed53c870b7e5e4c67f7789/src/ccstruct/statistc.cpp)
uses a clipped floating target and interpolation inside the final bucket;
ordinary percentile/quantile APIs are not automatically equivalent. Upstream
[Apache-2.0 license](https://github.com/tesseract-ocr/tesseract/blob/b2544450ca01407259ed53c870b7e5e4c67f7789/LICENSE)
applies to source reuse. The local Python adapter already identifies these
origins, so this is validation material, not a newly discovered full port.

Tesseract's [DetectOrientationScript API implementation](https://github.com/tesseract-ocr/tesseract/blob/b2544450ca01407259ed53c870b7e5e4c67f7789/src/api/baseapi.cpp)
calls `DetectOS` and returns orientation/script confidence. That differs from
Moxzk's [image script classifier](../../modules/detection/script_detection.py):
largest heuristic-line selection, optional vertical rotation, height48 Pillow
bicubic, RGBA compositing, weighted grayscale, polarity/statistics normalization,
then retained ONNX scores and CTC dominant-label policy. Replacing this with
Tesseract's page OSD API changes the pipeline and artifact contract.

The retained model repository metadata resolves to
**`82c21077f798b80def944eec379b06569c7d48e7`**; its
[model card](https://huggingface.co/ogkalu/image-script-identification/blob/82c21077f798b80def944eec379b06569c7d48e7/README.md)
contains Apache-2.0 metadata only, with no preprocessing implementation or Windows
validation. The repository listing contains ONNX and label files; only metadata
and the small README were read, never weights. Do not infer compatibility from
that card or change the already retained model revision to the inspected HEAD.

`leptess` pin **`4d12c67a43b7226cba5b343008ece31ad1cb0ce1`** has a real
[MIT license](https://github.com/houqp/leptess/blob/4d12c67a43b7226cba5b343008ece31ad1cb0ce1/LICENSE)
and [native wrapper manifest](https://github.com/houqp/leptess/blob/4d12c67a43b7226cba5b343008ece31ad1cb0ce1/Cargo.toml).
Its [API/source](https://github.com/houqp/leptess/blob/4d12c67a43b7226cba5b343008ece31ad1cb0ce1/src/lib.rs)
requires native Tesseract/Leptonica and language data;
[wrapper CI](https://github.com/houqp/leptess/blob/4d12c67a43b7226cba5b343008ece31ad1cb0ce1/.github/workflows/test.yml)
uses Ubuntu. Tesseract itself has a
[Windows CMake workflow](https://github.com/tesseract-ocr/tesseract/blob/b2544450ca01407259ed53c870b7e5e4c67f7789/.github/workflows/cmake-win64.yml),
but this is not a tested Moxzk Rust/Windows binding or matching ONNX model.
Adding this engine to obtain two tiny normalization primitives removes little
work and creates another native packaging and model-contract task.

## Concrete next existing-code interface

For OCR, continue the shared `ProcessingJob` operation and existing `OcrEngine`
library. Supply plain, stable block IDs and source geometry/lines; preserve the
full owned engine output until the UI validates stamp and atomically applies
the batch. Handle missing line/orientation/script policy explicitly rather than
silently substituting a new recognizer or a whole-page reading-order algorithm.

For clean, use [existing masks](../../rust/spikes/pipeline/src/masks.rs):
`bubble_clip`, `block_mask`/`generate_mask` and `fast_bubble_cleanup`. The latter
already returns owned cleaned RGB, residual mask and cleaned-block count with
dimension/block budgets and cancellation checks. Route only residual pixels to
the retained native cleaner, then apply patches through document undo/save.
This recommendation identifies reusable source; it does not assert those
operations are already integrated in the editor or prove the wider clean corpus.

Keep [heuristic-line scoring/repairs](../../modules/detection/heuristic_lines/core.py),
[block-order policy](../../modules/utils/textblock.py) and
[Thai/vertical render bounds](../../modules/rendering/render.py) local to their
actual pre-OCR/rendering stages. A generic reading-order port after OCR cannot
supply the missing pre-OCR image lines. The remaining work is connecting and
validating these contracts, not writing a neural runtime, font engine or second
worker.

Bounded search used exact function/artifact terms and GitHub repository queries
for Rust manga-image-translator, mask refinement, comic text segmentation and
image OSD, followed by the primary source inspections above. Zero repository
hits/exact-name search misses do not prove universal absence; private,
unindexed or renamed implementations may exist. No new candidate earned an
adopt/probe recommendation this round. No native execution, transitive license
audit, performance measurement or model-quality comparison was performed.
