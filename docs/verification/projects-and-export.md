# Project persistence and export verification

5 November 2026, Windows, .NET 10.0.403 / Avalonia 12.1.5. This is a development checkpoint, not a packaged production release.

## Delivered flow

Import/edit → Save/Save As `.moxzk` → New/Open with Save/Discard/Cancel → reopen editable work → export current-page PNG or ordered all-page ZIP. Header/footer state reflects dirty/saved content. Source file bytes remain unchanged; saving is manual.

## Checked

- Empty and two-page project round trips preserve order, stable IDs, duplicate Thai filenames, source image bytes, Thai/English text, geometry, font, font size, spacing, bold, alignment and ARGB color.
- Loaded documents start clean with a fresh history. A save completing against an older snapshot keeps newer edits dirty. Undo to saved content is clean. Saves belonging to an old document lifetime cannot mark a replacement document saved.
- A locked destination rejects replacement while keeping old file bytes and cleaning the temporary file. Pre-cancelled saves retain the old file. Wrong output extension cannot overwrite an image as a project.
- Unknown versions, invalid geometry, duplicate ZIP entries, missing artwork and oversized manifests are rejected. A bad image-dimension manifest is rejected before replacing existing window content.
- PNG decode produces the expected original dimensions and pixel-identical rendering. At 1:1, a cropped canvas render matches export byte-for-byte; a selected canvas differs, confirming that the comparison exercises the excluded selection overlay.
- ZIP names preserve Thai and prefix numbering in manifest order despite duplicate source names. Decoded ZIP page pixels match the captured page render. Original artwork bytes remain unchanged.
- The actual headless window opens/saves/reopens files; immediate editing during Save preserves newer work. Cancel New retains work. Save-before-New writes latest content and clears old UI rows. Discard-before-New retains the saved file unchanged. Reopening the same PageIds refreshes bitmap ownership safely.
- Save-and-close failure retains the window, dirty state and a visible error; retrying Save-and-close after unlocking persists the last edit and closes. Existing editor, popover, history, keyboard and responsive-layout checks still pass.

## Reproduce

```powershell
dotnet restore Moxzk.slnx --locked-mode
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/smoke/projects-and-export.png
```

The test uses a generated comic-panel fixture. Temporary check directories are created under the OS temp directory and removed with a guarded path check. With the output argument, ignored `artifacts/smoke/` also receives:

- `sample-project.moxzk`: editable two-page sample.
- `sample-page.png` and `sample-pages.zip`: actual export artifacts.
- `project-opened.png`: the loaded, saved-state window.
- The main editing screenshot, compact window, empty/error/modal and popover screenshots.

The test does not automate the native Windows file-picker UI. It invokes the same path-based save/open implementations and exercises actual modal actions in Avalonia Headless. Native input latency, Thai IME, Narrator, mixed-DPI behavior, large chapters at the documented limits and disk/power-loss fault injection remain unverified. OCR/translation/cleanup and detailed settings/search/review/story UI remain outside this checkpoint.
