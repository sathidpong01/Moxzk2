# Compact editor tools and application-wide tooltips

Date: 2 November 2026 · Status: native Python/PySide implementation delivered in the working tree. See [verification and screenshots](../performance/compact-tools-2026-11-02/RESULTS.md) for completed checks and remaining physical-desktop validation.

ข้อเสนอหลักที่แก้ตามเจ้าของ: รวมเครื่องมือเลือกกรอบ เลื่อนภาพ เพิ่มข้อความ และแปรงทั้งหมดไว้ในแผงขวา ไม่มีแถบเครื่องมือแยกข้างภาพ ใช้แผงคุณสมบัติที่เปลี่ยนตามสิ่งที่เลือก และคงแถบจัดรูปแบบลอยเหนือข้อความ พร้อมมาตรฐาน tooltip ไทย/อังกฤษทั้งโปรแกรม เอกสารนี้เก็บเหตุผลและเกณฑ์ของแผนเดิม ส่วนผลการนำไปใช้จริงแยกบันทึกไว้ในรายงานตรวจด้านบน

แผนการเชื่อมกับ Python/PySide ก่อน implementation: [COMPACT_TOOLS_WIRING_PLAN_2026-11-02.md](COMPACT_TOOLS_WIRING_PLAN_2026-11-02.md) ระบุเจ้าของข้อมูล เส้นทางคำสั่ง/refresh การรักษา selection และ Undo, working defaults ที่ Render/Add text ใช้, การต่อ OCR/บริบท และเกณฑ์ผ่านทีละหน่วย W1–W6

เจ้าของยอมรับแนวทางรวมถึง popup ที่เสนอแล้ว: ย่อรายละเอียดขอบ ระยะบรรทัด/มุมหมุนเข้า popover โดยยังเห็นค่าปัจจุบัน, จัดการ presets ผ่านเมนู, ขยายอ่าน OCR/ความจำ AI และขยายแก้บริบทที่ยาวผ่าน dialog ส่วนฟอนต์ ขนาด สี B/I/U เครื่องมือหลัก สถานะ และคำสั่ง OCR หลักยังใช้งานจากแผงได้โดยตรง การยืนยันครั้งนี้เป็นการตกลงแผนก่อนลงมือ ไม่ใช่หลักฐานว่าแอปจริงทำเสร็จแล้ว

## Intended outcome

Make the owner's comic lettering and correction workflow quicker to scan and operate: choose a tool, select a text object, correct its source/translation, adjust lettering, fit it, and return to the page. Use recognisable icons for commands and compact, readable controls for values. Give every icon an explanation on hover and an accessible name. Apply the tooltip policy throughout Moxzk, including settings and dialogs. The owner's additional reference requires a **floating formatting bar above selected text**, integrated with the same properties and Undo behavior as the inspector.

Keep Python/PySide, English/Thai, page-local edits, stable text object identities, Undo and existing `.mxpr` data. No provider, model, processing algorithm, project-format, release-number or packaging change belongs to this proposal.

This document separates inspected facts, proposed design decisions and acceptance work still to run. The accompanying `compact-tools.prototype.html` is a disposable browser wireframe with three layouts and simulated interactions. It is not a Qt rendering or a working translation application.

## What was inspected

The attached screenshot, `AGENTS.md`, `README.md`, `CONTEXT.md`, `docs/PYTHON_RETURN.md`, the workspace builder, tool controls, text controller, shortcuts, text presets, themes and relevant test files. The existing graph identified the owning modules; current source was checked directly because the graph is not evidence of current runtime behavior.

| Current evidence | UX consequence |
|---|---|
| `app/ui/main_window/builders/workspace.py:28` creates separate framed cards with header/margins; lines 583–590 stack translation, typography, boxes and painting vertically. | Tools unrelated to the immediate task compete for vertical space. Reducing padding alone does not address the hierarchy. |
| `workspace.py:260` and `:265` give both text editors a fixed 105 logical-pixel height, arranged side by side. | Long source and Thai translation wrap into narrow columns. Empty editors occupy space even when painting. |
| `workspace.py:735` calculates a content-dependent minimum; `:737` enforces at least 420 for the inspector frame. Splitter defaults also allocate 440 to it. | A new narrow layout must remove the old constraint and remeasure all controls. Changing just the splitter sizes cannot achieve it. |
| `workspace.py:630` uses a vertical QTabBar with five panels; `:650` gives each a text label. | Long rotated labels consume the right edge and are slower to scan than a consistent icon rail. |
| `app/ui/canvas/text_tools.py:15` adds a permanent multi-selection hint, a preset expander and two full-width fit/expand actions. `controller.py:156` inserts this widget after the builder has run. | These later controls must be included in the redesign and geometry checks. Editing only the builder would leave much of the height problem intact. |
| `TextController.on_text_item_selected` sets controls from one active object; `_apply_format_to_selected` can change several objects together. | Multi-selection needs an explicit count and mixed-value presentation. One object's value must not masquerade as the whole group's shared value. |
| `app/ui/canvas/image_viewer.py:175` already overrides scale/transform changes for brush-cursor updates; scrolling and viewport geometry are separate paths. `TextBlockItem.text_highlighted` reports selected-character properties in editing mode. | Floating-bar position needs viewport/scroll/selection/geometry hooks, not just a wheel handler. Formatting must preserve an existing character selection when a toolbar control receives focus. |
| `controller.py:291–298` connects language propagation, removing all boxes and resizing all blocks. | Global/page-wide commands must keep their true scope. “Resize all” cannot silently become “Resize selection.” |
| `app/ui/dayu_widgets/tool_button.py` already supplies icon buttons, hover and checked-state icon tinting. `resources/static` contains most required SVGs. | Reuse Dayu controls and existing icons before adding components or an icon dependency. Check the icon canvas/stroke consistency visually. |
| Source scan found 89 `setToolTip` call sites in `app/ui` and 7 in controllers, excluding vendored Dayu code. Button dictionaries and dynamic updates are additional paths. | Tooltips already exist. These are call-site counts, not a coverage percentage or proof that each interactive control is explained. |
| `resources/static/main.qss:1610` and `:1653` already style QToolTip. `ShortcutController.get_current_shortcuts()` reads user overrides. | Centralise appearance and shortcut formatting while leaving explanation text near its feature. Do not hardcode shortcut labels. |

Installed API inspection: PySide6 **6.11.2**, Qt **6.11.2**. `QWidget.setToolTipDuration`, `QMenu.setToolTipsVisible`, `QToolTip.showText` and tooltip delay style hints are present. This verifies API availability, not hover, focus, disabled-control or assistive-technology behavior.

## Design direction and alternatives

Adobe separates the tools panel, current tool options and document/property panels. Borrow that hierarchy and familiarity; Moxzk still needs source and translation editing, which are central to its own workflow.

**Owner correction, 2 November:** all persistent selection/text/painting tools belong inside the right-hand dock. An independent tool rail beside the canvas adds unwanted clutter and is excluded. This supersedes the initial left-rail recommendation. The requested floating text formatting bar remains available on selection.

