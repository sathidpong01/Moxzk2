# Desktop UI audit and implementation plan — 28 October 2026

Status: implemented in source. See [results and acceptance limits](../research/DESKTOP_UI_RESULTS_2026-10-28.md). The audit and proposal below record the approved direction.

## Outcome

Make Moxzk a coherent Windows desktop editing tool: readable controls, a large usable page canvas, discoverable commands, compact forms and predictable dialogs. Keep the existing Python/PySide application, processing behavior, seven settings categories, project format and owner data.

Address shared typography and control geometry together with layout. Increasing the font alone would make existing toolbar and tab overflow worse. Cover all active UI families in one coordinated change, delivered in independently checkable units.

## Evidence and boundaries

- Owner screenshots demonstrate Settings proportions and the custom unsaved dialog in the installed desktop environment.
- Source inspected: shared theme/QSS, startup, main window/frame/navigation/title bar, workspace builder, page delegate, all settings families, all five right-panel families, clean preview, export, font mapping, correction dialog, color picker, message helpers and batch-report presentation.
- Reproducible current-state render script: [render_ui.py](ui-audit-2026-10-28/render_ui.py). It uses temporary preferences, mocks keyring reads and model refresh, and uses synthetic image content. No generation requests or owner project writes are needed. The final run replaces preliminary renders and uses empty synthetic recent-project data.
- [Render manifest](ui-audit-2026-10-28/renders/manifest.json): 20 captures, covering Home, five workspace tabs, a smaller requested window, seven settings categories, five dialogs and a light-theme workspace. The script explicitly loads Windows fonts for the offscreen backend and applies the application theme.
- In this offscreen configuration, requesting a 1440-pixel-wide main window resulted in 1572 pixels; requesting 1100×720 resulted in 1572×720. This is a reproducible layout constraint, not evidence of a universal Windows minimum or measured rendering performance. Inspect layout minimum-size contributions in implementation.
- Offscreen images do not verify native window borders, snap, monitor scaling, screen sampling or emoji/system-font fallback. Missing glyphs or absent native borders in these renders are not automatically product defects. Thai and mixed-script acceptance still requires native checks.
- Some plain containers in the offscreen settings/font dialogs keep the backend's light palette under dark QSS, unlike the owner's dark Windows screenshots. Treat this as palette/inheritance coverage to investigate, not proof of the same appearance on the owner's machine. Final themes should explicitly handle their container backgrounds and selection colors consistently across supported environments.

## Shared causes

1. `app/ui/dayu_widgets/theme.py:263` sets body text to **9 pt**, secondary text to **7 pt**, H2 to **19 pt**. `resources/static/main.qss:3` applies the base globally. The issue is the relationship among these sizes and their different roles, not an assumption that all 9-point Windows text is invalid.
2. Startup and title-bar code have local pixel font sizes, while common QSS uses points. Other widgets use QFont overrides and fixed geometry. Font and spacing changes therefore do not propagate uniformly.
3. `app/ui/main_window/builders/workspace.py` places stage buttons, model selection, configuration, mode, region option and batch actions in one horizontal layout. Five right-panel tabs also compete for narrow space.
4. The theme styles both stock Qt and Dayu widgets. Nested cards, background layers, local styles and custom dialog shells amplify the visual differences among screens.
5. Some long-form areas use large fixed heights, while small numeric inputs use fixed widths. Settings' current-page sizing and scrolling must be reconciled with larger fonts, rather than patched with more fixed heights.

## Coverage and intended changes

