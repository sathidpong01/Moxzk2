# Python optimization and modern Ollama acceptance — 22 October 2026

Python/PySide source application on `codex/python-return`; Rust remains paused. This closes the implementation and source-runtime checks in the [optimization plan](../plans/PYTHON_OPTIMIZATION_PLAN_2026-10-22.md). It does not certify an installer or human translation quality. `.mxpr` remains v2.

## What changed

| Step | Delivered behavior and evidence |
|---|---|
| S0 | Baseline reproductions for B01–B03 retained; executable green regressions now exercise production methods. Profiling isolates preferences and writes only new `build/` copies. |
| S1 | Save snapshots carry document generation and per-destination ordering tickets. Older jobs cannot overwrite a newer successful snapshot; stale callbacks cannot clean or change a newly opened document. Existing SQLite transaction/rollback and v2 compatibility remain. |
| S2 | Story corrections match stable object IDs, with only unambiguous legacy fallback. Cancel/document guards apply before checkpoint, dispatch and commit. Manual translations and ambiguous objects are preserved. |
| S3 | Desktop batches retain bounded model instances; reset/close/idle release is serialized with active model work. The provisional idle timeout is 120 seconds. Ten repeated desktop batches created no additional ONNX sessions. |
| S4 | Automatic review skips identical successful inputs, including relevant context/settings/bindings. Failed/partial/cancelled review is not marked complete; explicit review still runs. |
| S5 | Retry diagnostics distinguish language, ID/schema and JSON syntax rejection. First-request language and JSON punctuation instructions reduce observed retries while preserving strict validation and the four-attempt limit. |
| S6 | Reuse the isolated OneOCR worker in source runs; frozen builds keep the existing one-shot fallback. See the [OCR measurement and Windows race regression](PYTHON_ONEOCR_2026-10-22.md). |
| S7 | Visible Qt whole chapter, ten repeats, live cancellation, 4K copied input, edit/Undo/Redo/Save/Save As/reopen/ZIP and data audits completed. Tests and limits are recorded below. |

Additional bugs discovered and fixed during implementation:

- B04: newly detected blocks were published beside an old layout while translation was pending. Build the page result locally and publish blocks/layout together; inference and network waits do not hold the snapshot lock.
- B05: both error and finished advanced the task queue. One failure could launch two queued workers; queue regression covers single advancement.
- B06: clearing a selected text widget queued an empty edit that could later overwrite a reopened object with the same ID. Flush edits and clear selection before reset. The 33-page Kiwi copy now preserves the edited text through reopening.
- B07: a Windows sharing violation could briefly prevent reading an atomically published OneOCR response. Retry only native sharing/lock codes 32/33 within the original deadline, retaining cancellation, process-exit and permanent-permission handling. A real held-handle regression and 2,000 actual-worker calls pass.
- GUI test isolation exposed callbacks surviving their widgets and a real window not being closed in a test. QObject-owned timers and explicit teardown fix the lifetime failures. Test QSettings/keyring/appdata are isolated at collection time.

## Modern Ollama

Installed Ollama **0.40.8** and Python SDK **0.6.2** were kept. Only **`gemma4:31b-cloud` through Ollama** was used for live AI. No provider/model switch or installation was performed. [Research and primary sources](../research/OLLAMA_GEMMA4_2026-10-22.md), [provider implementation/tests](PYTHON_OLLAMA_MODERN_2026-10-22.md).

Actual discovery reports completion/thinking/tools/vision, thinking values `[false,true]` with default false, and a 262144-token model window. The application retains its **8192 request context budget**; it does not silently increase requests to the model maximum. Cloud requests omit the local runner's `num_ctx` option. Metadata and optional cached-token counters survive the SDK's response parsing.

Cloud output is not guaranteed constrained JSON. Requests include the schema and concrete syntax instructions; existing validators still require exact IDs, complete translations, target language and source evidence. Malformed responses are rejected rather than repaired into guessed translations.

Real inference uses a per-request official async client in the existing background worker. Cancel closes that request connection and invalidates late results; it does not close another caller's metadata client. Offline loopback tests verify connection EOF and a usable subsequent request. Live cancellation confirms no partial page apply. Hosted GPU/billing stop time was not measured.

## Measurements

Environment: Windows developer machine, Python 3.12.14, ONNX Runtime 1.30.0, RTX 3050 8 GiB. Detector and LaMa sessions report CUDA with CPU fallback. GPU figures below are **total device use**, including desktop/other processes. Latencies are samples, not an SLA or a controlled before/after whole-chapter speedup.

| Check | Measured result |
|---|---|
| Whole raw chapter | 28 inputs, **26 nonblank pages complete**, two independently verified pure-white pages skipped as expected; **182.754 s** |
| Same page reprocessed ten times after chapter | **4.227–5.726 s** per batch; this is one page each time, not the whole chapter |
| Explicit whole-chapter Story review | **38.927 s**, 25 review requests; manual review bypasses automatic skip markers |
| Export all 28 pages | **2.277 s** |
| LaMa fixed image/mask, fresh / warm / after actual release | **12.410 / 1.230 / 12.347 s**; warm is about **90% less waiting**, all three outputs pixel-identical within this provider |
| OneOCR prior isolated measurement | One-shot median **1.213 s** → warm median **0.333 s**, about **72.5% less waiting**; identical ordered OCR text hashes over 30 calls |
| Live in-flight cancellation | Request span **124.945 ms**, enclosing Translate **125.327 ms**, then cancelled with unchanged page snapshot; not a separate button-to-idle or billing SLA |
| 4K copied-input pipeline | First **27.663 s**, warm **10.126 s**; actual cancel/retry and editor/save/export checks pass |