| Variant | Structure | Benefit | Cost / reason to choose |
|---|---|---|---|
| **A — Right dock with one tool row — recommended** | One compact tool row at the top of the right dock, contextual properties below and panel tabs on the dock's outer edge. | All permanent editing tools are in one place; canvas has no adjacent tool rail; row stays available across panels. | Costs one row of dock height. Best fit for the owner's correction. |
| B — Right dock with two tool rows | Same dock, with selection/text and painting tools arranged in two rows of three icons. | Makes the two tool groups distinct and uses less horizontal width. | Uses more dock height than A. |
| C — Tool column inside the right dock | Vertical tool column within the right dock, alongside properties and the panel tabs. | All tools still stay on the right and use little dock height. | Uses more dock width and leaves less room for values and Thai text; secondary alternative. |

This is a reasoned recommendation, not a user-study result. The wireframe can compare A/B/C with the same fictional page, tools and selection states. Use it to review spatial organisation, not to certify final Qt geometry, typography or tool effectiveness.

The floating bar is part of **all three** alternatives. It is an added proximity control, not a fourth competing workspace structure. The owner should not have to choose between a compact dock and formatting near the text.

## Recommended layout A

1. **Existing processing toolbar stays above the workspace.** Keep Detect/OCR/Translate/Clean, provider/model, Manual/Automatic and batch scope explicit. Its semantics and overflow remain separate from the editing tools in the right dock. Do not iconify Translate All or Retranslate in this first pass.
2. **Left page list stays where it is.** Canvas directly follows the page list. Do not insert any independent editing toolbar between them or beside the canvas.
3. **Tool row inside the right dock:** select/draw text regions, pan, add text, mask brush, erase mask, repair. Place the six icon controls in one row above the scrollable properties/panel content, with a small separator between selection/text and painting. The row remains visible when switching panels or scrolling properties. Preserve each existing tool's behavior. Pan can advertise the existing temporary Space gesture; add-text must preserve the existing placement action rather than introducing an unimplemented text-tool mode. Keep Undo/Redo near the existing global navigation; do not duplicate them in every section.
4. **Right inspector:** the current prototype starts at **348 logical pixels including a 44-pixel panel rail**, retaining the property content width. The owner's vertical-name reference supersedes the wider 376/72 horizontal-caption proposal. Validate real Qt minimum sizes before finalising. These are starting design targets, not measured final dimensions. Use thin section dividers, small section titles and one shared surface instead of nested cards.
5. **Panel rail:** properties, text layers, search, OCR review, story context. Preserve existing panel keys and navigation. The **active tab alone shows an upright icon above its vertically oriented group name**; all inactive tabs show only their icon in a compact 32-pixel-high target. Rotate the shaped line clockwise; do not stack Thai characters separately or wrap into horizontal lines. Mark the active tab with a blue edge and active background. When the open panel changes, remove the previous visible name and show only the new one, including programmatic changes. Keep the 44-pixel rail width fixed; the active tab grows vertically to fit its name. Use 18–20 px glyphs. All tabs retain tooltips and accessible names, and the content header retains its horizontal panel name. Permit vertical scrolling if the available height is insufficient.
6. **Stable context:** update the properties panel when selection/tool changes, but do not forcibly replace a manually opened Search, Layers, OCR or Story panel. Returning to Properties reveals the current context. Keep the right dock's tool row visible while these panels are open.

### Properties content by context

| Context | Main content | Required behavior |
|---|---|---|
| One text object selected | Selection summary → compact typography → source/translation editors → fit/expand actions. | Show actual values, font auto/manual state and overflow status. Editing source/translation still targets that object's stable identity. |
| Multiple text objects selected | “N text objects” → typography with mixed values → fit/expand. | Mixed numeric/font values display an em dash until deliberately edited; boolean styles support a mixed indicator. Do not write a displayed placeholder back as a real value. Source/translation bulk editing is disabled with an inline explanation; do not introduce bulk replacement. Preserve existing partial-text formatting for a single object in text editing mode. |
| No selection, selection/pan active | Brief “Select text to edit” state and explicit page actions menu. | Selection-only actions unavailable. No stale text from the last object. Current page languages remain accessible. |
| Mask brush / mask eraser | Brush size and unit, current tool name, mask preview state, **Clean mask** and clear-mask command. | Clean remains a labelled action because it launches processing. Eraser means mask erasing, not deletion of original artwork. |
| Repair | Brush size, current sample colour and concise “Alt+click to sample” help. | Retain the existing Repair semantics; do not silently turn it into clone-stamp or inpainting. |
| Add text placement | Clear placement hint; default font controls only if they already govern newly placed text. | Explicit “New text defaults” label; never imply defaults will alter the page's existing objects. |

Avoid excessive hiding: typography is the first block in the text context and remains expanded. Rare management commands go into menus, while common formatting stays one click away. Preserve text drafts, selection, cursor and focus when changing a panel; commit pending edits through the existing controller when navigation requires it.

### Typography block

- First row: font family (flexible width) + font size. Show the full family in the dropdown/tooltip if clipped; keep the actual selected value visible.
- Second row: fill swatch; three alignment icons; B/I/U. All are keyboard reachable and visibly reflect their state. A swatch needs a border so black and white remain visible in both themes.
- Compact secondary row: outline state/colour/width summary and current spacing/rotation summaries. Open the agreed anchored popovers to edit the detailed values; remember the last outline width when outline is off. Keep current values and mixed state visible without opening a popup. Do not invent a point or pixel unit for font/outline size without checking the renderer's current semantics.
- Compact named-preset selector with a neighbouring **…** menu for save/delete. Keep applying a preset distinct from applying-and-fitting. Preserve overwrite/delete confirmation and stored preset data.
- Show short **Auto/Manual** font state. Reset-to-auto uses an icon plus a clear tooltip; mixed groups show **Mixed**. Disable with an explanation if automatic emotion fonts are unavailable.
- Adjacent **fit text** and **expand text area** buttons may use icons after their metaphors are reviewed: the first changes font size within configured limits; the second keeps font size and enlarges its text area. Do not use indistinguishable expand arrows. Keep overflow **!** and its explanation visible when present; tooltip alone is insufficient.
- Move the permanent multi-select sentence to the selection tool's explanation or empty state, retaining the existing drag/Ctrl+click gesture.

### Text and language block

Keep source and target language names visible on one row. A menu next to them contains the labelled **Apply these languages to all pages…** action; it propagates language settings, not translations. Context and menu wording must make that distinction clear.

Use stacked **Source (OCR)** and **Translation** editors at the narrow dock width so Thai text gets the full content width. Keep their labels visible when populated; placeholder text alone is insufficient. Start around two or three text lines each, allow deliberate resizing/expansion, and scroll long content inside the editor. Do not grow the whole inspector indefinitely on every keystroke. Compare this with side-by-side editors at a wider manually resized dock before finalising.

### Commands which should retain visible wording

