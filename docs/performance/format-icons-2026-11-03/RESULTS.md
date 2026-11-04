# Formatting control affordance — 3 November 2026

Owner correction: retain numeric input boundaries and make the outline/spacing launchers look like controls. Both launchers now occupy the alignment/B/I/U row, using a hollow outlined A and lines with a double-ended vertical arrow. They have visible button frames; current outline/spacing/rotation values remain in translated tooltips and accessible descriptions. The existing Apply/Cancel popovers and framed numeric editors remain in use.

The row fits the 360-pixel dock in Thai dark/light and DPR 1.5 captures. It removes the previous separate summary row. No provider, persistence, format or Undo semantics were changed. The two icons are local SVG resources recolored through the existing theme icon path.

Images: [dark](native-th-dark-1-tools.png), [light](native-th-light-1-tools.png), [DPR 1.5](native-th-dark-1.5-tools.png). Help inventories in this folder contain zero missing tooltip/name entries. Captures use the isolated synthetic project and offscreen Qt; previous captures remain intact.

Focused checks passed:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_compact_workspace.py::test_format_popups_are_icon_buttons_on_the_alignment_row tests/test_compact_workspace.py::test_popup_cancel_is_no_edit_and_apply_is_one_operation tests/test_compact_workspace.py::test_outline_popover_owns_its_colour_picker tests/test_outline_width_control.py tests/test_live_font_size.py -q
# 5 passed
.venv/Scripts/python.exe -m pytest tests/test_settings_reorganization.py -q
# 5 passed
```

The native regression asserts same-row geometry, icon-only named controls, fit inside the dock and preserved frames on numeric inputs. Existing tests exercise popup acceptance/cancellation, nested color picking and numeric input behavior. Version check and scoped `git diff --check` pass.

**Unresolved verification limit:** a larger combined run crashed with a native access violation during MCompleter/QFontComboBox construction after repeated window creation. This recurs despite the earlier floating-toolbar teardown changes, so those changes did not eliminate all native failures. The focused checks and image captures pass, but the combined suite is not reported as passing. Physical Windows/mixed-monitor use and an installer build remain unchecked.