| UI family / source | Evidence | Intended treatment |
| --- | --- | --- |
| Shared controls — `theme.py`, `resources/static/main.qss`, Dayu controls actually used | Source + themed renders | Common typography, spacing, focus, enabled/disabled/checked states and content-based minimum sizes. Fix shared selectors before local exceptions. |
| Startup — `startup_home.py`, `splash_screen.py` | Home render; splash source | Compact New/Open command area and readable recent-project rows; consistent labels/icons and path/date hierarchy. Keep recent/pinned/search and drag/drop. Verify splash progress and high-DPI pixmaps, without redesigning the splash unnecessarily. |
| Main frame — `window.py`, `frame.py`, `title_bar.py`, `builders/nav.py` | Source + main render | Retain integrated project/Auto-Save/Undo controls. Normalize spacing, focus and icon treatment. Verify Windows move/resize/snap/maximize and project-details popup. |
| Main command bar — `builders/workspace.py` | Render + source + width constraint | Separate global translation/batch commands from current-page/manual-stage commands; remove one-row minimum-width pressure. |
| Page list — `list_view.py`, `list_view_image_loader.py` | Source + synthetic row render | Readable selected/hover/loading states, consistent thumbnail/name/index spacing, predictable scrolling and page-reorder feedback. Test long names and many pages. |
| Canvas and empty state — `canvas/image_viewer.py`, drawing/interaction modules | Source + synthetic page | Preserve page pixels, zoom/pan, masks, handles and cursor behavior; improve surrounding chrome/status only. Keep page overlays legible independently of application typography. |
| Tools panel — `builders/workspace.py`, `tools.py` | Render + source | Group source/translation editing, typography, box tools and brush tools. Align fields, reduce excessive card nesting, fit numeric values/units and separate destructive controls. |
| Text layers — `text_layers_panel.py` | Render + source | Use shared readable row typography, stable selection and clear page/object grouping. Preserve drag ordering within a page. |
| Search/replace — `search_replace_panel.py` | Render + source | Compact labelled form and visible option states. Keep results readable, highlighted matches, scope/field selection and replacement feedback. |
| OCR review — `ocr_review_panel.py` | Render + source | Group Read/Check actions, suggestion comparison and Accept/Translate actions. Distinguish pending/failed/partial/accepted status with text as well as color; preserve marker identities and review safeguards. |
| Story context — `translation_context_panel.py` | Render + source | Give rules, glossary and notes usable editor heights; group memory actions and secondary operations. Keep the single set of project editors and all existing project semantics. |
| Settings — all seven active destinations in `app/ui/settings/` | Seven renders + owner screenshots | Consistent forms and section spacing, readable labels, content-sized buttons, aligned numeric controls. Keep service/key/model together and per-field key visibility. Fix every category, including shortcuts and About. |
| Settings shell — `settings_dialog.py` | Render + owner screenshot | Use a regular resizable QDialog frame and a modest page heading; remove duplicate oversized custom header/shadow/scrim presentation where unnecessary. Preserve close-to-save behavior. |
| Unsaved confirmation — `unsaved_changes_dialog.py` | Render + owner screenshot | Standard message dialog/buttons with readable project-specific question; preserve save/discard/cancel and discard-only results, cancellation and save-failure behavior. |
| Font mapping — `emotion_font_dialog.py` | Render + source | Aligned four-style font form, ordinary Save/Cancel footer, adequate preview/readability; retain rendering/font configuration behavior. |
| Correction review — `translation_rule_dialog.py` | Render + source | Clear example/draft/destination grouping and standard Save/Cancel; retain validation and explicit user review before recording a rule. |
| Partition export — `export_chapters_dialog.py` | Render + source | Consistent output form, resizable table with clear headers/selection, explicit Export action and standard Cancel; preserve grouping, ZIP paths, overwrite checks and summary. |
| Clean preview — `clean_preview.py` | Render + source | Canvas-dominant layout, compact labelled mask toolbar, sensible region sidebar width and standard action footer; preserve Generate/Preview/Apply states and stale-result checks. |
| Color picker — `color_picker.py` | Source | Keep the custom image sampler and color plane because they serve a real workflow. Normalize typography, color inputs and action sizes; verify sampling cancellation and preview rollback. |
| Project details/recent popups — `title_bar.py`, `startup_home.py` | Source | Shared popup spacing and readable paths, clear rename/move/open-folder/pin actions; constrain popup to available screen and preserve focus return. |
| Batch report — `controllers/batch_report.py` | Source | Retain the existing report drawer initially; normalize table/text/actions and keyboard dismissal. Preserve retry identities and completed/failed/skipped information. |
| Errors/recovery/install/download/export progress — `messages.py`, `controllers/projects.py`, settings workers and existing Qt dialogs | Source | Consistent QMessageBox/QProgressDialog roles, readable main message/details, clear cancellation and long-path handling. No toasts for decisions that block progress. |
| Menus, file dialogs, context menus and tooltips | Call-site/source inventory | Keep platform file dialogs, standard shortcut display, screen-bounded menus and clear labels for icon-only commands. Verify page/layer/text context menus. |

