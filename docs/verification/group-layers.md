# Arrange selected lettering together

10 November 2026: section-8 arrangement follow-up after Fit/group-deletion commit `02c09cb0`. Existing layer arrows/chevrons and Layers-scoped Alt shortcuts handle the entire current-page lettering selection. No new controls, persistent groups, z-index fields, dependencies, release or file-format changes are introduced.

## Behavior and ownership

Forward/backward crosses each selected run over one neighboring unselected layer. Runs at an edge remain there while other runs may move. Front/back gathers all selected objects at the requested end. Relative order is stable within selected and unselected sets. Empty selections, one-lettering pages, all-lettering selections and blocked directions create no history. Selecting a source region keeps its separate source-editing behavior and cannot arrange linked lettering.

`LetteringLayers` owns the plain immutable ordering and availability rule. `EditorDocument.ArrangeSelectedTexts` captures actual selected current-page IDs, commits prior typing and applies one page replacement. All former index-based `MoveText` callers and that obsolete method are removed together. One Undo/Redo restores/reapplies the full original set/order, primary and additional selection and originating page. An empty/no-op command preserves Redo.

The existing frontmost-first Layers rows refresh through document changes, retaining all selected identities and scrolling the primary row into view. Existing four buttons name scope/count, stable internal order and one-step Undo through English/Thai tooltips/accessibility. Keyboard actions remain scoped to Layers; text inputs, canvas and page-list shortcuts retain their own behavior. File/modal/active-gesture readiness keeps its existing guards.

Wording, typography, geometry, source/lettering links, region reading order, original artwork, accepted patches, Story records and other pages are unchanged. Source stamps and existing OCR/translation/Clean/detection targets remain compatible. Canvas drawing/hit testing, saved text arrays and PNG/ZIP continue using the same order. Document changes cancel unpublished group Fit through its existing handler.

## Verification

`GroupLayerChecks` exercises all 32 subsets of a five-layer fixture for all four actions, including empty/all sets, contiguous/disjoint runs and partly blocked edges. It asserts each object's movement relative to unselected layers, exact internal selected/unselected order, availability/no-op agreement, field/content/target preservation, one-step document history with originating page and selection, and no-op Redo retention. Existing `LayerChecks` migrate to the shared selected-set command while retaining separate typing/history, source, caption, pixel/hit-test, persistence and compact-control checks.

Headless pointer/keyboard checks cover all four buttons/shortcuts, retained native list selection and displayed order, source exclusion, all-selected/front boundaries, canvas/text-input shortcut isolation, project save/reopen and page PNG/ZIP parity. Overlapping colored lettering checks the expected frontmost selected color in export.

Isolated build: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-group-layers-20261110`. Focused command: `--group-layers artifacts/smoke/group-layers`. Logs: `artifacts/group-layers-restore.log`, `group-layers-build.log`, `group-layers-focused.log`, `group-layers-smoke.log` and `.exit`.

Final results: locked restore passed; Release build passed with zero warnings/errors. Focused group-layer checks and the complete standard smoke suite passed (exit 0), including prior single-layer content/caption/typing history, group Fit/movement/deletion, controlled translation/context contracts, local OCR, Clean ownership, font/glyph rendering, page management and persistence/export. Owner-image detection and optional actual LaMa inference were skipped because their environment switches were not set. `git diff --check` passed.

Inspected `artifacts/smoke/group-layers/group-layer-workspace.png` at 1100×650: both selected rows remain at the front, original blue lettering stays above original red lettering, forward controls correctly disable at the edge, and the bilingual hint fits below the four existing controls. `group-front.png` and its byte-identical ZIP page preserve that frontmost color. Native acceptance remains separate from these headless checks.

Owner native acceptance, mixed-DPI and Narrator remain pending. No live cloud request, actual LaMa inference or Clean speed benchmark is part of this command. Group resize and the owner-deferred Clean responsiveness issue remain outside this checkpoint.
