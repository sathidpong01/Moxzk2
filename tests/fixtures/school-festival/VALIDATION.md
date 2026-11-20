# Validation — 21 November 2026

Source before this fixture change: `90c827ae`. This is point-in-time local Windows evidence, not an OCR accuracy or speed benchmark.

## Assets

- Four distinct PNGs fully decoded with Pillow. Recorded dimensions, byte lengths and SHA-256 hashes in [manifest.json](manifest.json); all fit the current 64 MB / 32-million-pixel import limits and detector aspect-ratio limit.
- Visually inspected all generated pages: two male students, school-festival dialogue, English/Chinese/Japanese, coherent panel borders, crowd chatter, signs, tones and sound effects. Easy has four regular panels; extreme has six. The medium request asked for five panels but the delivered image has four; the actual saved image is authoritative.
- Hard/extreme include outlined effects over uniforms, inverse lettering on dark areas, and unboxed text on textured backgrounds/hair. Exact dialogue, columns and placement can differ from [PROMPTS.md](PROMPTS.md).
- Originals are RGB PNGs with a black-and-white manga appearance and small channel differences; they were copied unchanged, without conversion, resampling or compression changes.

## Build and smoke

Used the pinned SDK at `C:\Users\ZAYHIII\.dotnet\dotnet.exe`; the system dotnet on PATH had no compatible SDK.

```powershell
& "$env:USERPROFILE\.dotnet\dotnet.exe" restore Moxzk.slnx --locked-mode
& "$env:USERPROFILE\.dotnet\dotnet.exe" build Moxzk.slnx -c Release --no-restore -warnaserror
& "$env:USERPROFILE\.dotnet\dotnet.exe" run --project tests/Moxzk.Smoke -c Release --no-build -- artifacts/manga-test-set-smoke/overview.png
```

Locked restore, Release build (0 warnings/errors) and full headless smoke passed, exit 0. The full run used its standard generated English artwork. It skipped optional supplied-page detection/guided checks without the image environment variable and optional native LaMa inference without its model flag. Controlled Google responses were used; no live Google-quality claim follows.

## New-page detection and test-harness boundary

Running the existing focused detection check with `MOXZK_PROCESSING_TEST_IMAGE` set to `01-easy-balloons.png` imported the actual page and found **12** bounded candidates. Reviewed the rendered detection screen in `artifacts/school-festival-easy-detection/`. This is a candidate count, not recall or correctness.

The denser page exposed a headless-test assumption: the last candidate's checkbox was outside the virtualized list. The test now calls `ScrollIntoView` before operating that checkbox, following the existing Layers test pattern. With that fix, the new page passed the review/selection, Undo/Redo, accepted-region persistence and overlay-free PNG checks before reaching the next assertion.

The new-page focused run then stopped at the existing OCR assertion requiring the word **AWAKE**. That assertion belongs to the original processing fixture; it does not measure the school-festival page's OCR quality. The entire focused run on the new page is therefore **not a pass**. Keep the original processing fixture for that automated contract, and use the workflow in [README.md](README.md) for this multilingual set.

After the one-line test fix, Release build again passed with 0 warnings/errors, and the focused detection test using the unchanged generated `artifacts/smoke/package-fixture/processing.png` passed end to end (4 detected candidates, exit 0). The full smoke run preceded the one-line test fix; the affected focused check was rerun afterward.

Graphify was refreshed after the test edit. It warned about an existing shared C# namespace node ID and skipped AXAML/non-code inputs; source inspection and executed checks provide the behavior evidence.

## Remaining checks

No full manual app session across all four pages, annotated OCR/detection scoring, comparative timings, live Google translation, or native LaMa-quality evaluation was performed for this set. Save/export checks above cover the easy page through the detection harness and the standard full-smoke fixtures. This change creates reproducible inputs and records their limits.
