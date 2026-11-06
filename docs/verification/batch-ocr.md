# Reviewed OCR across existing regions

6 November 2026, following `4b53c261` (page translation queue and lettering fitting). This checkpoint extends the existing page-selection dialog and local OCR review; it does not implement every missing automatic-processing feature.

## Delivered behavior

The play dialog selects translation or local English/Latin OCR, then current/all/individual pages with eligible counts. OCR captures existing blank-source regions in project/region order, bounded to the first 256 per run. Reads use the existing bundled PP-OCRv5 runtime sequentially off the UI thread. Crop previews are at most 320 × 180 pixels. No cloud key, upload, new dependency, project-format change or automatic translation is involved.

Reading and editing review drafts do not mutate project content. The result list retains successful suggestions alongside failed, waiting and skipped items. Accept-one or accept-all publishes only compatible nonempty drafts, each through the existing source-only Undo command. Existing lettering, accepted source and patches are preserved. Closing/reopening review retains edits; starting a new OCR run replaces previous unaccepted drafts with notice before Start. The report/retry toolbar identifies the latest batch operation. Failed/unread work requires explicit retry; successful/applied/stale items are excluded.

Document/page/region identity, crop geometry and accepted source own every result. Navigation, page insertion/reordering and lettering edits cannot redirect it. Removed pages/regions and changed input invalidate unfinished work, even if Undo restores it. Stop retains completed suggestions and prevents late acceptance. New/Open/Close cancels and clears the old session. Only accepted source enters `.moxzk`; previews, drafts and queue state do not persist or export. Review waits for active gestures/file/unsaved decisions and blocks workspace commands while open.

## Checks

`tests/Moxzk.Smoke/OcrBatchChecks.cs` drives real Avalonia controls/headless windows with the actual bundled OCR models and a network handler that rejects every request. Synthetic English dialogue is recognized as `ARE YOU AWAKE?`; one blank crop deliberately produces a per-item failure. Pages share filenames to expose index/name ownership errors. Checks cover:

- operation/page selection, exact eligible scope and partial success;
- insertion/reorder/navigation during reading, with no unintended page/frame processing;
- edited drafts retained through immediate row switching and closing/reopening review;
- accept-one/all, unchanged existing source/manual lettering and unselected pages;
- independent Undo/Redo and accepted-source/lettering `.moxzk` roundtrip;
- Stop/retry and removal plus immediate Undo, both during reading and after Stop with review closed;
- manually changed source/crop geometry and document replacement rejecting old work;
- the 256-target cap against a 257-region fixture without applying source;
- all review actions within a 1100 × 650 window, with rendered configuration/review frames inspected.

The first review-retention test found that a deferred text-change event could lose an edit when closing immediately. Review now commits the displayed item's draft before switching/closing. The ownership check also covers invalidating waiting/failed items while a stopped report is closed, so removing then undoing a page cannot revive its old work.

Release build with warnings as errors passed with zero warnings/errors. The complete smoke run with real OCR, opt-in real LaMa and the owner's WebP enabled exited 0. Existing translation contracts/queues, fitting/overflow, source-region links, projects/export, page management/drop and manual editor checks passed. Cloud translation responses were controlled; no owner key or quota was used. The LaMa checks used the already installed model, not a new download acceptance test.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/ocr-batch-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/ocr-batch-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/ocr-batch-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/ocr-batch.png
```

Screenshots: `artifacts/smoke/ocr-batch-config.png`, `ocr-batch-reviewed.png`, `ocr-batch-compact.png`. The isolated `artifacts/ocr-batch-build` output avoids replacing the owner's running executable. `git diff --check` passed; the separate Python worktree matched its recorded baseline. No version, installer or CI change was made.

## Limits and native acceptance

The owner subsequently reported testing all of this checkpoint's described functionality successfully in the actual app, including export and Undo/Redo. This records owner-reported native acceptance of the batch OCR workflow, in addition to the assistant's controlled checks. No individual test transcript or new output artifact was supplied with that report, so it does not independently establish every automated edge case or broader recognition quality.

Assistant interaction/rendering checks use Avalonia Headless on Windows. Narrator, Thai IME and mixed-DPI behavior were not separately reported or checked. The existing selected-OCR/translation/Clean native reports remain separate evidence.

Recognition remains English/Latin only and needs manually drawn gold regions. Quality beyond the synthetic and existing selected-OCR fixtures has not been evaluated across representative comics/languages. Reads are sequential, with a fresh existing engine per region and a two-minute per-item deadline; cancellation can wait for a native inference stage to return. No throughput/performance claim is made. Batch Clean, automatic region detection, OCR→translation chaining, autosave/resume of review drafts and Thai word-breaking improvements are outside this checkpoint.
