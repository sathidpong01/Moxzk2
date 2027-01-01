# Avalonia version and packaging

The Windows application is named **Moxzk** and the stable Avalonia release line starts at **3.0.0**. Python projects/settings are outside its compatibility contract. Current `.moxzk` format and supported readers are documented in [PROJECT_FORMAT.md](PROJECT_FORMAT.md).

## One release number

`Directory.Build.props` owns the SemVer release number. Use a patch for compatible fixes, a minor version for compatible features, and a major version for a breaking supported application/data contract. Do not maintain a second number in an installer or CI file.

`packaging/build.ps1` requires full Git history and derives the build number from `git rev-list --count HEAD`. For build N:

- Display version: `3.0.0+build.N`.
- Windows numeric file version: `3.0.0.N` (each component must fit 0–65535).
- Informational version: display version plus `.g<commit>` and `.dirty` for an uncommitted tree.
- ZIP/installer names include the display version, `win-x64`, and `-dirty` when applicable. `package.json` records the full source commit and payload/artifact hashes.

Distribution should use a committed tree. A dirty local build is clearly labelled for diagnosis. A docs-only follow-up commit does not change an existing package's recorded source revision.

## Windows package boundary

The self-contained `win-x64` publish includes .NET, application/native libraries, bundled Latin OCR models, LICENSE and third-party notices. Local Auto's additional multilingual models (~85 MiB for all pairs/classifier) download separately into per-user data; the embedded catalog contains only source/size/hash metadata. It is not trimmed or combined into one executable. Detector and optional LaMa models retain their existing verified on-demand download paths; Google translation still needs the owner's API key/access and network. No credential, settings file, owner image, test driver or smoke artifact belongs in the ZIP/installer.

Optional CUDA support is an on-demand per-user add-on, not part of this payload or a GPU NuGet dependency. The same executable provides an isolated non-UI GPU worker role, so a self-contained package needs no separate runtime/worker installation. Downloaded native CUDA/cuDNN/ONNX GPU files and receipts remain under application data and must not be copied into publish output. See [optional GPU](verification/optional-gpu.md).

The Inno Setup identity is `{AC2149F5-D45C-4A62-95FA-58B403E69623}`. Setup, Installed apps and the Start menu show **Moxzk**. The default per-user folder `%LOCALAPPDATA%/Programs/Moxzk Avalonia` supports in-place upgrades from the earlier preview. Setup replaces the earlier Start menu shortcut. Uninstall preserves saved projects and `%LOCALAPPDATA%/Moxzk/Avalonia` settings, models and recovery files. The portable ZIP uses the same application data location.

Setup asks Windows to close applications using the installed EXE and DLL files. It cleans obsolete binaries only for an upgrade to the registered folder. The interactive setup wizard displays the concise Thai summary in `packaging/installer-license-th.txt` while shipping the full `LICENSE` and `THIRD_PARTY_NOTICES.md` inside `{app}`. The optional desktop shortcut starts unchecked. Silent installation skips the post-install launch. The per-user project handler registers both `.mzk` and `.moxzk` with Open With and leaves an existing different handler in place. Uninstall removes the Moxzk project handler and clears extension defaults only when they still point to it.

Builds are unsigned Windows packages. Signing, clean-VM acceptance, distribution and a public GitHub release are separate work; the CI workflow uploads repository workflow artifacts and never creates a public release.

## Required gates

For local runnable builds, use `scripts/build.ps1`. It derives the same Git-based version metadata and keeps one verified copy at `artifacts/build/latest`. New builds are staged and validated before replacement; recognized old local build outputs are cleaned only afterward. `-CleanOnly` validates the current payload before cleanup, and `-WhatIf` is read-only. This local command does not create an installer or publish a release. `scripts/dev.ps1` uses its explicit `-SkipTests` path for quick runs with the local key.

Run `packaging/build.ps1` using the pinned SDK and Inno Setup. It checks the release identity, performs locked restore, builds Release with warnings as errors, creates a public processing fixture, runs the full headless smoke suite, and publishes both application and test driver. It then verifies native version metadata and writes ZIP, installer, `package.json` and `SHA256SUMS.txt`.

Run `packaging/verify-package.ps1` against the result. It refuses to overwrite an existing Avalonia installation or Start menu shortcut, checks ZIP/installed hashes, installs into a unique temporary directory, opens/closes the actual Windows app, drives project/export/OCR/Thai checks against a copied installed payload, uninstalls, and compares application data before/after uninstall. Test drivers/evidence stay outside the distributed files.

`.github/workflows/windows-preview.yml` runs these gates on Windows using pinned actions, full history and the SDK in `global.json`. Inno Setup 6.7.4 is downloaded from the publisher with a pinned SHA-256 and verified Authenticode signature. CI results remain unverified until the workflow actually runs remotely; local checks do not establish that result.

See [package verification](verification/windows-package.md) for point-in-time evidence and remaining acceptance. Historical Python version policy remains at `09fb9e9a:docs/VERSIONING.md`.

References: [self-contained .NET deployment](https://learn.microsoft.com/en-us/dotnet/core/deploying/), [Inno per-user privileges](https://jrsoftware.org/inno-setup/documentation/topic_setup_privilegesrequired.htm), [numeric file versions](https://jrsoftware.org/inno-setup/documentation/topic_setup_versioninfoversion.htm), [AppId/uninstall identity](https://jrsoftware.org/inno-setup/documentation/topic_setup_appid.htm).
