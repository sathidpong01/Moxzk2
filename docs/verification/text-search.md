# Text search verification

8 November 2026. Assistant checks use the real Avalonia window through Headless. The owner subsequently reported testing the delivered search/replacement checkpoint in the native app and that everything worked. This records owner-reported acceptance of that flow separately from the automated evidence below; no detailed test transcript was supplied for individual edge cases.

## Delivered checkpoint

`APP_FLOW.md` section 8 now has project-wide literal Source/Lettering search, stable result reveal, F3/Shift+F3, selected-frame/all-project replacement and one-command Undo/Redo. [Scope and limits](../TEXT_SEARCH.md). Layer arrangement and the remaining disabled screens are outside this checkpoint.

## Automated evidence

The focused `SearchChecks` fixture has two pages with identical filenames, linked and standalone lettering, accepted source regions, repeated English and Thai matches and unchanged artwork. It drives actual pointer clicks on the inspector/action buttons and headless keyboard input.

- Counts accepted region source once, includes standalone source and distinguishes case-sensitive/literal queries; no regex/replacement expansion. Empty queries do not match and empty replacement deletes matches. No-op replacement creates no edit.
- Canonical source replacement preserves linked lettering; output replacement preserves source, geometry, styles, links and order. Source changes reject captured OCR/translation inputs while retaining the Clean pixel target.
- All-project replacement is one Undo/Redo step; selected replacement affects only its stable target. Reorder/removal/replacement reject obsolete plans. Search cancellation is checked. A 503-frame fixture displays 500 but replaces all 503. Oversized output rejects before mutation.
- Ctrl+F focuses the field without edits, typed search/replacement stays outside the project, and Ctrl+Z there does not undo project history. F3 wraps pages, selects the intended object and pans it into view. Source results select gold frames. Editing through Properties refreshes the reopened search; page reordering refreshes page numbering/order.
- `.moxzk` save/load retains replaced text and replaced lettering exports to PNG. Opening the saved project clears query, replacement and result session state.
- The inspector's controls fit 1100 × 650, and icon commands expose tooltips and accessible names. `artifacts/smoke/search/search-compact.png` was inspected visually.

Build/focused commands:

```powershell
& C:/Users/ZAYHIII/.dotnet/dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/search-build --no-restore -warnaserror
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/search-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --search artifacts/smoke/search
```

Release build passed with zero warnings/errors; the focused suite passed. The complete smoke suite also exited successfully, including search, lettering fitting/overflow, project/persistence/export, controlled cloud translation, real selected/batch OCR, real current-page detection, real single-region/helper/multi-region LaMa Clean, page management/drop and the existing editor/compact UI checks:

```powershell
$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/search-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/search/full.png
```

The pinned models were already available; these checks used no new download or live cloud quota. Logs: `artifacts/search-build/build.log`, `artifacts/search-build/smoke.log`. The separate Python worktree's status matched its recorded pre-migration baseline. The isolated native build for the owner is `artifacts/search-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`.

## Native acceptance

The owner reported: “ทดสอบแล้วใช้ได้ทั้งหมด” after receiving the isolated build and the search/replacement instructions. The checkpoint is accepted and ready for commit. The following checklist records the suggested native flow, rather than independently asserting that every listed edge case was exercised:

1. Open a translated multi-page project. Click the right magnifier or Ctrl+F, search a repeated Thai word in Lettering and choose results on different pages; inspect the selected frames. Try F3/Shift+F3.
2. Replace a selected frame, Undo/Redo, then Replace all and Undo once. Confirm source/artwork/styles stay intact. Switch to Source and check linked frames are listed once.
3. Try a replacement that no longer fits: the existing red overflow warning and export check should still apply. Fit/adjust the frame before export. Save/reopen and export a corrected result.

No live cloud request, added model download, installer, native IME/Narrator or mixed-DPI acceptance is claimed. Thai wrapping quality remains the existing separate issue.
