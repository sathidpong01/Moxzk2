# Python workflow measurements and next plan — 22 October 2026

**Conclusion:** the strongest measured local opportunity is model lifetime between batches. Ollama request count/retries and repeated Story review are the next targets. Save and ZIP export are small in this sample. This investigation changes no production pipeline/model/save behavior; Rust remains paused.

**Later planning audit:** the [implementation plan](../plans/PYTHON_OPTIMIZATION_PLAN_2026-10-22.md) adds three confirmed offline correctness failures, including stale snapshot ordering in Save. Those safety fixes precede performance work. Save's small elapsed time is not proof that every concurrency case is correct.

## Scope and evidence

- Base Git HEAD: `cc1b126da606b3427eef62ba114df9cb321ebed0`, branch `codex/python-return`. New instrumentation is `tools/profile_python_workflow.py` with three focused profiler tests.
- Python 3.12.14, ONNX Runtime 1.30.0, RTX 3050 / 8,192 MiB / driver 616.56. Actual detector/LaMa sessions report CUDA + CPU providers for the GPU runs and CPU only for the CPU check. This is provider activation evidence, not a per-node GPU trace.
- Immutable byte copies of raw English pages 01, 03 and 04 from `image tester/img eng test`: 907×1268, 950×1329, 950×1329 pixels. The saved result has 2/11/12 OCR blocks and 2/11/10 rendered text objects; the existing renderability filter can exclude short/non-renderable translations.
- Production Python classes are invoked in a real Qt offscreen host, with real local Detect/OneOCR/LaMa, real font fitting and Qt raster/export. No inference result is mocked. No OS input/visible-window responsiveness is measured. The pipeline is invoked synchronously for attribution rather than through the desktop task queue.
- Only Ollama `gemma4:31b-cloud` is configured. The authoritative run guards every live chat request at the actual engine client alias: **16 calls**, all approved model. No other live provider. Missing-model downloads are refused.
- Actual project-scoped automatic Story memory is **enabled by the UI default**. An initial INI seed of false did not change this project-only checkbox. The completed flow therefore includes real automatic Story work; it is not a Story-off baseline. The final helper records the actual checkbox value.
- Source image hashes and copies are bound in the raw result. No original save/image was overwritten. `build/python-workflow/` contains full outputs; small evidence copies are under `python-workflow-2026-10-22/` next to this file.

## Full pipeline observations

Authoritative command, **exit 0**:

```powershell
.venv/Scripts/python.exe -u tools/profile_python_workflow.py --output build/python-workflow/run-04
```

First three-page production pipeline: **47.066 s**. Repeat of page 01 with the same in-process model caches retained: **7.358 s**, including automatic review of the chapter. Separate unchanged Story-review invocation: **2.763 s / 3 live requests**.

| Stage | Page 01, first use | Page 03 | Page 04 | Page 01 repeat |
|---|---:|---:|---:|---:|
| Detect, including first detector init | 1.673 s | 0.386 s | 0.411 s | 0.458 s |
| OneOCR | 1.393 s | 1.325 s | 1.319 s | 1.398 s |
| Translate, including retries inside translate | 3.900 s | 5.098 s | 4.929 s | 1.427 s |
| Clean, including first LaMa init | 12.958 s | 1.490 s | 1.453 s | 1.161 s |

Across the guarded full run, all Ollama requests total **27.393 s**. This includes page translation, retries, automatic Story extraction/review, the warm repeat and the separate Story invocation. Two rejected structured-response retries were logged. Do not add this row to Translate/Story totals: they overlap. Server response duration is retained separately in request events and is not interchangeable with client wall time.

Other measured work:

