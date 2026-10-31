# Rectangle Translate follow-up — 31 October 2026

The later [installed-toolbar investigation](HIDDEN_LOADING_TRANSLATE_FIX_2026-10-31.md)
identifies the immediate pre-provider guard that still blocked the owner's
session after this cache fix. The cache and output-validation repairs below
remain valid but are not the complete explanation of the installed no-op.

The owner reported that 2.2.2 still left one source bubble untranslated on
`21.webp`: seven regions, one pending translation, and six text objects.

## Reproduction and cause

The earlier acceptance invoked the Manual controller with a fresh cache and a
deterministic engine. It did not exercise the rectangle menu with an unusable
cached result. The new regression follows `MoveableRectItem.contextMenuEvent`
through its action, `RectItemController`, the main-window readiness check,
Manual workflow, the real TranslationService, and text-object restoration.

Before the cache fix, the no-cache case passed and the two cases with cached
`...` or an empty string failed: no provider call, no text object, one pending
translation. Command:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_manual_workflow_resume.py::test_rectangle_context_translate_creates_missing_layer -q
```

The cache reader accepted any source-matching cached value, including punctuation
and empty text, as a successful result. The workflow correctly treated that same
value as pending, and rendering correctly skipped it. Retrying therefore reused
the same unusable result indefinitely. A fresh provider output could also contain
only punctuation and finish without a visible error.

## Fix

- The shared cache reader returns a miss for unusable output associated with
  meaningful source. This covers single-block and whole-page callers, including
  old entries, without clearing valid cached translations or changing saves.
- TranslationService validates freshly produced dialogue translations before
  recording their input fingerprints or caching them. Unusable output raises an
  error through the existing UI error handler; it does not publish a successful
  page result. The user can retry or change models.
- Punctuation-only source still follows the existing skip policy. Valid
  single-character translations remain usable.

## Validation and limits

- The menu/cache regression changed from **2 failed, 1 passed** to **3 passed**.
- Cache and provider-output tests cover page and single-block calls, empty
  values, punctuation-only values and legacy empty cache records. The six new
  provider validation cases failed before the fix and pass afterward.
- A UI regression checks the visible error, absence of a false text object,
  retained source/pending work, released busy state, and successful retry.
- The final focused run covering Manual resume, cache behavior, the shared
  translation service, and versioning passed **50 tests in 37.01s**. A local
  full run recorded **669 passed, 81 subtests passed**, with two version-test
  failures caused by changing VERSION during that already-running test process
  (its imported constant remained 2.2.2 while runpy read 2.2.3). A fresh run of
  all three version tests passed in 0.49s. Release CI runs the complete suite
  against the immutable committed source; do not describe the mixed-version
  local run as a clean full-suite pass.
- A native Windows Qt menu probe on a temporary copy of the owner's project
  clicked the real popup action with QTest. With an unusable old cache and a
  deterministic engine, exactly one block reached the engine; text objects
  increased from six to seven and remained seven after Save/reopen. The original
  file's SHA256 remained unchanged. Result: **1 passed in 8.23s**. The opt-in
  harness is retained beside this report; copy it into `tests` to run.
- A separate live probe used the persisted Ollama configuration. It returned
  unusable output, which now raises the explicit error. That is failure-path
  evidence, not proof of a successful live translation. The screenshot's Gemini
  key/selection was not available in persisted settings, so successful Gemini
  inference remains unverified. No owner settings or project were overwritten.

These observations reproduce the reported symptom and close the demonstrated
cache/provider-output paths. They do not inspect the installed application's
in-memory cache or establish what its last Gemini response contained.

## CI follow-up

The first release CI run passed all new translation tests but failed one existing
OneOCR timeout test: an interpreter child still appeared running immediately
after the launcher exited. The full OneOCR lifecycle group passed locally
(20 tests, 6.41s), as did the exact timeout case (1.34s). Windows process
termination is asynchronous; waiting for the launcher alone does not guarantee
that its children have finished exiting at the instant the test checks them.
See Microsoft's [TerminateProcess contract](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess).

The three lifecycle assertions now wait for the already-captured children with
`psutil.wait_procs(children, timeout=2)` before asserting none remain. No sleep,
additional process killing, suppressed failure, or application behavior change
was added. A real surviving child still fails the tests after the bounded wait.
The installer is rebuilt from the follow-up commit so its Git build number
matches the source tested by CI.