## Desktop UI rules for this change

- Start typography comparison at **10 pt body, 9 pt secondary and 13–14 pt section headings**, with Windows-compatible English/Thai fallback. Treat these as initial design values; choose final sizes using actual glyph metrics at normal Windows scaling. No new user font-size setting is required.
- Keep UI font sizing separate from comic text rendering and exported text sizes. A theme change must not change saved font geometry, masks, line layout, project content or dirty state.
- Use shared logical spacing (roughly 4/8/12/16) and ordinary controls around 28–32 logical pixels where text metrics allow. Let font metrics and size hints enlarge controls; don't impose a height that clips Thai marks.
- Numeric fields must show their maximum value, units and step controls. Compute practical minimum width from font metrics; don't widen every field across the whole page.
- Use QFormLayout for settings and related forms, QDialogButtonBox for standard dialog actions, and existing Qt toolbars/actions/menus where suitable. Reuse the existing Dayu theme; do not replace the widget library or introduce a new UI framework.
- Buttons use their text/content width. Forms and text editors may stretch. Only the principal action has strong accent; checked tool, keyboard focus, hover and disabled are visibly distinct.
- Reduce unnecessary outlines/cards/shadows, keeping visible separators for actual groups. Preserve both existing dark and light themes.
- Keep destructive actions distinct, with existing confirmations. Do not add a global reset, move data or change credential storage as part of visual work.
- Work within Qt's DPI model. Audit `get_scale_factor()` and fixed logical-pixel sizes before adding any scaling multiplier; double scaling and primary-monitor assumptions are investigation targets, not already proven bugs.

## Layout decisions

**Main workspace:** keep left page list, center canvas and right inspector with resizable splitters. Keep the main integrated title bar for this pass because it owns real project/Auto-Save commands and Windows behavior. Replacing that frame wholesale is higher risk than making ordinary child dialogs standard.

**Command bar:** use two compact functional rows when needed. The first contains model/configuration and the primary translation/batch action. The second contains manual stage/current-page tools for the active mode. Put Report and Retry with batch result status, and show/enable Cancel only in the appropriate running state. Reuse the same QAction/signal targets; preserve all commands and shortcuts. Avoid solving overflow by shrinking text.

**Right inspector:** replace the five space-constrained tab labels with one labelled standard panel selector (Tools / Text layers / Search / OCR review / Story context) above the existing stacked content. This is a small use of QComboBox/QStackedWidget, not a custom docking system. Ctrl+F, the story shortcut and controller-driven selection must open the corresponding panel. Test discoverability and focus return; do not leave callers using numeric tab indices after migration.

**Settings:** retain the seven navigation categories and provider consolidation already implemented. Open the current category when returning and Translation from its direct shortcut. Align labels/fields consistently and use a readable content column. Remove custom dialog chrome without introducing Apply/Cancel semantics that the current immediate changes cannot honor.

**Standard confirmations:** use QMessageBox with explicit buttons/roles. Closing or Escape must mean Cancel, never Discard; preserve safe defaults in discard-only prompts. Include the relevant project/file name where available, with long-path details separate from the question.

