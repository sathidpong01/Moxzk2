# Python return checkpoint — 21 October 2026

Current direction, 25 October 2026: the owner ended the Rust migration, requested merging the Python work into `main`, and authorized removing local Rust artifacts. The archive and preservation notes below describe the historical checkpoint; consult [the cleanup record](research/RUST_CLEANUP_2026-10-25.md) for the current local inventory and retained project data. Python/PySide and `.mxpr` v2 remain active.

The owner paused Rust migration and returned development to Python/PySide. This branch, `codex/python-return`, starts from `origin/main` (`1b5b2f8386dbb6ccce0d6dcfa3f089a79119748c`), not from the unfinished native app. It does not migrate the Python save format.

## Preserved Rust work and workspace cleanup

- Remote archive branch: `codex/rust-migration-paused-2026-10-21`, commit `0c9110ef91051a462db53538c76fbf422cd9d359`. Its `docs/rust-migration/STATUS.md` records known failures, test evidence and the incomplete preview ABI. Do not resume migration without a new owner request.
- Rust source was removed from the active checkout by switching branches. Remaining local native build outputs, SDKs, test artifacts and the DirectML probe environment were moved outside the project to `D:\Project\Moxzk Rust Archive 2026-10-21`.
- The first PowerShell directory move stopped on a permissions/read-only error after partial progress. No files were deleted. The remaining directory was then renamed atomically on the same volume. Thus historical `build/` is preserved in **both** archive `build/` and `build-remainder/`; restoring it requires combining these two trees, checking any overlapping files before overwrite. The only overlapping top-level directory observed was `ocr-reuse-pure-src`.
- Native crate `target/` leftovers are in archive `rust/`. The modified migration graph and its caches are in archive `graphify-out/`; the active checkout's tracked graph was restored from Python main. Root pytest/ruff/bytecode caches were archived too.
- Python `.venv`, runtime resources, installed Python packages, legacy `dist/` and `release/`, owner images and saves are retained. Owner fixture additions/deletions remain local and unstaged. Archiving on the same drive tidies the workspace; it does not reclaim that drive's free space.

## Changes reused in Python

Only three Python source files and their focused tests were restored from the archive branch:

1. `app/projects/session.py`: prefer loaded project glossary/memory/auto-memory values over previous settings, snapshot fallback before clearing the session, and materialize lazy SQLite images even after a `None` cache placeholder. This fixes the headless ProjectSession path; the desktop uses its own live state, so this is not evidence of faster interactive saves.
2. `app/ui/canvas/text/metrics.py`: use Qt's font key to distinguish font state such as underline and cache precise bounds with the actual ascent. This corrects stale geometry reuse; it is not a measured speed improvement.
3. `app/ui/canvas/text/vertical_layout.py`: use UTF-16 offsets consistently with Qt so emoji/supplementary characters do not truncate or misalign later text in vertical layout. Existing layout and renderer remain in place.

Validation (exit 0):

```powershell
.venv/Scripts/python.exe -m pytest tests/test_project_session.py tests/test_vertical_unicode.py tests/test_text_outline_rendering.py tests/test_image_navigation_cache.py tests/test_list_view_image_loader_cache.py tests/test_text_block_item_matching.py -q
```

Result: **25 passed, 2 subtests passed**, 10.76 seconds. One existing `QFontDatabase()` deprecation warning from `app/ui/main_window/tools.py`; no suppressed failure. No live provider/model requests and no owner save writes. This is focused regression coverage, not full desktop/manual acceptance.

## What the migration taught us about possible bottlenecks

Implementation: the owner authorized the complete [Python optimization plan, 22 October](plans/PYTHON_OPTIMIZATION_PLAN_2026-10-22.md). S0–S7 source implementation and acceptance are complete; [final results](performance/PYTHON_OPTIMIZATION_RESULTS_2026-10-22.md) record correctness fixes, modern Ollama, additional reproduced bugs, whole-chapter/4K checks and remaining packaged/human-quality limits. Rust remains paused. Earlier passing save tests do not substitute for the ordering, stale callback and whole-flow regressions added in this round.

Measured next: [Python workflow profile and ordered plan, 22 October](performance/PYTHON_WORKFLOW_2026-10-22.md). Actual model teardown/reconstruction and Ollama/Story requests dominate the measured sample; Save is small. This report supersedes speculation about the dominant bottleneck below.

