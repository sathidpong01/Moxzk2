# Remaining clean, layout and editor reuse — 15 October 2026

สรุป: **พบ Rust implementation เพิ่มจริง แต่ยังไม่มีตัวใหม่ที่ลดงานส่วนที่เหลือ
ได้คุ้มกว่าการเชื่อม Qt/masks/ORT ที่มีแล้ว**. Efude เป็น native Rust painting/comic
engine ที่แยก crate ได้ ไม่ใช่ Python wrapper; แต่ text renderer ยังไม่ใช่ตัวแทน
Thai shaping/automatic fitting ของ Moxzk. Koharu มี automatic bubble fitting จริง
แต่ไม่ได้เปิดเป็น small fitting API และมี scene/render stack ของตัวเอง.

Read AGENTS.md, research skill, [USAGE_SCOPE](USAGE_SCOPE.md), [PLAN](PLAN.md),
[PROGRESS](PROGRESS.md) and all five earlier reuse notes. Only this report was
written: no code/dependency changes, builds, tests, model downloads/inference,
provider calls, owner image/project reads or credentials access. No additional
subagent was spawned.

| Newly inspected boundary | What exists | Comparative decision |
|---|---|---|
| Efude0.1.0 comic/canvas engines | Native Rust glyph rasterization, COW tiles, selections/history; engine MIT OR Apache-2.0 | Reference only: incompatible text/layout and document/history policies make an adapter costlier than current Qt commands |
| Koharu0.83.5 fitting module | Real native region/bubble fit, Unicode shaping; MIT OR Apache-2.0 | Keep Moxzk fitting over Qt metrics: fitting API is private and its policy differs |
| Embark texture-synthesis0.8.2 | Native exemplar inpainting; MIT OR Apache-2.0 | Skip: archived, different algorithm; removes no retained mask/patch work |

## Efude: native code, limited overlap

Pin **`ca3e3a414d603663723bed8c6ef8db6f89deab1f`**, committed **2026-09-26**.
The [workspace](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/Cargo.toml)
declares0.1.0, edition2024 and Rust1.95. Its
[comic manifest](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-comic/Cargo.toml)
uses glam, serde/serde_json, ab_glyph0.2 and ttf-parser0.25.
[Actual text source](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-comic/src/text.rs)
provides `render(FontRef, text, TextStyle)` and
`render_with(font_bytes, face_index, text, style) -> Option<Coverage>` in Rust,
without a Python delegate. It splits explicit newlines, maps each character to
a glyph, applies horizontal advances/kerning and manual vertical punctuation.
One font and no constrained width/height enter this API: it is neither automatic
fitting nor a complex-script shaping/fallback pipeline. It does not establish
Thai marks/dictionary breaks, rich styles or Qt-compatible pixels.

The [balloon source](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-comic/src/balloon.rs)
sizes authored balloons around rendered text. Moxzk fits text inside existing
speech regions; this does not remove its fitting work. The
[canvas source](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-canvas/src/lib.rs)
has 256×256 RGBA `TilePixels` with `Arc::make_mut`, `tiles_changed_since`,
`Selection` invert/expand/shrink/feather and `History` undo/redo. However,
`transform_selection` requires its own `Layer`, `Selection` and `History`; its
document owns another layer/metadata model. The
[canvas manifest](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-canvas/Cargo.toml)
pulls Efude core, serde, RON and postcard. Converting that model and maintaining
another history costs more than current path/patch commands. If future profiling
finds costly undo pixel copies, the permissive COW tile source is a useful
reference; that is not a reason to add a tile subsystem now.