| Command | Treatment |
|---|---|
| Common geometric/format actions: pan, select, brush, B/I/U, alignment, swatches | Icon, tooltip, accessible name, state indicator. |
| Current font, size, languages, spacing, rotation, preset, selection count | Visible value; compact icon/short label can identify the property. |
| Clean mask / preview text clean | Short label + icon; distinguish process launch from preview and clearing a mask. |
| Apply languages to all pages, resize all page regions, remove all page regions, clear all masks | Labelled menu items with scope. Keep existing safeguards/Undo behavior; do not add modal confirmation to every action. Review any destructive operation lacking recovery separately. |
| Errors, unsaved state, AI progress, overflow, unavailable-state reason | Visible status or inline explanation; tooltip may add detail. |

## Floating text formatting bar — added owner requirement

The second reference shows a compact formatting strip above a selected text box. Adopt the direct access to font, size and basic formatting. Effects, animation, lists and arbitrary positioning features in that reference do not enter scope unless Moxzk already offers the equivalent behavior required here.

### Contents and priority

Default row: **font family → size → fill colour → B / I / U → alignment menu → …**. Give every icon the common tooltip and accessibility treatment. Keep family and size visible because they are values the owner needs to inspect. Start with approximately 400–460 logical pixels for the normal row, then verify Thai font names and actual Qt hints. The browser wireframe demonstrates a compact example, not a final size.

The **…** menu exposes **fit text**, **expand text area**, outline, spacing, rotation and a labelled **More text properties** link to the inspector. Use standard menus/popovers for interactive controls, never put editable fields inside a tooltip. If the available viewport is narrower, move lower-priority controls into this menu; preserve the core family/size/colour controls and usable hit targets. Do not shrink the glyphs or create horizontal scrolling to fit the bar.

Show current selection properties exactly as the inspector does, including mixed values and character-level bold/italic/underline. The panel remains available for source, translation, precise values, presets and longer explanations. Do not create independent auto/manual font settings or a second persistent formatting state.

### Show, position and dismiss

| Situation | Required behavior |
|---|---|
| Select one text object | Show above its transformed visible bounds, centred horizontally, with about 8–12 logical pixels between bar and selection handles. |
| Highlight characters inside one text object | Keep the bar anchored to that object's box to avoid jumping while typing. Preserve the exact QTextCursor range when applying a format. |
| Select several text objects | Show one bar above the union of the selected text-object bounds and label the count where needed. Formatting applies only to the selected group. |
| Selection near left/right edge | Clamp the bar inside the canvas viewport, keeping the row usable. Its position must not cover the page list or inspector. |
| Not enough room above | Place it below the selection. If neither position fits, use a reserved viewport-edge position which avoids the edited text and handles; reduce secondary controls first. |
| Entire selection offscreen | Hide until it returns to view. Do not leave a toolbar apparently attached to unrelated visible content. |
| Zoom, pan, scroll, resize, rotation or text geometry change | Recompute anchor from scene geometry mapped to viewport coordinates. The bar keeps its screen-space size, remains horizontal and does not inherit the text's rotation. |
| Drag/move/resize/rotate or temporary Space-pan | Hide during direct manipulation; restore after the interaction ends if text remains selected. Avoid a chasing target beside the pointer. |
| Click bar or open its font/menu popup | Keep selection and bar alive. Focus leaving the scene for the bar is not a deselection. Popup lifetime is part of the same interaction. |
| Deselect, delete, switch page/project, activate painting | Hide and clear the target. Late callbacks must not format the previous page. |
| Escape | Close an open popup first. Otherwise dismiss the floating bar for the current selection without discarding text or clearing the selection. A new deliberate selection shows it again. Preserve existing canvas Escape behavior when the bar is not handling it. |
| Keyboard navigation | Expose the bar without forcing a mouse trip; provide a discoverable focus path and return focus to the original editor on dismissal. Decide the precise binding only after checking existing shortcuts. |

### Implementation boundary and data safety

Use a nonmodal **QWidget overlay parented to the canvas viewport**. Prefer this over embedding normal controls as scene content: toolbar size must not scale with the comic or appear in export/save. Calculate positions from the current text objects' scene bounds and the view mapping, handling rotated objects and multi-selection. Painting overlays drawn by the scene and the actual page export remain separate.

Reuse `TextController` formatting operations and its grouped Undo. There are two presentations of formatting values (inspector and overlay), but **one existing command path and current selection**. Do not physically reparent the inspector's widgets back and forth; that would remove them from their original location. Do not call property setters directly from a second parallel implementation. Add only the small synchronisation seam needed to publish current properties and submit an edit to the existing controller. Use signal blocking during display refresh to prevent recursive edits.

Font family and size handlers currently read main-window controls in some flows. Inspect and adapt those actual handlers so either presentation submits the intended value without dropping a pending edit or creating an extra Undo command. Capture and restore the selected character range before toolbar focus changes it, and validate current document/page/object identity before applying the command. Update both presentations after canvas-handle resizing, Undo/Redo and selection changes, not merely after toolbar clicks.

Follow existing selection and input paths in `image_viewer.py`, `event_handler.py`, `text_item.py` and `TextController`; add explicit notifications only where a required position/context update is missing. Coalesce repeated geometry notifications in one event-loop update if necessary. Do not poll the scene with a permanent timer or rebuild the whole inspector on each mouse move.

## OCR review panel — added owner scope

The owner supplied the current OCR screen and requested that its redesign join this plan. Use the same right dock, persistent editing-tool row and active-only vertical panel name. The OCR review content must be useful at the narrow content width; merely shrinking its existing three-column table is insufficient.

### Inspected behavior and boundaries

- `app/ui/ocr_review_panel.py` stacks two read buttons, provider text, status, three legend entries, a location hint, a three-column tree and four full-width actions. The empty table dominates the supplied screenshot.
- `app/controllers/ocr_review.py::_read` always uses Ollama for this review; translation uses the configured translator. Selected review is a **single selected block/crop**, not arbitrary multi-object or selected-page batch review. A full-page read also searches for possible missing regions.
- `_change` preserves source text edited since the review and uses the page-bound Undo stack. Matching readings, empty candidates and stale reviews cannot be accepted as corrections. `accept_all` considers the current review snapshot, not missing-text suggestions.
- `_pending_indices` can include other pending source on the current page. The existing `translate_corrected` action is therefore not accurately described as translating only the highlighted review row or only just-accepted corrections.
- `refresh_actions`, `_update_restore_action` and `restore_selected` distinguish accepting OCR, adding a missing text object, restoring an existing saved translation box, translating-and-creating a missing box and rereading empty source. Preserve these routes and their prerequisites.
- Missing suggestions use stored review keys (including negative keys for suggestions). A row is not an object ID or a permanent page index. Existing highlights are editor overlays and must stay out of save/export artwork.

### Proposed organisation

