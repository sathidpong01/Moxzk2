# Native layout parity with the original Moxzk

Latest 17 October 5-tab restoration checkpoint restores all 5 right tabs in the original
exact order inside `QTabWidget`: Tools, Text layers, Search, OCR review, Story context.
Tools tab hosts a dedicated `QScrollArea` with all 4 original cards in order: Text & Translation,
Typography, Box Drawing, and Inpainting (brush, eraser, repair, brush size slider + badge,
clean mask, and clear strokes). Text layers tab hosts the native `objects` list with
`InternalMove` drag-drop and rowsMoved Z-order callback. Search tab hosts full search & replace
controls with regex/case/word toggles, scope/field selectors, and results tree navigation.
OCR review tab hosts Ollama read page/selected, legend, status, results tree, and accept buttons.
Story context tab hosts story rules, glossary with live count, story notes, and story memory
(remember correction and rebuild memory). On the left navigation rail, an HLine divider and
Search rail button (switching to Search tab index 2) are placed before Settings. An indeterminate
`QProgressBar` is added below the workspace header, bound to processing busy state.
Layout self-test confirms 5 tabs in exact order, objects in Text layers, and 4 cards in Tools.
Typography and model-controls owner88 regressions pass with byte-identical saved copy SHA256
`1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb`.

Latest model-controls checkpoint restores the AI Model selector at the right of
the original workspace processing header. It synchronizes with Settings across
providers and preserves the source NoFocus behavior. LLMs now contains real
refresh/pull/cancel controls; Models02 checks Settings scroll accessibility and
both header/Settings screenshots were inspected. Source data/export, Settings,
two-page languages and owner88 regressions pass. See OLLAMA_MODELS; other retained
panels/tools and full physical-layout acceptance remain open.

Latest persistent translation settings checkpoint adds Tools translator selection
and the original LLMs/Credentials categories inside the Settings modal. The
workspace language card stays in place. Settings02 verifies category navigation,
Save/reopen and screenshots; translation/language/owner88-page source/export
checks pass after integration. Model discovery/toolbar, image/story controls and
the other retained categories/panels are still gaps; full layout acceptance stays
open. See SETTINGS_CONTRACT and PROGRESS for the current evidence and scope.

Latest16 October checkpoint restores the source→target language row and Set for
all in the Text & Translation card heading, above the paired105px editors.
Bindings follow original `TextController.save_src_trg`/`set_src_trg_all`: page
defaults only, no block/lettering rewrite or new text undo command. Pending edits,
RTL/LTR input defaults, unknown saved labels and stale worker suppression pass
the two-page native/source proof `native-editor-languages-05`. The source places
these controls in Tools, not the workspace header; earlier references to pending
"header language controls" were imprecise. Remaining workspace header/model/
progress/batch controls and retained panels/tools/settings remain open.

Source inspection: 15 October 2026; first verified relocation checkpoint:16 October. The latest owner direction in `USAGE_SCOPE.md:19` and `PLAN.md:7` requires the original Python Moxzk layout; Photocraft may guide implementation and appearance. Webtoon, PDF, PSD and the other excluded formats remain excluded. This remains a partial restoration, not full layout acceptance.

The next16 October checkpoint restores the working source/translation pair:
source left, translation right,105px height, canonical binding for rendered and
unrendered regions, one Apply/undo transaction and protected source composition.
`native-editor-paired-content-03` passes independent data/style/source/export
checks, and the final screenshot is inspected. Language controls and the other
retained panels/tools remain gaps; the missing-pair list in the earlier relocation
section below is now superseded. See P2_NATIVE_EDITOR for exact regression paths.

## 16 October relocation checkpoint

The native editor now puts title/Undo/Redo above the left navigation rail and
workspace. Existing file/export actions occupy the rail; Detect, Recognize,
Translate, Clean and Cancel share one workspace header above page list/canvas/right tabs.
Tools is the default real tab; Add text stays above its vertical scroll area.
Text, typography (including rotation) and box placement use ordinary Qt groups;
the actual objects list is Text layers. Settings launches a persistent modal
dialog with Tools navigation at left and scrolling controls at right. The same
OCR/cleaner combos live there, preserving selected engines and busy state.

