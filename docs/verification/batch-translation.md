# Chosen-page translation queue

6 November 2026, C#/.NET 10.0.403 / Avalonia 12.1.5, following page-management commit `0e5a5cf6`. The owner requested the next planned phase. `APP_FLOW.md` specifies multi-page orchestration after manual tools; `BATCH_TRANSLATION.md` records the bounded first operation and failure/retry policy chosen before implementation.

## Delivered scope

The toolbar play icon opens explicit current/all/individual page selection with eligible counts and model/language. Only nonblank accepted source with blank lettering is queued; existing nonblank translations are retained and linked objects are not duplicated. Regions without lettering create it after a successful response. Queue order captures project order, then region order and standalone text order at Start. It is not automatic OCR, detection, Clean, source-change tracking, story-context translation or replacement of existing output.

Requests use the existing direct Ollama Cloud client sequentially. The window captures settings and stable document/page/region/text identities, expected source/output, and applies through the same `EditorDocument.TryApplyTranslation` mutation as selected translation. Its extracted `IsCurrentTranslationTarget` guard is reused before dispatch and publish. Current geometry/style survive; active gestures finish and typing groups commit before output. Every applied result is an independent history edit.

Navigation, edits and page insertion/reordering remain available. New pages/frames do not join a running plan. Page removal invalidates its current/waiting items and cancels its request even if Undo restores it; unrelated pages can continue. Cancel prevents late publication, retains completed work and leaves unfinished items for deliberate Retry. The first request/response failure stops further requests rather than repeatedly using an unavailable service. Retry excludes successes and stale/removed inputs and requires another explicit action; no automatic retry consumes quota. Undo/Redo does not requeue successful work.

Report opens while running or afterwards, identifying each captured page/frame and applied/failed/skipped/cancelled/waiting work. Escape closes the report and retains the run. Dialog focus/shortcuts are isolated; OCR review defers until the dialog closes. Project replacement clears the old run/report, and close cancels processing. Saving captures completed state; later results leave the project dirty. Queues/reports/settings/credentials are not serialized into projects. The format remains version 3 with existing version 1/2/3 reading.

## Verification

`tests/Moxzk.Smoke/BatchChecks.cs` drives real windows with isolated Windows credentials and controlled HTTP responses. Fixture pages deliberately share filenames and include unlinked source, linked blank output, nonblank manual output, blank source, standalone source and an unselected page. Checks cover:

- exact target scope/order and no duplicate linked text;
- current/all/individual page selection, readiness, modal isolation, Escape, progress/report, 1440 × 900 and 1100 × 650 bounds;
- multiple frames/pages with insertion/reordering during a held response, retained selection and current typography;
- independent Undo/Redo without new requests, `.moxzk` roundtrip and source-size PNG export;
- partial success followed by HTTP 429, stopped dispatch, explicit retry of only unfinished items;
- Stop with a deliberately late response, manual output edits and changed waiting source;
- removal and immediate Undo without reviving old requests, while another page still completes;
- real canvas crop drag held across a response, followed by output at its current geometry;
- save during processing, dirty state after later replies, reopen with the same stored page IDs but a new document lifetime, and no old report/result leaking through;
- missing credentials opening configuration without sending requests.

Locked restore and Release build with warnings as errors passed. The complete smoke executable exited 0 with real bundled OCR, opt-in real LaMa/window checks and the owner's WebP fixture enabled; all preceding project/editor/source-region/page-management/drop checks passed. HTTP responses in queue tests were controlled and did not use the owner's account or cloud quota. No credential/source/response body was logged. Batch configuration and report frames were visually inspected, including compact size. Development compilation caught one nullable-selection access; it was fixed before runtime verification.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/batch-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/batch-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/batch-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/batch.png
```

Frames under `artifacts/smoke`: `batch-config.png`, `batch-config-compact.png`, `batch-progress.png`, `batch-report.png`. The separate `artifacts/batch-build` output avoids replacing the owner's previous executable. No dependency, version, installer or CI change was needed.

After adding the fixture-cleanup path check, the final Release build and complete default smoke run also exited 0. `git diff --check` passed and the separate Python worktree matched its recorded baseline. The opt-in inference run above precedes that test-only cleanup change; no production logic changed between those runs.

## Owner-reported native acceptance and layout finding

The owner subsequently reported translating the existing source frames on two real pages, proceeding to the next page, switching pages while translation continued, seeing results arrive one text at a time, and exporting both pages. Supplied outputs: `C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/05-translated.png` and `06-translated.png`. This is owner-reported native success for the queue/navigation/export path, not an assistant-run cloud request or a representative translation-quality evaluation.

The owner listed batch OCR, batch Clean and automatic source-frame detection as still unavailable. These remain scope limits, not instructions to implement all three.

The owner also reported needing to enlarge Thai lettering frames to show the full text. The exported images visibly contain clipped final lines. Source inspection confirms the current cause: new lettering copies the source region's X/Y/width/height, chooses initial font size from page width, and does not fit it to translated content. `PageDrawing` wraps at text width and clips drawing at text height; canvas and export share this behavior. Subsequent linked translation preserves the current lettering geometry/style. An overflow indication exists for selected text, but no automatic fitting, balloon-space calculation or export-wide overflow check is implemented. This is a real layout limitation distinct from queue target/order correctness; exported files alone cannot verify the stored complete text. No layout behavior was changed merely by recording this report.

Native cancellation/retry, Narrator, Thai IME and mixed DPI were not separately reported. Current OCR language coverage and manual Clean limits are unchanged. Queue/navigation/export acceptance does not establish finished lettering layout or the full future automatic page-processing flow. No further feature is selected by this report.

The owner subsequently authorized fixing the layout finding before further processing features. The shared selected/queue application path now fits newly created lettering, preserves existing manual style, and reports unresolved overflow; export validates layout. See `lettering-fit.md` for the implemented correction and its separate acceptance boundary.