1. **Scope and acquisition:** a compact row with labelled **Read page** and **Check selection** controls, each with a distinctive icon. Show **Current page** and a short provider line: `OCR: Ollama / <model> · Translation: <provider>`. Long model names can elide with a full tooltip, but never imply the translation provider also performs the OCR review.
2. **Status:** one readable status line, expanding only for warnings/errors. Before a review, show an instructional empty state with the read action instead of an unexplained empty table. Show busy/error/partial-result states in place; no spinner that hides completed usable results. Reuse current busy/cancellation policy; do not add a cosmetic Cancel button without an actual cancellable operation behind it.
3. **Results:** replace the narrow three-column presentation with a compact one-column list. Each entry shows a region identifier, status icon/text and a short OCR preview. Highlight selection independently from difference/missing status. Use text as well as yellow/blue/pink, so colour is not the only distinction. Show counts derived from current admissible results, not fake progress or model confidence.
4. **Selected-result detail:** below the list show stacked, labelled **Current source** and **Ollama suggestion** fields with the full text. Read-only comparison by default; do not invent direct editing of a suggestion. Show the useful distinction—different, matching, no reading, missing located/unlocated, stale—near the detail. Keep the existing link to its image region and a visible placement instruction for unlocated suggestions. Avoid horizontally scrolling Thai text or relying on tooltip-only access to the full candidate.
5. **Acceptance:** a nearby **Accept selected** action with an icon and short label. Put **Accept all differences in this page (N)** in an adjacent labelled menu, separated from acquisition and translation. It accepts only current, unchanged-source corrections; missing suggestions still require explicit placement. Opening a row, changing selection or opening the panel never accepts anything.
6. **Context action:** replace the permanent generic “Add missing text” row with the actual applicable action: **Add and place text**, **Create saved translation box**, **Translate and create box**, or **Check selected text**. Keep the explicit button equivalent of the existing missing-row double-click behavior. Do not change the meaning of a single click to creating an object.
7. **Continuation footer:** **Translate pending text (N)** with **Current page** scope, plus a compact result/status message. This submits current pending source using the configured translation provider. It is separate from accepting OCR and must not start automatically after acceptance. Show a reason when unavailable. Place footer actions outside the main list's scroll area in Qt, so they do not disappear below a large review.

Use the existing QTreeWidget/list controls and standard read-only text editors. Preserve `results`/`selected_index()` and signals where practical, including row UserRole keys; reordering the presentation must not redirect commands to another block. Keep list selection and full-text detail synchronised without invoking acceptance. A custom delegate is justified only if standard item text/layout cannot render the agreed compact row well.

### OCR states that must be designed and checked

| State | Visible explanation and available action |
|---|---|
| No image / no selected block | Open-page/select-block prerequisite beside the relevant unavailable action. Full-page review remains independent of a block selection. |
| No review yet | Brief empty state explaining that reading creates suggestions for review. |
| Reading / translation busy | Specific operation and truthful progress if available; disable conflicting actions through existing readiness logic. |
| Matching OCR | “Matches current source”; no Accept action. |
| Different OCR | Full comparison, region location and Accept selected. |
| No reading returned | “No reading”; offer the existing selected-crop retry, not an empty accepted source. |
| Missing region located | Visible image marker and explicit add/place workflow; never silently append source or translation. |
| Unlocated suggestion | Explicit “Position not found”; owner places text manually. Do not trust an AI-generated coordinate. |
| OCR block without rendered text | Distinguish restoring a valid saved translation from requesting translation and constructing a box. |
| Source edited after review / page or project switched | Mark review stale or clear it through the existing lifecycle. Recheck before accepting; keep manual edits intact. |
| Accepted source pending translation | Show pending count and the separate translation action; preserve it across page navigation and Save/reopen as existing behavior requires. |

## Story context panel — added owner scope

The second owner screenshot mixes manual project instructions, an AI-memory switch, generated memory and four maintenance commands in one long column. Reorganise by **who owns the information** and **what an action changes**, while preserving the same underlying project controls and persistence.

### Inspected behavior and boundaries

- `app/ui/translation_context_panel.py` directly reuses Settings controls for story rules, glossary, story notes, automatic-memory flag and generated memory. `controller.py::connect_ui_elements` connects those controls to the project's dirty state. Reuse these actual controls; a visually separate second editor must not become a second divergent store.
- Glossary validation already uses `parse_glossary`. Preserve its existing text syntax, ordering, comments and error reporting; do not migrate it to a new structured format as part of a layout change.
- `app/controllers/translation_rules.py` sends a corrected selection to the selected AI translator and opens a review dialog before saving a proposed guideline. It can add to glossary or manual story notes. It is not a “save everything” button and may use online API quota.
- `controller.py::clear_story_memory` clears automatic memory, summarized-page state, page `story_facts` and reviewed-input cache. It is broader than emptying a read-only text box. It does not clear manual story rules/glossary/notes.
- `rebuild_project_story_memory` checks current project/revision before applying a completed result. Its source-backed path derives facts from source text in page order and does not itself retranslate the page. Review and forced retranslation are separate operations; preserve their existing manual-edit/AI-draft policies.
- `review_previous_translations` requires automatic memory to be enabled. The context-panel retranslation command routes to `translate_image(force_retranslate=True)`: scope comes from the selected pages in the page list, falling back to the current page. Never label this as “entire project” by inference.

### Proposed organisation

1. **Scope header:** show **This project** once below the panel title. Avoid repeating the long “Project translation context” heading inside the already titled panel. Make clear that edits become project changes saved through normal Save/autosave; do not add a second Save button or falsely claim keystrokes have already reached disk.
2. **Manual context — expanded initially:** compact labelled editors for **Story rules**, **Glossary** and **Story notes**, stacked at full content width with consistent spacing. Use useful short starting heights, allow deliberate resizing/expansion and scroll long entries inside their editor. Labels remain visible after text is entered. Small explanatory/help icons can hold glossary syntax and note examples; validation errors remain inline and visible. Do not merge these fields: constraints, term mappings and narrative notes have different uses.
3. **Learn from a correction:** one compact **Remember correction…** button near the manual notes, enabled only for a valid corrected text selection. Its tooltip states that the AI proposes a rule/term for review and an online provider may use quota. The existing preview/edit/confirm dialog remains mandatory before the suggestion changes project context. Selection changes, cancellation and provider errors must retain current data.
4. **AI memory — separate compact section:** show the **Automatic memory** toggle, an explicit **AI-generated** label, presence/status summary and **View memory…** entry point. Full read-only content opens in the agreed larger viewer, replacing the large permanent memory textbox; current model/source explanations remain accessible. Turning the toggle off stops the automatic behavior without silently clearing existing memory. Do not treat AI interpretation as owner-confirmed story notes or make the generated summary editable through this layout.
5. **Maintenance within that section:** a short labelled **Rebuild memory…** button and a **…** menu containing **Clear AI memory…**. Clear must explain that it removes generated memory/facts while keeping manual rules/glossary/notes, and request confirmation at that point because it has no ordinary text-edit Undo. Rebuild must describe its source and provider/API impact, show real progress and preserve existing memory until a complete valid result is ready. Do not automatically chain a retranslation after rebuilding.
6. **Apply to translations — compact labelled actions:** **Review earlier AI drafts…** and **Retranslate selected pages…**, with a current scope summary such as “3 pages selected” or “Current page”. Review follows the existing policy that preserves manual edits. Forced retranslation has different replacement semantics and must describe those accurately in its existing launch/review flow. Avoid generic refresh icons shared by all three actions: memory rebuild, AI-draft review and forced retranslation must remain distinguishable.

