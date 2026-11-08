# Page translation / automatic memory verification

Historical checkpoint: the later owner test exposed defects not covered here. The [carryover correction and actual cloud verification](story-carryover-fix.md) supersede the promotion-action checks, gap-only context composition and pending live-contract status below. This document retains the original evidence, rather than treating that earlier pass as proof of corrected behavior.

8 November 2026. Tests drive the actual Avalonia window through Headless input/rendering and isolated controlled cloud responses. Owner native/live-model acceptance of this new page contract is pending. The earlier real-key per-frame translation check does not establish this response format's reliability or automatic-memory quality.

## Evidence

Release build completed with zero warnings/errors. The complete smoke suite exited 0 with the real-model flags below. This includes the new page/context flow, selected translation, actual selected/batch local English OCR, actual current-page detector, real single/helper/multi-region LaMa Clean, fitting/overflow, page management/drop, project malformed-input/save/export checks, search/layers and compact workspace input/rendering. No owner cloud key was read for inference and no cloud quota or new model download was used. The separate Python worktree still matched its recorded pre-migration status baseline.

The new `BatchChecks` fixture verifies:

- Three blank-output frames plus one manual reference frame on a page use one request; the second chosen page uses a second request, while an unselected third page remains untouched. Duplicate filenames do not affect IDs. The next page receives committed summary/term data. Source/links/geometry/styles and manual output retain ownership.
- Missing/duplicate/extra IDs, blank text and Markdown-wrapped/malformed translation replies reject without partial state. Reordered result IDs apply to the correct frames. Invalid optional memory retains valid translations with a report warning.
- A page plus its memory is one Undo entry; two completed pages are two steps. Redo restores exact values without requests and returns to saved clean content. Source changes invalidate generated memory and Undo can restore compatibility.
- Stop during the second page retains the first. Explicit retry uses the same effective request and does not resend the first page. Service failure stops further requests. Manual reference edits, manual output, predecessor reorder/insertion, removal/Undo and switch changes prevent late publication.
- Inserting a new image between the active and next page retains the valid active result and stops before the now-incompatible dependent suffix. An invalidated run cannot silently retry with changed context.
- A 65-region page stages two bounded requests with neighboring reference; no output/memory publishes after only the first chunk. Stop/retry reuses its successful chunk, and the complete result is one Undo edit.
- The saved switch toggles through an actual pointer click and keyboard Space, supports Undo/Redo, stops pending work and preserves retained memory. Off sends no automatic context, does not update records and still sends owner guidance. Save/reopen and re-enable retain switch/data correctly.
- Correction promotes a selected automatic record into editable owner guidance as one Undo edit; deletion is independently undoable. Gaps after valid preceding memory include available intervening accepted dialogue without another analysis request.
- Format-6 roundtrip preserves memory values and page identities. A genuine format-5 fixture without new fields retains pages/manual data and supplies empty automatic memory. Invalid hashes, foreign PageIds, duplicate records, oversized summaries, null arrays and nonboolean mode reject before replacing current work.
- Saving during a pending page writes only completed memory; late page publication stays dirty and preserves owner edits made while waiting. Undo of that page does not erase those owner edits. Image export remains separate from context.

The existing selected-translation fixtures were migrated to this same JSON contract, preserving transport/error/cancellation/gesture/style/selection checks. The insert/reorder destination check explicitly disables accumulation to verify the independent-page behavior; accumulation-enabled order invalidation is covered in the new page fixture. The manual Story fixture explicitly disables accumulation to isolate owner-field history, save races and New/Open/close ownership.

## Commands and artifacts

```powershell
& C:/Users/ZAYHIII/.dotnet/dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/page-context-build --no-restore -warnaserror
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/page-context-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --pages artifacts/smoke/page-context
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/page-context-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --story artifacts/smoke/page-context/story

$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/page-context-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/page-context/full.png
```

Logs: `artifacts/page-context-build.log`, `artifacts/page-context-focused.log`, `artifacts/page-context-story.log`, `artifacts/page-context-smoke.log`. The full suite covers integrated page/context behavior, middle insertion and memory-gap coverage. The final focused run additionally verifies that reopened automatic records are compatible with their stored page data; it and the final build exited 0. No production logic changed after the complete regression passed.

Visually inspected current 1100 × 650 renders: `artifacts/smoke/page-context/automatic-memory-compact.png`, `page-translation-config.png` and `page-translation-report.png`. The selector/status/actions fit the pane/dialog and the switch is available in the initial Story viewport. Labels/tooltips/accessibility use the existing theme; actual native IME/Narrator/mixed-DPI acceptance is not claimed.

Owner executable: `artifacts/page-context-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`. No commit, push, installer or release-version change was made.

## Owner live/native check

1. Use two or three OCR-reviewed pages and the existing configured cloud model. Enable **บริบทสะสมอัตโนมัติ**, choose pages and Start. Verify that each page returns all requested frames and that nonblank manual output is retained.
2. Open Story and inspect the originating-page summary/terms. Check names/continuity on the next page; correct/remove a record if needed. These semantic checks depend on the real model and are not proven by controlled replies.
3. Undo/Redo a completed page: lettering and memory should restore together without another inference. Save/reopen/export.
4. Disable accumulation: retained records should remain inspectable, while a new translation does not use/add automatic context. Re-enable and reopen the saved file to confirm persistence. Change mode during work to stop unfinished translation.
5. Stop/retry and insert an image between chosen pages while waiting. Completed/manual work stays, new pages do not join the old run and incompatible dependent work waits for a new run in current order.

If the actual model fails to return the required JSON/IDs consistently, record the response-contract failure and retain work rather than claiming a speed/quality improvement or silently sending per-frame fallback requests.
