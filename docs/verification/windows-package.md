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

### Committed-source deliverable

The complete build script and installer verifier passed again from clean commit `4e01def0b79466426f9553ae6d1bc843534d7b94`, with `dirty: false` in the manifest. Native application file version is `2.5.0.1491`, informational version `2.5.0-preview.1+build.1491.g4e01def0`, and installer product version `2.5.0-preview.1+build.1491`. Locked restore, Release/warnings-as-errors, the full smoke suite, both self-contained publishes, package hashes, actual native startup/normal close, packaged OCR/Thai/project/export, uninstall and application-data preservation all passed. Inno Setup 6.7.4 is also installed at this machine's existing permanent compiler location, `%LOCALAPPDATA%/Programs/Inno Setup 6`.

- Build/publish/smoke/installer logs: `artifacts/package-work/7c576d313b204ebeb099f54c3ec24eaf/`.
- Installed verification and install/uninstall/probe logs: `%TEMP%/moxzk-package-check-268dbf6bb3404810a29e0b09523687a3/`.
- Deliverables/manifest/checksums: `artifacts/packages/Moxzk-Avalonia-2.5.0-preview.1+build.1491-win-x64/`.

| Artifact | Bytes | SHA-256 |
|---|---:|---|
| `Moxzk-Avalonia-2.5.0-preview.1+build.1491-win-x64.zip` | 94785880 | `01E721E0995D4462581B13A99D280250D4A9C7389D8B6A562936B2E6A43836A8` |
| `Moxzk-Avalonia-2.5.0-preview.1+build.1491-win-x64-Setup.exe` | 70249463 | `0CC017143D70DE55198D0592F2A0D3FD80156A65C4F0586CE9051DAE98F6266F` |

This evidence-only follow-up does not change the packaged application. Active implementation items 1–6 are delivered and committed; the acceptance boundary above and deferred Clean performance remain explicit. No public release or remote CI success is claimed.
