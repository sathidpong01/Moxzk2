# Save completion and closing — 29 October 2026

## Owner report and preserved evidence

The owner reported complete Clean/translation output disappearing after Save,
immediate close and reopen. The example is `21.webp` in
`image tester/main.mxpr`. Read-only SQLite inspection found seven blocks, six
rendered text objects and six inpaint patches. The first block's saved source
is `题新题`, translation is `...`, and it has no rendered text object. The
punctuation-only translation also explains why that block is excluded from
rendering/inpainting. The SQLite `quick_check` returned `ok`.

This establishes that the incomplete page is already in the stored state; it
does not establish when the complete translation was replaced or omitted.
There is no captured pre-close in-memory state to compare against. Do not
claim that closing during Save is proven to have caused this particular page.

Consistent SQLite backups were made through read-only source connections to
`image tester/save-investigation-20261029-184355/main.mxpr`. A recovery file was
listed earlier, but it was absent by the backup attempt; no recovery copy was
made and its page contents were not inspected. The live owner application may
have changed recovery during this investigation; the reason it disappeared is
not established. The owner's main project was not edited or saved over. The
missing historical translation has not been reconstructed.

## Reproduced failures

The pre-fix focused command was:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_save_close_flow.py tests/test_save_job_callbacks.py -k 'close_during_save or save_then_close or save_is_pending' -q
```

Three tests failed. A close event was accepted and temporary assets deleted
despite a pending save; the Save-and-close callback unconditionally bypassed
unsaved changes made after snapshot capture; and queued/in-flight saves had
no queryable lifecycle for the close path. The first test uses the actual
window close handler and a sentinel temporary Clean asset.

## Changes

- Track existing save tickets from snapshot capture, including queued manual,
  realtime and batch autosaves. Closing polls their completion asynchronously
  through both disk writing and UI success/error handling, without shutting
  down workers, closing stores or deleting temporary assets.
  Once writes finish, normal close/unsaved-change handling resumes.
- Save-and-close bypasses the unsaved prompt only if the current document is
  actually clean. Edits made while saving remain dirty. A successful older
  snapshot no longer removes recovery for newer unsaved edits.
- Manual Save shows a persistent `Saving project…` message. Only a successful
  committed current save shows `Project saved.`; a saved older revision reports
  that newer changes still need saving. Failures retain existing error handling.
- Cancelling queued work marks dropped save tickets cancelled and completes
  their UI cleanup, so a cancelled job cannot leave closing waiting forever.
  The save is explicitly reported cancelled and does not mark the project clean.
- README and compiled Thai catalogs describe the behavior. Save format,
  inference providers and project content are unchanged.

## Verification

The asynchronous integration test uses the real task runner, worker, SQLite
writer and close handler. It inserts two actual inpaint patches and two text
objects, pauses the writer before persistence, requests close, asserts that the
window and source assets remain alive, releases the writer, waits for automatic
close, and reopens the resulting `.mxpr`. It verifies both translations, both
saved text objects and decoded white patch pixels. Model inference is excluded;
this test exercises publication, persistence and lifetime of its output.

Focused Save/close/cancellation/Undo/catalog tests: **45 passed, 5 subtests** in
8.25 seconds. The existing QFontDatabase deprecation warnings remain. The
repository's existing `tests/conftest.py` redirects settings, credentials and
LOCALAPPDATA/autosave storage to temporary test directories.

The expanded combined command (the six Save-related files plus
`test_thai_qt_translation.py`, `test_ollama_ocr_review.py`,
`test_ocr_review_recovery.py`, `test_text_block_item_matching.py` and
`test_restored_page_drag.py`) passed **95 tests and 5 subtests** in 34.69 seconds.
An earlier expanded run exposed an English-only OCR test assertion after the
Thai catalog was loaded; it now compares the translated message. A close race
seen while disk completion preceded its queued UI callback is covered by
keeping the save pending through callback completion. The final focused Save
run also passed 38 tests and 5 subtests. Catalog compilation and
`git diff --check` passed.

No visible desktop or packaged-app acceptance was performed. The owner's
Clean/translation inference sequence was not replayed. Test elapsed times are
correctness-run evidence, not a performance comparison or speedup claim.

## Release checks

For release 2.2.1, the full suite ran 642 tests: 641 passed and the offline
save-order probe failed because its headless owner cannot parent the new Save
message widget. The probe now mocks that UI boundary, like the other headless
save tests. Its regression group, save callbacks and version checks were rerun:
51 passed. No production code changed to accommodate the fixture. The version
policy check against the previous HEAD and `git diff --check` passed.
