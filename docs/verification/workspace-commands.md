# Workspace command cleanup — 14 November 2026

The owner selected Avalonia and authorized the next development-plan step, item 4: simplify duplicate and inactive UI entry points after chosen-page detection. This is a workspace change using existing processing and review flows.

## Delivered behavior

- The top toolbar keeps Detect, OCR, Translate and Clean, Google model/settings, and page-queue start/stop/retry/review. The ▶ tooltip now names all four independent page operations.
- The clipboard icon is **ตรวจผลคิวล่าสุด / Review latest queue**. Its available tooltip/accessibility name identifies the latest Detect, OCR, Clean or Translate queue. It opens the existing review/report and retains the original availability, draft, retry, acceptance and Undo rules.
- The inactive inspector Review tab is removed in favor of that existing entry. Ten other inactive placeholders are removed: Segment, Render, Manual, Automatic, Reuse regions, Retranslate, general Settings, workspace Brush, Eraser and Repair. Six icon resources without remaining callers are removed; Refresh remains used by Google model loading.
- Painting/erasing stays in the Clean editor, lettering appears directly on the page, Properties retains typography/Fit, and Translate can replace the selected frame's translation. F1 explains those entries and the separate processing steps. Its native ScrollViewer caps long instructions at 500 px while retaining keyboard focus and Escape.

There is no new processing mode, review state, project format, general settings screen, Repair tool, provider, automatic pipeline or whole-page retranslation. Cancelling a single OCR review still discards that single suggestion; queue reviews retain their drafts as before. Clean mask performance remains deferred.

## Validation

Locked restore and isolated Release build with warnings as errors passed: zero warnings/errors. Building into a new isolated directory first required restore there; the initial no-restore attempt failed for missing project.assets.json, before compilation. No dependency or lock-file changes were needed.

The existing smoke checks reopen Detect/OCR/Clean queue drafts through the same clipboard button. The page-translation check now also opens its report with actual focused-button Enter input. Compact workspace checks verify processing/model/settings/queue controls do not overlap at 1100 × 650, and workflow Help opens, has a bounded scrollable viewport and closes with Escape.

Final full smoke passed with exit `0` on the final Release build. This includes real installed local single/multi-page detection on the supplied owner image, real local OCR, controlled Google/context contracts, Clean masks/queue ownership, history, typography, page management and project/PNG/ZIP checks. Optional actual LaMa inference was skipped because `MOXZK_CLEAN_TEST_MODEL` was not set. No live Google quota was consumed.

The first full run reached an obsolete shell assertion that looked up removed placeholder buttons. That assertion now checks the remaining OCR/Clean source-region requirement; the final run completed normally. The initial failure is retained in `artifacts/ui-entry-smoke.log`; final build/suite evidence is in `artifacts/ui-entry-final-build.log`, `artifacts/ui-entry-final-smoke.log` and `artifacts/ui-entry-final-smoke.exit`.

Inspected `artifacts/smoke/ui-entry-final/editor-compact.png` and `ui-workflow-help.png` at 1100 × 650: remaining processing/model/queue controls fit without overlap, the inspector retains its editing tools/tabs, and Thai/English workflow text fits the scrollable Help surface. Existing OCR review rendering was also inspected. Graphify was refreshed after the code/test changes using the branch's code-only extraction command; AXAML was inspected directly. Changed-document local links and `git diff --check` passed.

```powershell
$buildRoot = 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-ui-entry-20261114'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path $buildRoot
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/06.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" artifacts/smoke/ui-entry-final/workspace.png
```

Logs and generated frames remain local/ignored under `artifacts/ui-entry-*` and `artifacts/smoke/ui-entry*/`. The build is isolated from the owner's running app. Native owner acceptance, Narrator/mixed-DPI and live Google requests are outside this check. The owner reviewed the before/after screenshots and requested committing this work. No benchmark, push or release was requested.