Keep the manual context and AI-memory section independently expandable so the owner can read generated memory beside their notes when needed. Do not force an exclusive accordion or auto-collapse an editor being used. Opening/closing a section or switching the inspector panel must not alter project data or call a model. Preserve focus, scroll positions and pending edits through the existing project lifecycle. Collapsed-section state is UI state, not a project-content edit.

### Context states that must be designed and checked

| State | Required treatment |
|---|---|
| Empty project context | Clear examples/placeholders; no claim that general application preferences are project rules. |
| Invalid glossary line | Visible validation message associated with the glossary; preserve the owner's text for correction. |
| No corrected text selected | Remember correction unavailable with a concise prerequisite; no provider request on hover. |
| AI memory off / no memory yet | Distinguish disabled automatic behavior from the absence of saved generated facts. No implicit clearing or rebuilding. |
| AI memory exists | Read-only content clearly identified as AI-generated, separate from the owner's notes. |
| Rebuild/review/translation running | Operation-specific status, current scope, appropriate busy controls and existing cancellation semantics. Do not show a fake percentage. |
| Cancelled/failed/stale request | Retain current project context and manual notes; apply completed results only to the valid original project/revision. |
| Clear memory | Explicit confirmation of generated-memory/facts scope; manual content and existing translations retained. |
| Reopen an existing `.mxpr` | Original rules, glossary, manual notes, AI flag and facts restored; no AI work starts merely because the panel opens. |

## Popup inventory and further compacting — owner follow-up

The owner accepted the additional compacting scope below. The plan includes menus, anchored popups and dialogs, but the HTML wireframe does not implement every native popup. The inventory distinguishes inspected existing UI from the accepted target presentation. Everyday controls specified as directly available stay on the panel; popup adoption does not mean hiding every control.

| Area | Current / already planned | Accepted target arrangement | Information that stays visible |
|---|---|---|---|
| Text fill and outline colour | Native `ColorPickerPopup` already exists in `app/ui/color_picker.py`; `ToolStateMixin.get_color()` opens it anchored to a button. | Reuse the same picker from either formatting surface, with the correct target context. No second colour-picker implementation. | Current colour swatch, outline on/off state and meaningful mixed state. |
| Font and size | Font dropdown exists; the floating-bar plan also retains direct family/size controls. | Keep direct access; avoid adding a second modal dialog merely to select the ordinary font/size. | Selected family/size or mixed state. |
| Named typography presets | Preset name/save/delete and overwrite/delete confirmations already exist in `TextTools`; compact management menu is planned. | Keep the current preset selector and move save/delete/apply-and-fit management into one menu. Reuse the small name/confirmation dialogs. | Preset name and the distinction between applying saved size and applying with fit. |
| Outline details | Typography currently has an outline checkbox, swatch and width field. | **High-value candidate:** one compact outline control showing on/off, colour and width summary; click opens an anchored popover for the detailed values. Keep actual values in the shared formatting path. | Whether outline is on and its current colour/width summary; mixed state must not masquerade as a numeric value. |
| Line spacing and rotation | Both currently have visible numeric controls; the floating-bar menu already provides access to secondary properties. | **High-value candidate:** a compact advanced-typography button/row showing current spacing and angle; open a small anchored popover to edit the numbers. Group with outline only if the resulting popover is still easy to scan. | Actual spacing/angle summary so the owner does not need to open a popup just to check the result. |
| Automatic font-role configuration | `EmotionFontDialog` already edits four font roles from Settings. Resetting a selected object's font to Auto is a separate action. | An optional typography-menu shortcut may open that existing dialog. Label it as application-wide settings; do not confuse it with selected-text Auto/Manual. | Selected text's Auto/Manual/Mixed state. |
| OCR read / acceptance / continuation | Read page/selection stay direct; Accept all is planned in a labelled menu with current-page scope. | Keep the menu for bulk acceptance. For long comparison text, add **Expand comparison…**, a larger read-only viewer bound to the originating page/review key. Do not force every row click through a dialog or move the whole review out of the panel. | Results list, current row/status, short current/candidate comparison and direct selected acceptance/translation actions. |
| Manual story rules / glossary / notes | Compact full-width editors and independent sections are planned. | Add a small expand control for a long field, opening a larger editor dialog for **that field**. Start with short editable fields plus optional expansion; replacing all three with summary-only launch buttons would add a click to every normal edit and is not the default recommendation. | Field labels, short content and visible glossary errors. |
| Generated AI memory | The earlier wireframe shows read-only content in a collapsible section. | Show a concise presence/state summary with **View memory…** opening a large read-only viewer; keep manual notes separate. Replace the large permanent generated-memory textbox while retaining full-content access. | Auto-memory toggle/state, AI-generated label, operation status and maintenance entry point. Never claim generated facts are owner-confirmed. |
| Remember a correction | `TranslationRuleDialog` already shows source/before/after, editable proposal, destination and Save/Cancel. | Keep it as a review dialog. It needs enough room to compare and validate; a tiny one-click popup would weaken the existing review step. | Selection prerequisite and request/result status in the panel. |
| Clean preview | `CleanPreviewDialog` / `CleanPreviewController` already provide mask/image preview with validity checks. | Keep the larger preview dialog and one concise launch control. Do not compress the image/mask inspection into a tooltip or a tiny style popover. | What the launch action previews and whether it is available. |
| Add text | The current flow uses `QInputDialog.getMultiLineText` before placement. | Retain its existing popup for this redesign; changing to direct in-canvas text creation is a different workflow change. | Add-text tool and resulting placement/selection. |
| Page/project-wide or destructive actions | Labelled menus already planned for applying languages, resizing/removing all regions, clearing masks and AI-memory management. | Reuse these menus and existing recovery/confirmations. Clear AI memory keeps the planned explicit scope confirmation; do not add confirmation to every undoable style change. | Scope at the point of choosing the action; progress/errors must not be hidden in a tooltip. |

### Which popup form to use

- **Tooltip:** supplemental explanation on hover/focus only; never editable controls, progress or essential errors.
- **Menu:** a short list of commands, such as save/delete preset or bulk acceptance. Keep related commands together and avoid nested menus several levels deep.
- **Anchored popover:** a few related editable properties, such as outline width/colour or spacing/rotation. It opens from the relevant control and preserves the original selection.
- **Dialog:** enough space for long text, OCR comparison, image/mask preview or an explicit review/confirmation. It must not appear automatically on tab selection or merely hovering a control.

### Accepted additional scope