Every hidden scenario checks actual widget hierarchy/order and opens/closes the
Settings action via a timer, asserting document/state/engine availability remain
exact. Settings grabs are rendered with DontShowOnScreen during this hidden
test, avoiding visible popup windows. The final1280×850 editor screenshot and
720×480 Settings screenshot were inspected; Typography wraps long rows to keep
its fields inside the narrow panel.

Warnings-as-errors bridge build, nine app tests and strict release Clippy pass.
Final runtime evidence under ignored build:

- `native-editor-clean-layout-lama-02`, `native-editor-clean-layout-aot-01`:
  complete actual cancel/stale/apply/undo/redo and independent source underlay,
  patch pixels/bounds/hash integrity, data/save/reopen/compositor/ZIP proofs.
- `native-editor-layout-ocr-01`, `native-editor-layout-detect-01`: ten/nine
  independent source/data/export checks after their actual UI sequences.
- `native-editor-layout-manual-01`: empty startup, manual add/edit/IME/delete,
  undo/redo/save/export and nine source/default/codec/preservation checks.
- `native-editor-layout-owner-01`:88-page owner project edit/save copy bytes
  exactly match its previous checkpoint; original project/sample hashes remain.

Missing original UI remains explicit: paired canonical source/translation and
Search/OCR review/Story context, manual drawing/inpainting,
remaining processing actions/rail functions/settings categories. There are no
empty stand-in tabs. Physical IME/pointer/DPI and full owner acceptance remain.
The source-reference tables below describe differences at the initial15 October
prototype; the relocated items above supersede those historical differences.

References below are repository-relative `file:line` references to the inspected source. The existing graphify query found the main-window/builders/settings modules but truncated its traversal; the actual source assignments and layout insertion order are the authority here. The initial source map opened no application/settings/credentials/models/builds; the16 October runtime tests are listed separately above and do not migrate legacy settings or credentials.

## Original shell and placement

```text
Title bar, including Undo / Redo
Left navigation rail | Workspace header: processing and translation actions
                     | Progress bar, when active
                     | Page list | Canvas | Right tabs
                     |                    | Tools / Text layers / Search /
                     |                    | OCR review / Story context
```

The rail is outside the workspace splitter. The header and progress bar span the workspace to the right of that rail. Settings is a dialog launched from the rail, not another inspector tab or a permanent fourth pane.

| Area | Original placement and authoritative source | Current native difference |
|---|---|---|
| Outer shell | Custom title bar above horizontal rail + central stack: `app/ui/main_window/window.py:148`; rail inserted before divider at `window.py:176`; startup/workspace stack at `window.py:181`. | `rust/spikes/qt-text/native/editor.cpp:248` uses global Project toolbar; `editor.cpp:383` installs the splitter directly as the central widget. No rail/startup stack. |
| Undo/redo | Group created at `app/ui/main_window/builders/workspace.py:70`, attached to title bar at `app/ui/main_window/window.py:180`. | Native Project toolbar actions at `editor.cpp:279` and `editor.cpp:280`. |
| Workspace header | Detect, Recognize, Translate, Segment, Clean, Render group at `workspace.py:77`; insertion order at `workspace.py:158`: group, loading, stretch, AI model, connection indicator, Manual/Automatic, existing-regions choice, Translate All, Retranslate, Cancel, Retry Failed, Report. Webtoon at `workspace.py:164` is excluded from native scope. | Native Detect/OCR/Cancel occupy Processing toolbar (`editor.cpp:282`); Clean occupies another toolbar (`editor.cpp:316`). No original workspace header container. |
| Page list | Left splitter pane, `workspace.py:183` and `workspace.py:633`. | Correct broad position: native `pages` at `editor.cpp:348`; currently a plain numbered/checkable list, capped at 220 pixels. |
| Canvas | Middle splitter pane, `workspace.py:219` and `workspace.py:634`; empty/import state and viewer share a central stack. | Correct broad position: native scene/view at `editor.cpp:349`; empty instructions are drawn into its scene. |
| Right tools | Right splitter pane contains tabs in exact order Tools, Text layers, Search, OCR review, Story context, `workspace.py:620`; minimum tab area width 320 at `workspace.py:628`. | Native flat form at `editor.cpp:350`, combining objects, geometry, rendered text and typography, without tabs or scrolling. |
| Pane sizing | Splitter order is explicit at `workspace.py:632`; stretch factors 40/80/10 at `workspace.py:639`, with minimum right widths at `workspace.py:628` and `workspace.py:637`. | Native only gives canvas a stretch factor (`editor.cpp:383`). These factors are resize weights, not proof of fixed screen proportions. |

