# Lettering layer verification

8 November 2026. Assistant verification uses the actual Avalonia window through Headless. After receiving the corrected content-caption build, the owner reported “ทดสอบแล้ว ผ่านทั้งหมด”. This records owner-reported native acceptance of the arrangement/content-caption flow separately from the automated checks; no individual test transcript was supplied for every edge case. The prior search/replacement checkpoint has owner-reported acceptance recorded separately.

## Scope and checks

Implements the arrangement portion of `APP_FLOW.md` section 8; [interaction and boundaries](../LETTERING_LAYERS.md).

The `LayerChecks` fixture uses three identical overlapping glyph runs in red/green/blue, two linked source regions, a retained Clean patch and another page with the same filename. It verifies:

- Invalid IDs/indices and boundary moves create no history or dirty content. Moving a layer commits preceding typing as its own edit; Undo/Redo restores one arrangement at a time.
- One-step and end moves preserve selected text identity/content/style/geometry, source order/links, patches/artwork and the other page. Captured translation/OCR/Clean/detection targets remain compatible; a returned translation updates its original object after arrangement. Page removal/Undo retains the arranged order.
- Real pointer clicks select rows and invoke all four buttons. Lettering displays frontmost first, while source rows keep their original order. Empty/no-selection/single-text/selected-source states disable the appropriate commands.
- The list must be focusable for keyboard commands. List-scoped Alt+Up/Down and Alt+Shift+Up/Down work in both directions; the same keys in a source text field or canvas do not arrange layers or move pages. Arrow buttons retain list selection/focus after an order change.
- Actual colored glyph pixels change on the canvas when the top layer changes; clicking the overlapping area selects that top object. Undo/Redo restores the corresponding rendered color.
- Save/open retains the exact arranged text records and source order. Export draws the new frontmost color; PNG bytes equal the rendered page and the first ordered ZIP entry contains that same PNG.
- The toolbar fits 1100 × 650 and its icons expose tooltips/accessible names. `artifacts/smoke/layers/layers-compact.png` was visually inspected.

The pointer helper moves the mouse before pressing, so previous tooltips leave normally. Clicking new coordinates without pointer movement had allowed an overlay tooltip to intercept a headless test click; this was a test-input problem, not a change to production tooltip behavior.

## Content captions

The owner clarified that a row should show its actual text, with an ellipsis for long content. The implementation now derives lettering/source captions directly from those fields, uses a one-line grapheme-safe preview with width-based ellipsis and a full-text tooltip, and refreshes on wording changes. The numbering experiment is removed from the document model, creation paths, search and queue labels. Selection/movement continues to use stable IDs, including when rows have identical wording.

Focused checks pass: three distinct Thai captions move with their original frames, the selected row follows a send-to-back move, Undo/Redo restores content order and save/open retains it. Editing lettering updates the row immediately; long Thai/emoji/newline content has a one-line ellipsized caption and its unmodified full text in the tooltip. Editing accepted source refreshes its source caption; empty lettering has a clear fallback. The rendered caption has bounded row width at 1100 × 650. Screenshots `artifacts/smoke/layer-content/layers-content-order.png` and `layers-content-ellipsis.png` were visually inspected.

An actual version-4 prototype fixture with obsolete `layerNumber` fields opens with all actual text/style/geometry/order intact. Its arrangement still undoes to clean original content. Saves write version 3 without any numbering metadata; malformed old text collections remain rejected. The compatibility resolver recognizes only the retired field, while normal unknown-member validation remains enabled.

Current build: `artifacts/layer-content-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`. Release build has zero warnings/errors and the focused suite passed. The complete regression suite also exited successfully with the real-model flags and supplied owner image listed below, using `artifacts/layer-content-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll` and `artifacts/smoke/layer-content/full.png`. This includes source/lettering history, fitting, search/replace, all OCR/translation/Clean queues, detection, project validation/roundtrip/export, page management/drop and compact workspace checks. Logs: `artifacts/layer-content-build.log`, `artifacts/layer-content-smoke.log`. The separate Python worktree still matched its recorded baseline. The owner subsequently accepted this corrected flow; the checkpoint is ready for commit.

## Commands and evidence

```powershell
& C:/Users/ZAYHIII/.dotnet/dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/layers-build --no-restore -warnaserror
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/layers-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --layers artifacts/smoke/layers
```

Release build passed with zero warnings/errors; the focused checks passed. The complete smoke suite also exited successfully, including lettering arrangement/search, text fitting/overflow, persistence/export, controlled cloud translation, actual selected/batch OCR, current-page detection, single/helper/multi-region LaMa Clean, page management/drop and the existing workspace/compact UI checks:

```powershell
$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/AppData/Local/Temp/codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:/Users/ZAYHIII/.dotnet/dotnet.exe artifacts/layers-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/layers/full.png
```

The models were already available; this used no new model download or live cloud inference quota. Logs: `artifacts/layers-build.log`, `artifacts/layers-smoke.log`. The separate Python worktree's status matched its recorded baseline. The isolated app for owner testing is `artifacts/layers-build/bin/Moxzk.Desktop/release/Moxzk.Desktop.exe`.

## Owner native acceptance

The owner reported that testing passed after receiving the content-caption build. The following checklist records the suggested native flow, without independently asserting that every listed edge case was exercised:

1. Place two or three overlapping lettering frames. Open Layers, select the covered lettering row and try single/double up/down arrows. The selected text stays selected; the upper lettering row is drawn in front.
2. Click the overlapping area on the canvas, then use Undo/Redo. Confirm the expected top frame is selected and the visible order restores correctly.
3. Focus the Layers list and try Alt+Up/Down and Alt+Shift+Up/Down. Gold source-region selection should disable arrangement; ordinary editing/page-list keys keep their existing scope.
4. Save/reopen and export. Confirm the front/back result and source regions remain correct.

This does not claim native Narrator/IME/mixed-DPI acceptance, a new installer or live cloud validation. No new model download is needed for arrangement.
