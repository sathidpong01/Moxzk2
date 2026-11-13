# Initial UI baseline

13 November Thai lettering: shared rendering now uses system dictionary opportunities and native font measurements. No additional UI controls are added. Inspector/source content and manual newlines remain untouched; canvas/Fit/overflow/PNG/ZIP share generated display-only wraps. Existing frames may need Fit/resizing. See [Thai layout verification](verification/thai-layout.md) for font/mark/history checks and pending owner acceptance.

13 November thinking-level follow-up: output language and a native Thinking level ComboBox share one settings row. Low is the app default; Default delegates to the model. Choices follow the documented model family, preserving compatible choices and using Low/Default when a changed model cannot keep the old level. Settings save/cancel and keyboard/accessibility use the existing modal flow; document Undo is unchanged. Google support documentation and verification are linked from the migration record.

13 November Google migration: the existing settings dialog, toolbar, Story and page queue now use Google Gemini API wording and model loading. Native links open key creation, active quota and data terms; explanatory text separates free-tier availability from project billing. The dialog scrolls within 600 px so its added help remains usable at 1100 × 650. Google keys have their own credential target; legacy language is retained but the model must be selected again. No provider selector or context confirmation screen. See [Google migration](GOOGLE_API_MIGRATION.md) and [verification](verification/google-api.md).

Current whole-app status and remaining work are maintained in [APP_FLOW.md](APP_FLOW.md). The dated entries below preserve interaction/design checkpoints; earlier descriptions of unfinished controls are historical, not the latest feature inventory.

10 November selected-group arrangement: the existing four arrow/chevron controls under Layers accept multiple lettering rows, with scope/count and preserved internal order in bilingual tooltips/accessibility. Alt+Up/Down and Alt+Shift+Up/Down stay scoped to Layers. All selected rows remain selected after ordering; the primary row is scrolled into view. Available directions reflect every selected run, including disjoint selections and partially blocked edges. A selection containing every lettering object disables all four no-op actions. Source rows stay exclusive/unarrangeable. See `verification/group-layers.md`.

10 November selected-group deletion: existing Properties/floating trash buttons enable for the selected lettering set and name its count, retained source/Clean and one-step Undo in bilingual tooltips/accessibility. Canvas and Layers Delete use that same document command; text/font inputs retain their own Delete. The existing empty-selection state follows deletion and Undo restores all selected borders/rows. Source-region selection still removes only that crop, retaining its lettering. No extra toolbar, confirmation dialog or persistent selection state is added. See `verification/group-deletion.md`.

10 November selected-group Fit: both existing T-in-corners buttons enable for multiple lettering and name the selected scope in tooltips/accessibility. Each frame keeps its own fitted size, so mixed numeric state remains meaningful. During calculation the buttons disable, the shared Stop button cancels, and navigation/other edits remain usable. Successful reductions publish together; impossible frames retain size/red warning and the status counts them. No popup, extra toolbar or automatic fitting on selection is added. See `verification/group-fit.md`.

10 November movement follow-up: dragging inside selected lettering keeps the group and previews all positions together, with existing blue/overflow-red frame borders and no resize handles. Release moves the group as one Undo edit; Escape/capture loss or page/tool/input changes discard the preview. A click without dragging selects that one frame. One shared edge clamp preserves spacing. Canvas-only arrows nudge 1 source pixel, Shift+arrows 10; text-input/list keys and Hand/Space panning retain their scope. Select tooltip, canvas accessible name and Help describe movement. There is no extra toolbar or group resize control. See `verification/lettering-movement.md`.

Marquee follow-up: in Select mode, left-drag empty canvas space to preview a translucent blue rectangle and highlighted lettering intersecting it. Release commits the selection; Ctrl at drag start unions the result with existing lettering. Reverse-direction and zoomed/panned coordinates use source-image bounds. A small click clears the selection (Ctrl+click on empty space retains it); Escape, pointer-capture loss, mode/page/project changes cancel the temporary rectangle. Source drawing, text placement and Hand/Space panning retain priority over marquee selection. No artwork or history edit occurs.

