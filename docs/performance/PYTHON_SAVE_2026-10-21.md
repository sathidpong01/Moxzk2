# Python Save/autosave investigation — 21 October 2026

Scope: Python/PySide only, on `codex/python-return`. Rust migration remains paused. No save-format change, model downloads or live AI calls. Owner `.mxpr` and images remain immutable.

## Reproduced defects and fixes

- **Rollback:** a save that inserted a new image then encountered a missing file left the cached SQLite connection in a transaction with new blob data. New failure-injection test failed before the fix. The transaction now covers blob insertion, page encoding and row updates, rolling back on preparation errors too.
- **Overlapping writers:** two saves to the same destination could enter blob reads together. An event-gated two-thread test failed before the fix. A single save lock now serializes writers, including Save As that may read assets from another project. Closing a cached connection also waits for active saves. Lazy image readers retain their existing behavior; this is not a new reader/writer architecture.
- **Worker reading later state:** manual Save, ordinary autosave and batch-page autosave now capture metadata before scheduling their worker. Workers receive independent snapshots, including settings, page state, paths/history references, patches, Story metadata and batch report. Decoded history images are represented by counts/placeholders because the writer only needs their indices and reads assets by path.
- **Failed autosave marked clean:** `GenericWorker` emits `finished` after `error`. Both autosave callbacks previously cleared dirty/recovery state on that path. They now retain dirty/recovery state after an error. Tests cover ordinary and batch autosave and verify queued snapshots do not change after later edits.
- **Progress timings:** existing batch progress logging now records elapsed milliseconds between distinct `(page index, step)` markers. Repeated markers do not reset the start. These intervals help locate expensive stages; they are not individual inference/kernel timings. The final interval has no completion measurement until another marker arrives.

Snapshots use the existing MessagePack save codec rather than `deepcopy`, which cannot copy Qt painter paths. A regression compares exact saved table rows for QColor, QPainterPath, NumPy brush data, TextBlock/manual translation, history and unknown page fields. This does not add a new schema or dependency.

## Commands and outcomes

Initial command: `.venv/Scripts/python.exe -m pytest tests/test_project_save_consistency.py -q` — **exit 1, two failures**: transaction remained open and second writer entered blob reads.

Separate initial autosave failure command: `.venv/Scripts/python.exe -m pytest tests/test_project_save_consistency.py::test_autosave_error_then_finished_keeps_dirty_and_recovery -q` — **exit 1**, clean callback incorrectly called after a simulated disk-full error.

Final regression command:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_project_save_consistency.py tests/test_batch_progress_timing.py tests/test_project_session.py tests/test_startup_dirty.py tests/test_unsaved_changes_dialog.py tests/test_image_navigation_cache.py tests/test_vertical_unicode.py tests/test_text_outline_rendering.py -q
```

**Exit 0: 36 passed, 7 subtests passed**, 11.34 seconds. One existing QFontDatabase deprecation warning. Intermediate failures were retained under `build/python-save/`: an invalid test fixture used QFont/QTransform objects unsupported by the existing save codec; corrected to the actual scalar font/rotation representation. The corrected Qt fixture then exposed the real QPainterPath deepcopy failure; implementation changed to the existing codec, with the same preservation assertions retained.

## Save profile

Reproducible offline tool: `tools/benchmark_project_save.py --output <fresh-directory>`, invoked through `.venv/Scripts/python.exe`. It generates 10/100/300-page projects with tiny PNGs and 40 text metadata entries per page. It measures actual writer calls with timing wrappers; source reads, hashing, serialization and SQLite execute/commit time are separate. SQLite cursor-fetch and Python bookkeeping remain in the residual wall time. Schema/connection setup is primed before the timed writer. Instrumentation adds overhead.

Commands run, all exit 0:

```powershell
.venv/Scripts/python.exe tools/benchmark_project_save.py --output build/python-save/baseline
.venv/Scripts/python.exe tools/benchmark_project_save.py --output build/python-save/after
.venv/Scripts/python.exe tools/benchmark_project_save.py --output build/python-save/final
```

Baseline predates snapshot capture and writer fixes. `after` profiles the corrected writer without UI snapshot capture. `final` profiles the snapshot path and records snapshot time separately. These are single observations, not statistically controlled before/after speed claims. Paths differ, affecting encoded metadata size slightly. First-save disk/antivirus/cache variation is substantial.

| Generated pages | Baseline unchanged writer, two observations | Final unchanged writer, two observations | Final snapshot capture, same observations |
|---|---:|---:|---:|
| 10 | 8.3 / 5.9 ms | 7.6 / 6.3 ms | 1.0 / 1.1 ms |
| 100 | 19.1 / 21.6 ms | 21.5 / 22.3 ms | 11.4 / 11.1 ms |
| 300 | 52.9 / 52.0 ms | 59.7 / 59.9 ms | 30.4 / 29.8 ms |

At 300 pages, baseline one-page edit was 57.2 ms; final writer 61.8 ms plus 28.6 ms snapshot capture. Repeated and one-page-edit saves read **zero image bytes** and do no image hashing. Baseline page serialization was approximately 7–8 ms for 300 pages, so dirty-page serialization tracking is deferred. The correctness snapshot has a measurable cost; this work does **not** claim a speed improvement. Preserve the cheap existing blob reuse path rather than introducing a new save format or broad cache framework.

## Actual Kiwi copy audit

Offline helper `build/python-save/kiwi_snapshot_audit.py` exited 0. It loaded a byte copy of `image tester/Kiwi bubble tea.mxpr` using the production Python loader, restored saved settings/report into a minimal host, then saved two other byte copies through direct and snapshot paths.

- All output SQLite tables match exactly between the direct and snapshot paths; output files have identical SHA256 `91c74c54a0d9a2036ee0c9d65939a946e3fcf46f9f1839720cea6af9dd5853c9`.
- Both contain 33 page rows, all 463 original blob rows/bytes, 1 batch report and 1,431 source fingerprints.
- Owner source and input-copy SHA256 remain `446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285`.
- Snapshot capture on this run took **97.4 ms**. This is useful latency evidence; it is not a complete physical desktop/large-chapter stress test.

Small evidence copies live in `python-save-2026-10-21/` next to this report. Full generated projects, failure logs and helper remain ignored under `build/python-save/`.

## Limits and next decisions

- No physical GUI batch run with concurrent edits, GPU/VRAM/resource stress, real inference or power-loss test was performed. Snapshot tests establish independence after capture and preserve the codec output; they do not prove a transaction across every background pipeline mutation while capture itself is running. Batch still has existing background state mutations. A document-wide mutation protocol would need its own focused reproduction and reviewed change.
- No dirty-page cache, v3 port, provider change, model-cache rewrite or Webtoon removal. Model/cache tuning requires real stage timings and memory evidence from the owner's Python workload first.
- Asset bytes are read by path when the save worker runs; externally replacing source files during Save is outside the snapshot guarantee.
- Python continues to save `.mxpr` v2. Existing temp-file replacement for non-SQLite conversion remains; normal SQLite saves use transaction rollback rather than whole-file atomic replacement.
