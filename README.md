# Moxzk — Avalonia

Windows desktop development branch for Moxzk, a personal comic translation and lettering editor. This branch uses C#/.NET and Avalonia. The current Python application's UI is the starting reference.

This is a fresh application. Old `.mxpr` files and Python settings do not need importing or migration; editable project storage will be designed for the new workflow.

The first working editor flow imports PNG/JPEG/WebP/BMP pages, shows thumbnails, switches pages, zooms at the pointer and pans with Space+drag. Place text, edit source/page text, move or resize its frame, and change font, size, black/white color, alignment, bold and line spacing. Canvas, inspector and floating toolbar share document history with Undo/Redo. Text and viewport survive page switches.

Editing runs locally in C# with document data independent of Avalonia controls. There is no Python bridge or processing API. OCR, translation and cleanup remain disabled; their implementation is undecided.

**Preview limitation:** project save/reopen and export are not implemented. Work remains in memory; closing requires explicit discard. This build is for trying the editing flow, not keeping real lettering work. Image import accepts files up to 64 MB and decoded pages up to 32 million pixels.

**ภาษาไทย:** นำเข้าภาพ เลือกหน้า วาง/พิมพ์/ย้าย/ปรับกรอบข้อความ ปรับตัวอักษร และ Undo/Redo ได้แล้ว แต่ยังบันทึกโปรเจกต์ ส่งออก หรือประมวลผล AI ไม่ได้

## Editing

- Import: folder icon in the left rail, add-images icon above the page list, the empty-workspace action, or **Ctrl+O**. Choose multiple page images; import adds them to the current workspace.
- Add text: **T**, then click the page. **Enter** places it in the viewport without a mouse. Type in the right inspector.
- Select/move: **V**, then click/drag a text frame. Double-click or **Enter** edits its text. **Delete** removes the selected object when the canvas has focus.
- Resize: drag the bottom-right corner, or open the geometry icon beside the selected object's name. The Layers tab selects overlapping text; the Properties tab returns to editing.
- Formatting: font and size share one row. Color, alignment, bold and line-spacing controls use icons; color, line spacing and geometry open live popovers. Closing or Escape retains edits; Undo reverses them. Inspector and floating-toolbar active states stay synchronized.
- Zoom/pan: **Ctrl+wheel**, **Space+drag**, middle drag, the hand tool (**H**), or the zoom bar. **V** returns to selection. **Ctrl+0** fits the page. A regular wheel scrolls the canvas.
- History: **Ctrl+Z**, **Ctrl+Shift+Z** or **Ctrl+Y**. Typing and dragging are grouped edits. Undo reveals the originating page. Space and Delete keep normal text-editing behavior inside the inspector.
- A red frame and an inspector message indicate text exceeding its frame height. Full typography, outlines and export parity remain later work.
- **F1** or the question-mark icon opens shortcut help. Toolbar commands use icons with bilingual tooltips and accessible names. Disabled tools explicitly say they are unavailable; model/language controls are placeholders, not configured processing settings.

The workspace UI pass follows the original Python toolbar/inspector/nav code. This is a workspace/manual-editor checkpoint: detailed Settings, Search, OCR review and Story context screens are not implemented. See the [UI coverage, closeout fixes and commit boundary](docs/verification/ui-workspace-polish.md) for what is ready and what remains.

## Run

Install the .NET 10 SDK matching `global.json`, then run from this directory:

```powershell
dotnet restore Moxzk.slnx --locked-mode
dotnet build Moxzk.slnx -c Release --no-restore
dotnet run --project src/Moxzk.Desktop -c Release --no-build
```

The SDK prepared on this machine is `C:\Users\ZAYHIII\.dotnet\dotnet.exe`. If `dotnet` is absent from PATH, invoke that executable with PowerShell's `&` operator.

## Check

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release
```

The smoke executable decodes real generated PNGs, rejects corrupt input, and drives the actual window with headless pointer/keyboard events. It covers page switching during typing, Thai/English text, shared history, zoom/pan, move/resize, typography, keyboard placement/selection, icon labels and close protection. Pass a PNG path to save the resulting frame:

```powershell
dotnet run --project tests/Moxzk.Smoke -c Release -- artifacts/smoke/editor-flow.png
```

This does not measure native input latency, mixed-DPI behavior, Windows file-picker interaction, Narrator or Thai IME composition. See [editing verification](docs/verification/editor-first-slice.md) and [UI verification](docs/verification/ui-workspace-polish.md).

## Working references

- [Current UI and interaction baseline](docs/UI_BASELINE.md)
- [New application flows and implementation order](docs/APP_FLOW.md)
- [Domain terms](CONTEXT.md)
- [Branch setup and cleanup record](docs/BRANCH_SETUP.md)
- [Installed skill sources](.agents/SOURCES.md)
- [Release boundary](docs/VERSIONING.md)

Python source, model downloads, generated graphs, old reports, installers and unrelated agent bundles are excluded from this branch. The original implementation remains in Git history and the original worktree; see the setup record.