9 November multi-lettering checkpoint: V/Ctrl+click selects/deselects current-page lettering; Ctrl+A is scoped to the canvas or Layers list, while text editors retain their own select-all. Layers retains native Ctrl/Shift selection, excluding source rows from lettering groups. All selected lettering frames show their blue/overflow-red borders and no resize handles. Properties shows the group count, mixed font placeholder, blank numeric values/dash and indeterminate B/I/U state; color/outline use a neutral mixed marker. Each typography command edits only its own field across the selected IDs. Both numeric sliders synchronize and retain the existing live-popover history behavior. Content/source/geometry/Fit/delete/layer-arrangement/selected-processing and whole-page/project template copying require a single frame; floating Fit/Delete follow the same state. A plain canvas click restores individual editing. See `verification/multi-typography.md` for checks and native acceptance limits.

Accepted typography follow-up, 9 November: the owner accepted the flat font-size arrows and requested the same appearance for outline width and line spacing, plus horizontal sliders. The three numeric fields share the `typography-spinner` class/theme. Outline/spacing sliders sit below their numeric inputs and synchronize live with typing, steppers, keyboard and document history. Outline range starts at 0–100, expands to contain typed values and remains steady while its popover is open; spacing remains 50–300%. Closing/Escape preserves the existing live-edit behavior. See `verification/font-controls.md`.

Font-size appearance trial, 9 November: at the owner's request the vertical arrows share the numeric field background, with no separate gray button fill/border. A soft hover fill and accent pressed fill identify only the active arrow. Keyboard focus outlines the entire numeric field; the inner native text editor stays transparent. Native repeat buttons, input, tooltips and accessible names remain in use. The trial is scoped to font size and can be reverted independently of font search or exterior-outline behavior.

9 November owner follow-up: native AutoCompleteBox replaces font-name typeahead with editable Contains search. Queries support repeated typing/deletion/local Undo; leaving an unmatched query restores the current font display. Selecting a result uses document history. The font-size field is 88 px wide for native spin buttons; native wheel adjustment requires text-editor focus. Outline growth is exterior to the frame and does not change fill placement, wrapping or Fit/export overflow. The frame still selects/resizes lettering; page edges clip output. See `verification/font-controls.md`.

Outline follow-up: the existing outlined-T icon next to text color opens width (source pixels, half-pixel increments, zero off, with the former 20 px cap removed) and black/white outline choices. It shows an active state for nonzero width. Values update live, Escape/close retains them, and document Undo restores them. Empty/removed selection closes/disables the editor; file/replacement flows commit and dismiss it. The existing scope popover copies width/color alongside the other typography fields. No extra toolbar row or per-character text model is added. See `verification/text-outline.md`.

8 November current checkpoint: I/U work in the inspector/floating toolbar and propagate across frames, following accepted page-sized translation/context and bulk typography. See `verification/text-styles.md`, `PAGE_TRANSLATION.md` and `verification/story-carryover-fix.md`. The dated descriptions below retain the preceding UI checkpoints.

6 November processing update: selected-source translation, cloud model/settings, cancellation, independent source regions, reviewed local English/Latin OCR, reviewed current-page detection and manual mask/preview/accept Clean are connected. Chosen-page operations include translation of existing source with blank output and local OCR of existing regions with blank source, with Stop/report/deliberate retry. Batch detection and automatic retranslation remain disabled; reviewed Clean queues are implemented below. See `verification/selected-translation.md`, `verification/source-regions.md`, `verification/selected-ocr.md`, `verification/manual-clean.md`, `verification/batch-translation.md`, `verification/batch-ocr.md` and `verification/detection.md`; earlier UI checkpoint descriptions below are historical.

The owner's current Moxzk Python UI is the starting reference. Preserve its useful layout and interactions before restyling individual controls.

