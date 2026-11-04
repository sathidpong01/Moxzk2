# Initial UI baseline

The owner's current Moxzk Python UI is the starting reference. Preserve its useful layout and interactions before restyling individual controls.

![Current Moxzk UI](reference/current-ui.png)

## Workspace

1. Top: document identity, autosave and Undo/Redo; compact processing toolbar with Detect, OCR, Translate, Segment, Clean and Render, model selection and workflow mode.
2. Left: application actions and a scrollable list of page thumbnails with filenames and a visible current-page state.
3. Center: one page on a neutral dark canvas, with selection/editing overlays and a stable zoom control.
4. Right: six editing tools above the contextual inspector, typography, OCR source and translation. Keep panels resizable and useful at desktop density.

The initial Avalonia shell establishes these broad regions only. Its disabled controls are placeholders, not working migration features.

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
