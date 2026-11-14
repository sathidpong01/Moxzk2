# Guided page workflow — 15 November 2026

After delivering selected-page retranslation, the owner requested the next planned step. This connects **Detect → review regions → OCR → accept source → ordinary Translate** on selected pages. Clean stays separate and its performance issue remains deferred. The preceding uncommitted retranslation work is retained.

## Delivered flow

▶ adds **Detect → OCR → Translate · ตรวจผลก่อนต่อขั้น** after the existing five choices. Setup names the review gates, the 256-target OCR batch size, Google settings at translation time, and replacement of the previous Detect/OCR session drafts. Empty page selection starts nothing.

The existing detection review gains **ต่อ: OCR** (or **ต่อ: แปล** if source is already accepted). Each page must accept its desired candidates or explicitly decline them all. Stopped waiting work blocks continuation until retry; failed/stale detection pages are excluded from later stages. Zero-result pages can continue with their existing accepted regions/source.

OCR uses the existing review/edit/accept-one/all controls. Nonempty unaccepted drafts and stopped waiting reads block continuation. Clearing an unwanted draft explicitly skips it; failed/stale items may be retried or skipped. **ต่อ: OCR อีกชุด** reads targets beyond the first 256 without repeating earlier queued regions. No proposal becomes source merely by advancing.

Final **ต่อ: แปล** starts the existing ordinary page translation queue: accepted source and blank output only, existing manual translations retained. It captures model/language/key/owner context at that stage, updates automatic memory through the existing switch, and retains per-page Stop/report/retry/history. Missing credentials open the existing settings dialog; continuation remains available after configuring the key. No remaining writable source ends the flow without a cloud request.

Closing review keeps the continuation. The active top **→** advances and **×** ends it after processing stops, retaining accepted work and latest queue drafts. Starting another page operation ends the old continuation. Page insertion/reordering never adds or redirects captured page IDs. Removing a retained page or replacing the document permanently ends continuation, including after Undo restores the page. Each processing stage retains its own history; the whole flow is not one Undo. Flow state/drafts are not saved in `.moxzk`.

Implementation is confined to the UI continuation in `MainWindow.Workflow.cs`, reused detection/OCR/translation entry points, their review refresh hooks, and an optional excluded-region set for bounded OCR continuation. Model implementations, transport, export, project format and dependencies are unchanged.

## Verification

Locked restore and Release build with warnings as errors passed: **0 warnings/errors**. Full smoke passed with exit **0**, including real local detection/OCR, guided flow, the preceding retranslation feature, controlled Google/context contracts, masks/Clean queue ownership, project/file/page flows, typography/history and PNG/ZIP parity. Optional actual LaMa inference was skipped because `MOXZK_CLEAN_TEST_MODEL` was not set.

The final focused `--workflow` run also passed with exit **0**, including the additional mixed-failure and blank-page checks added after the full run; application code was unchanged after that full run. Checks drive the installed pinned detector and local OCR on the owner's read-only `06.webp`; translation uses an isolated HTTP fixture and temporary settings/credential target, consuming no Google quota:

- Native keyboard starts the flow through the existing setup; detection cannot advance with unaccepted candidates, and OCR cannot send unaccepted source.
- Two selected pages with identical filenames retain their IDs across insertion and reordering. The inserted page stays excluded, accepted manual output is reference-only, and each completed page/context translation remains independently undoable. Redo makes no AI request; accepted regions/links/lettering survive save/reopen.
- Closing/reopening review preserves continuation. Pre-cancelled detection retains retryable work; explicit candidate rejection enables continuation; End retains accepted content.
- A 257-region fixture stops the first bounded OCR batch. Manually accepting its first 256 stale targets then continuing reads exactly the remaining one, without silently accepting that draft or sending cloud requests. Ending keeps all manually accepted source.
- Missing Google credentials retain a translation-ready continuation. After configuring an isolated key, it resumes without repeating local stages.
- A valid reviewed page beside an unsupported long page translates only the valid page. A zero-result blank page completes without document mutation or a cloud request.
- Page removal followed by Undo does not revive the continuation; New clears it. Existing processing still owns late-result admission and cancellation.

Inspected 1100 × 650 renders: `artifacts/smoke/workflow/workflow-setup.png`, `workflow-detection.png` and `workflow-ocr.png`. Native review actions fit their existing panels, and the active workflow toolbar remains within the minimum width. Completion and bounded-OCR frames are recorded alongside them. AXAML is inspected directly because Graphify does not extract it.

```powershell
$buildRoot = 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-workflow-20261115'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path $buildRoot
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/06.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" --workflow artifacts/smoke/workflow
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" artifacts/smoke/workflow-full/workspace.png
```

Logs/exit files remain ignored under `artifacts/workflow-*`. The build is isolated from the owner's running executable. Native Windows acceptance, real Google-key quality/latency, Narrator and mixed-DPI remain unchecked. The owner subsequently requested committing the completed translation work and continuing the remaining active plan in verified commits. This checkpoint adds no autosave/recovery or package; those follow separately. Clean performance remains deferred, and no public push/release was requested.
