# Google-only translation migration — 13 November 2026

The owner authorized implementation after the [migration plan](../GOOGLE_API_MIGRATION.md), including parallel work for separate files during this task. Google Gemini Developer API replaces Ollama in the runtime; no provider selector, localhost service or fallback is retained. Existing page/context/history behavior stays in the application. This is a development checkpoint, not a release or a live-account acceptance report.

## Delivered boundary

- `Translation/GoogleApiClient.cs` replaces the Ollama client and all runtime/test callers. It uses direct stateless Interactions, `x-goog-api-key`, pinned `Api-Revision: 2026-05-20`, structured `response_format`, and bounded paginated model discovery. Redirects, automatic inference retries, JSON-repair calls, continuation and automatic model changes are disabled.
- Only completed responses without reported errors and with model-output text reach the existing semantic validator. Schema IDs/count do not replace exact application-side ID, nonblank/length and grounded-term checks. Thought/tool/nontext output cannot become lettering. A complete JSON object followed by backticks/garbage is rejected; the earlier narrow malformed-optional-memory fallback remains for complete valid translations.
- Selected-frame corrections, ordinary whole-page requests, large-page chunks, read-only existing output, serial queue/retry, source ownership, on/off automatic memory and atomic page/context Undo remain intact.
- Credentials use `Moxzk.Avalonia.GoogleApi`, with isolated test targets for temporary directories. `translation.json` now includes `Service: GoogleApi`. Legacy settings retain language and discard the Ollama model; Google load/save/delete does not access/delete the old service credential. No project-format/dependency/release-number change is required.
- The existing settings dialog, toolbar, Story and queue name Google. Native links open key creation, quota and data terms. The bounded scrolling dialog fits 1100 × 650 with key/model/language/Save/Cancel visible. Model choice is explicit; model discovery neither generates text nor proves free access. No context confirmation screen is added.

## Automated evidence

| Check | Observed result |
|---|---|
| Locked restore | Passed |
| Release build with `-warnaserror` | Passed, 0 warnings / 0 errors |
| Focused `--google-api` run | Passed, exit 0 |
| Complete smoke suite | Passed, exit 0; optional owner-image detection and actual LaMa inference skipped |
| Compact settings screenshot | Inspected at 1100 × 650; control bounds checks passed |

Focused checks cover Google destination/key-header/revision, no URI credential or server conversation ID, stateless flags, JSON schema writable IDs/count/memory mode, pagination/filtering/repeated-token rejection, blocked/incomplete/malformed/oversized replies and safe errors. They also cover Windows credential isolation/migration/rollback, selected/page/queue ownership, cancellation, pending gestures, navigation, manual edits, stale page order, Stop/retry/chunks, context carryover/switch, Undo/Redo without another request, project persistence and image export. All cloud replies are controlled fixtures: no inference quota is used.

The first focused run caught trailing-marker acceptance through the inherited optional-memory recovery. The shared parser was corrected and the focused suite reran successfully. Existing ownership/history assertions were preserved while request/response fixtures moved to Google's REST envelope.

The complete suite additionally passed local Latin OCR and its review queue, mask assistance/Clean composition and queue ownership, page/file insertion and ordering, project format/history, search, typography/Fit/overflow, outlines/font controls, selection/group movement/deletion/layers and PNG/ZIP checks. Local Markdown links (121 across 12 changed documents), well-formed XAML, absence of old runtime Ollama routes/UI and `git diff --check` passed. The independent static review found no blocking contract/credential issue; it does not replace live-account acceptance.

Build artifacts:

`C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-google-tests-20261113`

Reproduction from the repository with the local .NET SDK:

```powershell
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' restore Moxzk.slnx --locked-mode --artifacts-path 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-google-tests-20261113'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' build Moxzk.slnx -c Release --no-restore -warnaserror --artifacts-path 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-google-tests-20261113'
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-google-tests-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' --google-api artifacts/smoke/google-api
& 'C:/Users/ZAYHIII/.dotnet/dotnet.exe' 'C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-google-tests-20261113/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll' artifacts/smoke/google-api-full/full.png
```

Ignored evidence files: `artifacts/google-api-test-build.log`, `artifacts/google-api-focused.log`, `artifacts/google-api-full.log` and `artifacts/google-api-full.exit`. Screenshot: `artifacts/smoke/google-api/translation-settings.png`.

## Thinking-level follow-up

The owner requested a saved model-aware reasoning selector after asking about the initial model-default behavior. The native settings control now defaults to Low, includes Default, and offers only documented levels for the selected family. Default omits `thinking_level`; known levels are sent explicitly and unsupported pairs fail before transport. Unknown families use Default. Settings without the new field adopt Low when supported, otherwise Default. This does not change `.moxzk`, automatic context or document Undo.

Focused checks exercise supported choices and REST payloads across Hydrogen, Flash, Flash-Lite and Pro, invalid levels without network calls, preference migration/roundtrip, saved UI choices, compatible/incompatible settings/toolbar model switches, Cancel, selected-frame level routing and page/chunk/retry capture even after settings change between attempts. The compact screenshot includes the selector. Google documentation checked 13 November: [thinking support and REST field](https://aistudio.google.com/docs/thinking#thinking-levels). No live latency/quality comparison is claimed.

The final follow-up build is `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-thinking-20261113`, keeping the preceding migration build separate. Locked restore and Release build passed (0 warnings/errors); focused `--google-api` and complete smoke both passed, exit 0, after the first-model-selection correction. Optional owner-image detection and actual LaMa inference retain their existing opt-in skips. The 1100 × 650 selector screenshot was inspected and control bounds passed. Evidence files: `artifacts/google-thinking-final-restore.log`, `artifacts/google-thinking-final-build.log`, `artifacts/google-thinking-final-focused.log`, `artifacts/google-thinking-final-full.log`, `artifacts/google-thinking-final-full.exit` and `artifacts/smoke/google-thinking-final/translation-settings.png`.

## Native/live acceptance still required

1. Launch the new `bin/Moxzk.Desktop/release/Moxzk.Desktop.exe` in the artifact directory. Open translation settings, enter a Google AI Studio key, refresh models, explicitly select a supported text model/output language and save. `gemini-4-hydrogen` is the first candidate to test, not a proven quality/latency winner.
2. Translate selected source and multiple pages with automatic context on, then off. Confirm manual notes/edits survive, pages may change while waiting, and Stop/report/retry works on remaining work.
3. Undo/Redo, Save/Open and PNG/ZIP should retain the completed translations/context as before. A Google-account quota/model-access/safety error should report failure and keep existing work; do not provoke paid retries merely for acceptance.

No owner key was read, no live Google request was sent and no translation-quality/latency/free-tier entitlement claim is made. `store:false` is not an opt-out from Google's separate free-tier data-use terms. Physical Windows focus/IME, browser launching, mixed-DPI and Narrator remain outside the headless evidence. Optional owner-image detection and actual LaMa inference require their existing opt-in test switches; Clean-mask speed remains explicitly deferred.