## Right-side Tools content

Tools has a fixed Add text header (`app/ui/main_window/builders/workspace.py:600`) above a vertically scrollable body (`workspace.py:585`). Cards occur in this order at `workspace.py:579`: Text & Translation, Typography, Box Drawing, Inpainting. Horizontal scrolling is disabled at `workspace.py:591`.

| Original location | Contents and evidence | Minimum native relocation / remaining gap |
|---|---|---|
| First card: Text & Translation | Set for all in card heading at `workspace.py:229`; source-language → target-language row at `workspace.py:241`; **source and translation editors side by side**, source left, translation right, at `workspace.py:261`–`workspace.py:278` (both fixed height 105). | Native `ComposingTextEdit` at `editor.cpp:357` edits rendered rich text. Place it with clearly identified rendered/translated text ownership in this first card; it cannot stand in for both original source and translation fields. Source/translation and language controls require actual binding to canonical region data before claiming parity. Do not add inert duplicate editors. |
| Second card: Typography | Font + size row `workspace.py:286`; color, alignment, bold/italic/underline `workspace.py:310`; outline + line spacing `workspace.py:344`; rotation `workspace.py:387`; emotion font state and automatic-font action `workspace.py:402`; row insertion order `workspace.py:416`. | Move existing native family/size (`editor.cpp:358`), alignment/direction (`editor.cpp:361`), spacing and B/I/U/color (`editor.cpp:368`) into this card. Move existing rotation from the current leading geometry rows into Typography. Preserve actual format signals and selection/IME handling. Native outline/emotion/automatic-font controls remain functional gaps. |
| Third card: Box Drawing | Box/select, pan, redraw existing blocks, clear boxes, delete selected at `workspace.py:430`–`workspace.py:459`; all-box size adjustment row at `workspace.py:461`–`workspace.py:493`. | Move existing Delete text action here. Keep native X/Y/Width as additional placement controls within this area, below the original box-tool location; there are **no original X/Y/Width spinboxes in this builder**. Their current position before text should not be copied as original layout. Box/pan/redraw/clear/resize controls need real behavior before insertion. |
| Fourth card: Inpainting | Brush, eraser, repair at `workspace.py:503`; brush size at `workspace.py:525`; Clean masked area and clear strokes at `workspace.py:549`–`workspace.py:569`. | The existing native Clean translated action is page processing, so move it to the workspace header's Clean position. It is not a substitute for original masked-clean/manual repair controls. Do not place inactive brush/repair placeholders in this card. |
| Text layers tab | Dedicated `TextLayersPanel` at `workspace.py:618`, second tab at `workspace.py:623`. | Move the existing native `objects` list (`editor.cpp:351`) to Text layers, preserving selection identity and callbacks. A list relocation establishes the tab location, not parity with all layer operations. |
| Search / OCR review / Story context | Actual panels are inserted at `workspace.py:624`–`workspace.py:626`; rail search switches the current right tab at `app/ui/main_window/builders/nav.py:208`. | These have no native counterparts in `editor.cpp`. Record them as remaining implementation work; empty labeled tabs would falsely imply completion. |

## Navigation rail and settings

Rail insertion order is authoritative at `app/ui/main_window/builders/nav.py:193`: New project, import/open menu, insert files, Save project, Save as, export current image, export all, divider, Search, then Start/Home/Settings. Start/Home/Settings order and callbacks are defined at `nav.py:134`; the rail ends with stretch at `nav.py:203` (these navigation buttons are not pinned to the bottom by this code).

Relocate existing native New from images/Open actions into the rail's project/import positions, Save copy into Save as, Export image into current-image export, and Export checked ZIP into the export menu. Keep truthful labels: native Save copy is not in-place Save, and checked-page ZIP is not automatically Export all. Original insert/in-place save/Start/Home/Search behavior needs implementation; do not wire a different operation under its label. Retain only supported image/project import and image/ZIP export entries; original excluded format menus at `nav.py:63`–`nav.py:78` and `nav.py:116`–`nav.py:132` are not restoration requirements.