The [engine MIT file](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/crates/efude-comic/LICENSE-MIT)
and SPDX/manifest establish MIT OR Apache-2.0. App/UI rights are separate:
[Windows CI packaging](https://github.com/852wa/Efude/blob/ca3e3a414d603663723bed8c6ef8db6f89deab1f/.github/workflows/ci.yml)
identifies application MPL2 and engines MIT/Apache2. CI declares Windows
formatting/Clippy/tests/build/MSI jobs; no passing run was inspected. These
primitives have no neural weights; fonts/assets retain separate rights.

## Koharu: new fitting evidence, not a repeated whole-app survey

Earlier reports established Koharu as native Rust; this inspection adds its
actual fitting boundary. Pin **`168aa434c67da16b313adcd9dac40f8c314f49c4`**,
committed **2026-10-15**. The [workspace](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/Cargo.toml)
is0.83.5, MIT OR Apache-2.0, `publish=false`; its
[MIT file](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/LICENSE-MIT)
exists. The [renderer manifest](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/crates/koharu-renderer/Cargo.toml)
uses Koharu config/rasterizer/scene/runtime plus Harfrust, Skrifa, ICU, Jieba,
Fontique, Unicode bidi, Vello, Tokio/Rayon and image facilities.

The [crate root](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/crates/koharu-renderer/src/lib.rs)
declares `mod layout` and re-exports `TextLayout`/`LayoutRun` only `pub(crate)`.
Their `pub` methods inside the file are not an external fitting API. Public
`Renderer` consumes Koharu's semantic scene. Extraction requires maintaining
internal font/segmentation/shaping interfaces or changing an upstream boundary.

Actual [layout code](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/crates/koharu-renderer/src/layout.rs)
implements `largest_fitting_font_size`: eight coarse size intervals followed by
up to ten fractional refinement steps in a fitting bracket. Tests explicitly
cover non-monotonic bubble fit, readability/hyphenation and relative whitespace.
[Bubble code](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/crates/koharu-renderer/src/bubble.rs)
uses contours and explicit scene relations; the
[text renderer](https://github.com/koharu-rs/koharu/blob/168aa434c67da16b313adcd9dac40f8c314f49c4/crates/koharu-renderer/src/text_renderer.rs)
uses those constraints for auto-fit. These are real native algorithms.

**Reusing only the small search helper has no demonstrated saving.** Moxzk's
[existing fitting](../../modules/rendering/render.py) already has the smaller
integer binary search over `QTextDocument`/custom vertical metrics, outline-aware
fit checks, Thai/no-space/ordinary greedy wrapping and minimum-size fallback.
The [native Qt slice](../../rust/spikes/qt-text/) retains that metric engine.
Borrowing Koharu's search changes chosen sizes; adapting it back recreates the
current algorithm. Borrowing wrapping changes Thai/hyphenation/shaping policy.
**Inference:** port small existing policy over Qt metrics; introducing another
renderer creates more parity work than it removes. Reference Koharu only for a
specific fitting defect. No dependency is justified. Fitting uses fonts rather
than weights; Koharu model artifacts elsewhere have independent licenses.

## Additional exclusion

A new bounded check of Embark texture-synthesis0.8.2 at
`22825ec4ad259ce2abb238dbe83a53882bd79fd7` confirmed an actual Rust
[inpaint API](https://github.com/EmbarkStudios/texture-synthesis/blob/22825ec4ad259ce2abb238dbe83a53882bd79fd7/lib/examples/05_inpaint.rs),
MIT/Apache2 and exactly image0.23.12 in its
[manifest](https://github.com/EmbarkStudios/texture-synthesis/blob/22825ec4ad259ce2abb238dbe83a53882bd79fd7/lib/Cargo.toml).
[Upstream](https://github.com/EmbarkStudios/texture-synthesis) is archived;
its retained [README](https://github.com/EmbarkStudios/texture-synthesis/blob/22825ec4ad259ce2abb238dbe83a53882bd79fd7/README.md)
already says it seeks maintainers. Stochastic exemplar synthesis is a different
algorithm from retained LaMa/AOT and fast bubble fill; it removes no mask/patch
integration work. **Skip**; no further investigation justified.

## What to reuse now

Use existing [pipeline masks](../../rust/spikes/pipeline/src/masks.rs)
`bubble_clip`, `block_mask`/`generate_mask` and `fast_bubble_cleanup`, feeding
residual pixels to the retained native cleaner. Existing editor source already
contains clean apply/cancel/stale/undo checks; this report does not certify them
or treat them as missing work. Preserve stamp validation and atomic document
patch application instead of importing another image editor's history model.

The existing [repair rasterizer](../../app/ui/canvas/stroke_rasterizer.py) draws
stored paths/colors/caps/joins with Qt antialiasing in reversed retained order;
repair is colored artwork, not automatic content-aware healing. A PatchMatch or
painting brush library does not replace that contract. Continue native Qt path
rasterization and local command semantics. Keep pre-OCR
[heuristic lines](../../modules/detection/heuristic_lines/core.py) local: the
new candidates above contain no compatible pixel-line extractor at that stage.

Known Koharu/XianScan model adapters, frederik-uni mask/line port, imageproc,
visioncortex, inpaint, OxiMedia, Scumble, OneOCR, Tesseract and Python-IPC GUIs
remain covered by the earlier notes. Search also surfaced Koharu forks and
JavaScript shape-fitting tools; neither was counted as a new compatible Rust
port. Negative search results do not prove ecosystem absence. The useful new
evidence is the concrete engine/API boundary above, not another list of names.

Source-only limits: no transitive dependency/license audit, Windows compilation,
glyph/pixel comparison, model-quality evaluation or performance measurement was
performed. No code was copied and no dependency was selected. Continue current
integration; reopen a candidate only for a concrete missing primitive or failing
parity case that its actual API can remove.
