# Native manual Story context

Manual checkpoint accepted, 17 October 2026. This document covers manual translation rules,
glossary and story notes. Explicit rebuild/clear is now accepted separately in
[STORY_MEMORY.md](STORY_MEMORY.md). Incremental automatic memory, correction
suggestions and earlier-translation review remain open in the migration plan.

The retained Story context tab edits the existing manifest fields
`llm_extra_context`, `project_glossary` and `project_memory`. Apply uses the same
document revision and bounded undo history as page edits. Metadata-only undo does
not navigate to another page or dirty page snapshots. Absent fields and nil values
are restored exactly on undo; unknown manifest fields remain intact.

Glossary validation reuses the translation core parser: `source -> target`, with
an optional ` # note`, or tab-separated fields. Blank lines and comment lines are
ignored. Source terms must be unique after case folding. Unsupported controls,
duplicate metadata keys and edits exceeding the history budget fail before
document mutation. A failed Apply retains the draft and reports the error.

The native editors retain plain text and IME composition state. Pending Story
input prevents worker-result application, as paired source/translation input
already does. Applying a changed context advances the document revision so an
older translation result becomes stale. Translation context reads the current
manifest overlay, including changes that have not been saved.

Save-copy includes metadata and page changes in one SQLite transaction on the
temporary copy before publishing a new destination. It preserves image identity,
image history, unknown tables and blobs, and does not overwrite the source. This
extends the current v2 checkpoint writer; the planned canonical v3 writer remains
open and is not claimed by this change.

Validation status:

- Document32 tests and strict Clippy passed, including metadata-only history,
  mixed page/metadata undo, two-page save/reopen, nil/absence restoration and
  atomic invalid-input rejection.
- Storage12/App25 tests and strict Clippy pass. The App test confirms unsaved
  metadata reaches the next translation context and undo restores the original.
- `build/native-editor-story-stage-02` / `native-editor-story-proof-03` pass the
  actual Story widgets: hydration, invalid glossary retention, Apply/undo/redo,
  simultaneous paired-content draft, metadata-only save/reopen, synthetic IME
  preedit/cancel with no false draft, and inflight translation stale rejection.
- The independent Story oracle uses the synthetic translation fixture and a
  loopback provider. It checks a metadata-only save against all original tables,
  then runs the existing translation/save/reopen/render/export oracle. It must
  passes, including original Python session reopen and PNG/selected ZIP exports.
- Search, image-input, Settings and owner88-page regressions02 pass on the same
  frozen stage. The owner edited copy remains SHA256 `1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb`;
  original owner project and sample image hashes remain unchanged.
- The stage has33 inventoried files /13 actual PE import scans, without
  Python/PySide/Shiboken imports. App SHA256
  `6be8968826ea1e69e715bfdc062c56f39b296732b0d836ff10694ddb433e7e8a`,
  Qt bridge `61442f058cdfab33f6cb29f7f33f646a35ca918c58335c448d97a583bdcd29be`.
- Physical keyboard/IME, DPI and complete interactive acceptance remain open.
- No real provider calls are required for this manual editing slice.

Errors and their final rerun evidence are recorded in `PROGRESS.md`.

The first independent proof found a pre-existing Python session loader bug:
the SQLite loader staged `_loaded_project_glossary`/memory/toggle while the
session read cleared live settings instead. The source session now prefers the
staged values and snapshots fallback settings before clearing. Seven session
tests pass, including actual SQLite reopen with both toggle values and stale
previous-session settings. Native persistence assertions were retained.
