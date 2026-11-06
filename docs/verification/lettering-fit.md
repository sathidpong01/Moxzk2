# Thai lettering fitting and export overflow

6 November 2026, C#/.NET 10.0.403 / Avalonia 12.1.5. The owner supplied two real translated PNGs and reported Thai output clipped until its lettering frame was enlarged. They explicitly chose fixing this layout issue before further processing features. The earlier queue/native export evidence remains in `batch-translation.md`.

## Cause and correction

New lettering previously copied source-region geometry and used a page-width-based initial font without measuring the returned text. `PageDrawing` wrapped to width and clipped to height. It could therefore save the complete output while hiding final lines on canvas and in export. The initial crop remains a valid placement reference, but it is not a measured Thai lettering layout or a balloon boundary.

`TextFitting` now measures the same shaped `TextLayout` used by drawing. It checks line advance/height/overflow and the union of actual per-line ink bounds, including overhang. Drawing uses a derived offset so ink fits inside its logical frame instead of cutting Thai marks or bold bearings at its edges. Stored frame coordinates and original artwork do not change; canvas/export share placement.

When selected or queued translation creates a new linked object, the UI measures its draft and passes a plain initial font size to the document command. The document stays independent of Avalonia and validates the supplied size. An already fitting initial size is retained; when reduction is needed, it chooses the largest fitting whole-pixel size below it. The automatic lower bound is 12 source pixels. If even 12 cannot fit, all translated content is retained at that size and status/report flags unresolved overflow. It does not retry the API for a layout problem.

Existing text/style remains unchanged on load and retranslation. The explicit T-in-corners action in the inspector/floating toolbar reduces the current font, preserving geometry/source/link/font family/color/bold/alignment/spacing. A user's already smaller font is its own lower bound. A failed Fit changes nothing; a successful Fit is one Undo step. New automatic fitting is part of the translation's existing Undo step. It does not detect balloon space, expand frames, rebalance line breaks aesthetically or change Clean/OCR.

PNG/ZIP export checks the chosen snapshot scope before opening the picker. It selects/reveals the first overflowing page/text and explains Fit/enlargement. Backend export validates again and fails atomically rather than publishing a clipped image; an existing destination remains intact. Project saving is still allowed for unfinished layout. Existing `.moxzk` font/geometry fields store the result, so no format/version migration is needed. Previously baked PNGs are not repaired; export again from the editable project.

## Checks and evidence

`LetteringChecks.cs` covers:

- long Thai fitting, natural retained small fonts, whitespace-only content and the automatic minimum;
- complete rendered glyph pixels: compare the actual clipped page renderer against an unclipped reference at the same drawing offset for Thai marks, punctuation/newlines and long Latin text, all alignments, regular/bold, and 50/120/180 percent spacing;
- selected and queued initial fitting, unchanged independent OCR region, retained manual typography on retranslation, and one-step translation/Fit Undo/Redo without requests;
- impossible tiny crops retaining complete output at 12 px and reporting layout warnings without API retry;
- fitted `.moxzk` roundtrip, PNG/ZIP equality, overflow rejection and untouched existing destinations/temporary-file cleanup;
- actual current/all-page export menu paths revealing the offending frame before the native picker, plus fit command accessibility and compact rendering.

The first glyph parity check found a real additional issue: bold Thai ink extended one pixel left of a nominally fitting frame. Per-line ink measurement and drawing offset fixed it. The complete glyph parity matrix now passes; this is stronger evidence than checking line count alone. Diagnostic `fit-clipped.png` / `fit-unclipped.png` artifacts describe that development failure, not the final result.

Locked restore passed. Release build with warnings treated as errors passed with zero warnings/errors. The full smoke run exited 0 with real bundled OCR, actual cached LaMa/window checks and the owner's original WebP fixture enabled, alongside queue, persistence/export, page management and drag/drop checks. After a test-only addition for an impossible tiny crop/report warning, the final Release build and complete default smoke run also passed; production logic did not change between them. Controlled cloud responses consumed no owner quota. No dependency, installer, release identity or CI change was made.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/lettering-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/lettering-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL='1'
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/lettering-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/lettering.png
```

Frames: `artifacts/smoke/lettering-overflow.png`, `lettering-fitted.png`, `lettering-fitted-compact.png`. The compact fitted frame was visually inspected. `artifacts/lettering-build` avoids replacing the owner's previous executable. The supplied `05-translated.png` and `06-translated.png` were not modified.

## Owner feedback and warning visibility follow-up

The owner subsequently confirmed that explicit Fit, Undo and Redo work in the native app, and that an overflowing export is rejected. They reported that the red warning disappeared when a frame was not selected, and interpreted “ข้อความ 2 ล้นกรอบ” as two overflowing frames despite deliberately overflowing one. Source inspection confirms that 2 was the text object's ordinal, not a detected count: export returns the first offending target and did not calculate a total.

The canvas now outlines every visible overflowing lettering frame even when deselected, another object is selected or its linked source region is selected. It uses the existing cached layouts and skips offscreen frames; resize/fit/Undo/Redo update warnings through normal document refresh. These outlines remain editor overlays, excluded from image rendering. UI/backend export messages explicitly say “กรอบคำแปลลำดับที่ N” to distinguish identity from quantity.

`WarningVisibility` renders a real window with two text objects, only the second overflowing. Pixel checks confirm the persistent red outline across selection/source selection, its disappearance after Fit, and its return/removal through Undo/Redo. The overlay does not dirty the project or appear in page rendering. The actual export menu selects text 2 and reports its ordinal while the test independently confirms exactly one overflowing frame. Frame: `artifacts/smoke/lettering-overflow-unselected.png`.

The owner also reported poor Thai word/line breaking. That is recorded as a remaining layout-quality issue, not authorization to add batch OCR/Clean/detection or change segmentation in this warning follow-up.

The initial rebuild target was locked by the owner's running executable. That failed build and its subsequent old-output smoke run are not new-build validation. A separate locked restore and warnings-as-errors Release build in `artifacts/overflow-build` passed with zero warnings/errors, leaving the owner's window open. The complete default smoke run from that new output exited 0, including the new warning pixel/ordinal checks and prior fitting, queue, project/export, OCR and page/drop checks. Optional LaMa inference was not rerun in this overlay/message-only follow-up; ordinary Clean patch/export checks passed. The unselected-warning frame was visually inspected. `git diff --check` passed and the Python worktree still matched its baseline.

## Remaining acceptance

The owner subsequently confirmed understanding the corrected ordinal message, reported testing the latest correction, and requested committing this work. This is owner-reported native acceptance of the tested follow-up, without individually restating every automated case. A new successful export after fitting was not separately reported. Native picker behavior, Narrator, IME/mixed DPI, arbitrary installed fonts and Thai word breaking/aesthetic balloon composition remain unverified. The 12 px floor is a bound in source-image coordinates, not a readability guarantee at every page/zoom. A very narrow crop may still require manual lettering enlargement. Batch OCR/Clean and automatic region detection remain outside scope.
