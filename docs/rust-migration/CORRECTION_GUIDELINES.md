# Remember correction: reviewed story guidelines

18 October 2026: the reviewed-correction checkpoint is accepted on frozen
`build/native-editor-correction-stage-02`. The full migration remains unfinished;
see [PROGRESS.md](PROGRESS.md).

The owner first applies a manual correction to a rendered text object, then uses
**Remember this correction for this story** in the Story tab. The selected source,
previous translation and corrected translation form an explicit example. A
text-only request proposes one conditional Story note or one glossary entry. The
reviewer can change its destination and wording, Save it, or Cancel. Only Save
changes project metadata. Suggestions never rewrite a translation or become
automatic story facts.

## Baseline and identity

`story_generated_translation` is authoritative when present, including an empty
string. An explicitly empty baseline disables the action. Older objects without
this provenance acquire a session-only baseline from their first successful
manual translation edit. Repeated edits retain the first wording for the same
source; a changed source starts a new baseline. Opening another project clears
these session baselines. Whitespace-only changes and blank examples are ineligible.

The document resolves canonical source provenance without mutating data. Optional
malformed or ambiguous provenance disables Remember and displays the error while
normal manual editing remains available. Unused legacy and unknown fields remain
in the saved project.

## Request, review and persistence

The existing shared translation runtime/transport supplies bounded requests,
deadlines and cancellation. Correction requests bypass translation caching and
ignore image preferences. They use the selected source's matching glossary and
current confirmed Story context. The suggestion decoder requires one complete
JSON object or complete JSON fence, known fields, a valid destination and at most
1000 characters. A glossary proposal contains exactly one entry.

Qt opens the modal through its event queue after the Rust callback has returned.
This avoids nested mutable App callbacks. A proposal captures project epoch,
page, document revision, source, object, baseline, corrected text and Story
context. The current selection and pending drafts are checked before opening and
before Save. The Rust acceptance boundary independently checks the saved stamp
and current target tuple. An outdated proposal cannot write into a new project.

Acceptance validates the combined glossary, then applies one existing Story
metadata undo command. A conflicting glossary leaves both the proposal and the
editable draft available for correction. Source text, translations, AI provenance,
lettering and automatic story facts are unchanged by acceptance. Project save
uses the existing transactional manifest/page path.

## Verification contract

- Translation core: strict decoder, source evidence, provider envelopes, request
  limits, blocked results, cancellation and timeout against loopback fixtures.
- Document: stable and legacy source association, missing versus empty provenance,
  duplicate/malformed data and read-only behavior.
- App: baseline eligibility, worker cancellation, shared-service cache bypass,
  stale identity/stamp/target rejection, failed glossary acceptance atomicity and
  metadata undo preserving translations and provenance.
- Native hidden flow: actual Apply and Remember controls, editable modal Save and
  Cancel, invalid glossary draft retention, worker failure/cancel/stale, source/
  Story/selection/project changes during review, undo/redo and reopen.
- Independent development oracle:
  [verify_native_editor_correction.py](tools/verify_native_editor_correction.py)
  checks exact source/before/after/context prompts, text-only HTTP requests, saved
  metadata, unrelated fields/tables/blobs, Python reopen, SQLite integrity, source
  compositor PNG/selected ZIP and unchanged input hashes.

No real model/provider calls are required for this checkpoint. Live testing stays
restricted to Ollama `gemma4:31b-cloud` when used. Physical IME/DPI, incremental
automatic memory, retrospective translation/OCR review and the full release gates
remain separate work.

## Accepted evidence

- Translation83, Document42 and App38 release tests pass; strict Clippy and
  native C++ warnings-as-errors builds pass. App acceptance tests use actual
  document history to reject stale input and preserve data on glossary errors.
- `native-editor-correction-proof-02` passes ten terminal worker outcomes: seven
  proposals, one intentionally malformed response, one cancelled request and one
  stale source request. Ten loopback text-only HTTP requests were captured. The
  native test checks modal Save/Cancel, edited suggestions, duplicate glossary
  draft retention, source/Story/selection/project staleness, explicit-empty and
  legacy baselines, reset on reopen, and one undo per accepted guideline.
- Independent Python comparison passes exact metadata, translations, provenance,
  unrelated tables/blobs/fields, source-reader reopen, SQLite integrity and PNG/
  selected ZIP. Both owner input hashes and the synthetic inputs are unchanged.
- Actual review and invalid-draft screenshots were inspected: source/before/after,
  destination, editable wording, validation message and Save/Cancel remain visible.
- Memory regression02 plus manual Story/Search/images/Settings/owner regressions01
  pass on this same stage. The owner copy remains exactly
  `1711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb`.
- App SHA256:
  `cc4b90da178c55056a88f7918c8513dcef1248d19489d99ac1e24b80ba4c2b71`.
  Bridge SHA256:
  `babde4f945fafab22e0cb7837292e913df588ae9a3148f3da363733d31e942ee`.
  The refreshed bundle inventory verifies33 files and13 actual PE imports, with no
  Python/PySide/Shiboken runtime imports. No real model calls in this checkpoint.

The first stage/proof also passed; stage02 adds modal screenshots without changing
the App binary. Strict Clippy required the equivalent `<2^53` token-bound spelling.
Initial document test code used unavailable `as_map_mut`; checked map matching
replaced it before the successful build. No failed assertion was removed or relaxed.