Implement outline details and spacing/rotation popovers first, retaining compact current-value summaries. Include read-only expansion for long OCR comparisons and AI memory, and optional full-size editing for long manual context. Short manual-context fields remain directly editable; the owner need not open a dialog for every normal edit. Font/size/B/I/U, primary OCR actions, manual context labels and current statuses remain directly available. Native focus, sizing and commit behavior still require the planned verification.

### Popup behavior contract

1. Opening, repositioning or closing a popup does not edit the project or call a provider. An actual command/request requires the owner's explicit action inside the appropriate flow.
2. Formatting popovers use the shared controller/target contract from the wiring plan. User confirmation applies one logical edit; Cancel, outside-click dismissal and Escape preserve the original values for draft-based popovers. Do not add live previews in this scope unless they have a proven rollback and single-Undo commit path.
3. Preserve each existing popup's own acceptance semantics. The colour picker has `choose()` / accept/cancel and a temporary eyedropper mode which hides it while sampling; that hide is not the end of the formatting interaction. `CleanPreviewDialog` has a separate apply operation and page/revision checks. Neither should be replaced by a generic “close means apply” rule.
4. Allow one active formatting popover at a time. Font dropdowns, colour sampling and owned child dialogs belong to the same interaction; focus moving into them must not deselect the text or prematurely destroy the toolbar. Escape closes the innermost transient surface first.
5. A long-context editor dialog owns a temporary draft. On Apply, validate glossary syntax if relevant and verify the same project and original field value are still current; write back through the existing field once. If that field changed meanwhile, keep the draft and show the conflict instead of overwriting silently. Cancel makes no field/dirty-state change. A read-only memory/OCR viewer needs no separate mutable project store.
6. The OCR expanded viewer is bound to the original page/review key and is read-only. Acceptance stays in the panel's existing command route, avoiding an extra dialog button accidentally accepting whichever row became selected later.
7. Popups stay within the screen's available geometry, move above their anchor when necessary, support keyboard operation and carry the common theme/tooltip/accessibility treatment. Inspect actual native DPI/focus ordering; CSS behavior is not proof.

## Application-wide tooltip policy

“Available throughout the program” means all surfaces follow the same rules and every ambiguous icon/control is covered. It does not mean every clearly labelled text button repeats its own label in a popup.

### Content

Use **action name + actual shortcut**, followed by **one short explanation of its effect and scope**. Add a concise prerequisite when disabled. Translate both lines into the selected interface language; avoid displaying Thai and English together by default. Keep technical implementation details out of UI text.

Examples in Thai (shortcuts below are examples only when those bindings are active):

| Control | Proposed tooltip |
|---|---|
| Delete selected region | **ลบกรอบที่เลือก · Delete** / ลบเฉพาะกรอบที่เลือกในหน้าปัจจุบัน |
| Pan | **เลื่อนภาพ** / กด Space ค้างเพื่อเลื่อนภาพชั่วคราว ขณะไม่ได้พิมพ์ข้อความ |
| Fit | **จัดข้อความให้พอดีกรอบ** / ปรับขนาดฟอนต์ของข้อความที่เลือก โดยคงพื้นที่ข้อความเดิม |
| Expand | **ขยายพื้นที่ข้อความ** / ขยายพื้นที่ของข้อความที่เลือก โดยคงขนาดฟอนต์เดิม |
| Reset auto font | **ใช้ฟอนต์อัตโนมัติ** / ยกเลิกฟอนต์ที่กำหนดเองของข้อความที่เลือก |
| Mask eraser | **ยางลบมาสก์** / ลบส่วนที่ระบายไว้สำหรับ Clean |
| Unavailable Fit | **จัดข้อความให้พอดีกรอบ** / เลือกข้อความก่อนใช้งาน |

Never advertise Photoshop's V/B/T shortcuts unless Moxzk actually implements them. Read user-modifiable bindings from `ShortcutController.get_current_shortcuts()`; refresh explanations after a binding change. Fixed gestures such as Space and Alt+click remain owned by their actual event handlers.

### Presentation and interaction

- Initial proposals: 450–650 ms first-hover delay, shorter transfer between adjacent tools, readable width around 280–340 logical pixels, concise one/two-line body. These are tuning targets, not Qt defaults or validated timings.
- Reuse Qt tooltips and the shared Dayu theme first. Specify foreground, background, border, padding and font together for both themes; preserve Thai marks, DPI scaling and monitor placement.
- Make icon controls focusable with a visible focus ring and accessible name. Keyboard users must be able to obtain the same help; `setToolTip` alone is not proof of focus-triggered help. Probe Qt behavior and add the smallest focus-help hook if needed. Do not trap Tab or steal text-editing shortcuts. Esc closes transient help without altering the document.
- Check disabled controls separately: a tooltip string being present does not prove hover/focus reaches it. Keep a visible reason on the owning section for essential prerequisites. A disabled control must not become clickable just to expose help.
- Suppress transient help while dragging, painting or using a modal popup. Keep help near its control without covering the edited text or appearing on another monitor.
- Tooltips contain information only. Preset management, confirmation and options use normal menus/dialogs. If a custom tooltip becomes necessary, require dismissible, hoverable and persistent behavior, using W3C's hover/focus guidance as a design reference rather than claiming web conformance for a Qt app.

### Minimal implementation seam

Use existing `setToolTip` / `setTabToolTip`, accessibility properties and `QMenu.setToolTipsVisible` where appropriate. Add one small shared formatter/helper only for repeated action-title/shortcut/body formatting and accessibility assignment. Keep domain wording next to its UI/feature and dynamic reasons in the controller that already owns readiness. Do not introduce a global command registry, duplicate shortcut database or new tooltip rendering framework.

Start at the workspace, then audit: title/navigation and page-list actions; processing toolbar and overflow; all five inspector panels; Settings pages and credential/model controls; import/export, presets, project and confirmation dialogs; canvas/context menus and custom interactive items. Check dynamically created actions as well as widgets constructed at startup. Reuse existing detailed tooltips, including API-quota explanations, instead of replacing them with generic labels.

## Implementation reach and regression boundaries

