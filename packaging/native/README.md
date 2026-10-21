# Native Windows candidate packaging

This path packages the Rust application beside the existing Python installer.
It does not compile Rust, rebuild the bridge, download models or runtimes, or
declare G7 passed. The build operator supplies a current verified stage and an
explicit file inventory. Historical stage `provenance.json` and `imports*.txt`
are excluded. App and bridge hashes and direct PE imports are regenerated from
the selected bytes.

The Qt 6.11 runtime requires Windows 10 1809 (build 17763) or newer, including
Windows 11. The installer enforces this minimum; clean testing on both supported
Windows versions remains a release gate.

Run with PowerShell 7 or Windows PowerShell 5.1 on x64 Windows. Supply the actual
`llvm-readobj.exe` path and a new output directory. Neither an old output stage
nor a directory inside the source stage can be used.

```powershell
& packaging/native/build.ps1 `
  -SourceStage 'D:/Project/Moxzk V2/build/verified-current-stage' `
  -InputManifest 'D:/Project/Moxzk V2/build/native-input.json' `
  -OutputDirectory 'D:/Project/Moxzk V2/build/native-candidate-01' `
  -ReadObj 'D:/tools/llvm/bin/llvm-readobj.exe' `
  -Mode Candidate -Version 0.0.0
```

Add `-Iscc 'C:/Program Files (x86)/Inno Setup 6/ISCC.exe'` to compile
`MoxzkNative.iss` after staging. It writes into the new stage's `installer/`
directory. No installer or application is launched by `build.ps1`. A failed
copy/compiler leaves its new output directory for diagnosis; use another new
directory for the next attempt.

## Input manifest, schema 1

Every `files` entry requires `relative_path`, byte `size`, SHA-256 `sha256`,
`role`, and `component`. Paths use `/`, are relative to `SourceStage`, and may
not traverse directories or use reparse points, reserved Windows names, or
alternate data streams. Windows case collisions are rejected. Model entries
instead resolve relative to the explicit `ModelDirectory` and install under
`%LOCALAPPDATA%/Moxzk/models/`.

The top-level shape is below. The abbreviated `files` list is illustrative and
will fail validation until the complete current inventory is supplied.

```json
{
  "schema_version": 1,
  "runtime_flavor": "Cpu",
  "files": [
    {"relative_path":"moxzk-native-app.exe","size":123,"sha256":"64 hexadecimal digits","role":"app","component":"moxzk"},
    {"relative_path":"licenses/Moxzk-NOTICES.txt","size":123,"sha256":"64 hexadecimal digits","role":"notice","component":"moxzk"}
  ],
  "notices": [
    {
      "component":"moxzk",
      "relative_path":"licenses/Moxzk-NOTICES.txt",
      "redistribution_approved":false,
      "artifact_identity":"Exact source revision and dependency artifact identity",
      "source_url":"",
      "source_offer":"",
      "qt_replacement_instructions":""
    }
  ],
  "required_models":["detection/detector-v4-s_int8.onnx"],
  "external_models":true,
  "vc_runtime":{"required":true,"redistribution_approved":false,"sha256":"","size":0}
}
```

Roles are `app`, `worker`, `bridge`, `runtime`, `qt-plugin`, `config`, `notice`, and
`model`. The application, owned OneOCR worker and bridge names are fixed. Native DLLs are restricted
to the current runtime allowlist in `build.ps1`. The required set includes
QtCore/Gui/Widgets, qwindows, JPEG/WebP plugins, ONNX Runtime, OpenBLAS, libc++,
libunwind, and `qt.conf`. No import libraries, Python/PySide payload, development
spikes, Microsoft OneOCR binaries/models, or unknown executable paths are accepted. Each binary
and model needs a matching component notice that is present and hash checked.
Every notice must name a source URL or exact artifact identity. The source stage
may contain other development files; only the approved inventory is copied.

`runtime_flavor` selects `Cpu`, `Cuda`, or `DirectMl` (exact spelling); omitted
means `Cpu` for existing manifests. The stage manifest records the selected
flavor. All flavors require the base runtime above. `DirectMl` additionally
requires `DirectML.dll` and `onnxruntime_providers_shared.dll`. `Cuda` requires
both `onnxruntime_providers_cuda.dll` and `onnxruntime_providers_shared.dll`, plus
the complete pinned CUDA 13/cuDNN 9 native closure listed in `build.ps1`, including
the dynamically loaded cuDNN engines and NVRTC builtins. The allowlist uses exact
filenames rather than a wildcard; missing members and DLLs from another flavor
are rejected. Each added DLL still requires its own size/hash and matching
component notice. Other runtime versions require an explicit allowlist review.

Select the matching pinned ONNX Runtime bytes and artifact identity when preparing
the inventory. A flavor label and complete filenames cannot prove the DLL's
compiled providers or that inference executed GPU kernels. Actual provider
session/kernel evidence, device acceptance and redistribution approval remain
separate gates. No driver, runtime or model is downloaded by staging.

`notices` is a component-to-license/source-rights proof list. Use multiple
entries for components with multiple licenses. `artifact_identity` should pin
the source revision/archive or model version; `source_url` should identify its
upstream source. The output attaches the actual staged license SHA-256. In
`Release` mode each component requires an approved proof and a concrete
`source_offer`. Qt additionally requires usable `qt_replacement_instructions`
and corresponding source information. Copying LGPL/GPL license texts or setting
an approval boolean alone does not establish compliance. The operator must
review these actual rights and artifacts before supplying approval.

## Models and VC runtime

The native app reads detection, OCR and inpainting assets from
`%LOCALAPPDATA%/Moxzk/models/{detection,ocr,inpainting}`. List each needed model,
dictionary and tokenizer in `required_models` using paths relative to that
models directory. Match the retained runtime's exact files and hashes. Do not
infer model completeness from the executable's PE imports. The operator owns
that workflow-specific model inventory and its license approvals.

A candidate can use `external_models:true` with no bundled models. Provision
the exact listed assets separately in that cache before exercising OCR/Clean.
The candidate records this dependency explicitly. There are no automatic model
downloads. A `Release` build requires a nonempty `required_models` list with
all entries bundled and hash checked, even when `external_models` is true.
Use `-ModelDirectory` to select the approved source of those model entries.
OneOCR redistribution is excluded until its rights are established.

The MSVC Qt runtime needs Microsoft VC++ x64 runtime 14.44 or newer. The
installer checks the installed x64 registry version before copying files. If
absent, it runs only the explicitly supplied offline `vc_redist.x64.exe`, then
checks again. It never downloads a prerequisite. The Microsoft installer may
request administrator approval; the app itself installs per user. A candidate
without the artifact fails installation on a machine missing that prerequisite.
For `Release`, supply `-VcRedistPath` and the exact `vc_runtime.size` and
`sha256`, with redistribution approval. The script verifies a valid Microsoft
Authenticode signature. Existing host runtimes do not substitute for the
redistributable's distribution proof.

## Artifacts and preservation

The output contains `app/`, optional `models/` and `prerequisites/`,
`stage-manifest.json`, `package-inventory.json`, and optional `installer/`.
The stage manifest records the current app/bridge hashes, payload size/hash/role,
the selected runtime flavor, PE inspector hash, regenerated direct DLL imports (including the owned worker), model requirements, and
notice rights metadata with license hashes. Direct imports must resolve to a
selected payload or the current Windows system directory/API set. This detects
obvious missing DLLs on the build host; it cannot prove clean-machine closure,
delay-loaded dependencies or GPU provider availability. `package-inventory.json`
hashes every actual package file, including any installer, except itself.

Moxzk Native has a separate AppId, shortcuts and
`%LOCALAPPDATA%/Programs/Moxzk Native` install path. The legacy Python installer
and its default association stay available for rollback. The unchecked
association task adds a separate `Moxzk.Native.Project` Open With entry. It does
not change the current `.mxpr` default. Font imports, settings, Windows
credentials, projects and user model caches are never removed by uninstall.
Bundled models use `onlyifdoesntexist` and `uninsneveruninstall`, preserving
existing cache files. Validate existing cache hashes during the installed
workflow gate; the installer does not replace a user's different cached model.

Keep owner `.mxpr` inputs immutable and use separate save copies for native v3.
The Python application is not assumed to open v3. Installer rollback cannot
convert a project back to a legacy format. To discard a failed candidate, remove
only its explicitly created output directory; leave source stages and owner
assets untouched.

## Checks and remaining release gates

For the offline Windows 10/11 kit, see [CLEAN_MACHINE.md](CLEAN_MACHINE.md).
`verify-clean-machine.ps1` validates a hash-pinned kit, runs the installed native
workflow with a loopback translation fixture, and uninstalls its dedicated test
installation. Automated success leaves G7 `MANUAL REQUIRED`; a developer-host
run does not establish a clean-machine result.

The retained OneOCR route uses Moxzk's `moxzk-oneocr-worker.exe` (`worker` role)
in an isolated Windows job. Microsoft `oneocr.dll`, `oneocr.onemodel` and its
distinct ONNX Runtime remain excluded from the package. The application discovers
the owner's existing versioned cache or installed x64 Snipping Tool and validates
the DLL signatures. Missing or damaged local runtimes are explicit errors.

```powershell
pwsh -NoProfile -File packaging/native/selfcheck.ps1 `
  -OutputDirectory 'D:/Project/Moxzk V2/build/native-packaging-selfcheck-new'
```

This synthetic fixture checks complete inventories and rejects output reuse,
traversal, case collisions, stale hashes, Python payload/imports, unresolved
imports, missing models/notices and incomplete release rights/model inputs. It
also checks all three flavor inventories, missing provider/dynamic DLLs, mixed
flavors, stale provider hashes, unknown GPU DLLs and the worker's PE import audit.
Its fake PE reader does not execute or validate a native binary.

Both Candidate and Release manifests always say `release_accepted:false`.
Release mode is an input packaging gate. G7 still requires actual clean Windows
10 and Windows 11 installation without Python, process/DLL/file audits,
OCR/Clean/UI/save/reopen/export smoke, upgrade/uninstall and data-preservation
checks, runtime/device evidence, legal distribution review, and owner
whole-chapter acceptance. Do not infer any of those results from compilation
or the synthetic guard checks.
