# Chosen-page detection verification — 13 November 2026

The owner authorized plan item 3 after the Google API and Thai lettering checkpoints. This extends the existing pinned local detector and review; no detector/model, cloud transport, package, project-format or Clean-performance change.

## Delivered flow

▶ → choose local multi-page Detect → select current/all/individual pages → start → inspect each page through the existing preview/candidate controls and new native page/status selector → include/exclude and arrange reading order → accept the displayed page. Acceptance is one Undo per page. Other pages remain drafts until individually accepted. Closing review retains inclusion/order and proposals; Report reopens the latest queue. Stop preserves completed proposals, and retry reads only compatible unfinished/failed pages. Starting a new queue explicitly replaces the previous queue's drafts; New/Open/Close clears session state.

Each item owns its captured document/page identity and original detection inputs. Insertion/reordering/duplicate filenames never redirect it or add pages to the run. Removal or region-geometry edits permanently mark unfinished items stale within that run, including Undo restoration. Source/lettering edits remain usable. Applied results are read-only and cannot be accepted again or revived by Undo. Empty/failed/stale pages can be inspected without blocking valid pages. Existing 256-candidate, 32-million-pixel and 3.5:1 limits apply per page. Initial sorting still uses Y then X; no semantic reading-order inference or automatic OCR/translation/Clean.

## Checks

`DetectionBatchChecks.cs` drives the real installed pinned ONNX detector against the owner's local `06.webp` (2030 × 2880), with a rejecting HTTP handler for translation. The original seven candidates include an ellipsis, so the existing review/exclusion remains necessary. One existing source region is filtered, leaving six new candidates. This is one-page quality evidence, not a representative detector benchmark.

Focused checks passed:

- Native page-operation setup, multiple selected pages with identical filenames, page insertion/reorder/navigation during inference, no unaccepted mutation and no redirected output.
- Existing source/lettering retained, inclusion all/none, candidate order retained when switching pages or closing/reopening review, and repeat acceptance disabled.
- One independent Undo/Redo for each accepted page, exact region IDs/order through `.moxzk` save/reopen.
- Stop/retry, ready drafts retained, page removal while reading or after review followed by Undo, harmless accepted-source editing and automatic-context switching during inference, an empty page selection preserving old drafts, geometry edits/Undo, and replacement document lifetime.
- Blank-page zero results and an unsupported long-page failure alongside a successful page; failure does not stop the other page.
- Rendered review inspected at 1100 × 650, with page selector/results/accept/retry bounds checked. Screenshot: ignored `artifacts/smoke/detection-batch/detection-batch-compact.png`.

Release build: zero warnings/errors. Full smoke: exit `0` on the final build, including real single/multi-page detection, local OCR, Clean ownership/masks, Google/context controlled contracts, page management, typography/history and persistence/PNG/ZIP. Optional actual LaMa inference was skipped because `MOXZK_CLEAN_TEST_MODEL` was not set. Focused log: ignored `artifacts/detection-batch-focused.log`, exit `0`; build log: `artifacts/detection-batch-build.log`. Final full-suite log/exit: `artifacts/detection-batch-final.log` / `artifacts/detection-batch-final.exit`. Locked restore also passed (`artifacts/detection-batch-restore.log`).

```powershell
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-detection-batch-20261113'
# Use a local page containing several dialogue crops; no image is uploaded.
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/06.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-detection-batch-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' --detection-batch artifacts/smoke/detection-batch
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-detection-batch-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' artifacts/smoke/detection-batch-full/full.png
```

The isolated build does not replace the owner's running executable. Native owner acceptance, first-use network download/recovery, Narrator and mixed-DPI behavior remain unchecked in this checkpoint. No speed benchmark or Clean optimization was performed. Session drafts are intentionally not saved; save accepted regions before exiting. No commit/push was requested for this implementation turn.