| Area | Expected reach | Preserve / verify |
|---|---|---|
| Workspace builder and tool-state mixin | Reparent current buttons, inspector layout, panel rail, min-width calculation, overflow labels. | Existing member names/connections, tool exclusivity, active state, toolbar commands' text labels. |
| `controller.py` wiring | Placement and attachment of `TextTools`, existing button connections, context refresh. | No duplicate signal connections or duplicate command execution; use the same widget instance instead of making two live copies. |
| Canvas viewport overlay, `image_viewer.py`, `event_handler.py`, `text_item.py` | Floating bar, transformed selection anchor, lifecycle/focus and manipulation hooks. | Fixed screen-space size, partial-text selection, no scene/export/save content, no stale page/object target, no per-frame full-scene work. |
| `app/ui/ocr_review_panel.py`, `app/controllers/ocr_review.py` | Compact acquisition/results/detail/footer; truthful pending scope and context-sensitive restore/add actions. | Existing review signals/UserRole keys, source-change protection, selected crop, missing placement, page-bound Undo and overlay exclusion. |
| `app/ui/translation_context_panel.py`, `app/controllers/translation_rules.py`, relevant `controller.py` connections | Compact manual context, separate AI memory, scoped maintenance actions and clear confirmation. | Same underlying Settings editors, glossary syntax, review-before-remember, project dirty/save behavior, AI-draft/manual-edit policies and stale-result guards. |
| `app/ui/canvas/text_tools.py` | Compact fit/expand, presets selector and management menu. | Preset persistence/validation/confirmations; fit/expand feedback and grouped Undo. |
| `app/controllers/text.py` | Present mixed selection state and context; connect UI changes to existing operations. | Pending-edit commit, object identity, partial selection, page-bound Undo, manual/automatic font rules. |
| `app/shortcuts.py`, `app/controllers/shortcuts.py` | Read existing active bindings for descriptions. | Custom shortcuts, input focus exclusions, temporary Space-pan, no new unrequested bindings. |
| Dayu theme/shared controls, `resources/static/main.qss`, SVG resources | Shared tooltip style and compact states, a few missing metaphors only if needed. | Hover/checked/focus/disabled distinctions, light/dark, no broad vendored-widget rewrite. |
| Other panels/settings/dialogs and controller readiness text | Coverage pass using the shared tooltip policy. | Correct scopes, dynamic reasons, existing warnings and error/status placement. |
| English/Thai translation resources (`resources/translations/mx_th.ts` / `.qm`) | Add/update translation keys using actual contexts; rebuild bundled translations through the existing workflow when implementing. | No raw untranslated keys or mixed-language labels. |
| README | Describe final tool locations, fit versus expand, hover help. | Update after implementation reflects actual behavior. |
| Tests/fixtures | Adapt affected layout assertions; add focused interaction/tooltip/mixed-value checks. | Do not rewrite existing behavior tests just to match widget arrangement. No owner-save writes or live provider calls in UI tests. |

Reuse existing tests: `test_text_group_tools.py`, `test_text_fit.py`, `test_live_font_size.py`, `test_text_rotation_control.py`, `test_outline_width_control.py`, `test_font_settings_integration.py`, `test_hold_space_pan.py`, `test_brush_cursor_size.py`, `test_repair_brush.py`, `test_settings_reorganization.py`, `test_ollama_toolbar.py`, `test_manual_workflow_resume.py`, `test_text_save_page_flow.py`, `test_thai_qt_translation.py`, `test_dayu_theme_rendering.py`. Run based on the actual resulting diff, then the repository-required suite.

For the two added panels also reuse `test_ollama_ocr_review.py`, `test_ocr_review_recovery.py`, `test_translation_context_panel.py`, `test_translation_rules.py`, `test_project_context.py`, `test_story_memory_rebuild.py`, `test_story_facts.py`, `test_story_context.py` and the relevant retranslation tests. Add focused coverage for new presentation/action-state behavior rather than duplicating provider or persistence tests.

## Delivery sequence

1. **Confirm geometry and baseline in an isolated Qt session.** Capture the current populated inspector, real minimum sizes, focus behavior and tooltip behavior in English/Thai, light/dark. Inventory controls without an explanation, name or visible scope. Use temporary preferences and a copied/synthetic project.
2. **Ship the common tooltip foundation and workspace coverage together.** Shared style/formatting, real shortcut updates and focus/disabled probes. This makes iconification understandable from its first usable version.
3. **Build layout A as one coherent UI change.** Right-dock tool row, compact contextual inspector, panel rail, text/preset controls, removal of old minimum width and obsolete card spacing. No separate canvas-side tool rail. Preserve widget identities and existing command paths.
4. **Add the floating bar through the shared text operations.** Bind both presentations to current selection values; validate character selection, popup focus, viewport anchoring, mixed groups and page lifetimes. Neither the floating bar nor an inspector-only implementation completes the requested UI.
5. **Redesign OCR review and Story context as scoped above, then complete the all-program coverage pass.** Verify populated, empty, busy, failed and stale states; finish tooltip coverage in panels, settings, dialogs, dynamic menus and overflow; translate copy. An isolated workspace-only tooltip pass does not complete this task.
6. **Run workflow acceptance, document the result.** Update README and save real screenshots, viewport dimensions, DPI, test output and measured interaction evidence under `docs/performance/compact-tools-<date>/`. Resolve clipping and ambiguous icons before claiming completion.

## Acceptance gates

**Geometry:** test actual 1366×768, 1920×1080 and a snapped window, at Windows 100%, 125%, 150% and 200% scaling as available. Record screen resolution, scale and resulting logical client size separately. A 1366×768 screen at 150% is not a 1366×768 logical viewport. When space is insufficient, permit vertical scrolling and ordinary splitter resizing; never squeeze labels or targets below their minimum. Essential text actions remain directly reachable in the target roomy viewport; rare/expanded content may scroll. No horizontal scrollbar in the inspector.

**Input:** 32×32 logical-pixel minimum proposed target for frequent icon tools; 18–20 glyph within it, 4 px gaps, 8–12 px section spacing. Keep editing fonts readable rather than shrinking them for density. Validate hit targets and icon recognition with the owner. Active/pressed/focus/disabled states must remain distinguishable without colour alone. Aim for 4.5:1 normal-text and 3:1 meaningful control-boundary/icon contrast where applicable; measure the actual palette, not just CSS tokens.

**Workflow:** use a synthetic page and a copied existing `.mxpr`. Select one/many objects; edit long Thai source/translation; change a partial text selection; apply fonts/outline/spacing/rotation; apply preset with and without fit; fit then expand; Undo/Redo; switch page while a text edit is pending; Save/reopen and compare text/style/object identity. Verify no-selection and mixed values never overwrite objects by merely receiving focus. Move between Properties/Search/OCR/Story without losing draft text or unexpectedly switching panels. Check no-text-object OCR regions too.

**Painting:** switch mask brush/eraser/repair; adjust size; hold Space temporarily, release outside the window; sample repair colour with Alt+click. Clean preview, actual Clean, clear mask, delete selected region and remove all regions remain distinguishable. Do not call a real model merely to validate layout.

**Floating bar:** test each canvas edge/corner; rotated text; one/many selections; 25%, 100% and 400% zoom; manual pan/Space-pan and scrollbars; partly/fully offscreen selection; window resize and mixed-DPI monitors. Open the font combo, change family/size, colour and B/I/U, then verify selected-character formatting, selection retention and focus return. Resize text using its handles and verify both displays refresh without formatting feedback. Undo from either surface creates the same single logical operation. Switching pages/projects or deleting the object while a popup is open cannot apply an edit to a stale target. Export/save and reopen confirm the bar is never rendered or persisted. Add focused Qt regressions for these invariants in addition to existing text/Undo tests.

