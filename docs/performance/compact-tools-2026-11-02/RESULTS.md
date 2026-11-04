# Compact native editor verification — 2 November 2026

The approved layout is implemented in the Python/PySide working tree. Source version is **2.5.0**; `tools.check_version` reports `2.5.0+build.0049` against the existing Git HEAD. No commit, installer build or publication was performed. `.mxpr` remains v2.

## Delivered behavior

- Six editor tools remain in the right dock across all five inspector panels. Painting shows retouch properties; ordinary text editing shows typography and source/translation. Page-wide region actions use a scoped menu.
- Only the open panel has a vertical name. All tabs retain their full accessible names and tooltips. Default dock width is 360 logical pixels, with content-based minimum sizing.
- The floating bar is a viewport child. It shares TextController commands and the active page Undo stack with the inspector. It preserves highlighted characters, handles multiple selections and mixed values, follows zoom/scroll, clamps to viewport edges and hides while dragging or panning. Secondary operations remain reachable through its menu at narrow widths.
- Outline and spacing/rotation popovers use drafts and Apply/Cancel. Untouched mixed fields remain unchanged, editing outline width preserves each object's color, and Apply groups the changes into one Undo operation. A nested color picker does not close the outline popover prematurely.
- Typography keeps direct font/size/color/B/I/U/alignment, a visible Auto/Manual/Mixed indicator, preset selector, fit/expand commands and an application-wide font-role settings shortcut.
- OCR uses compact two-line result previews, selected full current/candidate text and a read-only expansion dialog. Acceptance stays separate from viewing; bulk acceptance and pending translation explicitly refer to the current page. Missing/restore actions are contextual.
- Manual story context and AI memory collapse independently. Expanded manual editors retain drafts on conflict and validate glossary content. AI memory remains read-only; clearing requires confirmation and preserves manual context and translations. Existing busy guards also control the menu action.
- Shared help covers application surfaces, keyboard focus, disabled controls and customized shortcut bindings. New UI strings have Thai translations. Toolbar overflow retains readable action labels and help.

## Native geometry

Method: [capture.py](capture.py) creates the same synthetic text fixture with isolated settings/credentials, registers the installed Windows Tahoma font, requests a 1366×768 logical window, selects one text object and captures native Qt widgets. Baseline Python/QSS is loaded directly from pinned Git commit `3649c5b3bb243c8b1cee140a45015809a0c2bf08`; owner files are not replaced. Both captures use Qt 6.11.2, `QT_QPA_PLATFORM=offscreen`, DPR 1.0 and the same expanded property sections.

| English/dark, logical pixels | Baseline | Implemented |
| --- | ---: | ---: |
| Actual window | 1366×768 | 1366×768 |
| Default dock width | 440 | 360 |
| Dock minimum | 420 | 340 |
| Canvas viewport | 575×590 | 655×590 |
| Property-panel scroll range | 398 | 27 |
| Visible vertical tab names | 5 | 1 |

Thai/dark minimum dock width is 357 pixels, accommodated by the 360-pixel default. Thai light and dark captures and a DPR 1.5 capture were also inspected. These are layout measurements, not latency benchmarks or evidence of faster model inference. The short remaining scroll range includes the bottom translation field. Long story content can still require vertical scrolling; fields have expansion dialogs and sections can collapse.

Raw records: [baseline](baseline-en-dark-1.json), [English/dark](native-en-dark-1.json), [Thai/dark](native-th-dark-1.json), [Thai/light](native-th-light-1.json), [Thai/DPR 1.5](native-th-dark-1.5.json).

Screenshots: [properties and floating bar](native-th-dark-1-tools.png), [OCR](native-th-dark-1-ocr.png), [manual context](native-th-dark-1-story.png), [AI memory](native-th-dark-1-memory.png), [outline popover](native-th-dark-1-outline.png), [light theme](native-th-light-1-tools.png), [DPR 1.5](native-th-dark-1.5-tools.png).

The automated help inventory opens every inspector panel and all settings pages. No visible icon button was missing both meaningful hover help and an accessible name in the four captured variants. This checks presence, not screen-reader pronunciation or usability. Raw inventories: [English](native-en-dark-1-help.json), [Thai dark](native-th-dark-1-help.json), [Thai light](native-th-light-1-help.json), [DPR 1.5](native-th-dark-1.5-help.json). Existing color-picker and preview tests exercise separate dialog controls.

## Regression checks

Final focused runs cover actual widget input, not just controller calls: partial-range bold followed by typing, font-popup selection, color-picker selection, nested outline color picking, grouped Undo, mixed default preservation, stale page rejection, viewport zoom/pan/drag geometry, context draft conflicts/cancellation, independent collapse, busy-action mirroring and disabled/custom-shortcut help. Existing tests cover accepted/missing OCR, translation rules, source preservation, layout fitting, rendering, project page replacement/reordering and Save/reopen.

```powershell
.venv/Scripts/python.exe -m pytest tests/test_text_fit.py tests/test_compact_workspace.py tests/test_text_group_tools.py tests/test_page_list_diagnose.py tests/test_settings_reorganization.py tests/test_ollama_ocr_review.py tests/test_translation_context_panel.py tests/test_thai_qt_translation.py -q --junitxml=build/compact-tools-final-tests.xml

.venv/Scripts/python.exe -m pytest tests/test_color_picker.py tests/test_project_reopen_edits.py tests/test_text_save_page_flow.py tests/test_live_font_size.py tests/test_text_rotation_control.py tests/test_outline_width_control.py tests/test_translation_rules.py tests/test_story_memory_rebuild.py -q --junitxml=build/compact-tools-persistence-tests.xml

.venv/Scripts/python.exe -m tools.check_version
```

Final results are saved in [test-results.json](test-results.json): 80 main UI/flow cases passed; 30 persistence/color/rules cases plus eight subtests passed. A final 17-case compact-controls/outline run also passed after adding the outline-off/defaults regression; it overlaps the main run. Editing outline defaults while all outlines are off creates no empty Undo entry.

The first integration run of the full suite completed with 704 passing and five failures. Those failures were the toolbar-free shortcut host, the old tab-top layout assertion and three fit fixtures missing page/Undo ownership. They were corrected and are included in the final focused runs; the full 14-minute suite was not repeated afterwards. The separate Thai-first/settings-second run also passes after translator teardown was isolated between tests. Existing QFontDatabase constructor deprecation warnings remain.

A repeatable native create/destroy failure was isolated by disabling the floating toolbar event filter, then fixed by detaching it and stopping refreshes when its owner is destroyed. The previously failing fit→window lifecycle sequence is included at the start of the final focused run. Popup refresh also preserves an open owned popup instead of resizing its controls underneath it.

## Reproduce screenshots

```powershell
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --baseline
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language en
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th --theme light
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th --scale 1.5
```

## Remaining limits

Physical mixed-DPI monitor transitions, Windows Narrator and extended manual use with the owner's real chapter have not been checked. Captures use a synthetic project and a controlled font; actual installed fonts and Windows text scaling can differ. No live OCR/translation provider request, installer build or installed-app test was performed. Existing provider, processing and save-format behavior was retained.
