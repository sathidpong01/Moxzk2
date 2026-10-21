# Automatic source checkpoints after translation

18 October 2026: implementation is under verification. No incremental native
GUI checkpoint is accepted yet. [PROGRESS.md](PROGRESS.md) records the evidence
and errors; [STORY_MEMORY.md](STORY_MEMORY.md) covers explicit Rebuild/Clear.

The Story panel's **Auto summarize pages** setting belongs to the project and
supports undo. New and older projects without this setting default to off;
explicit saved false remains off. It is separate from global LLM preferences.

A successful full-page translation can start source-memory extraction, including
a cache hit or a protected-text no-op. A selected-block request skips this step.
The translation is applied first. Extraction uses the successful translation's
target language, current manual Story notes and canonical source pages through
the translated page. It does not use translations, AI provenance, image input,
glossary or global translation rules as extraction evidence.

A meaningful source page is pending when its checkpoint is missing, has another
version or has a different digest of the trimmed, newline-joined canonical source.
Legacy/manual-protected translations can coexist with pending source pages; no
translation ownership is changed. Empty source pages are skipped while cited page
numbers keep their original project positions. Ordinary updates wait for four
pending source pages. The core planner also supports flushing a final partial
group for the later retained batch/retranslation flows.

Each owned worker extracts one group. The App validates its project/page/revision
stamp, publishes the group's records as one global undo command, then starts the
next group with the new stamp. A later failure, Cancel or stale result keeps the
completed translation and every earlier committed group. Pending pages are tried
again after another eligible translation. This differs from explicit Rebuild,
which replaces all observations only after the whole job succeeds.

Subset publication validates incoming identities, digests and source quotes before
changing anything. Records outside the group remain untouched. Current records
contribute to generated memory and summarized page identities; stale/future records
remain saved but do not contribute. Malformed current evidence is reported as an
error. Unknown fields, including those inside updated record maps, are retained.
An extraction with no facts still records its digest so the same source is not
requested repeatedly.

The incremental provider path shares explicit Rebuild's bounds, strict schema,
quote validation, retries, cancellation and text-only transport. It bypasses
translation caching. Memory errors appear separately in the status text so the
owner can see that translation was retained and which source work remains pending.

Verification uses the independent development oracle
[verify_native_editor_story_incremental.py](tools/verify_native_editor_story_incremental.py).
Its synthetic project has10 pages,9 meaningful source pages and40 protected manual
translations. Expected ordinary groups are original pages `1,3,4,5` and `6,7,8,9`;
page10 waits. All HTTP requests must therefore be source-only extraction, with
zero translation requests. Partial saved copies are compared with original Python
records/digests/memory, unrelated fields/tables/blobs, original session reopen,
SQLite integrity and source compositor PNG/selected ZIP. Both real owner input
hashes must remain unchanged.

The current-page flow does not establish retained multi-page retranslation/final
tail flushing, retrospective translation/OCR review, physical input or full release
acceptance. Real model testing remains restricted to Ollama `gemma4:31b-cloud`.
