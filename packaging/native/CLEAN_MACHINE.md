# Offline native candidate verification

Copy the complete kit to a local directory on a disposable **x64 Windows 10
1809 or newer**, and repeat on **Windows 11**. Keep the kit outside the output
directory. Windows PowerShell 5.1 and the kit are sufficient; Python, Rust,
LLVM, Inno Setup, internet access and a live model provider are not required.
Disconnect the test machine from the network before running. The HTTP fixture
listens only on loopback and supplies deterministic translation responses.

Candidates containing `moxzk-oneocr-worker.exe` also require a locally installed
x64 Snipping Tool with OneOCR, or an existing valid Moxzk OneOCR runtime cache.
Provision Snipping Tool before disconnecting the machine. Microsoft OneOCR DLLs
and models are not distributed in the kit. Its manifest must include the
hash-checked `oneocr_fixture_image`; that Candidate runs the OneOCR UI flow too.
A missing runtime fails the test rather than skipping the retained engine.

Use a fresh Windows user/profile with no existing Moxzk Native installation.
The driver refuses the native AppId's uninstall registration in HKCU/HKLM and
their WOW6432Node views. It installs into a new directory under the specified
output, disables optional shortcut/association tasks, and uninstalls that
dedicated installation in `finally`, including after a test failure. It never
deletes projects, settings, credentials, fonts or the model cache. Bundled
models persist in `%LOCALAPPDATA%/Moxzk/models` by installer design. The signed
offline Microsoft VC++ runtime may request administrator approval and remains
installed afterward. Use a disposable VM snapshot for a complete reset.

```powershell
& 'C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe' `
  -NoProfile -ExecutionPolicy Bypass -File 'D:/Moxzk-kit/verify-clean-machine.ps1' `
  -KitDirectory 'D:/Moxzk-kit' -OutputDirectory 'D:/Moxzk-results-win11-01'
$LASTEXITCODE
```

`OutputDirectory` must not exist, and must be outside the kit. Preserve failed
output directories and choose a new name for each attempt. Run from x64 Windows
PowerShell so registry checks cover the native 64-bit view. An existing install
is a failure/precondition rejection, never authorization to remove that install.

The kit's `kit-manifest.json` uses `schema_version:1`, relative `/` paths in
`installer`, `stage_manifest`, `fixture_project`, and `fixture_image`, and a
nonempty `files` array of `{relative_path,sha256,size}`. Every referenced input,
including `tools/translation-fixture.ps1`, must appear in that inventory.
New kits also include hash-checked `manga_fixture_image` (Japanese lettering) and
`paddle_fixture_image` (English lettering). These select the corresponding OCR
smoke inputs; older manifests fall back to `fixture_image`. Use actual readable
text for recognition checks: the geometric detector fixture has no lettering
and its incidental OCR output cannot establish successful text recognition.
The stage manifest is the unmodified schema 1 output from `build.ps1`.
The translation fixture accepts `-OutputDirectory`, writes
`fixture-ready.json` containing a numeric `port`, and terminates after a
`fixture-stop` file appears in that directory. Both fixtures are synthetic;
never substitute an owner's editable original project/image.

Before executing anything, the driver validates every kit inventory hash/size,
rejects duplicate case-insensitive paths, path traversal, reserved Windows
names, alternate streams and reparse points, and checks required references.
These hashes detect a stale or damaged kit; obtain the kit from the trusted
build operator, since the manifest itself is not a digital signature.
It checks installed application/model bytes against the stage inventory and
checks the installed stage manifest against the kit copy. An existing different
model-cache file causes failure rather than being replaced. Prerequisite hashes
are covered by the pinned installer; a system-installed redistributable is not
compared as though it were an installed application file.

The native checks use the executable's actual hidden self-test CLI: base project
editing, image import, canvas, offline translation, detection, Manga OCR, Paddle
English OCR, LaMa clean and AOT clean. Every command must exit zero, produce
`result.json`, and confirm native save/reopen pixel equality, export equality
and hidden-window execution. Each gets its own new proof directory. Native
stdout/stderr, installer/uninstaller logs, exact command arguments and exit codes,
installed hashes, OS/PowerShell version and failure details are retained in
`report.json` and adjacent files. PATH is restricted to the dedicated app and
Windows during native checks; Qt plugin paths point at that app. There are no
live Gemini, Custom or Ollama requests. The fixture's Custom protocol is local.

Native self-tests verify their own invariants and save/reopen/export behavior;
they do not substitute for the development Python semantic/rendering oracle,
subjective OCR/image quality approval, kernel profiling or physical IME input.

To verify a copied kit without installing or launching the native application:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File 'D:/Moxzk-kit/verify-clean-machine.ps1' `
  -KitDirectory 'D:/Moxzk-kit' -OutputDirectory 'D:/Moxzk-kit-validation-01' `
  -ValidateOnly
```

Validation-only exits **0** after valid hashes/schema/path checks; this means
only input validation passed. A normal run exits **2** when all automated checks
and uninstall pass and manual evidence is still required. **1** means a genuine
validation, installation, native test, timeout, fixture or uninstall failure;
inspect the preserved evidence before retrying. No automated run returns G7
complete: `g7` stays `MANUAL REQUIRED`, `release_accepted:false`, and
`clean_machine_proven:false`. A developer-host run must be labeled as such.

For the release evidence, retain both independently fresh OS images/snapshot
identities, OS build and prerequisite inventory, kit SHA-256, the command and
exit code, the full output directories, and screen recordings/notes of physical
Thai/Japanese/Chinese IME composition, plus English caret and selection.
Provision the required Windows input methods before disconnecting the test
machine. For each IME, use physical keys to start, update, cancel and confirm a
composition in the canvas text editor; record the active input method, text,
caret/selection behavior, undo/redo, and a saved-copy reopen/export. Keep the
fixture input unchanged. Synthetic IME self-tests do not satisfy this check.
Separately exercise a whole
chapter through OCR/clean/translation/manual edit/save/reopen/edited-only ZIP,
capture the process tree and loaded DLL/file origins (no Python/developer paths),
run the required hardware/provider matrix, and verify upgrade/uninstall preserves
owner data using disposable copies. Legal redistribution approval and owner
acceptance remain separate gates. Attach failures and incomplete checks as
FAIL / BLOCKED / NOT RUN / MANUAL REQUIRED; never turn them into PASS because
the script ran successfully on one host.
