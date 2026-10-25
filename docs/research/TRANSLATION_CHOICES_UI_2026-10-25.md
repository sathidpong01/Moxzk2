# Compact translation-choice dialog and regeneration — 25 October 2026

The owner requested a smaller dialog, clearer separation between source/current
translation, removal of wording-style titles and a button to generate another set.
This follow-up supersedes the earlier spacious card screenshots.

The current native Qt sample measures **500 × 334 pixels** (widget capture,
excluding the operating system title bar), compared with the previous 680 × 686
sample. Source and current translation occupy separate compact reference rows;
the current translation has an accent on its left border. Each choice contains
only its number and translated text, with full-card clicking and a selection tint.
The repeated title, explanatory subtitle, style titles, Selected badge and keyboard
hint row were removed. Number keys, Enter and Escape still work.

**Translate again** remains in the same popup. It starts one background operation,
disables repeat clicks and confirmation while waiting, and keeps Cancel available.
On success the cards receive the new drafts and selection clears so the owner must
choose again. On failure the previous drafts and selection remain usable and an
inline error appears. Closing the popup cancels admission of late results. It does
not guarantee that a request already accepted by the provider stops consuming quota.

The controller supplies the existing captured page inputs and model lock for each
regeneration. The service includes the previous three suggestions in the prompt to
discourage immediate repetition. This is an instruction to the model, not a
promise of unique wording across attempts. Final publication uses the dialog's
latest drafts and the existing page-target check, layout and Undo/Redo paths.

Regeneration uses the existing GenericWorker on Qt's background pool. It cannot
use the main operation queue: that queue's finished callback is waiting for this
modal dialog to return. The UI keeps a cancellation token for the retry and ignores
late results after closure. No additional dependency or save-format change was made.

## Verification

```powershell
$env:QT_QPA_PLATFORM='offscreen'
.venv/Scripts/python.exe -m pytest tests/test_translation_choices.py tests/test_retranslation.py tests/test_retranslation_flow.py tests/test_page_result_admission.py tests/test_undo_regressions.py tests/test_translation_service.py tests/test_translation_shared_flow.py tests/test_thai_qt_translation.py -q
```

Result: **63 passed, 21 subtests passed in 21.83 seconds**. This is test-suite time,
not translation latency. Tests cover compact dimensions, reference labels not
intersecting their content, full-card/keyboard selection, long-text scrolling in
both themes, fresh-wording prompt context, asynchronous retry success, duplicate
retry prevention, provider failure, cancellation, latest-draft publication and
Undo/Redo after regeneration.

A standalone native Windows Qt run rendered both themes with the recorded live
Gemma response. It checked reference geometry and no scrolling for the short
sample, clicked a card, ran asynchronous regeneration using a local fake callback,
selected with key 3 and confirmed with Enter. Both runs passed with exit 0. The
screenshots were visually inspected with the rebuilt Thai catalog.

No new live-provider request, owner-save write, packaged-build check or full
main-window right-click check was performed in this follow-up. The screenshots
reuse the responses from [the live Gemma test](TRANSLATION_CHOICES_LIVE_2026-10-25.md).

![Actual compact Qt dialog, dark theme](TRANSLATION_CHOICES_COMPACT_2026-10-25_dark.png)

![Actual compact Qt dialog, light theme](TRANSLATION_CHOICES_COMPACT_2026-10-25_light.png)
