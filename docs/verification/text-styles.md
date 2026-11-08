# Italic and underline completion

8 November 2026. Previous context/page-translation and bulk-typography work was committed at the owner's request as `2ea9a014`. This next slice completes the existing italic/underline controls in APP_FLOW section 3. Clean mask speed remains deferred in [known issues](../KNOWN_ISSUES.md).

## Delivered behavior

I/U toggle whole-lettering-object styles through the shared document commands in both inspector and floating toolbar. Checked states follow selection, linked lettering and history. Propagation to the current page/project copies both flags alongside the six existing fields. Save/Open and PNG/ZIP use the same stored state and native text layout. No per-character markup, new dependency or provider setting was introduced.

New saves use project format 7; versions 1–6 remain readable with absent flags off. Existing format-6 automatic context/switch values and format-5 owner notes stay intact. Merely opening old work does not rewrite it. Earlier app builds cannot open format-7 saves; Save As retains an older-format copy if needed. The app release number, installer and CI are unchanged.

## Rendering faults found and corrected

The existing pixel comparison between a frame-clipped export and an otherwise identical unbounded rendering exposed underline loss at the bottom of a fitted frame. Another sample exposed italic ink outside its left edge. Shared fitting now includes native per-run underline position/thickness and reconstructs signed line ink bounds using the installed Avalonia semantics. It also no longer assumes that failure at the minimum font size proves all larger candidates fail: hinting/wrapping can change the horizontal fit. Every returned candidate is still measured before use; minimum automatic size remains 12 source pixels or the owner's already smaller size.

API behavior was checked against installed Avalonia 12.1.5 XML and its exact repository commit: [TextLineImpl](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextFormatting/TextLineImpl.cs), [ShapedTextRun](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextFormatting/ShapedTextRun.cs) and [TextDecoration](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextDecoration.cs). This is measurement around the built-in renderer, not a separate decoration drawing implementation.

## Checks

- `artifacts/text-styles-typography.log`: initial focused check passed for toggles, page/project propagation, content/geometry/context preservation, one-step Undo/Redo, no-op/history branches, accessible compact controls, pointer/keyboard/escape, save/reopen and export/render parity. The fixture also opens generated versions 1–6 with both flags absent and rejects invalid boolean types.
- `artifacts/text-styles-lettering.log`: focused Thai/Latin fitting, clipping parity, initial translation fitting, explicit Fit/history, independent source, overflow-safe PNG/ZIP and unchanged destination checks pass. The rendering matrix covers plain/bold, italic, underline, three alignments and 50/120/180% spacing without adding another full matrix of duplicated cases.
- `artifacts/text-styles-smoke.log`: final complete smoke run exited 0 with the supplied owner-image and real local LaMa flags. It includes the style/legacy-file checks plus existing OCR, detection, Clean/mask/batch, translation/context, search/layers, file/page/drop, history, export and compact input/rendering checks. This run made no live cloud inference requests.
- Inspected `artifacts/smoke/text-styles/typography-scope.png` and `editor-compact.png`: I/U appear in both toolbars, checked states agree, and the propagation choices fit the 1100 × 650 workspace.
- Build log: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-text-styles-build.log`. Desktop and smoke projects built successfully, zero warnings/errors, targeting Windows x64 through the smoke project's existing project reference.
- Final binary: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-text-styles-20261108/bin/Moxzk.Desktop/release_win-x64/Moxzk.Desktop.exe`.

The first build exhausted D: while copying native outputs for multiple platforms. Automatic approval review rejected cleanup of the incomplete output directory; it was left in place. A temporary source copy on C: allowed independent progress; the owner then freed space on D:. All final source changes are in the original Avalonia worktree; build output remains on C: and diagnostic screenshots/logs are in `artifacts/smoke/text-styles/`. Runtime-specific lock-file changes from the build were removed; no dependency versions changed.

On 8 November 2026 the owner reported testing everything successfully and requested this commit. This records owner acceptance of the delivered I/U flow in the actual app; it does not establish separate mixed-DPI, IME, Narrator or arbitrary-font coverage. No Clean optimization or cloud-quality/performance claim is made. The style slice is committed at the owner's request.
