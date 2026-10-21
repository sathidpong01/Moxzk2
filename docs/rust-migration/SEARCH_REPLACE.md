# Native Search and Replace — 17 October 2026

The Search tab now searches canonical source/translation blocks on the current
page or throughout the story, including unsaved page snapshots. It counts each
occurrence, not just matching blocks. Click a result or the previous/next buttons
to navigate to its page, region and editor selection. Both fields can be searched
together. Literal, match-case, whole-word, regex and preserve-case options are
connected to the actual operations. The default scope is the whole story, as in
the source application; the default field is translation.

Replace changes the selected occurrence; Replace All prepares every affected
page and lettering update before publishing one document undo command. Source
replacement preserves translation and lettering. Translation replacement changes
canonical translation plus associated rich HTML and partial-outline positions.
Insertion inherits the first matched character's format; other styles, geometry,
AI baselines, unknown project data and unrendered regions remain intact. The
existing tagged-outline encoder is shared with ordinary content edits.

Search results carry the current document revision, project epoch and result
generation. An intervening edit or different project rejects stale navigation/
replacement. Pending source/translation edits pass through the existing commit
guard before searching or replacing. A 250 ms timer updates live queries without
rendering pages for each match. Invalid patterns and replacements appear as
errors; they are not silently converted to empty result sets.

## Native boundary and compatibility

The Qt boundary supplies QRegularExpression and QTextDocument operations; Rust
owns canonical page iteration, scope, revision checks, replacement preparation
and document history. No regex dependency or Python runtime was added. Matching
uses Qt's PCRE2 engine with explicit execution limits. Common retained Python
patterns and replacement syntax are checked against the source helpers; this
is not a claim of complete equivalence between the two regex dialects.

Literal whole-word boundaries use Unicode letters, numbers and underscore,
matching the source rule rather than Thai dictionary segmentation. Empty matches
are skipped. Replacement accepts `$1`, `$&`, `${name}`, `$$`, Python numbered/
named groups and replacement escapes. Invalid groups/escapes are rejected even
when the pattern has no hits. Preserve-case applies consistently to plain and
rich text. Offsets at the native seam are UTF-16, including matches after emoji;
the source HTML helper's codepoint-to-Qt offset bug is not reproduced.

Canonical translation may differ from its rendered text only in layout
whitespace. The helper maps those spans before rich edits or navigation and
rejects different non-whitespace content. It never flattens an unmatched rich
item or creates new lettering for a canonical-only region.

Bounds are explicit: 4096-byte App query, 1 MiB per text/replacement, 10000
matches and 7 MiB serialized App results; a native request/output also has a
bounded buffer. The document retains its existing 1 MiB aggregate undo budget
and 256-command limit. Oversized work fails before applying the batch instead
of dropping results or partially editing pages. Whole-project latency under
concurrent processing still needs the release benchmark.

## Evidence and failures

Document30 tests and strict Clippy cover multipage staging, one undo/redo,
save/reopen, malformed later targets, stale values, duplicates, history budget,
AI/manual provenance and unknown fields. App24/Qt-services5 tests and strict
Clippy pass, including the final Document check after map-entry cleanup.
The native GUI self-test uses a two-page source-generated fixture with ten
case-insensitive source/target occurrences and a bold/italic item containing an
emoji and two partial outlines. Six case-sensitive regex replacements produce
one undo command. An independent Python oracle verifies exact saved HTML,
outline tags/positions, all unrelated values/tables/blobs, original reader/session
reopen, SQLite integrity, PNG and selected ZIP output. Final search-stage-04 /
proof04 also verifies current-page scope, both-field results and navigation
after emoji. Image, Settings and owner88 regressions02 pass on the same stage.

`search-cases.json` records23 additional native cases, including expected errors;
the independent oracle compares17 successful cases with the source pattern
helpers or UTF-16-aware Qt edits. It also verifies visible bounded-regex failure
without running an unbounded catastrophic expression in Python.

Failures retained during development:

- The initial document test set an AI baseline before admitting a new manual
  item, violating an existing invariant. It now admits the valid manual item,
  then seeds the loaded-data baseline for the search test. Validation stayed.
- Strict Clippy requested BTreeMap entry admission; it was fixed without lint
  suppression. An initial locked document check also required the prior image
  dependency's lockfile update, completed offline with cached dependencies.
- Native compilation rejected QVariant scope/field values in JSON; explicit
  string conversion fixes the options boundary.
- Native probe01 rejected a valid terminal zero-length regex result. In Qt
  6.11.2, advancing that iterator prefetches beyond the subject. The helper now
  skips a terminal empty result before advancing; real execution failures still
  propagate. This follows the [exact Qt source](https://github.com/qt/qtbase/blob/v6.11.2/src/corelib/text/qregularexpression.cpp#L1033).
- Proof02 passed native GUI assertions but failed the independent saved-data
  check: outlines had lost their tagged record representation. Reusing the
  existing `stored_outlines` encoder fixes the persisted format; proof03 reruns
  the complete GUI/reader/export check successfully.

Exact stages, hashes, regressions and remaining acceptance work are recorded in
[PROGRESS.md](PROGRESS.md). Search does not implement the pending Story context,
OCR review, physical input, GPU, installer or v3 project-format gates.
