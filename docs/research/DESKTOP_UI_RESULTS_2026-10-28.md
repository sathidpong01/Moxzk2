# Desktop UI results — 28 October 2026

Implemented the [desktop UI plan](../plans/DESKTOP_UI_PLAN_2026-10-28.md) in the Python application. Dark/light theme color definitions remain unchanged. No project-format, provider credential-policy or release-number change.

## Delivered behavior

- Shared body/secondary/heading sizes are now 10/9/14 pt (other heading levels 16/12/11), replacing the 9/7/19 proportions. Startup/title-bar typography uses compatible point sizes. Shared focus/default/disabled/button-box states use existing theme colors. Theme application now sets the matching Qt palette, so ordinary containers and native widgets do not depend on the OS's background palette.
- Workspace global commands and manual stages use separate compact rows. Numeric controls have room for multi-digit values, outline and line spacing occupy separate rows, and the model selector supports keyboard focus. Cancel starts disabled until the existing workflow enables it.
- The inspector now uses vertical tabs with icons along the right edge beside QStackedWidget (the initial dropdown was replaced following the owner's CorelDRAW reference). Search, layers, OCR and story shortcuts/controllers were migrated with their consumers. Selection synchronizes in both directions, and Ctrl+F still focuses Search. No legacy right-tabs adapter remains.
- Left page list, center canvas and right inspector retain resizable splitters. Page labels remain elided and horizontal page-list scrollbars are suppressed. The main integrated Windows title bar and its project/Auto-Save/Undo behavior remain.
- All seven settings destinations inherit common typography, aligned selector forms and wider numeric controls. Text/font settings use a form and a content-sized font preset button; the existing house file-picker push button provides a labelled font import action. Per-service key visibility and existing storage policy remain.
- Settings is a regular resizable QDialog with a Close footer; custom title/shadow/scrim were removed. Closing preserves its existing save behavior. Unsaved confirmation uses an ordinary dialog with QDialogButtonBox roles, the project/window name and preserved SAVE/DISCARD/cancel return values. Discard-only still defaults safely to Cancel.
- Story editors have minimum usable heights; secondary story/OCR actions use content width. Text layers inherit shared typography instead of a separate enlargement. Search, OCR, correction review and batch report retain their existing behavior and share the updated control styles.
- Startup New/Open cards are smaller, use standard file/folder icons, and respond to Enter/Space. Recent/pinned/search remain. Project popup typography is normalized. Color picker retains image sampling with a flexible minimum width. Splash is retained without an unnecessary redesign.
- Font-role dialog is wider, wraps long form labels and constrains font-combo size hints. Partition export explicitly labels its primary action Export. Clean preview keeps its image-dominant layout and uses a compact toolbar and Latin numeric brush-size input. Existing error/recovery/progress dialogs inherit the shared styles and palette.
- English/Thai resources and the compiled catalog include the inspector label and Export action. README describes the selector and desktop layout.

## Verification

- Main regression run: **174 passed, 5 subtests passed**, 131.12 seconds. Covers settings, theme rendering, unsaved defaults/keyboard return codes, Thai strings, color picker, outline controls, pending text save, project consistency/reopen, page list, text outlines/Unicode, search navigation/sync/highlights, clean-preview and controller, page/ZIP export/progress/formats, startup dirty state, Qt callback lifetimes, fonts, context and OCR review. Sixteen existing QFontDatabase deprecation warnings remain.
- Final compact-control/startup-keyboard checks: **20 passed**, 7.56 seconds. Final font-import widget change: **13 passed**, 2.69 seconds. These are overlapping focused reruns, not additional distinct coverage counts.
- The new keyboard test verifies Enter/Space activate a startup action. Inspector tests verify named-panel synchronization, the story shortcut, shared dirty tracking and 1100-pixel layout. Offscreen geometry tests explicitly load Windows fonts; without real font files the offscreen fallback produced misleading inflated size hints.
- `git diff --check` passed on changed application, resources, tests and README.
- Render evidence: [baseline](../plans/ui-audit-2026-10-28/renders/manifest.json), [Windows English](../plans/ui-audit-2026-10-28/renders-windows/manifest.json), [Windows Thai](../plans/ui-audit-2026-10-28/renders-windows-thai/manifest.json). Each contains 20 captures, including dark/light workspace, all settings categories and primary dialogs. Windows runs use the actual Windows Qt backend with WA_DontShowOnScreen, synthetic page content, temporary preferences and mocked provider refresh/keyring reads. They exercise Windows fonts/layout/painting, not physical window-management gestures. No inference or owner-project writes were required.

## Layout evidence and boundaries

In the same synthetic workload the old 1100×720 request expanded to **1572×720**. The new English and Thai Windows captures remain **1100×720**. This establishes removal of that reproduced width constraint; it does not establish a general minimum for every display scale or a speed improvement. UI typography remains separate from document text formatting; save/outline/Unicode regression tests passed.

Canvas overlays, undo identities, export validation, reviewed-correction rules, retry behavior, recovery prompts and color-sampling rollback were preserved. Source/automated coverage supports these; this pass does not claim full manual acceptance of every state.

Not verified: physical monitor moves at 100/125/150/200% scaling, Windows snap/resize gestures and assistive technology, populated long-chapter batch-report usability, hosted inference quality/cost, human evaluation of every dark/light state, or a rebuilt installer. No timing benchmark was run; test durations above are verification evidence only. Existing unrelated graph/fixture changes were left untouched.

Inspector follow-up: vertical East-side QTabBar keeps all five destinations visible with icons, labels and tooltips. Theme changes refresh icon colors. Real mouse-click tests cover each tab and reverse synchronization from programmatic panel selection; 43 relevant tests passed. Windows Thai dark/light renders at 1100×720 are in ../plans/ui-audit-2026-10-28/renders-side-tabs/.

## Full-size workspace correction

The owner reported that the top commands spread across a maximized window, the vertical tabs were centered vertically, the inspector lost its rounded frame and narrow inspector sizes clipped tool contents. These observations supersede acceptance based only on the earlier small-window captures.

- Added trailing stretch to the global command row so controls keep content-based widths and stay together at the left.
- Aligned the vertical tab bar to the top and restored the rounded inspector frame and tab ends using existing theme colors/radii.
- Stopped splitter children from collapsing, gave spare window width to the canvas and retained sensible initial page-list/inspector sizes.
- The tools scroll area's minimum width now follows the content's actual minimum hint plus scrollbar space. A LayoutRequest/FontChange/StyleChange observer updates that constraint after styling, rather than retaining a stale construction-time estimate. Dragging the splitter stops before tool contents are clipped.
- Regression checks now actually activate the workspace before measuring it, check content-sized commands at 1920×1080, top-aligned tabs, and an aggressively narrowed inspector. The smaller desktop check targets 1366×768; the owner's full-size editing workflow is the main acceptance target.

Verification: 50 relevant tests passed before the final dynamic-width refinement; the final settings/search/callback/theme subset passed 29 tests. The Windows Thai render harness also asserts that tools content fits its viewport and generated 20 captures at 1920×1080 and 1366×768 in [renders-fullscreen-fix](../plans/ui-audit-2026-10-28/renders-fullscreen-fix/manifest.json). This includes light-theme output. Color definitions remain unchanged. No owner project writes, provider inference or installer build; physical multi-monitor DPI interactions remain unverified.

## Single-row toolbar follow-up

The owner requested a compact single row again. The top controls now share one non-movable QToolBar, grouped with separators and content-based widths. It does not expand buttons to fill a maximized window. At smaller widths the extension menu exposes overflowed commands; a focused reproduction established that Qt's default-widget actions otherwise produce an empty overflow menu when the toolbar is embedded outside QMainWindow's toolbar area, so the menu is populated with actions that invoke the existing controls. Tests verify an overflowed button can actually be activated, not just that an extension icon appears.

The relevant settings/search/callback/theme suite passed 29 tests. Final Windows Thai dark/light captures are in [renders-single-toolbar](../plans/ui-audit-2026-10-28/renders-single-toolbar/manifest.json), including the primary 1920×1080 workspace and a 1366×768 check. This supersedes the original two-row toolbar proposal. Existing top-aligned side tabs, rounded inspector and minimum-width safeguards remain.

## Release layout — 2.2.0

The final owner-requested toolbar alignment keeps manual stages, model/configuration and mode options on the left. Only Translate All, Retranslate, Cancel, Retry Failed and Report are right-aligned, using an expanding spacer before that group. Regression assertions check the right edge and content-sized buttons at 1920 pixels. [Final layout captures](../plans/ui-audit-2026-10-28/renders-release-layout/manifest.json) use Windows Qt, Thai labels, and the existing theme colors. The compatible provider/settings capabilities and desktop controls are released as 2.2.0; the build counter is derived from the release commit.

Release gate: `.venv/Scripts/python.exe -m pytest tests -q` passed **621 tests and 81 subtests** in 388.24 seconds, with 25 existing QFontDatabase deprecation warnings. `tools.check_version --base origin/main` passed for release 2.2.0. The installer is built from the release commit using packaging/build.ps1 so its Git-derived build identity matches the committed application.

## Provider routing correction before publication

The owner reproduced Gemini settings with an Ollama toolbar/error. A regression test reproduced it: choosing the visible Gemini provider left `SettingsPage.get_tool_selection("translator")` equal to `Ollama`. MComboBox is editable internally even when its line edit is read-only; `setCurrentText` changed display text without changing the selected item/protocol ID. Translation correctly read that stale ID.

Provider and Gemini-model selection now resolve the catalog ID with `findData` and select the corresponding index. The regression covers the actual SettingsPage -> TranslationConfig -> GeminiTranslation -> mocked Google HTTP endpoint, model changes, switching back to Ollama and toolbar synchronization. The focused suite passed 48 tests and 23 subtests. No real credentials or hosted requests were used. The earlier build 0041 predates this fix and is superseded by the subsequent release commit/build; it was not pushed.

Final provider-fix release gate: the complete suite passed **622 tests and 81 subtests** in 393.64 seconds, with the same 25 QFontDatabase deprecation warnings. The subsequent build supersedes 0041.
