# Selected-source translation verification

5 November 2026, Windows, .NET 10.0.403 / Avalonia 12.1.5. First processing checkpoint after `ec97455b`; not an OCR/full-page/batch implementation.

## Delivered

- Direct C# Ollama Cloud model discovery and non-streamed selected-source translation, with a masked configuration modal, current model selector and output-language display. Thai is the initial output language.
- Windows Credential Manager stores the API key; bounded ordinary JSON preferences store model/language. Secrets are excluded from project files, preference JSON and user-facing HTTP failures. Forget-key is explicit. No key is displayed when reopening settings.
- Stable document/page/object targeting compares captured source and existing output. Valid replies update only output, retain current geometry/style and do not redirect selection. Navigation and other-object edits are allowed. Deleted/changed/replaced targets and cancelled operations reject replies.
- Text dragging continues if a reply arrives; publication waits for release. Output is one separate Undo edit, and Redo makes no request. Editing source never automatically translates.
- One translation at a time, cancellation, bounded HTTP replies, three-minute inference/30-second model-list deadline and sanitized errors. No retry, image upload, local model server or Python runtime.
- Saving during inference saves current content. A later accepted output remains dirty. Successful document replacement/close cancels the old operation. Translation/file status ownership is separate.

## Checks performed

Release build with warnings as errors passed with zero warnings/errors. The whole smoke executable passed after the final code change; `git diff --check` also passed.

Controlled HTTP checks cover request destination/authentication, source preservation/no image field, non-streamed output, sorted/deduplicated model names, bad credentials/permission, quota/rate limits, missing models, server/network failure, timeout classification, invalid/empty/truncated/non-object/oversized responses, invalid input and pre-cancellation. These are contract checks, not a live call or measured timeout benchmark.

Windows Credential Manager was exercised on this machine with an isolated dummy key tied to a temporary test profile. Read/write/delete passed. Locking the preferences file retained old preferences and restored the previous dummy key. The test removes its key/profile; it does not read or modify the owner's normal credential target.

Actual Avalonia Headless window checks cover off-page and other-selection completion, concurrent geometry/style edits, source/output conflicts, deletion, cancellation with a late reply, visible failure without mutation, snapshot save during inference, New/Discard during inference, missing-key configuration, settings save/cancel, secret-field masking, toolbar model persistence and clean-project state after preferences changes. A pointer-driven drag receives a reply before release, continues moving, then preserves separate translation/drag Undo steps.

The supplied WebP was imported at **2030 × 2880**. `ARE YOU AWAKE?` was manually transcribed from the image; the test supplied `ตื่นแล้วเหรอ?` as its controlled HTTP reply. It was placed in the top margin, saved/reloaded as `.moxzk` and exported as PNG, checking that embedded source image bytes and output text survived. This is not OCR recognition, model translation quality or cleanup/finished lettering. The original English artwork remains visible. The user image is not checked into Git or uploaded by this test.

Generated screenshots were visually inspected: configuration dialog and the supplied page in the workspace. They are ignored under `artifacts/smoke/`:

- `translation-settings.png`
- `translation-user-workspace.png`
- `translation-user-page.moxzk`
- `translation-user-page.png`

## Reproduce

```powershell
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
# Optional local fixture, never a secret. Without it, generated page fixtures still run.
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:/path/to/test-page.webp'
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/smoke/selected-translation.png
```

On this machine use `C:/Users/ZAYHIII/.dotnet/dotnet.exe` if the SDK is not on PATH. Smoke checks require Windows Credential Manager and use their own temporary target. No additional NuGet dependency was introduced.

## Owner-reported live check

On 5 November 2026 the owner reported entering a real API key and receiving a translation. This is evidence from the owner's manual check of the live success path, separate from the agent-run controlled-response tests. No key, model name, source dialogue or returned translation was supplied with that report; none is inferred or recorded here.

## Still unverified

Translation quality across representative pages and real service quota/error handling remain unverified. The owner report does not establish acceptance for every model or failure path. Do not put API keys in a chat, fixture or project.

Native settings keyboard/IME/screen-reader and physical mixed-DPI/input-latency acceptance remain pending. The headless input checks and real credential-store calls do not cover those surfaces. OCR/source regions, cleanup and page/project batch translation remain later work.
