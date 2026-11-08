# Story context verification

Historical manual-context checkpoint. The current page translation, optional automatic context, on/off switch and updated live-acceptance boundary are recorded in [page/context verification](page-translation-context.md). Current manual-field checks use accumulation off to keep their scope separate; old build paths below are retained as evidence rather than the current owner build.

8 November 2026. Checks drive the actual Avalonia window with Headless rendering/input and controlled HTTP responses. Owner native acceptance of this checkpoint remains pending.

## Focused evidence

`StoryChecks` uses two identically named pages with independent source regions, owner-authored Thai context and a multiline English/Thai glossary. Checks cover:

- Context is separate from page content, with no-op handling, grouped typing, Undo/Redo, saved-content comparison, inclusive field limits and rejection of oversized input. Independent translation/OCR/Clean targets remain compatible; page history retains context.
- Pointer navigation opens Story and focuses notes; real text/key input changes document content and Ctrl+Z/Y uses project history. Notes can be saved without images. Properties/Layers/Search and Story do not overlap.
- Selected translation sends the original dialogue unchanged and captures its current reference; editing context/switching pages while waiting preserves newer notes and applies output to its original page. Translation Undo and context Undo remain separate.
- A controlled quota failure followed by deliberate retry uses the queue's original reference for every item/page. A later new selected request uses updated context. No inference quota is consumed.
- Save/open preserves context and stable page content, including a context edit during an asynchronous save remaining dirty. Undo back to the written context is clean. Context changes do not alter PNG bytes.
- Version-5 saves reject missing/null/oversized/unknown Story data without replacing the open project or damaging a previous destination. Older projects open with empty context. New/Open clear previous Story UI and cloud reference; unsaved Cancel retains work and Discard clears project/history.
- The 1100 × 650 pane fits horizontally, scrolls vertically and exposes accessible names. `artifacts/smoke/story/story-compact.png` is the current rendering evidence.

The initial input check exposed focus still on the tab button when Story was first shown. Focus now posts after the pane becomes visible, with a visibility/closed guard. The corrected test uses real pointer and keyboard input rather than bypassing focus.

## Commands

```powershell
& C:/Users/ZAYHIII/.dotnet/dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/story-build --no-restore -warnaserror
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/story-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --story artifacts/smoke/story

$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/story-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/story/full.png
```

Logs are `artifacts/story-build.log`, `artifacts/story-focused.log` and `artifacts/story-smoke.log`. No dependency, model download, live cloud request, installer, release identity or CI change is included.

Release build passed with zero warnings/errors. Focused Story checks and the complete regression suite exited 0, including actual local OCR/detection, real single/helper/multi-region LaMa Clean, selected/batch cloud contracts, page management/drop, persistence/export, fitting, search, layers and compact workspace checks. After the final explanatory-copy/snapshot update and extra save-race/isolation assertions, the final build's Story and Search focused suites both exited 0 (`artifacts/story-search.log`). The compact Story screenshot was visually inspected. The separate Python worktree still matched its recorded pre-migration status baseline.

Owner testing executable: `artifacts/story-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`. Changes remain uncommitted pending owner native acceptance; no further release work is implied.

## Owner native check

1. Open a translated project, click the right speech-bubbles icon and enter notes plus preferred names. Try Undo/Redo, save and reopen.
2. Translate one frame and then a chosen-page queue. Edit context during work: the current run/retry retains its starting reference and new work uses the edits. Review the model's wording, since glossary adherence is guidance rather than guaranteed enforcement.
3. Export, then open another/older project or create New. Confirm image output is unchanged by notes and context does not follow into a different project. Cancel an unsaved replacement to retain the current notes.

Native IME/Narrator/mixed-DPI behavior and live-model translation quality/glossary adherence are not established by the controlled tests.
