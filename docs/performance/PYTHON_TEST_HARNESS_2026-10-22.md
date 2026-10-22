# Python test harness isolation and Qt teardown — 22 October 2026

## Failure reproduced

The full suite stopped at the first Gemini connection button test without a pytest summary. Gemini's UI tests alone passed (4 tests, 2 subtests), with their HTTP requests mocked. The smallest reproducer was:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_color_picker.py::ColorPickerTests::test_moxzk_caller_applies_sample_as_one_undoable_change tests/test_gemini_translation.py::GeminiConnectionButtonTests::test_button_checks_generation_without_saving_key_and_recovers_after_failure -vv -s
```

Before the teardown fix, the subprocess returned `-1073740791` (`0xC0000409`); no Python traceback was available even with `-X faulthandler`. Calling `sendPostedEvents(window, DeferredDelete)` in the color test moved the same native failure into that test's teardown, proving that the subsequent Gemini event processing was exposing deferred destruction of the earlier Moxzk window.

## Diagnosis and change

The color test hid its real Moxzk window and called `deleteLater()`, bypassing `closeEvent()` cleanup. Keeping a strong session-wide QApplication reference did not fix the reproducer. Mocking startup Ollama discovery alone did not fix it either. Those observations do not identify the exact native Qt destructor that failed.

The fixture now follows the application's close path (bypassing only the unsaved-choice dialog), processes events for 300 ms while the window wrappers are still alive, and explicitly completes deferred deletion before the test returns. Closing alone prevented the native crash but exposed delayed title-bar, Dayu popup and text-layer callbacks referring to already-deleted widgets. Startup Ollama discovery is mocked in this color test because color selection does not need network access.

The next full-suite run returned **431 passed, 85 subtests passed**, but its stderr still contained destroyed-widget tracebacks. This was not a clean acceptance result. The affected zero-delay callbacks now use Qt's existing `QTimer.singleShot(delay, context, callback)` overload: the expanding editor, popup, title bar, text layers, post-pull Ollama refresh and startup Ollama discovery expire with their owning QObject. Five native event-loop regressions queue the real component callbacks, delete the parent before delivery, then assert that `sys.excepthook` captured no exception. No stderr filtering or exception suppression was added to the application or harness.

## Persistent state isolation

`tests/conftest.py` installs isolation before test collection, including imports that capture QSettings directly:

- Organization/application QSettings constructors use temporary INI files, with fallbacks disabled. Explicit filename/format constructors and Qt's format/static APIs remain available.
- Each test gets a separate settings root and in-memory keyring entries, preventing saved Gemini fingerprints or application shutdown from changing the owner's preferences or credentials.
- LOCALAPPDATA/XDG_DATA_HOME and the default project autosave folder point to temporary test paths, including crash recovery cleanup during real closeEvent execution.

Two focused checks verify settings constructor behavior, actual INI roundtrips, keyring operations and temporary recovery/autosave paths. No owner project or image was used by the reproducer. The initial close-path diagnosis preceded recovery-path isolation and therefore may have attempted cleanup of the pre-existing default recovery file; the owner project format and saves were not written.

## Verification

```powershell
.venv/Scripts/python.exe -m pytest tests/test_harness_isolation.py tests/test_color_picker.py tests/test_gemini_translation.py::GeminiConnectionButtonTests -q
```

Initial result: **11 passed, 2 subtests passed in 3.52 seconds**, exit 0. No native crash or destroyed-widget traceback in that focused run.

Expanded check:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_project_reopen_edits.py tests/test_qt_callback_lifetimes.py tests/test_harness_isolation.py tests/test_color_picker.py tests/test_gemini_translation.py::GeminiConnectionButtonTests -q
```

Result: **18 passed, 2 subtests passed in 7.62 seconds**, exit 0.

## Selected text survives same-project reopen (B06)

`tests/test_project_reopen_edits.py` creates its own tiny image and v2 project, selects a rendered text item with a stable ID, then reopens that same save with and without a pending old-document edit. It waits beyond the 400 ms text-command debounce and checks canonical translation, rendered text, stable identity and clean state. It then makes a new manual edit, saves and reopens again. Provider discovery is mocked; no model or owner asset is used. The real window closes and drains callbacks before deferred destruction; callback exceptions are test failures.

The red check removes only the two new text-controller calls from `ImageStateController.clear_state` in memory, leaving the working tree unchanged. Both cases then fail: canonical translation becomes empty after the old selected item's editor is cleared and its pending command resolves against the reopened same-ID item. Local evidence: `build/python-plan/reproduce_reopen_clear.py` and `build/python-plan/reopen-clear-before.log`. The production fix commits old-document text and clears selected text bindings before resetting project state. Both cases pass with that ordering.

Full suite after the callback fixes: **440 passed, 85 subtests passed, 4 deprecation warnings in 240.62 seconds**, exit 0. `build/python-plan/full-suite-harness-03.log` contains stdout and stderr; inspection found no traceback, destroyed-widget error, RuntimeError or fatal Python error. The four warnings are existing `QMouseEvent.pos()` deprecations in the pan/drag tests. The focused callback tests ran against installed PySide6 **6.11.2**.

These tests exercise mocked provider calls; they do not validate live Gemini service behavior, model performance, visible Windows rendering or the owner's full chapter workflow.
