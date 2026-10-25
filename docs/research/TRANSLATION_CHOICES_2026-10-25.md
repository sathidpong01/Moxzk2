# Right-click translation choices — 25 October 2026

Right-click Retranslate on rendered text and OCR rectangles now requests three
alternative phrasings from the selected AI model and opens a Qt selection dialog.
The dialog shows the source and existing translation. Nothing is published until
the owner selects a suggestion and confirms. Cancel, Escape, provider failure,
obsolete page inputs and navigation retain the existing text. Selection uses the
existing retranslation publication, layout and Undo/Redo paths. Page/story
retranslation and ordinary Translate retain their existing behavior.

The service supplies all current-page OCR source text and the same configured
continuity context as ordinary translation: nearby pages, glossary, story notes,
rules and available memory. Image input follows the selected engine settings.
Three copies of the selected source use the existing block-key response decoder;
the prompt identifies them as alternative drafts of one bubble. It requests
precise/natural, conversational and concise/expressive wording while preserving
meaning and story rules. The current translation is provided to discourage repetition.
Empty or duplicate drafts fail without publishing; there are no automatic retries.
Traditional providers report that an AI translator is required.

## Verification

Executed with the project's installed Python/PySide6 runtime:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_translation_choices.py tests/test_retranslation.py tests/test_retranslation_flow.py tests/test_page_result_admission.py tests/test_undo_regressions.py tests/test_translation_service.py tests/test_translation_shared_flow.py tests/test_thai_qt_translation.py tests/test_text_block_item_matching.py -q
```

Result: **59 passed, 21 subtests passed in 21.38 seconds**. This is automated test
runtime, not provider latency or a measured translation speed improvement.
Tests cover response decoding, context inclusion, unchanged source drafts/cache,
duplicate/empty responses, non-AI providers, cancellation, selection requirements,
dialog acceptance/rejection, delayed publication, Undo/Redo, navigation, provider
failure and manual edits both before and during the selection dialog.

A real Qt dialog was rendered with the compiled Thai catalog, a suggestion was
selected, and its screenshot was visually inspected. Existing translation text
remains selectable, the choice confirmation starts disabled, and all popup labels
and buttons appear in Thai. The updated catalog was compiled using the installed
`pyside6-lrelease`.

## Request cost and limits

The focused fake-provider test verifies **one translation invocation for three
drafts**, with no translation-cache reads/writes. Generating drafts still consumes
provider tokens even when selection is cancelled. No live provider request,
provider latency/quality measurement, owner project write or packaged-build test
was performed. Distinct wording depends on the model; if it returns duplicates,
the user must retry. This change introduces no save-format migration.