The owner waived old project/settings compatibility on 4 November 2026. This document is a visual and interaction reference, not a requirement to reproduce the Python implementation. `APP_FLOW.md` describes the new application's proposed flow.

![Current Moxzk UI](reference/current-ui.png)

## Workspace

The right processing toolbar opens one page-selection dialog with an explicit translation/local-OCR operation selector, current/all/individual pages and operation-specific eligible counts before Start. Stop shares processing cancellation; report/retry icons name and reopen the latest batch operation. Translation reports can close while processing continues. OCR results open the existing crop/source/editor review with a left result list, accept-one/all and retry; closing retains draft edits. The review fits 1100 × 650 and blocks workspace actions while open. New OCR runs warn before replacing unaccepted drafts; the dialog shows the 256-region bound and English/Latin coverage. Review defers during gestures/file/unsaved decisions. Existing source and translated frames remain untouched until the relevant explicit action. Current-page detection is reviewed separately; batch detection and automatic retranslation remain disabled; reviewed Clean queues are implemented below.

1. Top: document identity, autosave and Undo/Redo; compact processing toolbar with Detect, OCR, Translate, Segment, Clean and Render, model selection and workflow mode.
2. Left: application actions and a scrollable list of page thumbnails with filenames and a visible current-page state.
3. Center: one page on a neutral dark canvas, with selection/editing overlays and a stable zoom control.
4. Right: six editing tools above the contextual inspector, typography, OCR source and translation. Keep panels resizable and useful at desktop density.

The first Avalonia editing slice implements these broad regions with image import, page switching, a text canvas and a shared inspector/history. Processing controls remain disabled placeholders.

As of 5 November 2026, New/Open/Save/Save As and PNG/ZIP export are active. Project state uses a dirty marker rather than a temporary-work warning, and close/replacement offers Save/Discard/Cancel. See `PROJECT_FORMAT.md` and `verification/projects-and-export.md`; the UI-pass record below describes the earlier checkpoint.

## Tool icons

Italic I and underline U are active ToggleButtons beside Bold in both inspector and floating toolbar. Their checked state follows selection and Undo/Redo, including linked lettering. Scope propagation names/copies these flags too. Empty-selection controls remain unavailable. The compact shared tool sizing and accessible bilingual names are retained; no rich-text markup or per-character selection is introduced.

The existing stacked-layers icon beside **ข้อความและภาษา** now opens typography scope choices: current page or whole project. It requires selected lettering (a linked source region can supply its lettering). The compact popover names font, size, color, bold, alignment and line spacing and warns to inspect overflow. Choosing a scope uses one Undo step; Escape/outside close changes nothing. Content, source regions, geometry and layer order stay intact. This is a formatting action, separate from the Layers inspector.

The Story speech-bubbles tab opens the saved automatic-memory on/off switch first, followed by a source-page selector and read-only accumulated summary/term preview, removal icon, and the owner’s two multiline fields. The selector follows the current page or nearest preceding record, while explicit selection holds until navigation/reopening. No confirmation/promotion action is required or shown. Available preceding source is shown even without stored summaries. Opening focuses the switch so keyboard Space can toggle it and the initial viewport shows its state. Disabling keeps previous records and owner guidance; changing mode while translating stops unfinished work. Invalid dependency records are labeled without deleting translations. The scrolling pane fits 1100 × 650; fields/actions have accessible names/tooltips and Properties/Layers/Search/Story stay mutually exclusive. Batch setup reports mode, results/reporting are page-oriented, and complete pages/context share one Undo. See `PAGE_TRANSLATION.md` and `verification/story-carryover-fix.md`.

Layer rows show their actual lettering content, or accepted source prefixed with **ต้นฉบับ ·**. Long captions stay on one line and use an ellipsis within the row width; a bounded grapheme-safe preview also protects large fields, and the tooltip retains the complete original text. Empty lettering/source has a readable fallback. Editing text/source refreshes the caption immediately even when identities/order are unchanged. Moving a layer moves its content row and retains selection by identity. The inspector's selected-object caption follows the same content rule. No separate layer naming/numbering is stored.

