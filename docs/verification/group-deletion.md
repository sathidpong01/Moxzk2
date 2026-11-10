# Delete selected lettering together

10 November 2026: bounded section-3 editing follow-up after selected-group Fit. The existing trash icons and canvas Delete now handle one or multiple selected lettering objects; Layers gains locally scoped Delete. No additional control, mandatory dialog, dependency or project-format field is introduced.

## Behavior and ownership

`EditorDocument.DeleteSelection` retains exclusive source-region deletion and delegates lettering to `DeleteText`. That shared command filters actual selected current-page lettering IDs and unlinks only those objects. One immutable page replacement creates one history edit; selection clears afterward. Undo restores the complete original set, stacking, links, primary/additional selection and original page; Redo deletes the same set. Empty deletion adds no history and retains Redo.

Linked source regions keep their geometry, accepted OCR and order, so an intentional later translation can recreate output. Standalone text source is part of the deleted text object and is removed with it. Artwork, accepted Clean patches, unselected lettering, owner/automatic Story records and other pages retain their content. Existing Story dependency checks still decide whether an old generated record is applicable after a wording/link change. Source-region deletion remains distinct: remove the crop and keep its lettering plus accepted source as standalone text.

The two trash icons name the group count and Undo/source/Clean behavior through existing bilingual tooltips/accessibility. No global Delete shortcut is added: canvas and Layers focus own object deletion, the page list retains page removal, and text/font editors retain native character editing. Modified Delete in Layers is not assigned to object deletion. Existing background-result ownership rejects a deleted lettering target; document changes cancel unpublished group Fit, and Undo keeps the existing processing cancellation behavior.

## Verification

`DeletionChecks` covers plain document commands and native pointer/keyboard routes through Properties/floating trash icons, canvas and Layers; font/text input safety; invalid/duplicate/foreign selection filtering; empty/no-op deletion and Redo; single-text/source-region regressions; deleting all lettering; exact group Undo/Redo after page navigation; surviving OCR/Clean/unselected translation targets; rejected deleted translation targets; pending Fit cancellation; project save/reopen and PNG/ZIP parity with a visible accepted Clean patch retained.

Focused invocation: `--deletion artifacts/smoke/group-delete`. Isolated build: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-group-delete-20261110`.

Result: locked restore and final Release build passed with zero warnings/errors. Focused deletion checks and the complete standard smoke suite passed (exit 0), including group Fit/movement, source-region behavior, controlled translation/context contracts, local OCR, Clean ownership, font/outline rendering, native-control input and project/PNG/ZIP boundaries. Logs: `artifacts/group-delete-restore.log`, `artifacts/group-delete-build.log`, `artifacts/group-delete-focused.log`, `artifacts/group-delete-smoke.log` and `.exit`. `git diff --check` passed. Owner-image detection and optional actual LaMa inference were skipped because their environment switches were not enabled.

Inspected the 1100×650 headless screenshots `artifacts/smoke/group-delete/group-delete-ready.png` and `group-deleted.png`: both trash icons are active for a two-frame selection before deletion; afterward the unselected lettering and magenta accepted patch remain visible and no lettering is selected. The inspector retains its existing scrolling behavior. Exported PNG pixel checks also confirm the accepted patch survives, and the ordered ZIP contains the identical page PNG.

Native owner testing, mixed-DPI and Narrator remain separate acceptance checks. No live cloud request, model inference or Clean speed benchmark is needed for this editing command. Group resize/stacking and the deferred Clean responsiveness issue remain outside this change.
