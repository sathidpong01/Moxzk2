# Native vision library and cancellation boundary

The existing `rust/spikes/vision` package now exports its exact raster adapter as
`moxzk_vision_spike`. The CLI and library share the detector/LaMa/AOT preparation,
output validation, HD Resize/Original/Crop and composition code. Library calls do
not write the CLI's tensor or image evidence. No Python, subprocess inference,
model download, extra runtime or generic provider framework is used.

`images::VisionSession::open(dll, model, kind)` accepts supplied trusted local
artifacts and owns the mutable CPU ORT session. Keep it in a worker and run jobs
sequentially. Initialize the supplied pinned runtime before constructing a fresh
`JobCancellation::new()` for each job. Clone that handle to the UI/controller;
`cancel()` sets the job flag and calls installed rc10
`RunOptions<NoSelectedOutputs>::terminate()`. It requests termination; joining
the worker or receiving its completion is the acknowledgement. Never reset/reuse
a job handle, reuse buffers, or apply a result while that worker remains active.

`initialize_runtime(dll)` now exposes that same CPU-runtime initialization
without opening model weights. Clean uses it before its cancellable masks and
fast-fill stage, then opens VisionSession lazily only for a residual. The session
builder/threads/optimizations are unchanged. Full clean policy source comparisons
pass14 LaMa and14 AOT fixtures; integrated editor evidence is in P2_NATIVE_EDITOR.

`process_file(input, optional_mask, HDConfig, &job)` decodes bounded inputs;
`process(&RgbImage, optional_gray_mask, HDConfig, &job)` accepts owned application
data by borrow. Cleaners require equal-size grayscale masks. `VisionOutput`
contains the complete owned cleaned image (or detector boxes in `report`) and
timing. The library preserves the current tensor/finite/dimension/crop budget
guards. These bounds do not bound model/session RAM.

Cancellation is checked before file reads, before/after native execution, between
crops and after output materialization before returning a result. The session,
inputs and per-job options remain alive for the actual `run_with_options`; native
outputs are copied/decoded before their borrowed lifetime ends. A cancelled job
returns an error with typed `Cancelled`; native termination errors retain their
ORT source in the error chain. The app must also reject stale results by job/page
revision immediately before applying them, including cancellation after a result
has already left this function. This is the same app boundary as other workers.

The development example `examples/cancel_recovery.rs` observes
`JobCancellation::is_inferencing()` only to prove requests happen during actual
native CPU runs. It requests cancellation after 10 ms in that run, measures
request-to-worker-completion, requires ORT's termination error and repeats three
times with exact same-session recovery against an existing independent oracle
PNG. It retains a failure JSON instead of reclassifying failure as success.

## Source-only remaining detector/mask requirements

The detector library exposes the existing single-image RT-DETR native boundary,
corresponding to `modules/detection/rtdetr_v2_onnx.py::_detect_single_image`.
`detect` also uses `utils/slicer.py` for tall images (height/width above 3.5,
slice ratio 3.0, overlap 0.2, final-height ratio 0.7), with offsets and merge/
duplicate policy. Removing continuous Webtoon UI alone does not prove tall raster
inputs never need slicing. These policies have not been ported here.

`detection/base.py::create_text_blocks` further clamps/fixes and merges boxes,
matches text with bubbles, extracts foreground colors and annotates heuristic
lines. Those domain blocks are not equivalent to the raw returned boxes. Line
heuristics and reading order require their own source/corpus evidence.

`utils/image_utils.py::generate_mask` ORs per-block masks from
`collect_block_mask_data`/`build_block_mask_data`. These skip blocks without text
or translation by default, resolve padded crops, detect content components,
perform 3x3 close, select anchored glyph-like components, dilate with current
padding/iterations and clip bubble strokes/envelopes. `detection/utils/content.py`
supplies Otsu/content component filtering with area/border/small glyph policy.
Supplying an explicit gray mask to LaMa/AOT proves cleaner execution, not this
automatic mask production. Existing imageproc contour reuse serves HD Crop;
it does not replace these policies. No unrelated pipeline algorithm was added.

CPU cancellation evidence does not approve CUDA/DML interruption latency,
production model memory budgets, OCR cancellation, complete editor application,
installer rights or no-Python clean-machine deployment.

## Executed checkpoint —15 October2026

Native fmt,14 tests, strict all-target/all-feature Clippy and locked offline
release/examples pass. `build/native-vision-cancel-01/report.json` proves actual
CPU LaMa cancellation three times after native run entry, with ORT termination
errors and worker completion at17.4219/12.9609/11.7506ms after request. Each
following run in the same session matches the existing independent oracle PNG
exactly; cancel-before-read also refuses a nonexistent input before I/O. Supplied
DLL/model hashes match the retained runtime/model evidence. These are observations
on this host, not a general device/latency guarantee.

The extracted CLI regression at `build/native-images-library-01/summary.json`
passes all6 detector/LaMa/AOT odd/small cases with exact prepared tensors, raw
outputs and final pixels. The separate library returns owned results without
publishing intermediate crop files. Complete editor admission/stale-result/
shutdown/checkpoint wiring remains G8 work. No new model downloads or provider
API requests were made. This concretely reuses ORT's existing termination API
from the open-source investigation instead of writing an interruption substitute.

HD Crop regression after the same extraction also passes8/8 cases/14 actual
LaMa/AOT calls with exact prepared tensors/raw outputs/pixels at
`build/native-hd-crop-library-01/report.json`; admission/empty/threshold and
ordered paste policy remain intact.
