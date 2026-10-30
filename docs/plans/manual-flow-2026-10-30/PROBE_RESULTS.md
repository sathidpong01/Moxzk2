# Manual flow planning evidence — 30 October 2026

This records investigation, not an implemented fix. No application code or owner project was changed. The probe specifies the requested behaviour; in particular, creating a missing text object during Translate is a proposed UX change to the current separate Translate/Render stages.

## Reproduction

Run on the source Python/PySide environment:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_manual_flow_plan_probe.py -q --tb=short
```

Result: **4 failed in 19.85 seconds**, exit 1. Each failure reached the intended assertion; none was a setup/import/provider failure.

| Probe | Observed result |
| --- | --- |
| Accept a matching OCR reading for a block without translation, then click Translate corrected text | No translator call; status `Accept an OCR correction first.` |
| Translate a source block with no rendered text object | The returned translation is applied to TextBlock, but `image_viewer.text_items` remains empty |
| Refresh the current-page retranslation action for a page with source but no previous translation | QAction disabled |
| Enable manual controls on an image with no source blocks | Translate button enabled |

The first probe uses real panel button clicks and the OCR review controller, with deterministic OCR/translation stand-ins. The second uses the actual manual controller and replaces the translation service operation with a deterministic result. All tests use an offscreen QApplication and the repository's isolated preferences/credentials fixture. There were no live provider calls.

The probe is retained as `probe_manual_flow.py.txt`, outside test collection, so an intentionally failing investigation does not break the normal suite. To repeat it, copy it to a **new** `tests/test_manual_flow_plan_probe.py` (first check that this destination does not exist), run the command above, and remove that temporary copy afterward. Future implementation should turn these into permanent regression coverage through the appropriate existing test modules rather than keep a second harness.

## Existing coverage baseline

```powershell
.venv/Scripts/python.exe -m pytest tests/test_manual_ocr.py tests/test_ollama_ocr_review.py tests/test_retranslation.py tests/test_retranslation_flow.py tests/test_project_reopen_edits.py -q --tb=short
```

Result: **46 passed, 23 subtests passed, 1 warning in 47.97 seconds**, exit 0. Warning: existing `QFontDatabase()` deprecation at `app/ui/main_window/tools.py:133`. These passing tests do not cover the four desired-behaviour probes above.

The elapsed times are test execution durations, **not** UI latency or performance benchmarks. No app performance improvement has been measured or claimed.

## Read-only owner save evidence

Inspected `image tester/main.mxpr` through SQLite `mode=ro`, decoding page rows with the installed MessagePack codec and `ProjectDecoder`:

- 21 page rows; saved current index 19. The screenshots show unsaved changes, so this is not asserted to be the exact screenshot state.
- `21.webp`: 7 TextBlocks with nonempty source, 7 with nonempty translations, **6 saved text objects**. Follow-up implementation inspection found that one translation is only `...`: there are **6 usable translations**, not 7. That region needs translation before rendering; the counts alone did not prove a missing usable saved layer.
- One TextBlock has an empty object_id; the six other block IDs correspond to the six saved text object IDs. Exact live rendering association must still use the existing identity/geometry matcher.
- Its page state contains blocks, strokes, languages, skip status, story facts and viewer state. The manifest contains current page/history, image references and story settings; it has no project workflow mode or accepted-OCR pending queue.
- `20.webp` has no saved TextBlocks or text objects. Its state should remain untouched by a repair of page 21.

The original save was not opened for writing or re-saved. No recovered save or batch output was generated.

## Remaining limits

- Did not drive the owner's currently running window, invoke Gemini/Ollama, or verify packaged behaviour.
- Matching OCR reproduces the same warning, but does not prove which acceptance path the owner used. Accepted differences followed by another review, Undo/Redo or block replacement also need regression coverage.
- A current-page retranslation action already exists in source. The source-only gating failure does not explain every possible failure on an already translated page; reopen and actual-menu acceptance remain implementation gates.
- The owner save proves a block/layer count mismatch, not that the translation provider failed. See the implementation results for the punctuation-only translation and separate saved-layer restoration checks.
