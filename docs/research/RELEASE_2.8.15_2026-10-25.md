# Moxzk 2.8.15 release — 25 October 2026

## Included changes

Right-click retranslation now offers three AI drafts in a compact dialog, with
separate source/current reference rows and a Translate again action. The latest
selected draft is applied through the existing page-target checks and Undo/Redo.
Regeneration runs without blocking the modal dialog and keeps previous choices
when the provider fails. English/Thai text and the user guide were updated.

The application version, default build version, Inno Setup version and README
build example are all 2.8.15.

## Build evidence

Executed the existing release script:

```powershell
.\packaging\build.ps1 -Version 2.8.15
```

PyInstaller and Inno Setup completed successfully. The existing bundled startup
smoke check reported `Bundle smoke test passed. Window title: Moxzk`.

- Installer: `release/Moxzk-Setup-2.8.15.exe`
- Size: 213,273,891 bytes.
- SHA-256: `63229bb4903dc45caf3db4c568e1fc608611baa025e2a125da0df2d6d901249e`.
- Current portable bundle: `dist/Moxzk/Moxzk.exe`.
- The embedded Python archive contains `app.ui.translation_choices`,
  `app.thread_worker`, `modules.translation.service` and version `2.8.15`.
- The bundled compiled Thai catalog exactly matches the source catalog file.
- Build log retained locally in `build/release-2.8.15/build.log`.

PyInstaller reported unresolved optional CUDA/TensorRT DLL dependencies. Startup
passed; this is not validation of every packaged OCR/GPU processing path. The
project's CUDA runtime downloader already references CUDA 13, but runtime download
and GPU inference were not exercised for this release.

## Test evidence

The first full suite run reported 600 passed and one failed shortcut test. The
new test sent a key before Qt had confirmed window activation. Its setup now uses
the same modal execution as the real dialog and waits for window activation.
Only the test changed after packaging; application files did not change.

Final full suite (`QT_QPA_PLATFORM=offscreen`, `python -m pytest tests -q`):
**601 passed, 81 subtests passed, 26 warnings in 372.95 seconds**, exit 0.
Warnings were the existing `QFontDatabase()` deprecation in `tools.py`.
The focused shortcut test also passed with an explicit assertion of the modal
Accepted result. Logs are retained in `build/release-2.8.15/tests-final.log`;
the earlier failed run is retained as `tests.log`.

## Cleanup

The previous `release/Moxzk-Setup-2.8.14.exe` and PyInstaller's `build/moxzk`
intermediates were moved out of the active project into:

```text
D:\Project\Moxzk Build Archive 2026-10-25\Moxzk-Setup-2.8.14.exe
D:\Project\Moxzk Build Archive 2026-10-25\packaging-intermediates-2.8.15
```

Both old paths are absent from the project and release contains only 2.8.15.
The attempted delete command was rejected by the execution safety policy with
`blocked by policy`; no deletion occurred. The reversible archive move succeeded.
It tidies the project but does not reclaim disk space. Build/test logs and older
research evidence remain available; owner saves and source images were not part
of cleanup. Pre-existing graph changes and image-fixture deletions are excluded
from this release commit.

The installer was built locally; an in-place installation/upgrade and complete
packaged translation/OCR/GPU workflows were not performed. The live Gemma request
and native popup checks are recorded separately in the translation-choice reports.
