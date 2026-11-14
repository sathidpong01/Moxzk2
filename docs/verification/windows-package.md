# Windows preview packaging

Date: 15 November 2026. Product: **Moxzk Avalonia 2.5.0-preview.1**, `win-x64`, unsigned development preview. See [version policy](../VERSIONING.md).

## Reproduce

On Windows with PowerShell 7, the pinned SDK and Inno Setup:

```powershell
$result = & ./packaging/build.ps1
& ./packaging/verify-package.ps1 -Manifest $result.Manifest -DriverDirectory $result.DriverDirectory
```

The build returns the public manifest, application/driver directories and logs under `artifacts/package-work/<id>`. All gates run before packaging. Test driver binaries stay outside the distributed application. Installer/ZIP hashes and every payload filename/length/hash are recorded in `package.json`; `SHA256SUMS.txt` covers the two distributable artifacts.

CI uses full history, `global.json`, locked NuGet files including the `win-x64` graph, pinned action commits, and publisher Inno Setup 6.7.4 verified by SHA-256 and Authenticode. The compiler bootstrap was executed successfully locally. The workflow has no release publishing or write permission.

The public fixture contains four generated English dialogue balloons. Its detector result is checked before use. `MOXZK_PROCESSING_TEST_IMAGE` feeds Detect/batch/guided checks independently of the optional owner-image crop tests; packaging clears the owner-image variable during smoke, then restores it. Regular local OCR still reads its own generated English fixture. No owner image is copied into artifacts intended for distribution.

## Installed payload checks

The verifier refuses an existing product uninstall key or Start menu shortcut. Installation is silent into a unique temporary directory using the same per-user identity/default settings as the normal installer. It checks every ZIP and installed payload file against the manifest, starts the actual app hidden and closes only its owned process through Windows messages.

A separate copy of the installed payload gets only the smoke driver and Avalonia.Headless adapter. Application assemblies, native libraries, runtime and OCR models are not replaced. That copy runs `.moxzk`/image/PNG/ZIP, actual local OCR and Thai layout/rendering checks through the packaged self-contained executable. Uninstall then removes the isolated installation, registration and shortcut. SHA-256 snapshots confirm application data is preserved. Verification logs/screenshots stay in a unique temporary directory, outside distributable files.

## Acceptance boundary

Local validation does not establish a remote GitHub Actions run or a clean Windows VM. The first package is unsigned. Actual Thai IME, accessibility, mixed DPI/hardware behavior, live Google account access/translation quality and owner page acceptance remain separate. Optional actual LaMa inference is not part of these package checks; Clean performance remains explicitly deferred.

## Local evidence

Host: Windows 11 Pro x64 10.0.26300, PowerShell 7.6.9, SDK 10.0.403, Avalonia 12.1.5, Inno Setup 6.7.4 (pinned bootstrap).

The initial `build.1490` dirty validation passed locked restore, Release build with zero warnings/errors, full smoke including recovery's real 30-second timer, real detector/batch/guided stages, local OCR, controlled Google, history and project/PNG/ZIP. Logs: `artifacts/package-work/bc7778226ee3423386de65b8d0646579/`. The Inno version strings contain padding; the gate trims that padding before comparing the exact selected versions. Only manifest finalization was resumed after correcting this assertion; the clean committed-source build below verifies the whole build script from the start.

Initial installer/portable verification passed at `%TEMP%/moxzk-package-check-cc2113bb960c4c3e949ec4cd22f2422b/verification.json`: all payload hashes, native startup/normal close, packaged project/OCR/Thai/export, uninstall, registration/shortcut removal and unchanged application-data SHA-256 snapshot. The smoke driver was overlaid only into a separate copy; it did not replace installed application libraries.
