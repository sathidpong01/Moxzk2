# Page management checkpoint

6 November 2026, Windows, .NET 10.0.403 / Avalonia 12.1.5. The owner approved completing page insertion/reordering/removal before multi-page orchestration, specifically requiring existing translations and their order to survive an image inserted into the middle of finished work.

## Delivered behavior

- Existing import actions append. The insert-page icon below the thumbnails imports before the selected page, capturing its ID before opening the picker. Multiple selected images retain their input order and form one history step. A vanished insertion anchor reports failure instead of silently inserting elsewhere.
- Up/down icons move the selected page. Alt+Up/Down do the same only in the page list. Delete in that list removes the page; canvas/text-field Delete retains its previous meaning. The list explicitly accepts keyboard focus, and its page shortcuts run before built-in arrow navigation.
- Each row shows its current ordinal separately from the unchanged filename. Boundary, empty, file-operation and modal command states follow the workspace. Removal chooses the following page, or the previous page when removing the last one; an empty project has no selected page.
- Page commands change the ordered page collection without rebuilding page content. Page IDs, original artwork, text order/IDs/typography, source-region order/links and Clean patches stay together. History retains decoded images for Undo until project replacement or window close; removal never deletes a source file.
- Active translation, OCR and Clean preparation watch removal of their originating page and cancel immediately. Undo restoring that page does not revive the cancelled operation. Insertion/reordering alone preserve valid processing targets and do not redirect responses.
- Save/open and numbered ZIP export use the current collection order. No project-format change: version 3 continues to read versions 1/2/3.

## Checks

`tests/Moxzk.Smoke/PageManagementChecks.cs` creates three already-lettered pages with two linked dialogue objects each, different Thai output, accepted source and a Clean patch. All three intentionally use the same filename. It captures each rendered PNG before insertion, inserts another page in the middle, moves/removes/restores pages, saves/reopens, and compares the original page content and rendered PNG bytes. Every ZIP entry is compared with its own page render and checked for its expected sequence prefix. This catches index/filename-based reassignment and internal text-order changes, rather than checking page count alone.

Additional checks cover multi-image insertion order and one-step Undo, selection restoration, removal of all pages and recovery, invalid/no-op commands, missing insertion anchors, typing committed before moving, mouse clicks, list-scoped keyboard commands, boundary states, accessible icon names and 1440 × 900 / 1100 × 650 rendering. Actual OCR and Clean preparation are cancelled by removal followed immediately by Undo; no review/preview is reopened from the old request.

`TranslationChecks.cs` holds a controlled response while importing before and moving the target page, then verifies that the original text receives the result while the inserted page remains untouched. A second held response arrives after removal and immediate Undo; the restored lettering remains unchanged. These are real window/client paths with controlled HTTP responses, not live cloud calls.

Validation uses a separate output directory so the owner's previously open build need not be stopped:

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/pages-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/pages-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/pages-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/pages.png
```

Frames: `artifacts/smoke/page-management.png` and `page-management-compact.png`. Development checks caught the list not accepting direct focus and built-in arrow handling preceding the page command; the final focus/tunnel routing is exercised explicitly.

Final result: locked restore passed; Release build with warnings treated as errors passed with zero warnings/errors; the full smoke executable exited 0 with actual bundled OCR, pinned LaMa inference/window checks and the owner's WebP fixture enabled. Page-management and held-response translation checks passed along with the preceding editor/persistence/source-region flows. Both page-management frames were visually inspected. `git diff --check` passed, and the separate Python worktree still matched its recorded baseline. Earlier failed keyboard checks were development findings, not native acceptance evidence.

## Limits

Interaction checks use Avalonia Headless with actual controls/rendering. Native Windows picker interaction, keyboard/input feel, Narrator, mixed DPI and Thai IME composition have not been acceptance-tested for this checkpoint. The picker itself is not automated; insertion tests invoke the same `AddImages` path with decoded pages and the captured following-page ID. No automatic page detection or multi-page processing queue is added. No live cloud inference, installer, version change or push is part of this work.

## Drag/drop follow-up

The owner subsequently requested dragging images into a chosen sequence. The list now accepts Windows image files and existing-page drags, with a blue insertion line and timer-driven edge scrolling. External file drops sort with .NET numeric filename comparison; existing-page drags carry document/page identities in a dedicated application data format. Moves adjust the destination after removing the original position. Other documents' payloads, text/folders/non-images, unsupported drag effects and unavailable workspace states are rejected. A drop captures the following page ID, then uses the same decoding/error/partial-success path as the picker. The original artwork/text/region/patch records are never reassigned by index or filename.

`DropFlow` uses the installed Avalonia Headless raw drag/drop helper and actual local `IStorageFile` objects returned by the framework. It checks routed acceptance/marker/leave, natural order, middle insertion, same-name translated-page preservation, save/load, corrupt-plus-valid files, internal downward move and Undo, navigation, empty-project drop, untouched source files and scrolling. A 500 ms dispatcher loop drives the real auto-scroll timer. Frame: `artifacts/smoke/page-drop-insertion.png`.

These checks simulate the drop-target side of an OS transfer. The owner subsequently reported that dragging files from Windows passed in the native app. This is owner-reported acceptance of the external file-drop path; thumbnail drag initiation/OS drag cancellation, pointer feel and accessibility announcements were not separately reported. Controlled raw drag events do not prove those native interactions. No new package or project-format change is required.

Follow-up result: Release build passed with zero warnings/errors; the complete default smoke run exited 0, including upward/downward/self drops, timer-driven scrolling, real bundled OCR, project/export checks and the prior editor flows. Optional LaMa inference/owner-image checks were not rerun in this follow-up; ordinary Clean patch/history/persistence/export checks passed. The insertion-line frame was visually inspected and `git diff --check` passed. A test attempting to race a second raw drop against a tiny image decode was removed because the headless input helper can finish the import before delivering that event; this does not establish a busy-import race test. Production drop readiness uses the existing file/import/modal guard.

The owner also confirmed keeping Alt+Up/Down scoped to the focused page list after observing that they do not act from other editor controls. No global shortcut change was made. The page-management checkpoint is complete within insertion/reordering/removal/history/persistence/export and the approved file-drop extension; multi-page processing remains separate planned work.