**Help:** hover and keyboard-focus every icon across the complete surface inventory, including disabled and dynamically created actions. Change a custom shortcut, language and theme; reopen dialogs; verify current wording and no stale tooltip. No command executes because help opens. Essential progress/error/overflow information stays visible without hover. Check multi-monitor placement and Narrator names manually.

**OCR panel:** use long Thai text, matching/different/empty readings, located/unlocated suggestions and an old saved block without a rendered box. Verify single-click location, existing double-click placement, full-text comparison, Accept selected versus all, correct page scope, unchanged-source checks, pending translation count, Undo, page/project changes during requests and Save/reopen of accepted source. Review overlays must not export. No acceptance or AI call occurs merely from navigating a result or opening the panel.

**Story context panel:** edit all three manual fields; validate/correct a malformed glossary; expand/collapse without edits; review/cancel a remembered-correction proposal; toggle AI memory without deleting facts; inspect/rebuild/clear generated memory with a copied project; verify explicit retranslation selection scope and manual-edit protection during AI-draft review. Cancel/fail/stale-project scenarios preserve existing content. Save/reopen compares the original context fields and fact ownership, with no automatic provider call on opening the panel. Test long Thai/English labels at the same DPI/geometry matrix as the rest of the inspector.

**Evidence/performance:** establish before/after in the same fixture, viewport, DPI and expanded state. Record visible inspector height, canvas area, scroll required for fit/brush and interaction counts for the same tasks. Measure selection/tool switching responsiveness only if it regresses or new context work makes it uncertain; separate layout timing from OCR/provider latency. Save raw method, environment and results. Do not claim a percentage improvement from the attachment's cropped pixel dimensions or a browser mockup.

## Sources and interpretation

- [Adobe Photoshop workspace overview](https://helpx.adobe.com/photoshop/desktop/get-started/learn-the-basics/workspace-overview.html): tools/options/panels hierarchy. Layout A is our application-specific design derived from this separation.
- [Adobe Illustrator workspace overview](https://helpx.adobe.com/illustrator/desktop/get-started/learn-the-basics/workspace-overview.html): workspace and properties/control-panel references.
- [Adobe Photoshop tooltips](https://helpx.adobe.com/photoshop/desktop/get-started/set-up-toolbars-panels/show-or-hide-tool-tips.html): names/shortcuts and hover explanations. Rich videos are unnecessary for the requested scope.
- [Microsoft Windows tooltip guidance](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/tooltips): concise supplemental help, icon labels, essential information visible in the interface. This is UX guidance, not a WinUI dependency.
- [Qt for Python QToolTip](https://doc.qt.io/qtforpython-6/PySide6/QtWidgets/QToolTip.html): existing QWidget tooltips and custom help events. Verify installed behavior before promising keyboard/disabled handling.
- [W3C hover/focus guidance](https://www.w3.org/WAI/WCAG22/Understanding/content-on-hover-or-focus.html): predictable dismissal, pointer access and persistence for author-controlled help; used as an accessibility design reference.

## Limits of this planning pass

No application source, project data, settings, release number or package was changed. Source/API inspection and browser-wireframe review do not establish Qt layout correctness, accessibility, performance gains or usability preference. The recommended geometry, timing and hierarchy remain to be validated in the native application and with the owner.

### Browser wireframe review completed

At a 1366×900 browser viewport, reviewed all three variants and saved [A](compact-tools-review-2026-11-02/variant-A.jpg), [B](compact-tools-review-2026-11-02/variant-B.jpg), [C](compact-tools-review-2026-11-02/variant-C.jpg) and [review results](compact-tools-review-2026-11-02/browser-review.json). The wireframe's floating row measured 392 CSS pixels and remained that width at simulated 125% page zoom. Its normal, top-edge fallback and right-edge/zoom examples stayed inside the simulated canvas; no selection hid the row. These are browser layout observations, not native dimensions or performance measurements.

Also checked simulated bold synchronisation, mixed properties and unavailable bulk text editors, retention of the Search panel on selection changes, hiding the floating bar for the mask brush, opening the secondary menu and closing that menu with Escape while retaining the bar. No browser console errors were recorded during the review. Popup character-range retention, Undo, export and Qt accessibility remain native acceptance work.

The initial review preceded the owner's right-dock correction. Updated screenshots and the [right-dock review record](compact-tools-review-2026-11-02/right-dock-review.json) supersede the original layout images. At the same browser viewport, all six editing tools are inside the dock in A/B/C, with no separate canvas-side toolbar and no horizontal dock overflow. Tools remain visible in Search; selecting the mask brush hides the floating bar and shows brush properties in Properties; returning to selection restores the floating bar. No console errors were recorded. These remain browser-prototype checks, not native Qt acceptance.

**Earlier horizontal-caption review, superseded:** checked all five panel selections in the prior prototype at 376/72 CSS pixels. See the historical [active-group review](compact-tools-review-2026-11-02/active-group-review.json). The owner subsequently supplied the vertical-name reference; the current design above takes precedence. Native Qt sizing and English labels remain to be checked during implementation.

**Earlier vertical-name review, superseded:** all five names were visible as clockwise vertical lines beneath upright icons. See the historical [review results](compact-tools-review-2026-11-02/vertical-group-review.json). The owner's subsequent correction keeps this orientation but shows the name only for the currently open panel; inactive tabs are icon-only. Native Qt rendering and other DPI/height combinations remain untested.

**Current active-only vertical-name review:** switched through all five panels and verified exactly one visible vertical name, matching the currently open panel. The four inactive tabs have no visible text and remain 32 CSS pixels high; all five retain accessible labels/tooltips. Rail width remains 44 CSS pixels. Updated A/B/C screenshots reflect this state. See [review results](compact-tools-review-2026-11-02/active-vertical-review.json) and the [detail image](compact-tools-review-2026-11-02/active-vertical-detail.jpg). This is browser verification only.

**OCR/Story added-scope prototype review:** the prior placeholder content in these two panels is replaced with fictional examples of the proposed organisation. At a 1366×900 browser viewport, reviewed three OCR result selections: their current/candidate detail follows the selected row, the missing-text row exposes placement rather than acceptance, and comparison fields remain read-only. OCR acceptance and pending-translation actions share the persistent prototype footer. Checked that manual and AI-memory sections can remain expanded together, collapsing either does not change field content, and generated memory is read-only. Six editing tools remain within the right dock, its width remains 348 CSS pixels, there is no dock horizontal overflow and only the active vertical tab name is visible. No browser console errors were recorded.

See [OCR example](compact-tools-review-2026-11-02/ocr-panel-full.jpg), [manual project-context example](compact-tools-review-2026-11-02/story-panel-full.jpg), [expanded AI-memory example](compact-tools-review-2026-11-02/story-memory-full.jpg) and [review record](compact-tools-review-2026-11-02/ocr-story-review.json). These are spatial/interaction wireframes, not the native implementation. Their example context fields are deliberately read-only and example action buttons explain the intended flow without calling providers or modifying project data. Empty/busy/failure states, actual image location, native focus, persistence, Undo, provider behavior and performance still require the implementation/acceptance work above.
