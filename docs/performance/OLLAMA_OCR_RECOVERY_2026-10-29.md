# Ollama OCR recovery — 29 October 2026

## Owner example and cause

Inspected `image tester/main.mxpr` through a read-only SQLite connection, decoding
page state and the embedded original image without saving the project. In
`19.webp`, block index 1 (display row 2) has coordinates `(316, 388, 428, 590)`,
empty source text, empty translation, and no rendered translation object.
The pink overlay is selection, not evidence that Ollama recognized its text.

The page reader accepted an empty string as a completed reading. The panel
displayed it as an unexplained blank; accepting had nothing to change, while
the restore action attempted to translate empty source. Selecting a review row
also could not reliably select a crop when no canvas rectangle existed.

## Delivered behavior

- A full-page review retries each block whose original OCR and new reading are
  both empty, once using its original pixels as a crop. Selected-crop requests
  do not recursively retry. Existing page results survive crop request failure.
- Empty results display `No reading returned`; accepting an unread block points
  to a selected-crop check. The recovery button reads the selected row rather
  than sending empty source to translation.
- Row selection supplies the block for selected-crop review even without a
  canvas rectangle. After accepting readable source, the existing translation
  and Undo flow creates the box at that block's coordinates.
- The panel identifies the configured Ollama model requested for OCR and the
  translation provider selected at review time. OCR always calls Ollama;
  translation uses the existing selected-provider adapter, including Gemini.
  Thai catalog and README are updated.

## Actual provider check and latency evidence

One live request used the embedded original crop from the owner's page, with
the configured `gemma4:31b-cloud` model. It returned block index 1 as `嗯\n哈`,
an empty unmatched list and no warnings. This confirms that the actual model
can read this crop; it is not a guarantee of transcription accuracy on other
pages. The setting's connection mode was `local`, while the model's `-cloud`
suffix is treated as cloud by `OllamaConfig.is_cloud`.

The synchronous `read_with_ollama` call took **22.45 seconds, one sample**,
including model metadata validation, image encoding and the completed inference
request, excluding application startup and SQLite extraction. The timed call
returned the text above; it was not a mock or an unawaited request. This is
latency evidence, not a benchmark or speedup claim. No before/after comparison,
load isolation, repeated sampling or limiter profiling was performed. The
recovery adds one crop inference per still-empty original block and may make
full-page review take longer; that cost depends on the provider.

The separately instantiated application's persisted translation selection was
Ollama. This does not establish the selection in the owner's already-running
window, where they report using Gemini. No live Gemini translation was made.

Project SHA-256 after read-only inspection:
`cff9c4beb2004b4ae33927951780f2ab9edabdca5430700cdf08f537097e6eac`.

## Automated validation

Before the fix:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_ollama_ocr_review.py -k 'empty_ocr or selected_empty' -q
```

Two failures: empty OCR remained empty instead of using the crop result, and
the panel displayed a blank instead of `No reading returned`.

After the fix:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_ollama_ocr_review.py tests/test_ocr_review_recovery.py tests/test_thai_qt_translation.py tests/test_text_block_item_matching.py -q
```

46 passed in 19.36 seconds. Coverage includes bounded blank-crop retries,
provider failure preserving partial results, selecting an unrendered empty
block, accepting recovered source, translating and creating its box at the
original position, Undo/Redo, and a Gemini translation selection coexisting
with Ollama review. UI tests use offscreen Qt and mocked provider responses.

```powershell
.venv/Scripts/python.exe -m pytest tests/test_text_save_page_flow.py tests/test_restored_page_drag.py -q
```

3 passed in 4.80 seconds. These cover existing save/reopen and restored-text
interaction. Both suites report an existing QFontDatabase deprecation warning.
Translation catalogs compiled successfully and `git diff --check` passed.

No full-suite run, packaged build, visible desktop acceptance, live full-page
detector/inference run or live Gemini translation was performed. The owner's
project was not saved or edited. No save format or dependency changed.

## Follow-up: stale current OCR and unlocated suggestions

The owner reported row 10 still showing `40` after its actual source became
`哈`, and missing-text rows without blue boxes. A fresh read-only inspection
confirmed that the supplied project stores source `40` for block index 9,
coordinates `(1131, 2473, 1309, 2710)`. That number came from the saved OCR,
not the Ollama result. The review table retained its initial snapshot after
acceptance, while the actual block and text inspector already held the new
source. A repeated acceptance skipped the changed block and displayed a generic
no-corrections message. Two added regression assertions failed before this fix:
current OCR was stale after acceptance, and an unlocated suggestion was styled
as a blue missing-text item.

The Current OCR column now follows live source changes and Undo/Redo; its
tooltip retains the original review snapshot. Difference markers compare
against live source. Repeated acceptance explicitly reports an already-matching
reading; conflicting source edits remain protected and require another review.
Updating the existing rows preserves selection and does not request inference.

Unlocated model suggestions are gray and labelled separately from blue located
candidates. Selecting one explains that no position is known and that it may
duplicate existing dialogue. The application does not invent coordinates for
these strings. Located candidates continue to highlight normally, with pink
marking the currently selected candidate. This follow-up made no live provider
requests or owner-project writes. README and compiled Thai catalogs were updated.

Follow-up validation ran the six test files listed above together: 49 tests
passed, including the added acceptance/table, Undo/Redo, actual source-editor
signal, protected manual edit, and located/unlocated presentation assertions.
The existing QFontDatabase deprecation warnings remain. Catalog compilation and
`git diff --check` also passed. No visible desktop or packaged-app check was made.

## Follow-up: layout whitespace versus source changes

Exact string equality was still treating `嗯哈` and `嗯\n哈` as different
readings. It also rejected a real correction when the current source differed
from the review snapshot only by CJK line wrapping. A regression reproducing
that acceptance failure was run before the change.

One shared OCR comparison now drives the initial difference count, row colors,
canvas difference markers, acceptance checks and the admission of accepted
blocks to translation. It ignores layout whitespace between Chinese/Japanese
characters and repeated whitespace between words. Word boundaries in other
word runs and all non-whitespace characters are retained: `ice cream` differs
from `icecream`, `40` differs from `哈`, and `哈！` differs from `哈？`.
The original and suggested strings remain unchanged for display and storage.
Equivalent formatting is reported as already matching rather than overwritten.

Meaningful source edits, block identity, page identity and asynchronous result
guards remain in place. Accepting a real correction after a layout-only edit
records the actual current text as the Undo value, preserving its precise line
breaks. Translation can still use an accepted reading after equivalent layout
edits. No live inference or owner-project writes were needed for this change.

The same six-file regression command passed **59 tests in 28.40 seconds**,
including nine text-comparison cases, UI difference counts/colors, acceptance
after line wrapping, exact Undo restoration and translation after equivalent
layout edits. Three existing QFontDatabase warnings remain. `git diff --check`
passed. This is a correctness check; no performance improvement is claimed.
