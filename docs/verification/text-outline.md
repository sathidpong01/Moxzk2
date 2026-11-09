# Lettering outline checkpoint, 8 November 2026

Superseded interaction policy, 9 November: the owner requested exterior outline growth, stable fill positioning and removal of the artificial 20 px cap. [Font controls verification](font-controls.md) records that correction and current bounds. Earlier stroke-inclusive fitting descriptions below retain the initial checkpoint's evidence rather than current behavior.

Continues APP_FLOW section 3 after accepted I/U. The separate page-translation/context plan is complete. This slice connects the existing Outline icon; it does not change the owner's deferred Clean mask responsiveness issue.

## Delivered behavior

Select lettering (or its linked source) → outlined-T icon beside text color → adjust outer width from 0–20 source-image pixels and choose black/white. Zero disables it. Numeric keyboard arrows use 0.5 px increments. Values preview immediately; Escape/outside close keeps edits, and existing grouped document Undo/Redo restores them. Selection/Undo refresh width/color and active state. Clearing selection and file/replacement decisions dismiss the popover.

The existing page/project typography action copies width/color with the other style fields in one Undo edit. Text/source, links, object identities, geometry, artwork, patch/layer/page order and context dependencies remain unchanged. New text defaults to no outline. No rich-text spans, dependency, setting or release identity is added.

Shared drawing expands the shaped glyph paths and native underline into a solid silhouette before drawing the native text fill. It uses the same fallback faces, glyph positions, line advances, alignment and baseline as the existing layout. Geometry caches follow each layout's lifetime through weak-key caches, retaining expansions by width; moving a frame reuses the canvas's existing layout. Fitting reserves horizontal stroke space and includes the same expanded geometry bounds with a one-source-pixel antialias fringe. Remaining overflow retains the existing red warning/export rejection. Width is fixed in source pixels, so shrinking font does not shrink the chosen stroke.

## Native API evidence

The installed Avalonia 12.1.5 package identifies source commit `5825bf8c66fba0c11e67c980d8ece6444576bffa`.

- [TextLineImpl.Draw](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextFormatting/TextLineImpl.cs) supplies line start, per-run baseline offset and run advance; [ShapedTextRun.Draw](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextFormatting/ShapedTextRun.cs) draws native glyphs and decorations at that origin.
- The pinned Skia [BuildGlyphRunGeometry](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Skia/Avalonia.Skia/PlatformRenderInterface.cs) uses advances but omits per-glyph offsets. [GlyphRunImpl](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Skia/Avalonia.Skia/GlyphRunImpl.cs) uses those offsets for native text. Outline construction therefore gives each glyph its actual baseline/offset before requesting its native geometry. It does not reshape or split the input string by character.

The initial clipped/unclipped pixel check caught antialiased outline pixels at the left frame boundary even though mathematical bounds fit. Including the fringe corrected the clipping; the original actual-pixel check remains in the fitting matrix.

## Validation

Solution build: `dotnet build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-text-styles-20261108`, zero warnings/errors. Build log: `artifacts/outline-build.log`.

- `OutlineChecks`: actual 1100×650 headless-window pointer/keyboard interaction, accessible action, live width/color, Escape, one-step Undo/Redo, zero/off, no-selection, invalid domain values, fitted versus overflowing stroke, save/open and identical page/PNG/ZIP bytes. Thai/Latin native fill versus geometry checks in both directions with a two-pixel raster/hinting tolerance detect displaced glyphs/marks; plain and italic samples are included.
- `LetteringChecks`: 72 Thai/Latin, alignment, bold, I/U and line-spacing combinations, now including 2.5 px outlines. Pixel-identical clipped/unclipped results after fitting, minimum size, existing selected/batch fitting, overflow-safe PNG/ZIP and history checks.
- `TypographyChecks`: page/project scope preservation/no-op/history, real compact pointer/keyboard controls, complete saved style roundtrip, versions 1–7 without outline fields, preservation of v7 I/U, and rejection of malformed/null/out-of-range outline fields. Layer and automatic-memory checks expect format 8.