Settings opens a centered modal dialog from the rail (`app/ui/main_window/window.py:261`), with a Settings heading and close button (`app/ui/settings/settings_dialog.py:39`). Inside, a scrollable category column is on the left, divider in the middle, independently scrollable content/title on the right (`app/ui/settings/settings_ui.py:288`–`settings_ui.py:336`). Categories in order are Personalization, Tools, LLMs, Text Rendering, Project, Export, Shortcuts, Advanced, About (`settings_ui.py:263`–`settings_ui.py:277`); they are not the workspace's right-side tabs.

The original OCR and inpainter selectors belong to **Settings → Tools**, not the header: `app/ui/settings/tools_page.py:32`, `tools_page.py:48`, and insertion order at `tools_page.py:121`–`tools_page.py:133`. Move existing native OCR engine and LaMa/AOT combos there when adding the real settings dialog. Reuse their existing values/connections rather than creating competing selector state. The original AI Model selector is an explicit header exception (`workspace.py:147`). Do not read legacy user settings or credentials merely to restore these widget placements.

## Smallest coherent restoration sequence

1. After the processing checkpoint, keep the current `Editor`, callback protocol, scene, worker lifecycle and selftest assertions. Change widget ownership/layout only: introduce the outer horizontal rail + workspace container, retain the existing page/canvas splitter positions, and move processing actions into one workspace header. Put Undo/Redo in the title/header area as the original title bar group; visual decoration may differ.
2. Replace the right flat form with a Tools page inside `QTabWidget`, using `QScrollArea` and ordinary Qt layouts/group boxes. Move Add text above the scroll area; order the existing text, typography and box-placement controls as mapped above. Move the objects list into a working Text layers tab. Reuse each existing widget/action and signal connection once.
3. Add the settings dialog and a working Tools category using the existing OCR/cleaner controls, then remove those selectors and the extra Cleaning toolbar from the global toolbar area. This does not complete the remaining settings categories. Preserve the currently selected engines and processing busy-state disabling when opening/closing settings.
4. Restore original source/translation pairing and missing retained panels/actions only with their actual data flow. Keep a documented gap list until completed; do not fill unimplemented tabs/cards with placeholders to satisfy a screenshot. Full layout acceptance requires the retained original panels and working controls, beyond the relocation checkpoint.

## Concrete layout acceptance checks

- At 1280×850, compare against the source structure: title/undo area above rail + workspace; rail outside the splitter; workspace processing header and progress above page list → canvas → right tabs. Canvas remains usable and no action or Thai/English label is clipped. Verify normal Windows display scaling as a separate manual check; no pixel-identical theme requirement.
- Header processing stages remain in original order. Available Detect/Recognize/Clean/Cancel controls use their existing actions and busy state. No separate permanent clean toolbar remains. Webtoon and excluded format entries remain absent.
- Rail file actions occur in original order and open the correct dialogs/operations; save-copy and checked ZIP semantics remain explicit. Keyboard shortcuts still invoke the same actions.
- Tools opens by default. Add text stays above its vertical scroll area; Text & Translation precedes Typography, then Box Drawing, then Inpainting once their real functionality is available. Source is left of translation, languages above; typography and rotation do not precede these editors. No horizontal scrolling is needed to reach controls.
- Text objects appear in Text layers, not above Tools. Selection from list/canvas still selects the same stable object; page switching commits pending edits or refuses the switch during uncommitted IME exactly as before.
- Full acceptance checks right tabs in original order: Tools, Text layers, Search, OCR review, Story context. Search rail action activates Search; changing tabs preserves the active project and pending-edit rules. Missing real panels remain an explicit failed gate rather than passing via empty tabs.
- Settings launches from the rail as a centered dialog, not a workspace tab. Category order and left-navigation/right-content split match source. OCR/inpainter appear under Tools, AI Model remains in the workspace header. Opening settings must not reset controls or load model/credential state as a side effect of layout construction.
- Rerun existing hidden detection/OCR/clean and text/IME action selftests after relocation, then inspect the visible layout. Hidden action tests prove behavior preservation; they do not prove pane visibility, readability, physical IME, or original-layout acceptance.

Unverified: visible sizing, native rendering at Windows scaling, keyboard/tab traversal and physical IME. This document changed no runtime code and is not evidence that layout parity has been achieved.
