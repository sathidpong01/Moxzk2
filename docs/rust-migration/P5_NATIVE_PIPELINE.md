# Native detector and automatic mask policy — 15 October 2026

[pipeline](../../rust/spikes/pipeline) adds neutral page processing around the
already tested native VisionSession and existing image/imageproc primitives.
Detector-region processing is now wired to the editor worker/document apply;
see P2_NATIVE_EDITOR for synthetic and authorized natural-page GUI/source proof.
Explicit Manga/Paddle/LaMa/AOT editor routes now pass in P2; full automatic
OCR/translation/batch orchestration and settings remain. This closes no
full PLAN gate.

Regular clean policy now passes the retained source flow with LaMa and AOT:
14 exact cases per engine at `build/native-clean-pipeline-lama-02/comparison.json`
and `build/native-clean-pipeline-aot-01/comparison.json`. Routes, adaptive costs,
ordered inference bounds, full RGB bytes and original-mask output patches match.
The first LaMa run exposed the >0 contour threshold; its failed `lama-01` report
is retained. Clean normalizes only contour input, leaving soft inference masks
and HD Crop's >127 threshold intact. Pipeline13 release tests and strict release
Clippy pass. This is policy/library evidence; separate actual editor Clean
proofs for both engines now pass in P2_NATIVE_EDITOR.

## Executed comparisons

| Boundary | Evidence | Scope |
|---|---|---|
| Slicing, ordered overlap merge, block geometry/bubble association and foreground colour | `build/native-detection-pipeline-release-01/report.json`:56/56 exact including52 geometry cases and4 actual CPU detector inputs; earlier debug proofs retained | Cached retained int8 model/runtime; raw slice boxes, ranges, final blocks/colour compared with source |
| Automatic block/global masks and fast bubble cleanup | `build/native-masks-release-01/comparison.json`:47/47 exact; debug02 retained | Block bounds/pixels, global mask, cleaned RGB, residual mask and successful-block count |
| Cancellable CPU masks/fast cleanup | `build/native-masks-cancel-parity-01/comparison.json`:47/47 exact after checkpoint changes; `build/native-masks-cancel-01/cancellation-current.json` typed cancellation and exact next-run recovery | Cancellation requested from another thread after128 checkpoints on synthetic1024×1024 input; mask0.158ms / fast0.089ms acknowledgement on this run, immutable inputs, no partial owned result |
| Existing imageproc contour adapter, after oracle filename repair | `build/native-mask-points-recovery-02/report.json`:545/545 exact ordered points | Every input hash/expected/actual sequence equals the historical `native-mask-points-02` result |
| Library checks | Eight release Rust tests, rustfmt, denied-warning release all-target Clippy and locked/offline release examples pass | Slice threshold/tail/order, block clamp/filter/merge, foreground colour, mask connectivity/even morphology/invalid inputs and cancellation inside component traversal |

The four actual detector images produced5,5,11,3 blocks. Source model calls were
1,3,5,3: the tall-image tuple route makes a discarded first-slice probe and then
repeats that slice. Rust already knows the detector result type and omits this
discarded type probe; strict release comparison still matches raw slice boxes
and final blocks in all56 cases. The source also calculates a0.7 small-tail reduction but its
tuple result route recomputes the count without it. Native preserves those actual
slice ranges; changing their coverage/merge policy needs a separate quality check.

The mask corpus includes odd/even padding, bubble boundaries and holes, small
glyphs, diagonals, clipping/empty/manual/translation cases, uniform/coloured/
nonuniform backgrounds, five manual-stroke arrangements, multiple blocks and24
seeded RGB patterns. It does not prove general comic cleaning quality. The first
run at `native-masks-01` failed two random cases by106/164 mask pixels; all fast
RGB/residual/count outputs were already exact. The source's imkit component stats
add1 to mahotas' already exclusive bounding-box dimensions. Native now preserves
that policy, which affects component admission, and the two cases pass without
tolerance. Source Python was not changed to make the comparison pass.

## Reuse and runtime boundary

`detect_page(&mut VisionSession, &RgbImage, &JobCancellation)` returns owned
neutral TextBlocks. It uses one caller-owned detector session and checks the job
between slices; the established native ORT cancellation handles actual inference.
The document remains responsible for stable IDs, unknown fields, provenance and
stale-result checks. There is no Python worker or inference subprocess in the
library. Development examples are separate oracle entry points.

`block_mask`, `generate_mask` and `fast_bubble_cleanup` return owned mask/image
data; Qt objects stay outside processing. Mahotas Otsu and Pillow fixed-radius
blur numerical behavior use narrowly adapted upstream algorithms with notices
in [THIRD_PARTY_NOTICES](../../rust/spikes/pipeline/THIRD_PARTY_NOTICES.md).
The fresh [reuse search](RUST_REUSE_SEARCH_2026_10_15.md) did not find a compatible
whole mask/heuristic-line replacement. New Telea/visioncortex/Scumble candidates
were not imported; imageproc/Qt/ORT remain the existing dependency direction.

Raster admission is limited to16384 dimensions/16 megapixels. These checks are
not a measured production peak-memory budget: component maps, temporary masks,
foreground vectors and model buffers still require parent job admission/cancel
and real page/batch memory measurement. Public mask operations now accept a
worker-owned cancellation predicate and return the shared typed `Cancelled`
error. Checkpoints cover rows, pixel chunks, components, morphology and blending;
fixed-size histograms preserve exact order statistics without whole-image sorting.
The measured acknowledgement above covers this synthetic CPU fixture, not a
worst-case16-megapixel/GPU/editor shutdown guarantee. Parent completion/join and
page/revision validation remain necessary before applying any result.

The first strict check after the mask agent's usage-limit interruption found two
formatting differences and a denied `manual_is_multiple_of` lint. Root formatted
the source and used the equivalent `is_multiple_of(1024)` checkpoint. Current
release tests, strict Clippy, examples and cancellation/recovery pass; the failure
was not suppressed or the cancellation check removed.

## Reproduction and remaining work

Use the portable compiler environment recorded by the vision/document spikes,
one Cargo job and the crate's lockfile. Native examples are `detect` and
`masks_oracle`. Development-only Python helpers are
`tools/verify_native_detection_pipeline.py` (`--geometry-only` omits inference)
and `tools/verify_native_pipeline_masks.py`. The original contour helper remains
`tools/verify_native_masks.py`, with its original flags and fixture-test API.
Helpers accept new output directories and only use cached models; no model
downloads or live translation calls were made.

Heuristic lines, complete OCR→clean→translate→render orchestration, manual mask/
repair tools, document patch/content apply, editor progress/cancel/checkpoints,
GPU/device fallback, broader owner corpus and installer remain. Debug/example
comparisons are not an installed release or owner interaction acceptance.
