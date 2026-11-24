# Guided workspace — 23 November 2026

The owner approved `artifacts/ux-flow/index.html` and asked to apply its flow to Avalonia. This changes the everyday route through the existing processors, using the actual dark shell, page list, canvas, document commands and Settings.

## Everyday route

1. Import images from the empty canvas or the left controls. Once pages are in scope and a workflow step is selected, the task toolbar shows Start. It defaults to **all pages**, with Current page and Choose pages also available.
2. Keep **หยุดตรวจกรอบก่อนแปล** enabled to stop before reading/translation. Detections become real, undoable source regions on the same workspace. Drag, resize, add or delete them normally; page thumbnails identify pending reviews.
3. Press **ใช้กรอบนี้ แปลต่อ**. Later stages capture the current, corrected regions. Existing regions are reused by subsequent guided runs. Detect-only intentionally ends after confirmation; the main action then offers reading/translation from those regions.
4. Read/Translate/Clean/Fit review uses the existing draft editors inside the workspace inspector. Select a page at the left. Confirm one page with **หน้านี้เรียบร้อย**, or explicitly accept the remaining current-stage results with the main action. Clean still requires valid regenerated, disjoint masks; unclear readings still force review. Per-region reading acceptance/skipping remains available.
5. Edit source/translation first in the inspector, expand typography when needed, then Export using the existing current-PNG/all-ZIP routes. Undo, manual wording, original-page/revision checks, Pause, explicit Retry and GPU/CPU fallback remain in force.

**ปรับขั้นตอน / Steps** selects the page scope and saves the recipe in the project without sending requests. Skip/Review/Automatic, stage/page traversal, source comparison and deliberate translation replacement remain. Reading/image overrides are under Advanced, alongside application Settings. Presets retain the configured reader/image choices. New recipes review detection and automate Read/Translate/Clean/Fit; explicit saved project/application recipes and reading-engine choices remain intact.

One application Settings gear stays visible. Named selected-frame/legacy queue commands and the session model selector are under **เครื่องมือเพิ่มเติม / More tools**. The floating toolbar appears when typography is expanded.

## Persistence and ownership

`WorkflowRun.InWorkspace` restores the presentation. A detection job can be Applied while `WorkflowJob.WorkspaceReview` retains its review barrier. `Next()` cannot cross it and Complete remains false until confirmation. Both values use the existing atomic draft cache. Geometry edits use document history. Ending a review keeps published regions; use Undo to remove them.

Open restores pending runs/drafts without starting requests. Save/Open wait for pending inspector selection work before flushing drafts. Document replacement resets transient scope and overwrite choices. GUI primary actions are serialized. Legacy queues keep their existing review surfaces.

## Checks and limits

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --guided-workspace artifacts/guided-workspace/focused
```

This check uses all four original School Festival pages. Controlled local results exercise actual pointer editing, document commands, runner and cache; translation uses the real Google protocol against a controlled HTTP handler. It checks the all-page barrier, headless region drag/Undo/Redo, navigation, Save/Open without calls, corrected source/geometry continuation, all-page translation/Clean/Fit, Apply without requests, retained reader choice, and 1440×900 / 1100×650 renders.

It also runs the **real pinned local detector** on the four pages with no reading, translation or Clean. Observed candidate counts: **12 / 16 / 14 / 15**. These are not precision/recall measurements. Captures are under `artifacts/guided-workspace/focused/`.

The solution build and normal full smoke executable are required in addition to the focused check. Existing pointer tests reveal expanders before using the moved controls. Compact toolbar checks cover scope/customization/primary action.

Validation completed: Release solution build with warnings as errors, full smoke (with its documented opt-in owner-image/Clean-inference skips), the focused guided check, and the editor-only headless interaction/render check passed. The focused check also verifies visible failure details, explicit primary-action Retry, and returning to lettering selection after translation. The local `.env` launcher check passed without sending a request.

The initial test build was `artifacts/guided-workspace/publish/Moxzk.Desktop.exe`, labeled `2.5.0-preview.1+ux.g5977e09.dirty`. Latest-only cleanup now replaces that temporary path with `artifacts/build/latest/Moxzk.Desktop.exe`; rebuild using `scripts/build.ps1`. It uses normal saved credentials; `scripts/dev.ps1` opens the same current source with the owner's local `.env` test key. This is a local test build, not a new installer/release.

Headless checks do not establish native Windows mouse/IME/DPI or hardware acceptance. This change has not used live Google inference. Existing Clean/GPU quality/performance limits remain. Computer Use was not used.
