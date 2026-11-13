# Thai word-aware lettering — 13 November 2026

After committing Google API/thinking controls as `b08fe98c`, the owner explicitly requested the next planned work: Thai word/line layout quality. This checkpoint adds dictionary-aware wrapping to the existing shared lettering path; it does not introduce balloon detection/resizing, a new typography UI, a translation request or a project-format change.

## Cause and implementation

The pinned Avalonia 12.1.5 line breaker maps Thai's Unicode ComplexContext class to alphabetic/combining classes without dictionary segmentation. A native regression fixture wrapped `ทดสอบการตัดคำภาษาไทย` after `ทดสอบก`, inside `การ`. See the [pinned line-break source](https://github.com/AvaloniaUI/Avalonia/blob/12.1.5/src/Avalonia.Base/Media/TextFormatting/Unicode/LineBreakEnumerator.cs).

Windows ICU supplies dictionary-based Thai line opportunities. `ThaiLineBreaking` uses the system-only `icu.dll` C API with a pinned UTF-16 buffer and one iterator per operation. Opportunities are restricted to Unicode grapheme boundaries and cached weakly by immutable source string, so concurrent Fit preparation shares no mutable iterator and project lifetime does not create an unbounded strong text cache. No NuGet package, model/dictionary download or native binary is added. See [Microsoft's ICU/Windows versions](https://learn.microsoft.com/en-us/windows/win32/intl/international-components-for-unicode--icu-) and [ICU boundary analysis](https://unicode-org.github.io/icu/userguide/boundaryanalysis/).

Invisible soft-break markers alone were insufficient: font fallback split them into separate shaped runs, and the pinned formatter failed to retain their run-ending opportunity. The final implementation does not insert such markers. It measures token advances using Avalonia's actual unwrapped font/shaping and greedily places display-only newlines at ICU opportunities. Native drawing still shapes and renders the final lines, including an emergency grapheme wrap if an indivisible token is wider than its frame. Manual whitespace/newlines and every original character are retained. Paragraphs without Thai retain the native path.

`PageDrawing.CreateTextLayout` owns this preparation for canvas, initial/single/group Fit, overflow checks, outlines and PNG/ZIP. Original `TextObject.Text`, accepted source, clipboard/editor text, project history and persistence do not receive the generated newlines. Resize/font/style changes recalculate from the original text, so temporary wraps never become permanent edits. Underline decorations still belong to each individual layout.

If Windows is older than 10 version 1903, ICU cannot load, an export is missing or ICU reports failure, the prior native layout remains available. The checkpoint was exercised on this machine's system ICU 72.1.0.4. Dictionary decisions can differ with Windows ICU versions and will remain fallible for names, slang and ambiguous language. No claim of cross-machine pixel identity is added.

## Checks and evidence

- Locked restore and Release build with `-warnaserror`: passed, 0 warnings/errors.
- Focused `--thai-layout`: passed. It proves the original mid-word regression, word-aligned lines across widths/sizes, installed Segoe UI and MN Kha Ki including bold/italic, retained Thai marks/emoji/Latin/manual breaks/control characters, concurrent preparation, narrow-frame Fit and Undo/Redo, unchanged source/context/project and identical PNG/ZIP.
- Full smoke: passed, exit 0, including Google/context, local OCR, Clean ownership/mask assistance, pages/history, all typography/Fit/outline/selection/group/layer and project/PNG/ZIP checks. Optional owner-image detection and actual LaMa inference retain their existing opt-in skips. Existing glyph clipping/parity checks use an independent native drawing surface with the same wrapping policy, keeping their unclipped-versus-export comparison meaningful.
- Inspected `thai-wrap-comparison.png`: the original `ทดสอบก / าร...` break becomes whole words; every visible character remains present. This is an automated native-font rendering sample, not owner acceptance on actual comic pages.

Artifacts: `artifacts/thai-layout-restore.log`, `artifacts/thai-layout-build.log`, `artifacts/thai-layout-focused.log`, `artifacts/thai-layout-full.log`, `artifacts/thai-layout-full.exit`, `artifacts/smoke/thai-layout/boundaries.json`, `artifacts/smoke/thai-layout/thai-wrap-comparison.png` and project/PNG/ZIP samples in that directory. Generated files stay ignored.

Build directory: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thai-layout-20261113`.

```powershell
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thai-layout-20261113'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thai-layout-20261113'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thai-layout-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' --thai-layout artifacts/smoke/thai-layout
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thai-layout-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' artifacts/smoke/thai-layout-full/full.png
```

## Owner check and limits

Open a representative existing project, inspect long Thai balloons at narrow/wide widths in the intended fonts and try Fit. Word-aware packing may use more lines than the previous arbitrary splits; existing overflow warnings/export protection remain, and old frames may require Fit or resizing. Try manual newlines, mixed Thai/English, marks, undo/redo and PNG/ZIP. Source text should remain exact, without added invisible characters or permanent automatic line breaks.

Balanced comic typography, vocabulary-specific editorial decisions, Thai IME behavior in the inspector and automatic balloon-boundary layout remain outside this checkpoint. The inspector edits the untouched source text; this implementation changes rendered lettering, not the editor's native caret/wrapping. No latency benchmark or Clean speed change was made. Owner acceptance remains pending; authorizing the commit of the preceding Google work is not proof of either live Google inference or native acceptance of this Thai change.
