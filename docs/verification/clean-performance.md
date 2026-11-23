# Clean processing speed — 23 November 2026

The owner requested the previously deferred Clean speed fix. No change to image resolution, crop context, detector scaling/thresholds, model weights, CPU thread count, mask geometry, preview acceptance, project format or document commands is included. Computer Use was not used.

## Measured bottleneck and change

Before the change every preview rebuilt the LaMa ONNX session, including model loading/graph preparation. Both the old selected/batch Clean paths and the configurable workflow call the same processor. Reusing that processor's session removes repeated initialization across crops, queues and windows. This follows [ONNX Runtime's session lifetime guidance](https://onnxruntime.ai/docs/get-started/with-csharp.html). The mask helper also reuses its detector; its smaller improvement indicates that detector inference/image processing still dominates that stage.

`SerializedModel<T>` holds at most one native model for each processor and serializes requests on a background worker. Each request owns its tensors, output, RunOptions and cancellation registration. A cancelled waiter does not terminate another request; failed initialization can retry. Application shutdown requests disposal without blocking the UI; an active request disposes after leaving its critical section. Two native models remain in process memory until shutdown rather than loading/unloading them per frame. This is a bounded reuse policy, not a memory reduction.

LaMa still checks the installed file against its pinned SHA-256 on every request. The mask helper checks the installed detector bytes on every request and reloads when their hash changes; missing models still enter the existing error/recovery flow. No key, network call, model download or dependency change is needed.

## Same-machine before/after

The committed `--clean-performance` harness uses all four original [School Festival fixtures](../../tests/fixtures/school-festival/README.md). Each uses a fixed 160 × 160 source region at `floor(width × .65), floor(height × .15)`, the existing 96 px context (352 × 352 crop), and the same 110 × 90 rectangular inference mask (9,900 pixels). Original PNG hashes, exact bounds, suggested-mask hashes and patch hashes are recorded. The rectangles are processing workloads, not annotated text masks or cleanup-quality ground truth.

Each operation is timed from calling the production asynchronous processor to completion: crop preparation, suggested mask, and preview. The first operation in each process is separate; each fixture then has three identical repeats. Other fixtures' first operations share process resources. Four CPU inference threads, net10.0, Avalonia 12.1.5, pinned LaMa hash `DE31FFA5BA26916B8EA35319F6C12151FF9654D4261BCCF0583A69BB095315F9`. Before/after are separate sequential processes on the same Windows machine, with no concurrent inference benchmark. OS filesystem caches were not cleared.

Machine snapshot: Intel Core i5-13400F (10 cores/16 logical processors), approximately 15.84 GiB physical RAM reported by Windows, Windows 10.0.26300, .NET runtime 10.0.14. The active High performance power scheme was read after the trials and not changed; its entire history during the run was not monitored. See ignored `artifacts/clean-performance/environment.json`.

Median of the three repeats, milliseconds:

| Fixture | Preview before | Preview after | Speed ratio | Mask before | Mask after |
| --- | ---: | ---: | ---: | ---: | ---: |
| 01 easy | 8,215.6 | 1,405.9 | 5.84× | 420.3 | 388.4 |
| 02 medium | 8,211.7 | 1,416.8 | 5.80× | 405.1 | 387.1 |
| 03 hard | 8,311.5 | 1,352.9 | 6.14× | 435.1 | 390.6 |
| 04 extreme | 8,153.5 | 1,380.1 | 5.91× | 421.6 | 358.6 |

The first process preview was 8,897.9 ms before and 8,384.9 ms after: first-use latency is still present. Crop preparation was approximately 53–80 ms before and 57–77 ms after; it was not optimized. All 16 corresponding encoded patches and suggested masks match before/after SHA-256 exactly. This establishes unchanged outputs for these inputs, not universal pixel determinism or general accuracy.

Ignored evidence: `artifacts/clean-performance/before/timings.json`, `after/timings.json` and corresponding patches/previews/masks. The harness records OS/framework/CPU count and image/mask identity. Painting, physical input latency, maximum crop size, large-page memory pressure and owner-project latency have not been benchmarked. Native owner acceptance remains pending.

## Reproduction and regression checks

Run the timing harness once per checkout/build after provisioning the pinned local model; do not run before/after inference simultaneously:

```powershell
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --clean-performance artifacts/clean-performance/measurement
```

The resource regression runs with `--clean-mask` and the full smoke suite. It checks reuse, identity replacement/disposal, initialization failure/retry, request cancellation, queued-caller cancellation isolation and active-request shutdown disposal. Existing real mask checks cover missing-model recovery, Stop, manual strokes, idempotent suggestion, stale edits, preview invalidation and real LaMa when `MOXZK_CLEAN_TEST_MODEL=1`. Existing Clean tests cover preview/accept, one-step Undo/Redo, save/open, original artwork and PNG/ZIP; automation tests cover the shared processors' workflow integration.

Focused real mask/resource checks passed. Release solution build passed with zero warnings/errors. The complete smoke command uses the installed local detector and LaMa, with controlled cloud responses:

```powershell
$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_PROCESSING_TEST_IMAGE = Join-Path $PWD 'artifacts/environment-setup/fixtures/processing.png'
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/clean-performance/full/overview.png
```

The complete smoke suite passed with exit 0, including real detector/OCR/LaMa, configured automation, Clean Stop/stale edits/accept/Undo/save/export and the resource regressions. The log is `artifacts/clean-performance/full-smoke.log`. No physical desktop, IME, DPI or owner-project acceptance is claimed by these headless/native-font/native-model checks. The local code graph was refreshed; existing shared-namespace warnings were cross-checked against source and executed tests.