Layers now adds four icon commands below its list: bring to front, bring forward one layer, send backward one layer and send to back. Source-region rows retain their order; lettering rows display frontmost first. Selecting a source region disables arrangement, even if linked; lettering selection enables only legal moves. Commands retain selection and focus the list, where Alt+Up/Down and Alt+Shift+Up/Down are scoped to lettering arrangement. Page-list shortcuts keep their own scope. Each move is one Undo edit and uses the existing canvas/export stacking. The compact panel fits 1100 × 650. See `LETTERING_LAYERS.md` and `verification/lettering-layers.md`.

The right magnifier tab now opens project-wide Source/Lettering search, also available through Ctrl+F. The pane contains query, field, match-case and replacement inputs; icon commands replace the selected frame/all project matches or navigate previous/next. Tooltips state each replacement scope and Undo behavior, including all matches beyond the 500-row display limit. Result rows show page/file/frame identity, counts and excerpts; selection centers the original gold/lettering frame while retaining the pane. F3/Shift+F3 navigate results; Properties opens the existing editor. Local query/replacement Undo stays within those inputs. See `TEXT_SEARCH.md` and `verification/text-search.md`.

The processing ▶ dialog now offers translation, local OCR and **เตรียม mask และ Clean หลายกรอบ**. Clean preparation shows page/region counts, 32-region/64 MiB limits and notice that a new run replaces old drafts. Clean review expands the existing editor with a 210 px result list: row text selects the editor; an independent checkbox includes the region. Status distinguishes masks/previews/failure/stale/applied; retry handles unfinished preparation. Existing single-region tools remain, plus **สร้างตัวอย่างที่เลือกทั้งคิว** and **ใช้ผลที่เลือกและจบคิว**. Closing returns to the workspace and retains drafts. Stop/report/retry target the latest operation. Preview generation keeps navigation available; review defers for file/unsaved decisions/gestures. Read-only completed reports retain before/after inspection. The layout fits 1100 × 650.

Clean mask assistance adds a text-in-corners icon inside the existing Clean editor beside erase/clear. Its bilingual tooltip/accessibility name says **เตรียม mask ข้อความ / Suggest text mask** and explains that it adds within the source frame while retaining painted areas. It is disabled during any Clean work or stale target; Stop handles preparation as well as inference. The existing red editable mask, compare, Generate and Apply controls remain the review flow. No new dialog or automatic preparation on opening is added. Status text distinguishes preparing mask, no new pixels and the separate image preview. The toolbar and action row retain compact 1100 × 650 bounds.

The first processing icon now opens current-page detection with explicit model download/local installation. The review pairs a zoomable/pannable original-artwork preview with a numbered list, independent inclusion checkboxes and icon up/down order commands. Blue/gray/gold boxes distinguish included/excluded/existing crops; the text list provides a keyboard equivalent. The 960 px panel fits 1100 × 650; preview zoom uses the wheel or +/-, pan uses right/middle drag or arrows, and Ctrl+0 fits. Results remain temporary until **เพิ่มกรอบที่เลือก**; Cancel/Escape discards them. Processing runs with the workspace available, while review is modal and defers during file/unsaved decisions/gestures.

Lettering fitting adds a T-in-corners icon beside Geometry/Delete and in the floating lettering toolbar. It reduces font size within the existing frame, with bilingual tooltip/accessibility name and one-step Undo. It works when lettering or its linked source region is selected. Initial translations fit newly created lettering automatically; existing manual typography does not resize on load/retranslation. Every visible overflowing text frame keeps a red warning outline independently of selection. PNG/ZIP export reveals the first offending page/text before the picker rather than silently clipping the file, with explicit frame-ordinal wording. Glyph ink offsets are shared by canvas/export to protect Thai marks and bold edges. Warning outlines remain editor-only.

