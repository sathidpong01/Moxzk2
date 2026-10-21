# Existing contour library reuse probe

Development-only comparison of `imageproc` 0.27.0 borders against Moxzk's
`modules/utils/inpainting.py:boxes_from_mask` / `imkit.analysis.find_contours`.
The Rust executable reads an L8 PNG and returns ordered exclusive rectangle
bounds. It has no model, API, worker or destination writes.

The unmodified library's full border list passed the seven initial geometric
cases but failed all eight random sparse masks: it included extra hole borders.
Moxzk admits foreground starts with background immediately to their left and
consumes those starts after tracing. The small Rust compatibility policy selects
existing library borders by that start's first directed edge and preserves scan
order; it does not implement a new contour tracer.

The compatibility path passed **33/33** independent reference comparisons:
empty, edge/isolated/threshold, holes/nested regions, diagonal contacts, eight
seeded masks, single rows/columns, multiple densities, checkerboard and stripes.
An additional exhaustive comparison passed **512/512** binary 3x3 masks.
Reports are retained at ignored `build/native-mask-reuse-{01,02,03}/report.json`
and `build/native-mask-exhaustive-01/report.json`; failed raw evidence is not
reclassified. Binary SHA-256:
`babf9f977995cee80786d042488342f825262b14dfa5624262eca1ae86e025e3`.

Reproduce from the repository root, using the configured portable GNU toolchain:

```powershell
cargo fmt --manifest-path rust/spikes/mask-reuse/Cargo.toml --check
cargo test --manifest-path rust/spikes/mask-reuse/Cargo.toml --locked --offline
cargo clippy --manifest-path rust/spikes/mask-reuse/Cargo.toml --all-targets --all-features --locked --offline -- -D warnings
cargo build --manifest-path rust/spikes/mask-reuse/Cargo.toml --release --locked --offline
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_masks.py --binary rust/spikes/mask-reuse/target/release/moxzk-mask-reuse-spike.exe --output-directory build/native-mask-check-01 --exhaustive-3x3
```

Choose a new ignored build subdirectory. Python supplies the development oracle
only. Native `MASK_PNG --raw` emits the original library list for diagnosis.
Two Rust boundary tests and strict formatting/Clippy/release checks pass; Python
fixture checks cover the independent patterns and exhaustive enumeration.

`imageproc` is MIT licensed; its [pinned source](https://github.com/image-rs/imageproc/tree/v0.27.0)
and [contour implementation](https://github.com/image-rs/imageproc/blob/v0.27.0/src/contours.rs)
are unchanged. Cargo.lock pins transitive dependencies. This manifest requires
Rust 1.89 because resolved nalgebra/safe_arch/wide require it; the tested compiler
is Rust 1.99.0, Windows GNU. Earlier advertised 1.88 was corrected before delivery.

This proves ordered bounds on these masks, not complete HD Crop composition,
Paddle quadrilateral geometry or cleaning quality. The 16MP/16384-dimension input
limits are probe admission caps; contour labels/points/maps have no measured
production peak-memory guarantee. Check that budget before shared-worker use.
It is a selective reuse candidate, not an adopted application dependency.

## Shared ordered points (14 October)

The same adapter is now exposed as a small library for vision/OCR callers.
`contours(&GrayImage, false)` returns the reference start, orientation and closed
point sequence (isolated pixels have one point); `boxes` derives exclusive bounds
from those points. The imageproc tracer is still unchanged. The `--points` oracle
comparison passed **545/545** cases, including all binary 3x3 masks, at
`build/native-mask-points-02/report.json`. This stronger point comparison is
separate from the historical bounds-only binary/hash above. Native formatting,
two library tests, strict Clippy and locked release passed after extraction.
Use `--points --exhaustive-3x3` with the same oracle to reproduce it.

DB callers must apply their probability threshold first and supply a 0/255 mask;
this API's threshold127 must not replace the detector's probability threshold.
HD Crop uses the shared bounds adapter. Production memory/cancellation budgets
and real geometry/cleaning acceptance remain separate checks.

15 October oracle recovery: a parallel pipeline task reused the contour oracle's
filename. The pipeline helper is now `verify_native_pipeline_masks.py`; the
original `verify_native_masks.py` CLI and `masks()` interface are restored. Its33
synthetic patterns are frozen under `docs/rust-migration/fixtures/contour-masks`
with hashes; all512 generated masks were compared against the previous corpus.
`build/native-mask-points-recovery-02/report.json` passes545/545 full ordered
points and exactly matches every input hash/expected/actual sequence in the
historical `native-mask-points-02` report. Two existing fixture tests pass.
