# Rounded UI refinement — 2 November 2026

Follow-up, 3 November: the owner requested stronger numeric/button affordance and a single formatting row; see [the correction and current native-crash limitation](../format-icons-2026-11-03/RESULTS.md). Repeated-window native crashes have recurred, so the earlier teardown change is not a complete resolution.

Applied within the existing Python/PySide Widgets interface. No dependency, project-format or processing change.

- Shared DPI-scaled radii: large 12, ordinary 8, small 5; drag surfaces 12 and dialogs retain 16. Both themes read the same values instead of using separate light/dark shapes.
- Removed visible borders and separate backgrounds from nested property cards and the font-state badge. Their existing margins and transparent border widths retain layout geometry.
- Idle inspector/floating-bar icon buttons and inactive inspector tabs blend into their owning surface. Hover, checked state, mixed values and keyboard focus remain distinguished.
- Text-editor viewports use a transparent background so the editor's rounded frame supplies the surface.
- Light-theme selection uses a pale blue surface. Disabled buttons use a quiet solid boundary instead of a dashed frame.

Native snapshots use the isolated synthetic project and installed Tahoma font described in the [earlier verification](../compact-tools-2026-11-02/RESULTS.md). Old captures remain intact. New captures cover Thai dark/light at DPR 1 and dark at DPR 1.5, including tools, OCR, story context, memory and the outline popup. The icon help inventories report no missing tooltip/accessibility names.

Compare [earlier properties](../compact-tools-2026-11-02/native-th-dark-1-tools.png) with [refined dark](native-th-dark-1-tools.png), [refined light](native-th-light-1-tools.png), [OCR](native-th-dark-1-ocr.png) and [DPR 1.5](native-th-dark-1.5-tools.png).

During multi-window offscreen testing, a native access violation reappeared while creating a completer. The floating toolbar now detaches at the accepted-close boundary, before widget cleanup, rather than relying solely on QObject destruction. Pending-save and cancelled-close branches still return before teardown. Focused close, popup and settings checks exercise these paths; this is not evidence that every possible native Qt failure is eliminated.

Reproduce images without replacing the earlier evidence:

```powershell
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th --output docs/performance/rounded-ui-2026-11-02
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th --theme light --output docs/performance/rounded-ui-2026-11-02
.venv/Scripts/python.exe docs/performance/compact-tools-2026-11-02/capture.py --language th --scale 1.5 --output docs/performance/rounded-ui-2026-11-02
```

Physical mixed-DPI monitor transitions and Windows Narrator remain unchecked. No installer was built. These are native offscreen captures, not a physical Windows desktop acceptance session.

Validation: `tests/test_compact_workspace.py`, `tests/test_settings_reorganization.py`, `tests/test_color_picker.py` and `tests/test_save_close_flow.py`: **29 passed** (30.39 s). The settings/Thai-translation check also passed **14 cases**. Existing QFontDatabase deprecation warnings remain. `git diff --check` passed for this work.
