# Automatic recovery copies — 15 November 2026

The owner requested committing completed plan work and continuing the remaining active items in verified commits. This delivers plan item 6's autosave/recovery slice before packaging. Clean performance remains deferred.

## Delivered behavior

The desktop lifetime enables a 30-second timer. Dirty accepted content is captured without ending the current typing/Undo session and written through the existing atomic `.moxzk` writer into `%LOCALAPPDATA%/Moxzk/Avalonia/recovery/<session-id>/Recovery-<title>.moxzk`. The original project and dirty/save marker are untouched. Unchanged content is not rewritten; file/import work defers a tick. New/Open, a clean manual Save or explicit Discard/close discards only that document's obsolete copy, waiting for its writer. Separate sessions isolate an old document's delayed cleanup from new work.

An exclusive lease stays open for each active session. Startup and the file-rail recovery command offer only abandoned copies. Later/Escape retains them. Recover validates all project/image/layout input using the normal loader and asks about existing unsaved work before replacement. It adopts the checkpoint lease and opens a new dirty document without assigning the checkpoint as the Save path. Delete copy requires acquiring its lease and deletes only that selected copy. Corrupt, cancelled or unavailable recovery retains current work and the file.

Recovery includes accepted artwork, text/source/links/styles, Clean patches and Story data. It excludes undo history, viewport state, processing queues and unaccepted drafts. A crash may lose edits after the last completed checkpoint. Storage failures report an error and retain dirty work/any older valid copy. Full copies cost storage roughly comparable to the project; no performance improvement is claimed. Normal Save remains explicit. Recovery uses the current project format 8 without a migration.

Default/designer/headless windows do not write to the owner's recovery directory; the actual desktop lifetime supplies the default root, and focused tests inject a temporary root. Production timer/thread behavior is checked separately from directly invoking the checkpoint method.

## Checks

Locked restore and Release build with warnings as errors passed with 0 warnings/errors. Focused `--recovery` passed with exit `0`:

- The real dispatcher timer produced a checkpoint while the project remained dirty. The test runs Avalonia's dispatcher event loop; merely calling `RunJobs()` in a wall-clock polling loop did not drive platform timers and was rejected as insufficient verification.
- A child process held an exclusive recovery lease; another process could neither list nor claim it. Killing that owned child released the lease and exposed the intact checkpoint.
- Existing original file bytes remain unchanged by autosave. Snapshotting during typing preserves one-step Undo. Recovery retains Thai text, typography, accepted source/links, a transparent Clean patch and owner/automatic Story context.
- Existing-checkpoint replacement failure and cancellation retain the previous bytes. An unwritable storage location reports an error without clearing work.
- Recovered content starts dirty, stays leased and clears its copy after a successful explicit Save. Notes-only documents recover too.
- Old-document writing/cleanup cannot delete a newer document's checkpoint. Discard waits for its active writer. The real close/Discard path waits before closing and leaves no obsolete copy.
- Cancelled restore and corrupt data preserve the open document and recovery file. Deleting one abandoned copy preserves both the active document's copy and the original project. Candidate paths reject traversal and skip reparse entries.

The initial compile exposed Avalonia's requirement for an actual public parameterless constructor; that constructor was retained alongside the injected storage-root overload. The locked-file test also confirmed Windows can report `UnauthorizedAccessException` for replacement failure, and the expected-error assertion handles it alongside `IOException`.

Inspected `artifacts/smoke/recovery/recovery-startup.png` at 1100 × 650: recovery entries, bilingual actions and the original-file/save warning fit the native modal. Full smoke passed with exit `0`, including recovery, guided flow/retranslation, real local detection/OCR, controlled Google/context contracts, mask/Clean ownership, project/PNG/ZIP, typography/history and compact UI. Optional actual LaMa inference was skipped. A final focused run also covers ignoring non-session directories (including an all-zero ID); no unexpected local files are treated as recovery copies. Evidence remains in `artifacts/recovery-build.log`, `recovery-focused.log` / `.exit` and `recovery-full.log` / `.exit`.

```powershell
$buildRoot = 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-recovery-20261115'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" --recovery artifacts/smoke/recovery
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/06.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" artifacts/smoke/recovery-full/workspace.png
```

Logs and exit files remain ignored under `artifacts/recovery-*`. Tests use temporary data and isolated credentials; no Google inference is requested. Native owner acceptance, live Google quality, mixed-DPI and Narrator remain separate. This build is isolated from the running app; package implementation follows this commit.