Page management adds four icon commands below the thumbnail list: insert before the selected page, move up, move down and remove from the project. Existing image-import commands still append. Each row shows its current ordinal separately from the original filename. Alt+Up/Down and Delete act on pages only when the list has focus; editing a text field or using the canvas retains its existing keyboard behavior. Commands expose bilingual tooltips/accessibility names and boundary/empty/modal states.

The thumbnail list also accepts image files from Windows and page drags from the current project. A blue horizontal line shows the insertion gap without modifying the document during hover. Upper/lower thumbnail halves choose before/after; empty trailing space appends. Edge hovering scrolls the list. Drop positions resolve to stable following-page IDs before asynchronous decoding. External files use natural filename order; existing-page moves preserve all internal content. The icon commands remain available for keyboard use. The canvas and inspector are not file-drop targets.

The owner prefers icons or familiar symbols over function labels in toolbars. Use a consistent vector icon set for recognizable tools. Every icon button needs a tooltip with its action and available shortcut, an accessible name, and visible active/disabled states. Keep short text beside icons when the action would otherwise be ambiguous; confirmation choices and input labels remain readable text.

The first slice uses selected Lucide geometries with licenses retained in `../THIRD_PARTY_NOTICES.md`. Do not substitute unrelated Unicode/emoji glyphs for toolbar icons.

## Workspace UI pass

The 4 November 2026 pass covers the whole current workspace: document header and history; six processing slots, model/mode/batch controls; application rail; thumbnail list and import actions; canvas/zoom/floating tools; six editor tools; Properties/Layers and reserved inspector tabs; compact formatting popovers; empty/error/loading states and close confirmation. See `verification/ui-workspace-polish.md` for coverage and source locations.

Toolbars use icon-only commands. Standard B/I/U glyphs, document/page identity, field labels, values, onboarding actions and confirmation choices remain readable text. Editing tools stay above inspector tabs. Font and size share a row; formatting follows color → outline → alignment → B/I/U → spacing. Color, spacing and geometry use popovers, preserving live edits on close/Escape. Active formatting state is shared with the floating toolbar.

Use `EditorIcon` for the shared 24-unit vector viewport and `Resources/EditorTheme.axaml` for tool sizing, hover/press/focus/checked/disabled states. Reuse the brushes in `App.axaml`. Current tools are Windows-focused; native IME, Narrator, DPI and animation feel still require hardware acceptance.

## Interaction to retain when implemented

- Ctrl+wheel zoom anchored under the pointer; temporary Space+drag pan; Space inserts text while typing.
- Selection, movement, multi-selection and typography share the same document commands and Undo history.
- The compact floating text toolbar uses the same selection and commands as the right inspector.
- Typography order: text color, outline, alignment, bold/italic/underline, then line spacing. Inputs must visibly read as controls. Line spacing uses percent.
- Formatting popovers apply live and retain edits on close/Escape; Undo reverses them. Mixed-selection values are display state, never values to save.
- Long OCR/translation/cleanup operations keep navigation responsive, report progress, support cancellation and reject obsolete results.
- Page changes preserve current edits. Save/export must include the committed text and exclude temporary editor aids.
- Verify Thai vowels/tone marks, caret/selection, font fallback, wrapping, outlines and screen/export agreement with real examples.

The Lunacy references supplied by the owner guide compact tool density, contextual controls and precise feedback. They do not request collaboration, vector-design features or a copied feature set. Motion should explain state changes without delaying direct manipulation.

## Source checkpoint

Baseline commit: `09fb9e9a1d435b0cd91ba854fe28761c8061322a` (Python `main` at branch creation).

Consult old source on demand without restoring it into this branch:

```powershell
git show 09fb9e9a:app/ui/translation_context_panel.py
git show 09fb9e9a:app/ui/main_window/builders/workspace.py
git show 09fb9e9a:app/ui/canvas/zoom_control.py
git show 09fb9e9a:app/projects/project_state_v2.py
git show 09fb9e9a:README.md
git show 09fb9e9a:CONTEXT.md
```
