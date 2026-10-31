# Installed toolbar Translate no-op — 31 October 2026

The owner installed 2.2.3+build.0045 and still observed an enabled toolbar
Translate button that did nothing on a page with seven regions, six text
objects, and one pending translation. The cache fix addressed a real failure
path, but did not explain this installed application's immediate no-op.

## Observe the installed application

A fresh toolbar test using the real worker and deterministic provider passed.
A native Qt toolbar test on a consistent SQLite backup of the latest recovery
project also passed: one block submitted, seven text objects. These results
contradicted the premise that a missing text object or failed provider response
was the first failure in the owner's current session.

Computer Use reproduced the no-op in the owner's running installed app. A
temporary diagnostic wrapper then captured only busy flags and code locations,
without source text or credentials. The observed state was:

```json
{
  "retranslation": false,
  "batch": false,
  "queue_busy": false,
  "queued": 0,
  "model_active": 0,
  "current_cancelled": false,
  "review_reading": false,
  "review_translating": false,
  "loading_visible": true,
  "loading_hidden": true
}
```

The toolbar readiness code used `not loading.isHidden()` and correctly enabled
Translate. ManualWorkflowController instead used `loading.isVisible()` and
returned at lines 382–383 of the shipped module. The trace never reached
translator validation, request preparation, or a provider. No exception occurred.
This is an observation of this installed toolbar state; it does not claim that
all Qt widgets or toolbar configurations report these values.

## Fix and actual acceptance

All application translation, story review, and correction busy gates now use
the same explicit hidden state already used by workflow readiness. Explicitly
showing loading still prevents concurrent work even if its parent is hidden.
No new operation-state framework or project-format change was introduced.

The toolbar regression simulates the exact observed visibility/hidden pair and
clicks the actual button through the real worker and TranslationService. Before
the fix: **1 failed, 1 passed**; after the fix: **2 passed**. Another regression
ensures an explicitly shown loading widget still blocks a second translation.

For live acceptance, a temporary compatibility override made the installed
application's visibility guard follow the explicit hidden state. Clicking the
same toolbar button then completed with the already-selected real Gemini 3.8
Flash provider, yielding:

```json
{"blocks": 7, "text_objects": 7, "pending": 0, "model_active": 0}
```

No provider or key was changed. The diagnostic wrapper and exception hook were
removed and instrumentation detached. The temporary visibility compatibility
override remains only in that process so the owner can continue working; a
restart removes it. The 2.2.4 installer contains the permanent source fix.
The live project was neither reloaded nor programmatically saved. The owner was
asked to save the successful translation before closing to install the update.

The recovery backup, runtime flags, trace and live success record remain local
under `release/validation/context-2026-10-31/`. Owner project data, images and
credentials are excluded from Git. The opt-in recovery-copy probe is retained
beside this report as text, outside default test collection.

## Release validation

The release also includes the bounded process-exit assertions documented in
[the first CI follow-up](CONTEXT_TRANSLATE_FIX_2026-10-31.md#ci-follow-up).
The previous local and first CI run are not reported as clean full-suite passes.
The final build must use the same commit as the fresh release CI run.
The focused final checks passed **95 tests and 29 subtests in 60.62s**, covering
Manual resume and toolbar clicks, explicit retranslation, page-result admission,
translation choices/rules, OneOCR process cleanup and version identity.
The subsequent local full run passed **674 tests and 81 subtests** and exposed
one remaining test double in `test_story_memory_rebuild.py` that still exposed
only `isVisible`. That double now implements the `isHidden` contract used by the
application. This follow-up changes tests/documentation only; the real-app fix
and release number remain 2.2.4, with a new Git build identity.