Whole-chapter/repeat run had **103 successful HTTP responses and one cancelled dispatch**. Successful responses: 36 translation, 60 review, seven checkpoint. Each warm one-page repeat used one translation and one review; unchanged neighboring pages were not reviewed again. Explicit final review used 25 requests.

Logs show **94 of 95 accepted translation/review chunks succeeded on attempt one (98.95%)**, one succeeded on attempt two, none exhausted retries. Checkpoints are outside that denominator. Available cached-input counts total **161344 / 240787 input tokens (67.0%)**; these counters are descriptive, not a billing or quality guarantee.

| Resource boundary | Process-tree RSS bytes | Total GPU MiB | ONNX sessions created |
|---|---:|---:|---:|
| Imported | 479797248 | 1298 | 0 |
| First chapter | 1954398208 | 2701 | 2 |
| Warm batch 1 | 1956007936 | 2705 | 2 |
| Warm batch 2 | 1965740032 | 2702 | 2 |
| Warm batch 5 | 1973899264 | 2720 | 2 |
| Warm batch 10 | 1984262144 | 2697 | 2 |

Whole-run sampled peak RSS was **2045878272 bytes (1.91 GiB)**; maximum sampled/boundary device use **2720 MiB**. RSS grew about 27 MiB from first chapter to repeat ten, including retained project/Undo state; this is evidence of bounded observed instances, not proof of zero leaks. The 4K sample peaked at **2597474304 bytes (2.42 GiB)** and **2701 MiB total GPU**.

## Persistence and editor acceptance

The visible desktop checks immediate sidebar→canvas and canvas-signal→sidebar updates, Undo/Redo, manual Save, Save As, reopen and a selected-page ZIP. This exercises real item signals and controllers; it is not a claim that every physical keyboard/IME gesture was manually tried. The 4K screenshot was also inspected for the existing overall layout.

The original **Kiwi bubble tea.mxpr** SHA-256 remains `446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285`. Kiwi audit: 32 unedited pages remain canonically exact; the edited page has the expected translation/layout/legacy-ID changes. Manifest, history, patches, Story and unknown fields are preserved. Fresh Save As excludes 59 already-unreferenced original blob rows; all referenced assets remain valid. The copied-database production probe preserves all 463 original blobs. [Detailed data audit](PYTHON_DATA_AUDIT_2026-10-22.md).

Raw 28-page manual Save and Save As are byte-identical. Reopen/materialization changes extraction paths and reference IDs, so compare canonical page data and asset hashes rather than SQLite bytes. Both ZIPs are separately CRC-checked. `summarized_story_pages` is a set: path sorting before/after extraction can change its serialized order without changing membership; the audit normalizes this known set while retaining other list order.

All live acceptance runs report unchanged owner input hashes and preferences fingerprint `ca0240d01de2f09d6409093f9c0fea8ff9015176143ad41604613354d352f872`. Owner defaults remain GPU, OneOCR, LaMa, English→Thai and Ollama gemma4:31b-cloud. Private rejected responses, screenshots and owner projects stay in ignored `build/`, not Git.

## Reproduction and failure history

Run from repo root; choose a fresh output directory each time:

```powershell
.venv/Scripts/python.exe -m pytest -q
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/python-workflow/next-chapter --desktop --all-pages --acceptance --repeat-batches 10
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/python-workflow/next-4k --desktop --pages 0 --upscale-long-edge 4096 --acceptance
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/python-workflow/next-cache --cache-only-from build/python-workflow/modern-chapter-02/project.mxpr
```

Authoritative local artifacts:

- `build/python-workflow/modern-chapter-02/`: result/events/log, raw Save/Save As, final project and 28-page/selected ZIPs.
- `build/python-workflow/modern-4k-01/`: 4096-pixel copied input and acceptance results.
- `build/python-workflow/modern-cache-final/`: actual release/reload pixel-parity check.
- `build/python-workflow/optimization-kiwi-05/`: 33-page existing-project GUI lane.
- `build/python-project-audit/modern-final-02/`: canonical raw chapter comparison and 28-page ZIP check.
- `build/python-plan/full-suite-final-02.log`: final full regression log.

Failures are retained: `modern-chapter-01`/`modern-diagnose-01` rejected invalid cloud JSON; the first chapter harness also failed to click Cancel because its cross-thread timer did not run. The harness now polls an event on the GUI thread and clicks the actual Cancel button. `full-suite-final-01.log` records 461 passes and the real OneOCR sharing failure; it is superseded only after B07's fix and a clean full run. No failed run is relabeled PASS.

Final regression result: **470 passed, 85 subtests passed, 4 warnings, 238.29 s**, exit 0. Warnings are existing deprecated `QMouseEvent.pos()` calls in four pan/drag cases; there are no suppressed test failures or unhandled Qt tracebacks. The subsequent audit-only set-order regression passes separately with **3 focused tests**. The final profiler error gate/settings-isolation check (`modern-isolation-final`, no inference) also reports PASS with zero failed events/logged errors and unchanged owner input/preferences hashes. Earlier successful live runs were independently checked for zero failed events and ERROR/CRITICAL log entries before using their results.

## Remaining limits

No clean-machine installer/frozen-worker acceptance or packaged release rebuild was performed. Frozen OneOCR retains one-shot behavior. Translation style, OCR accuracy on every script and detection/inpainting quality still need the owner's visual judgment. The 4K test is an enlarged copy, not an independent collection of naturally high-resolution pages. Idle timing and resource use are provisional for this measured machine; do not infer a universal memory ceiling.