| Operation | Observation |
|---|---:|
| Python imports for the measurement host | 1.544 s |
| Moxzk window construction, offscreen | 1.035 s |
| Import/preparation of three copies | 0.121 s |
| Font fit, 32 calls across pipeline/review work | 0.938 s total; first call 0.702 s |
| GPU availability probes, 21 calls | 0.048 s total |
| Snapshot, three-page result | 2.7 ms |
| First Save, three-page result | 70.3 ms |
| Unchanged Save | 8.3 ms |
| Reopen through the production loader, separate audit | 17.5 ms |
| ZIP export of three rendered pages | 283.1 ms, including 34.1 ms rasterization |
| Sampled peak RSS of host plus child processes | approximately 1,806 MiB; excludes VRAM |

These are individual observations on small pages, not percentiles or a 28/33-page resource guarantee. Network/model timing changes with context, output, retry and cloud scheduling; the repeat is not an identical-prompt latency comparison.

Artifact audit (`build/python-workflow/audit_run.py`) exited 0: generated v2 project reopens with 3 pages and 2/11/10 rendered items, all 3 ZIP members pass CRC/decode/dimension checks, and the project bytes are unchanged by loading. This is not human translation quality, geometry or visual typography acceptance.

## The desktop releases models between batches

Source trace: `controller.py::on_batch_process_finished` unconditionally calls `pipeline.release_model_caches()`. `pipeline/main_pipeline.py::release_model_caches` clears handler/factory caches for detection, OCR, inpainting and translation and calls GC.

The initial warm-repeat host deliberately retains caches, so it is an available reuse case, **not the default desktop's complete batch-finished lifecycle**. A second local-only check invokes the actual release function and repeats Detect/Clean on the same image, saved blocks and mask. No AI calls are made in these checks.

```powershell
.venv/Scripts/python.exe -u tools/profile_python_workflow.py --output build/python-workflow/cache-01 --cache-only-from build/python-workflow/run-04/project.mxpr
.venv/Scripts/python.exe -u tools/profile_python_workflow.py --cpu --output build/python-workflow/cache-cpu-01 --cache-only-from build/python-workflow/run-04/project.mxpr
```

Both commands **exit 0**, all six same-provider output comparisons match the first output exactly:

| Configuration / stage | First model use | Retained cache | After actual cache release |
|---|---:|---:|---:|
| CUDA profile, Detect | 1.695 s | 0.475 s | 1.267 s |
| CUDA profile, LaMa Clean | **13.474 s** | **1.330 s** | **14.724 s** |
| CPU profile, Detect | 0.941 s | 0.449 s | 0.933 s |
| CPU profile, LaMa Clean | 18.786 s | 4.525 s | 18.954 s |

LaMa ORT session construction accounts for **11.428 s** first use and **12.621 s** after release on CUDA; CPU construction is 14.066/14.268 s. The release call itself took 176 ms in the CUDA check. Actual cached model operation is much cheaper than reconstruction. Keeping CUDA for LaMa is supported for this fixture; CPU/GPU pixel equivalence and all workload sizes were not tested.

## Ordered implementation plan

### 1. Preserve useful model caches between adjacent batches

**Owned paths:** `controller.py`, `pipeline/main_pipeline.py`, focused model-lifetime/cancellation tests. Keep existing cache keys and one active model per handler; no new cache framework or toolkit.

**Change to investigate:** replace unconditional successful-batch teardown with a bounded lifetime, releasing on project/app close, model/provider changes and an explicit memory/idle policy. The owner uses one Windows workstation; avoid a configuration matrix. Decide the exact release policy after measuring retained RSS and VRAM across repeated batches.

**Acceptance:** two successive same-configuration batches do not reconstruct LaMa unnecessarily; saved/rendered results stay equivalent; changing model/provider still rebuilds; cancel/failure/restart does not leave a dead engine or unbounded resource growth. Measure after 10 batches and across project close. Report memory tradeoff and observed latency, not an assumed fixed speedup.

**Rollback:** restore the current batch-finished release call. Current evidence suggests avoiding roughly 11–13 seconds of LaMa session reconstruction on later runs of this fixture, not accelerating every page by that amount.

### 2. Avoid unchanged retrospective Story requests

