# Selected-page retranslation — 14 November 2026

The owner selected plan item 5's retranslation slice: replace every source-bearing frame's existing output on chosen pages, including manual translations, while preserving placement/style and one Undo per page. Continuous Detect → reviewed OCR → Translate remains outside this slice. Clean performance remains deferred.

## Delivered flow and ownership

▶ → **แปลใหม่ทุกกรอบ · ทับคำแปลเดิม · Google Gemini API** → choose current/all/individual pages → inspect source-frame and replacement counts → **แปลใหม่และทับคำแปลเดิม**. The ordinary translation option continues to preserve nonblank output. The new choice is appended to the existing picker, keeping the local-operation indices stable.

Both modes use the existing page-sized request, strict writable-ID validation, staged chunking, optional context and publishing flow. Source-frame enumeration is shared by queue capture and setup counts; the former duplicated empty-output enumeration is removed. A run captures its replacement scope, Google preferences and target source/output identities. Report/Stop/retry use that captured run even if a different operation is selected later.

Existing output remains intact until a whole page's validated response is ready. Replacement changes only existing lettering wording; IDs, coordinates, size, typography and stacking survive. Missing lettering is created and initially fitted through the existing path. Empty-source regions, source-less lettering and unchosen pages are excluded. Automatic page memory publishes with that page as one Undo edit; Undo/Redo never calls Google. Newer source/output edits reject old replies. Stop preserves completed pages, and deliberate retry excludes them while retaining unfinished captured work. The same model can return identical wording; retranslation does not promise a different or better result.

No additional modal confirmation, toolbar button, project format, provider, new pipeline, autosave or release identity is added. Save/reopen and export keep the existing format and overflow rules.

## Focused checks

Release build with warnings as errors and locked restore passed with zero warnings/errors. `--pages` passed with exit `0`, using controlled Google responses and isolated settings/credential targets:

- Setup replacement counts include manual wording; cancel sends no request or edit. Native focused-button Enter starts the selected operation at 1100 × 650.
- Exact source IDs include linked existing lettering, missing output and standalone source without duplicates; source-less lettering and blank source stay outside the request. All requested output remains visible while waiting; navigation does not redirect the result.
- Manual text is replaced while all existing lettering fields, unchosen pages and source-less objects remain intact. Fully translated pages can be sent again; ordinary translation stays disabled when no output is missing.
- Page/context Undo/Redo and `.moxzk` save/reopen retain exact lettering, source links and compatible memory. Each completed page is independently undoable.
- Stop does not overwrite the active unfinished page. Retry retains its original replacement request and skips completed pages after switching the picker back to ordinary translation. The report describes the captured replacement scope.
- A newer manual output edit rejects the old result and disables stale retry. Quota failure preserves previous wording and memory.
- A 65-frame page with existing owner wording spans multiple requests, publishes no partial replacement, resumes only its unfinished chunk, retains every existing lettering property, and undoes the page/context atomically. A page with no source sends nothing and remains clean.

Rendered setup/report screenshots were inspected at 1100 × 650: `artifacts/smoke/retranslation/retranslation-setup-compact.png` and `retranslation-report-compact.png`. The operation, replacement warning, page rows, start action and report fit inside the existing modal.

Full smoke passed with exit `0` on the final Release build, including the new retranslation checks, controlled Google/context contracts, real local single/multi-page detection and OCR, Clean masks/queue ownership, typography/history, file/page flows, persistence and PNG/ZIP parity. Actual optional LaMa inference was skipped because `MOXZK_CLEAN_TEST_MODEL` was not set. No live Google quota was consumed. Evidence: `artifacts/retranslation-build.log`, `retranslation-focused.log` / `.exit`, and `retranslation-full.log` / `.exit`. Graphify was refreshed after the source/test changes; AXAML, changed-document links and `git diff --check` were checked directly.

```powershell
$buildRoot = 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-retranslate-20261114'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path $buildRoot
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" --pages artifacts/smoke/retranslation
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/Users/ZAYHIII/OneDrive/Project แปล/One-night Stand Traffic/Ori/06.webp'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' "$buildRoot/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll" artifacts/smoke/retranslation-full/workspace.png
```

Logs, exit files and generated frames remain local/ignored under `artifacts/retranslation-*` and `artifacts/smoke/retranslation*/`. The isolated build does not replace the owner's running executable. Native owner acceptance, real Google-key translation/quality, Narrator and mixed-DPI remain unchecked. No benchmark, commit, push or package was requested for this slice.