Follow-up implemented on 21 October: [Python Save/autosave investigation](performance/PYTHON_SAVE_2026-10-21.md) records reproduced rollback/concurrency/autosave failures, fixes, snapshot overhead and actual Kiwi-copy evidence. The table below records the initial candidates before that investigation; consult the follow-up for their current status.

These are source-backed candidates for measurement, not measured Python bottlenecks or implemented optimizations.

| Priority | Existing Python behavior | Useful next measurement/change |
|---|---|---|
| 1 — Save serialization | `project_state_v2.py` assembles and MessagePack-serializes every page, then loads existing row blobs and only writes changed rows. Existing blob fingerprints/lazy references already avoid many image reads/hashes. | Measure unchanged Save and one-page edit at increasing chapter sizes. Separate serialization, blob read/hash and SQLite time. If serialization dominates, track dirty page revisions and encode only changed pages while preserving global manifest/order/history. |
| 1 — Save consistency | Batch autosave already coalesces pending requests in `ProjectsController._on_batch_page_done`. Workers save live application data; serialization and blob work occur before the final row-write lock scope. | Stress edit/navigation/batch autosave together and verify each saved file has one consistent revision. If needed, snapshot the document on the UI thread and serialize that immutable snapshot in one save worker. Do not add another autosave queue before proving a gap. |
| 2 — Model and image memory | Inpainting already caches its instance by model/backend/device; pipeline caches OCR/translation; image navigation has cache tests. | Measure cold versus warm Detect/OCR/Clean, page decode, peak RSS/VRAM and cancellation. Retain useful caches and bound them based on real chapter sizes; do not recreate models per page or clear GPU caches indiscriminately. |
| 2 — Translation/Story | Batch stages and per-page progress already exist; model/network latency can dominate. | Record per-stage elapsed time and request counts. Reuse the migration's exact page/block association, manual-edit protection, partial-failure and Story-tail acceptance ideas as Python regression tests before changing batching/concurrency. |
| 3 — Save durability/schema | Python already uses SQLite transaction scopes and incremental row comparison; non-SQLite conversion uses a temporary file then replace. Native v3 and native atomic/no-clobber work are separate implementations. | Add failure-injection and old-project/unknown-data preservation tests before changing the format or save lifecycle. Do not claim all normal SQLite saves use whole-file atomic replacement. |

The native auxiliary-table transaction improvement (224.22s to 4.62s in its six-case Rust roundtrip group) was measured on the Rust converter. **It is not a Python speedup**: Python already has its own transaction scopes. Do not copy the native workaround blindly.

Keep Python v2 `.mxpr` as the active save format. Do not assume a native v3 save is editable in the legacy desktop app; use the original v1/v2 save or an independently verified copy. Owner Kiwi input remains immutable. A v3 reader/format migration, new inference providers, removing Webtoon, and broad save/pipeline refactoring are deferred until the owner requests them and there is a failing correctness test or measured bottleneck.

Direction update, 24 October 2026: the owner requested a [combined page-only architecture plan](plans/PAGE_ONLY_ARCHITECTURE_PLAN_2026-10-24.md), including complete Webtoon removal because their workflow uses separate manga pages. They require no compatibility with old Webtoon projects. This supersedes the Webtoon deferral above; the plan also scopes the source-backed duplication findings for later focused changes. It does not resume Rust, migrate the save format, or mean implementation has started.

Implementation update, 24 October 2026: the page-only plan is now implemented in source, including Webtoon removal and ZIP/current-page-only export. Shared translation and save policies remain inside the existing modules. See [the implementation results](research/PAGE_ONLY_ARCHITECTURE_RESULTS_2026-10-24.md) for actual validation and limits. Rust and the save format are unchanged.

Implementation update, 25 October 2026: pending text commits, origin-bound Undo, page lifetimes and asynchronous result admission now protect the page workflow. Save adds transaction-level reference checks and retains full snapshots; the measurement gate did not justify incremental snapshots or a new asset allocator. See [Text State and Save results](research/TEXT_STATE_AND_SAVE_RESULTS_2026-10-25.md) for the generated and owner-copy measurements, automated/native acceptance, and remaining limits.