Focused artifacts: `artifacts/smoke/outline/`, `artifacts/smoke/outline-lettering/`, `artifacts/smoke/outline-typography/`. Inspected `outline-popover.png`, `outline-workspace.png` and `outline-render.png`: controls fit, active states agree and outlined Thai/Latin/underline render visibly.

Full smoke completed with exit 0; `artifacts/outline-smoke.log` records all passes. It includes this outline slice, the actual pinned detector, local OCR, real LaMa/mask assistance and reviewed Clean queue on the supplied WebP, page management/drop, search/layers, translation/context ownership and compact workspace interactions. Cloud contracts use controlled HTTP fixtures; no live inference request was made. Full-run images/projects are under `artifacts/smoke/outline-full/`. The separate Python worktree still matches its recorded pre-migration status baseline.

## Compatibility and limits

Current saves write `.moxzk` version 8. Versions 1–7 open with width 0 and white outline color when absent; v7 I/U, existing source/context/patch data remain intact. Merely opening does not rewrite the file. Previous binaries reject v8, so Save As retains an older-format copy when needed. Reader and save validation reject nonfinite/out-of-range widths; strict JSON rejects wrong types/nulls.

At this initial checkpoint native owner acceptance was pending. Headless checks do not establish mixed-DPI hardware, Thai IME/Narrator, arbitrary-font or color/bitmap-glyph coverage, nor aesthetic line wrapping. No cloud request or Clean optimization is required by this slice. Subsequent owner corrections and the requested typography commit boundary are recorded below and in `font-controls.md`.

## Owner-reported thick-outline correction

The owner supplied an MN Kha Ki screenshot with white wedges/crescents inside thick black outlines around the Latin i dot and Thai marks. The installed MN Kha Ki font reproduced the full supplied wording; a single lowercase `i`, 64 px font and 12 px outline retained the failure. Running `--outline artifacts/smoke/outline-bug-minimal` against the original path reported 47 white gap pixels outside the native fill. The earlier 2.5/3 px default-font checks did not exercise this failure.

This is the thick curve-stroke path, not a displaced combining glyph: one unshifted Latin glyph reproduces it. Adding a fill beneath the original stroke left the same 47 gap pixels; directly unioning one wide stroke with the original fill retained the defect too. Building a solid expansion through bounded round-stroke/union steps removed it. Each step is at most the already accumulated radius (the first at most one source pixel), so the maximum 20 px width takes six steps. Cache results by layout/width; color changes do not change outline geometry. Canvas and export draw that filled silhouette, and overflow/fit measures its bounds. Glyph shaping, source/output, project version 8 and document history remain unchanged.

`OutlineChecks` now checks both the minimal i and the owner's full Thai/Latin wording at 12/20 px in Segoe UI and the installed MN Kha Ki. Independent native-fill pixel masks test solid inner stroke coverage and reject ink beyond the requested radius, allowing raster/hinting tolerance. The MN-specific checks explicitly skip when that privately installed font is absent; Segoe UI remains covered. The font files are not copied into the repository. The usual live controls/history/save/open/PNG/ZIP checks also pass. Inspected `artifacts/smoke/outline-fixed/MN Kha Ki-12-owner.png` and `MN Kha Ki-20-owner.png`: no original crescents/wedges remain.

Build output is isolated at `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-outline-fix-20261108` because the owner still has the preceding executable open. No process was terminated and no project data was changed. Current build log: `artifacts/outline-bug-build.log`. Native owner acceptance of the correction remains pending.

Closeout checked 9 November 2026: `artifacts/outline-fixed-smoke.log` reaches the suite's final PASS, including the MN Kha Ki coverage checks, fitted/clipped pixel comparisons, history/save/export and actual local detection/OCR/Clean regressions. `git diff --check` is clean and temporary outline debug logging is absent. The corrected executable exists at `bin/Moxzk.Desktop/release/Moxzk.Desktop.exe` under the isolated build directory above. The owner should reopen existing saved work in that build to check the original scene; no re-creation or format migration is required.
