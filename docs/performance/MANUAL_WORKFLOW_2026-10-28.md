# Manual workflow repair — 28 October 2026

## Reproduction and fix

Before editing production code:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_pipeline_engine.py -k 'constructs_real or uses_real' -q
```

Both tests failed. The real detection processor raised the reported missing
`settings_page` TypeError. The real OCR processor exposed the sibling call to
nonexistent `OCRProcessor.ocr`. After passing configuration to detection, the
same regression also exposed `sort_blk_list(..., rtl=...)`, whose installed API
accepts `right_to_left`. Detection now receives the plain configuration captured
from Settings on the UI thread, including GPU selection. Both current-page and
selected-page detection use it. OCR initializes the existing processor with
plain configuration and uses its `process` API. No save format changed.

## Real workflow checks

The existing profiler now has `--manual`. It uses offscreen Qt objects and real
toolbar signals, with no computer-use tool. Live AI calls are guarded to permit
only Ollama `gemma4:31b-cloud`. Local detection uses RT-DETR, OCR uses Windows
OneOCR, and Clean uses LaMa. These are the app's vision components, not substitute
translation models. Each run copies the source inputs into its own ignored
`build/` directory and isolates settings.

```powershell
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/manual-fix-2026-10-28-toolbar-2 --pages 0 --manual
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/manual-fix-2026-10-28-selected --pages 0,2 --manual
.venv/Scripts/python.exe tools/profile_python_workflow.py --output build/manual-fix-2026-10-28-batch --pages 0
```

All three runs passed with zero failed events or logged errors. Input hashes and
owner preference fingerprints stayed unchanged. The single-page manual run
found two blocks and completed all six toolbar buttons, edit propagation,
Undo/Redo, Save As, reopen, and selected-page ZIP export. The two-page run also
asserted that both selected pages received detected blocks before repeating the
manual/editor lane. Batch completed both the first run and a warm repeat.

Single-page manual wall times (one successful observation, not a benchmark or
speedup claim; model initialization and hosted-service latency vary):

| Toolbar action | Seconds |
| --- | ---: |
| Detect | 1.643 |
| OCR | 1.235 |
| Translate | 3.472 |
| Segment | 0.139 |
| Clean | 13.451 |
| Render | 0.736 |

The translation run made one actual `gemma4:31b-cloud` request, 0.978 seconds
inside the provider call. Action times also include application work, worker
completion and event processing. Clean includes loading the local model.
No comparison with the pre-fix failing path is presented as a performance gain.

An initial manual-harness attempt failed because the batch-oriented import setup
had not installed a visible canvas image; it never dispatched Detect. The manual
lane now explicitly displays the copied image before exercising signals. This
was a harness failure, retained under `build/manual-fix-2026-10-28-toolbar`.

Local full logs, per-event timings, copied saves and rendered screenshots remain
under the three successful `build/` directories above. The compact committed
JSON evidence contains counts/timings and preservation assertions, without model
response text or credentials.

## Regression and release checks

Focused workflow/clean/export checks: **75 passed, 4 subtests passed**, 24.67s.
Additional engine/version/profiler checks after review: **17 passed**, 1.01s.
Preset regression checks default collapse, opening/closing, and visible fit/area
actions; existing preset save/apply/undo tests continue to pass.

Two independent code-review axes checked task compliance and repository
standards. The standards reviewer reproduced a missing-Git startup failure in
the initial version implementation. Source runtime now falls back to build 0000;
packaging still requires Git history. Regression tests cover both that case and
the packaged version reading embedded metadata without calling Git.

Full suite: **605 passed, 81 subtests passed**, 362.69s, exit 0. Its 26 warnings
are the existing `QFontDatabase()` deprecation in `app/ui/main_window/tools.py`.
The two additional version-boundary cases were added after full-suite collection
and passed in the 17-test focused rerun above. After committing, all three
version tests passed again against build 0039.

Packaging command `powershell -NoProfile -ExecutionPolicy Bypass -File
packaging/build.ps1` completed with exit 0. PyInstaller built the executable,
the bundle startup smoke check found the Moxzk window, and Inno Setup compiled
the installer successfully. Direct Windows version-resource inspection found
`2.1.1+build.0039` in both products, numeric `2.1.1.39`, and the bundle's actual
embedded `moxzk-version.json` contains build 39.

Artifact: `release/Moxzk-Setup-2.1.1+build.0039.exe`, 213,278,565 bytes.
SHA-256: `D1773D7E3E6479CBC9662D0902AF5E4C8502621346FF035E97E3FB5847CD5D17`.
Complete compiler/smoke output: `build/manual-fix-2026-10-28-package.log`.
The installer was not applied over the owner's running installed app.

Limits: automated offscreen checks do not judge human translation quality or
native Windows visual appearance. Other OCR providers were not all run live.
Packaged validation covers startup and version metadata, not all six inference
actions inside the installed bundle. The builder emitted optional CUDA/TensorRT
dependency warnings; installed GPU inference was not exercised in this run.
No owner save was overwritten, and no old installer/release history was renamed.