**Owned paths:** `pipeline/batch_processor.py`, `modules/translation/story_facts.py` if required, tests protecting manual edits and later source evidence. No save-format change.

**Evidence:** the automatic post-batch review scans the chapter again; the warm one-page repeat made four calls (one page translation plus three additional calls), and immediately invoking Story review again made another three calls in 2.763 s. This work must remain available when later source changes interpretation.

**Candidate:** skip review only when a fingerprint of the actual review input is unchanged: source/context evidence, relevant rules/notes/glossary, model/settings and current eligible draft/object binding. Do not use a page number or “already reviewed” boolean alone. A new draft or later evidence must invalidate the appropriate review. A session-local result marker may be enough; do not introduce v3 just to persist it.

**Acceptance:** unchanged review makes zero new requests; updating source, nearby evidence, relevant rules/model or an eligible draft reruns the affected review; manual translation remains protected; partial failure/cancel does not mark unfinished reviews complete. Compare actual request counts and saved data before/after. **Rollback:** remove the skip marker and use current review behavior.

### 3. Diagnose structured-response retries without weakening validation

**Owned paths:** Ollama translator and response/parser tests. The completed run logged two rejected structured outputs; translate time includes the successful retry. The precise rejection reasons were not captured, so no parser/prompt root cause is claimed yet.

**Next step:** record a redacted rejection category/expected-vs-returned key counts, reproduce the actual shape in an offline fixture, then consider a prompt/schema adjustment or safe parsing fix. Keep missing-block, target-language and manual/provenance validation strict. Measure first-attempt acceptance and request count on several pages. **Rollback:** retain current strict parser and retry path.

### 4. Split OneOCR startup from recognition before changing its worker

**Evidence:** approximately 1.3–1.4 s per page here even for the two-block page. Source uses a fresh Python child worker and PNG/request files for every call. Startup/IPC are candidates, not a proven share of that time.

**Next step:** time image encoding, process startup, runtime/model load, recognition and response read separately. Only consider retaining one worker if startup dominates. Preserve crash isolation, timeout/cancel and recovery; do not move an unstable native OCR DLL into the GUI process for a timing win. Revert to the current one-shot worker if reliability worsens.

### Defer until a measured need

No extra Save cache, v3 migration, broad renderer rewrite, GPU-probe cache or concurrency framework. Current samples do not justify them. Large-chapter/4K scenes, visible canvas responsiveness, VRAM peak, cancellation under load and concurrent UI-edit/autosave stress remain separate measurements. Repeat an actual owner chapter after the first two optimizations before treating them as complete.

## Measurement failures and settings incident

- `run-01` exit 1: profiler shared its span stack across thumbnail/UI worker threads; fixed with thread-local stacks and a concurrent regression test.
- `run-02` exit 1: missing-model guard called a helper that recursively invoked the patched guard; fixed to check expected local paths directly. No missing model was downloaded.
- `run-03` exit 1: actual pipeline/export completed, but the counter patched the provider's client factory while the engine held an imported alias. Its request attribution is incomplete; excluded from authoritative results. `run-04` guards both aliases and verifies all 16 requests.
- A profiling-host cleanup defect closed the window **after** isolated-settings patches were removed, allowing test preferences to be written into the real app. Original preferences were not fully backed up, so exact restoration was not claimed. Source saves/images were unaffected. Fixed by closing the host inside the patch lifetime; `--init-only` test exit 0 confirms the real preferences fingerprint stays unchanged.
- The owner explicitly chose restoration to **GPU on, Windows OneOCR, LaMa, English → Thai, Ollama gemma4:31b-cloud**. Only those specified settings were written and reread successfully. No credentials were printed or changed.

The three profiler tests plus the batch-progress timing test pass: 4 passed, exit 0. They cover concurrent trace frames, failure propagation, output confinement to ignored build/ and duplicate progress markers. Runtime application source is unchanged in this measurement task. No Rust work was resumed. Ollama was initially stopped; the installed local server was started for the authorized measurements and remains available for normal use.
