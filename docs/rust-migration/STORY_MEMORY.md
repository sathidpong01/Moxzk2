# Native explicit Story memory rebuild

Accepted checkpoint: `build/native-editor-story-memory-stage-01`, 17 October 2026.
This adds explicit **Rebuild story memory** and **Clear story memory** in the
retained Story context tab. Remember correction has an accepted separate checkpoint in
[CORRECTION_GUIDELINES.md](CORRECTION_GUIDELINES.md). Earlier-translation review
and incremental automatic memory remain open.

Rebuild reads current and unsaved canonical source blocks in project order.
Empty pages are skipped without renumbering evidence. Groups contain four source
pages, including a final partial group. The target language comes from the first
source page, matching the original flow. If no source exists, the App reports it
without starting a worker or changing existing memory.

Only source text and the owner's story notes enter extraction. Existing
translations, images and text styles do not enter this request. Selected provider
settings use the shared native transport with a bounded request size, job deadline,
cancellation and existing local Ollama startup policy. Explicit rebuild does not
enter the translation cache.

Each completed provider response must contain exactly `facts`, `scene` and
`uncertain`. Facts cite an original page number and a nonempty contiguous source
quote, compared after whitespace removal and Unicode case folding. OCR character
corrections are not inferred. Limits are12 facts per group,500 characters per
statement,1000 for scene,12 unresolved references of at most300 characters each.
Malformed responses can retry up to three times. The native path accepts one
complete plain/JSON Markdown fence, but never searches arbitrary prose for the
first JSON object or silently drops unverified facts on the last attempt. These
are intentional stricter boundaries than the permissive original extraction path.

Results remain private until every group succeeds. The App then checks project
epoch, page and document revision through the shared processing stamp. A project
switch, page navigation or any document edit discards an older result. Failure or
cancellation preserves all old records and memory.

Publication validates every stable page identity, complete source coverage,
record version, source digest, quote and recomputed memory before committing.
Per-page `image_state.story_facts`, manifest `auto_story_memory` and
`summarized_story_pages` form one bounded global undo command. Summarized keys are
stored in project order. Undo/redo does not navigate; unrelated page fields,
manual rules/notes, automatic-memory toggle, blobs and unknown values remain
intact. Clear removes generated records and memory through the same history.
Undo restores absent/nil/unknown records and their original field positions.

Persisted memory keeps the original Python `statement | Source: quote` format.
Translation request assembly still strips AI interpretations through
`memory_context`, so only verified source quotes become evidence. The memory
viewer is read-only; manual notes remain a separate authoritative input.

The App's reusable Tokio runtime now has one worker thread. This allows HTTP
connection tasks to finish cancellation cleanup while the processing worker is
idle, while retaining the transport and cache. A focused regression fails against
the previous current-thread runtime and passes the new runtime: peer closure is
observed after `execute()` returns and before any next job, then retry and a prior
cache hit both succeed.

Validation for the frozen stage:

- Translation77 / Document36 / App27 release tests and strict Clippy pass. Native
  Qt compilation uses warnings as errors. Seven Python session tests also pass.
- `native-editor-story-memory-proof-03` verifies actual Rebuild/Clear controls,
  one global undo/redo, invalid source quotes, later-group HTTP failure, cancel,
  and stale manual context. The fixture has10 pages /9 source pages in `4+4+1`.
- The independent Python oracle compares every saved fact and full memory with
  the original `story_facts` implementation, all other rows/manifest/tables,
  Python session reopen, SQLite integrity, PNG and selected ZIP. Source and seed
  hashes remain unchanged. The fixture preflight requires10 distinct restored
  page paths to catch image-reference identity collisions before the GUI run.
- Manual Story, Search, image-input, Settings and owner88 regressions01 pass on
  this same stage. The owner edited copy stays exact `1711dbf5…b4c6eb`; original
  owner project and sample image hashes remain unchanged.
- App SHA256 `c3bbf3491aef3f46cdc7e757266fb608fe5eb2ef0a8df8cb4b7b5d2b3b5f3c37`;
  Qt bridge `914d84e7161ca3e2e897e247fdde79c5a41e7fd8ba83f125165599486625ef1c`.
  Actual imports of13 PE binaries contain no Python/PySide/Shiboken names;
  all33 staged files have verified absolute-path inventories and hashes.

GUI provider proofs use deterministic loopback fixtures. The initial misconfigured
unit-test endpoint, interrupted hang, corrected fixture setup, precision assertion,
and runtime red/green history remain in [PROGRESS.md](PROGRESS.md). No real-model
quality or physical input acceptance is claimed by this checkpoint. The v3 writer
and complete migration acceptance also remain open.