## Delivery order

1. **Record baseline and shared foundations.** Retain these renders. Audit computed fonts, QSS precedence, Dayu size properties, DPI and fixed geometry. Establish one typography/spacing/control-state system. Build representative settings/form and toolbar comparisons before applying globally. Fix common combo/spin-box arrow and text geometry together.
2. **Workspace density and navigation.** Reorganize command rows, inspector selector, page list and tool groups. Migrate every right-tabs caller in UI/controllers/tests to named panel selection in the same unit. Verify canvas area, keyboard navigation, selected tools and batch states at the target window sizes.
3. **Settings and editing panels.** Finish all seven settings layouts, then source/translation, search, layers, OCR and story editors. Preserve shared project controls, provider selections, credentials and focus/commit behavior. Changing UI typography must not resize document text.
4. **Dialogs, popups and feedback.** Standardize Settings and unsaved shells, then font mapping, correction, export, clean preview, errors/recovery and progress. Normalize remaining purpose-built popups without removing their real functionality. Preserve Windows-native file dialogs.
5. **Startup, theme sweep and acceptance.** Align startup/recent/pinned/splash with the same standards. Sweep local style overrides, icons, empty states and dark/light states; update English/Thai labels and README where navigation changes. Record final before/after renders, native acceptance and any measured performance change.

These are verification units in one coherent UI effort. Do not ship a larger font against the old constrained toolbar and stop there. Keep the scope focused on this visual/interaction cleanup, with no unrelated translation-provider, pipeline or project-format refactor.

## Verification and completion criteria

- Source inventory includes every active family above, and final results mark each as changed, already conforming, or explicitly unresolved with evidence.
- At native Windows scaling 100%, 125%, 150% and 200%, test both languages and themes. Include a 1366×768 desktop work area and a larger display, maximize/restore and movement between differently scaled monitors. Record logical viewport sizes; do not assume offscreen pixels simulate native DPI.
- The main window fits the available work area, controls remain reachable and the right-panel choice is discoverable. Large images and long chapter/page names don't force excessive window width. No clipped Thai marks, numeric values, labels or dialog buttons.
- Test empty/loading/disabled/running/success/partial/error states, long messages/paths, unavailable model and canceled downloads. Mock failures and responses rather than spending provider quota for styling checks.
- Keyboard walkthrough: Tab order, Alt mnemonics where provided, Enter/default and Escape, Ctrl+F, menu shortcuts, popup dismissal, restoration of focus to text/canvas. Avoid changing focus policies blindly because canvas shortcuts and editing depend on them.
- Actual editing flow: import synthetic pages -> detect/OCR fixtures -> edit source/translation -> change text style -> preview/clean fixture -> undo/redo -> find/replace -> inspect layers/OCR/story -> save/reopen -> export -> cancel/close unsaved prompt. Existing project data and undo identities must survive.
- Run relevant existing suites: `test_dayu_theme_rendering`, `test_unsaved_changes_dialog`, `test_settings_reorganization`, `test_font_settings_integration`, `test_thai_qt_translation`, search navigation/highlights/sync, clean-preview/controller, page/export/progress, startup dirty, project context/reopen/text-save and Qt callback lifetimes. Add behavior/geometry checks for changed interfaces; avoid pixel snapshots that merely freeze a theme.
- Measure any suspected slowdown with the same synthetic project before/after: construction, opening Settings, switching panels, resize and scrolling with a larger page list. Save conditions and samples before claiming a speedup or regression. This audit contains no timing benchmark.

## Current acceptance limits

This is source and offscreen-render planning, not a native usability sign-off. Batch-report populated states, popup sampling, actual Windows frame/snap and multiple physical DPI settings have not been exercised. The synthetic canvas has no real OCR/translated text objects, so selection-handle and Thai document-text behavior require the implementation acceptance pass. Existing user/graph/image changes were not reverted. No application implementation changes are included in this planning turn.
