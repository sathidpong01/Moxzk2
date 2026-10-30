# Manual translation and project resume — 30–31 October 2026

Release: **2.2.2**, compatible fixes on the existing Python/PySide application and v2 `.mxpr` format.

## Delivered behaviour

- Manual Translate sends only missing or stale source. Existing translations and their text styles remain intact; explicit Retranslate still replaces the requested page/block. A current-page request ignores other selected pages.
- Translation creates missing text objects, including on partly rendered pages. Usable saved translations can restore their text objects without provider validation or an AI call. Repeating this operation does not duplicate text objects.
- OCR review uses pending work on TextBlocks rather than an ephemeral list of text differences. A matching reading can proceed to translation without a second acceptance. Accepted corrections survive another review, navigation and Save/reopen.
- Source changes update both the live block and its saved counterpart. Existing translations receive an input fingerprint before source edits, so an unchanged legacy translation is preserved and an edited source becomes pending.
- Toolbar, rectangle context menu and OCR panel use content readiness: source availability, usable translations, existing text objects, masks and active work. The toolbar reports scope and counts; disabled actions explain why. Repair strokes do not enable Clean.
- Project mode and reuse-existing-regions preference are captured with the save snapshot. Workers and busy state are not saved. Old files without workflow metadata still open; loading establishes a clean baseline.
- Completed manual translation is rendered and undoable before an optional Story memory request starts. The memory request no longer holds the translated text off the canvas. Background-page completion receives its own originating-page Undo command.
- Translation/restore Undo uses page lifetimes and restores blocks, text layout and detection rectangles without changing artwork or patches.
- Added OCR suggestions are source previews, not completed translations. Their Add/Undo command resolves object IDs and originating page lifetimes, including after translation restores block instances or navigation changes the visible page.

The design is smaller than a stored workflow queue: accepted source already belongs to the TextBlock. A source/target fingerprint and the existing saved content determine pending work. No second page model, workflow engine, provider or dependency was introduced.

## Owner-project acceptance

Ran the opt-in [owner acceptance harness](../plans/manual-flow-2026-10-30/owner_acceptance.py.txt) against a temporary copy of `image tester/main.mxpr`, using the native Windows Qt platform and isolated settings/credentials. The harness blocks live provider construction.

- 21 pages; the saved current page is `21.webp`, index 19.
- Initial page: 7 source blocks, 6 usable translations and 6 text objects. The seventh saved translation was only `...`. This corrects the initial planning assumption that seven nonempty translations meant seven usable translations.
- Normal Translate submitted **one block** to a deterministic translation stand-in and created the seventh text object. The six existing translations were retained.
- Removing one usable text layer in the copy and invoking Translate again restored it with **zero additional translation requests**.
- Save/reopen retained all seven text objects and Manual mode. The other 20 pages' source/translation/object IDs/text layouts were unchanged. The original project hash was unchanged.
- There were **zero live AI requests** in this acceptance. This verifies application flow and persistence, not model translation quality.
- Native widget rendering was inspected. The local screenshot contains owner artwork and is retained only under ignored `release/validation/manual-flow-2026-10-30/`; it is not included in the commit.

## Validation evidence

The four planning probes were first observed failing. They are now permanent regression tests in `tests/test_manual_workflow_resume.py`, with additional coverage for partial pages, input fingerprints, rereview/reopen, exact current-page scope, busy controls, and rendering before Story memory.

The Story-memory regression was separately observed red: no text object existed when the memory request started. It passed after moving visible completion and Undo before that optional request.

The full suite passed **654 tests and 81 subtests**, with 25 existing `QFontDatabase()` deprecation warnings, in 476.89 seconds. Subsequent checks of source-preview creation and Add/Undo identity passed **55 tests** across manual/OCR/Undo/group/save flows, with 15 instances of the same warning, in 61.92 seconds. The new origin/lifetime and source-preview Undo cases passed separately: **2 tests**, 3.36 seconds. Packaging results are recorded in the local release validation log and final delivery. Focused follow-up command after the Story-memory correction:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_manual_workflow_resume.py::test_manual_text_is_visible_and_undoable_before_story_memory tests/test_manual_workflow_resume.py tests/test_translation_choices.py tests/test_translation_rules.py tests/test_page_result_admission.py -q --tb=short
```

Result: **49 passed, 8 subtests passed**, 18.29 seconds. The explicit memory test is also selected by its module, so this command executes it twice; these are executions, not 49 unique tests. A previous focused UI/save/undo/translation/catalog group passed **41 tests and 19 subtests** before that additional correction.

The first broad run exposed incomplete test fixtures for the larger render/Undo interface and a nondeterministic Story-memory setting in the new fixture. Fixtures now specify their state and block live provider construction. The original production tests were retained, including cancellation, stale results and owner edits; restored widgets are looked up by persistent identity after Undo rather than holding an obsolete widget reference.

## Observed local timings

[Raw native-Windows results](../performance/manual-flow-2026-10-30/owner-copy-results.json) include 15 warmed readiness-refresh samples and a separate untimed profile.

| Operation | Observed time |
| --- | ---: |
| Fill pending block and create text object, deterministic provider | 654.25 ms, one run |
| Restore usable saved translation's missing text object | 7.18 ms, one run |
| Capture project snapshot | 10.08 ms, one run |
| Write copied 21-page project | 1,184.06 ms, one run |
| Reopen copied project, synchronous test navigation | 371.97 ms, one run |
| Readiness refresh, median of 15 warmed calls | 0.40 ms |

These are local observations, not before/after benchmarks, latency guarantees or speedup claims. Rendering/first-use font work is part of the repair timing; provider/network latency is absent. Reopen timing excludes the subsequent explicit wait and screenshot rendering. Profiling was outside the measured refresh loop and showed local readiness/tooltip work, not model/network work. The machine had other activity; a nearby CPU sample was 87% on a six-core Ryzen 5 3500, so the single-run timings are not isolated hardware measurements. Existing benchmark tools remain available for comparative save/pipeline work.

## Limits and release handling

Live Gemini/Ollama inference and human translation quality were not tested. The native owner-copy acceptance uses stand-ins and preserves the original. Unaccepted OCR suggestions remain temporary, as scoped in the plan. Clean readiness follows actual mask availability; legacy projects are not assigned invented completed-stage flags.

The owner subsequently requested build, commit, push and shutdown. Build uses `packaging/build.ps1` after the source commit, so the binary and installer identity match that commit's Git-derived build count. Local installer and bundle-smoke evidence are retained under ignored `release/validation/`; owner projects and pre-existing graph/image changes are excluded from the commit.
