# Workspace UI pass

Historical UI checkpoint committed as `99ba1f03`. New/Open/Save/Export slots described as unavailable below were subsequently implemented on 5 November 2026; see [projects-and-export.md](projects-and-export.md).

4 November 2026. Scope: finish the current Avalonia workspace UI before project persistence or processing integration. This is a UI coverage record, not a claim that disabled features work.

## Original source consulted

The separate Python worktree was read without modification. Its code matches the visual reference at checkpoint `09fb9e9a`:

- `app/ui/main_window/builders/workspace.py:75`: six processing stages and toolbar configuration; model, mode, batch/retry/report controls follow in the same builder.
- `app/ui/main_window/builders/workspace.py:294`: font/size layout; compact icon formatting and live popovers at line 426.
- `app/ui/main_window/builders/workspace.py:684`: Properties, Layers, Search, OCR review and Story context inspector slots.
- `app/ui/main_window/builders/workspace.py:715`: Select, Pan, Add text, Brush, Eraser and Repair above the inspector.
- `app/ui/main_window/builders/nav.py:20`: project/import/save/export rail actions.
- `app/ui/canvas/zoom_control.py:18`: compact zoom controls and value feedback.
- `docs/reference/current-ui.png`: original workspace screenshot.

## Coverage

| Region | Result |
| --- | --- |
| Document header | Page identity, Undo/Redo icons, temporary-work indicator; no development framework branding in the workspace. |
| Processing toolbar | Six icon stages including Segment; model/settings/manual/automatic/reuse-region and batch controls occupy their intended positions. All are explicitly unavailable. No provider/model value is invented. |
| Application rail | Import plus New/Save/Export/Settings slots; unavailable actions are disabled. Help opens actual shortcut guidance. |
| Pages | Compact thumbnails, names/dimensions, selected state, full filename tooltip and add-images action. |
| Editor tools | Six icons above the inspector. Select, Hand and Add text work; mask brush/eraser/repair are disabled. Active tool follows keyboard and pointer state. |
| Inspector tabs | Properties and Layers switch actual views without editing the document. Search, OCR review and Story context remain disabled slots. |
| Typography | Font/size share one row; color, outline, alignment, B/I/U and spacing have the intended order. Color, bold, alignment and spacing work. Outline/I/U are visibly unavailable. |
| Popovers | Color, spacing and geometry apply live. Escape/close retain edits; document Undo works while an input has focus. |
| Floating toolbar | Bold/alignment/deletion use the same document operations. Checked states match the inspector; clicking an active alignment cannot uncheck the current alignment. |
| Text editing | Source and page text retain tall, labeled fields; language controls are disabled layout slots. |
| Canvas | Pointer zoom, fit, temporary and persistent pan; viewport stays centered on resize. Selection and overflow feedback remain intact. |
| Empty/loading/error | Empty workspace offers import; all import entry points share a busy guard/progress indicator. Error details scroll and can be copied/dismissed without changing work. |
| Close confirmation | Clear temporary-work consequence, safe continue action, explicit discard, Escape to continue. |
| Shared styling | Resource brushes, common icon viewport, consistent tool size/spacing and hover/pressed/focus/checked/disabled states. Brief background transitions do not delay canvas manipulation. |

## Commit closeout

Reviewed against foundation `9abee9c5`, including tracked working-tree changes and all new source/resources/docs. **Ready as an Avalonia editor workspace/UI foundation checkpoint**, with the boundaries below. This is not a completion claim for every application screen or an A/B usability result against Python.

The closeout found and fixed these reproducible issues:

1. Clearing a numeric field and leaving it could show a blank font size while the document retained its old value. Ending an inspector/popover edit now restores the display from committed document values without adding a document edit.
2. Ctrl+0 during a captured text drag fitted the page but allowed later pointer movement to keep editing the object. Fit now finishes the gesture and releases capture first.
3. Switching tools during a drag could leave the previous drag active. Tool changes now finish the originating gesture and preserve its single Undo step.
4. Editing a value and returning it to its starting value produced an invisible Undo step because immutable-array identity differed. Completed edit groups now compare final page/text content before recording history.

Focused checks reproduce those triggers and verify the resulting data, originating page, gesture termination and Undo/Redo. Numeric checks type through the actual TextBox and switch page before a dispatcher turn. Decorative vector controls are excluded from the UI Automation Control/Content views; their command buttons retain names.

### Included in this checkpoint

- Workspace layout, icons/themes, empty/error/close states, Properties/Layers, popovers/help and resizable panels.
- The supporting local manual-editing prototype: image import, canvas viewport, text objects, typography and grouped history. The pending diff is broader than styles alone.
- Flow/scope documentation, source attribution/license and the runnable smoke checks. Generated `bin/`, `obj/` and `artifacts/` remain ignored.

### Open UI and product work

- Detailed Settings, Search/Replace, OCR review and Story context screens are **not implemented**; they currently have disabled entry points only.
- Detailed processing/model/mode/batch configuration, repair/mask tools, outline/I/U controls and richer color selection remain follow-up work. Disabled layout slots do not implement their dialogs or flows.
- Save/reopen/export and processing integration remain absent; manual edits still live only in memory.
- Native hardware/IME/Narrator/DPI acceptance and same-task old/new usability comparison remain open. Commit readiness does not establish that every task is faster or more intuitive.

Commit from `D:\Project\Moxzk Avalonia` on `codex/avalonia`. The original Python worktree is a separate checkout. Suggested title: `feat: add Avalonia editor workspace and manual editing UI`.

## Validation

```powershell
dotnet restore Moxzk.slnx --locked-mode
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/smoke/ui-polish.png
```

The existing editing checks pass with the updated UI. Additional headless checks exercise Properties/Layers navigation, persistent hand pan/H/V, shared toggle state, same-alignment reselection, live spacing and color edits, Ctrl+Z inside a formatting popover, geometry Escape/Undo, F1/help Escape preserving selection, and error dismissal retaining document revision. Every realized icon command has a tooltip and automation name; vector bounds stay within the shared 24-unit viewport. Unimplemented commands remain disabled.

Rendered frames were inspected at 1440 × 900 and 1100 × 650, including empty workspace, selected text, layers, spacing popover, an error banner and close confirmation. Generated snapshots live under ignored `artifacts/smoke/`; rerun the command to recreate them. Error-banner examples are synthetic; corrupt-image decoding is separately exercised by the real importer.

Native file-picker interaction, hardware input latency, Thai IME composition, Narrator and mixed-DPI behavior remain unverified. Saving/reopening, export, processing, detailed settings/search/review/story workflows and unavailable typography/repair operations remain implementation work. The UI slots do not implement those features, and current edits still live only in memory.
