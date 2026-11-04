# Floating canvas zoom — 3 November 2026

Added a themed overlay on the image view at the bottom center of its viewport: minus, centered percentage, plus. The readout derives from the actual view transform, not a separate step counter. A unit transform displays 100%; fit-to-view may display a different percentage. It follows scale/reset/transform changes, Ctrl+wheel, page restoration and viewport resizing. Clearing the canvas hides it. It is outside the graphics scene and exported text/image content.

Buttons zoom by the existing mouse-wheel factor (×1.25 / ÷1.25), anchored at the viewport center. Existing Ctrl+wheel retains its pointer anchoring. Default shortcuts are Ctrl++ and Ctrl+−; Ctrl+= is also accepted for the default zoom-in binding. Both actions appear in Keyboard Shortcuts settings, and tooltips follow customized bindings. Text-input focus guards remain in effect. Zoom does not add an editing Undo command or mark the project dirty.

Native checks: canvas zoom, image navigation and Space-pan regressions **11 passed**; settings/page-list regressions **13 passed**; Thai translation checks **9 passed**. The zoom tests click both buttons, exercise both plus-key forms and minus, customize a shortcut, send Ctrl+wheel, verify 100/125/50/62.5% synchronization, fit-to-view, bottom-center positioning after scrollbar/layout settling, empty-canvas hiding and scene exclusion. Focused zoom tests were repeated after adding wheel/plus-key coverage and passed (2 cases, overlapping the 11 above).

Screenshots: [dark](native-th-dark-1-tools.png), [light](native-th-light-1-tools.png), [DPR 1.5](native-th-dark-1.5-tools.png). Offscreen captures use synthetic image data. Percentage is the Qt logical view scale; physical mixed-monitor DPI calibration has not been tested. Scoped diff/version checks pass. No installer build, full-suite rerun or live provider requests were performed; the earlier repeated-window native Qt crash is not claimed resolved.

## Pan anchoring correction

Reproduced HUD drift during middle-button, Space+left-button and pan-tool dragging. Qt scrolls child widgets of the graphics viewport along with its contents: a 70 × 40 drag moved the HUD by the same amount. Space release refreshed its position, explaining the delayed correction. All three regression cases failed before the fix, while the drag was still held.

Parented the HUD to the image view instead and positioned it relative to the viewport geometry. This keeps it above the scrolling viewport without changing pan behavior or adding per-drag refreshes. The regression checks three successive movements before releasing the mouse or Space key, verifying that scrolling occurs while HUD geometry, percentage, visibility and button hit target remain correct.

Validation: `.venv/Scripts/python.exe -m pytest tests/test_canvas_zoom.py tests/test_hold_space_pan.py tests/test_image_navigation_cache.py -q` — **14 passed**. These are native Qt offscreen checks; physical mouse/keyboard interaction in the running Windows app and an installer rebuild were not performed.
