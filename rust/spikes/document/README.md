# Native persisted document edit checkpoint

`DocumentPage` opens a read-only project with one lazy current page. Edits address
saved rendered text by `object_id`, validate the complete field set before
mutation, and retain bounded before/after field deltas for undo/redo. It does not
clone project images or infer a one-to-one link to OCR TextBlocks. Save-copy uses
the existing storage transaction/no-clobber publication for every dirty page;
the input is never saved. Navigating keeps only edited page snapshots, keyed by
the original stable stored page key. Undo/redo returns to the affected page.

Geometry fields include position/origin, rotation, scale and width. Existing
plain-text font/color/bold/italic/underline/spacing fields are supported. Rich HTML
style changes explicitly require the retained Qt formatting path; metadata-only
changes must not be presented as visible style edits. Unknown values, IDs, blobs,
page history, TextBlocks and unrelated rows/tables remain preserved.

```powershell
& rust/spikes/document/check.ps1
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_document.py --binary rust/spikes/document/target/release/moxzk-document-spike.exe --project 'image tester/Kiwi bubble tea.mxpr' --output build/native-document-new --qt-binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe
```

The existing owner file passed edit→undo→redo→save-copy→native/Python reopen,
exact unchanged tables/assets/other pages, malformed-operation atomicity and
native versus Python full-page pixels for geometry and generated plain styles.
Evidence: ignored `build/native-document-proof-02/report.json`. Owner SHA-256 is
unchanged:88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5.
Two Rust tests, strict Clippy/release and the synthetic persisted-project Python
test pass. Python and PySide are development oracles only.

The first exact row comparison found a1ULP coordinate drift in default JSON float
parsing. `serde_json` float_roundtrip now preserves binary64 values; assertions
remain exact and the failed copy is retained under `native-document-proof-01`.
The Python fixture also initially reused an already populated extension-table
primary key; it now adds a distinct second unknown row and verifies both survive.

The multi-page proof at `build/native-document-multipage-01/report.json` edits
owner pages0 and1, navigates between them, undoes/redoes across pages, saves all
dirty rows in one copy, and reopens them. Both full-page rasters have zero RGB
pixel differences from Python. All other rows remain byte exact, and unrelated
tables/assets remain exact.300 edits stay editable;44 oldest undo steps are
evicted, and undoing the retained256 keeps the earlier edits in the document.

History retains at most256 edits/1MiB of serialized deltas by evicting oldest
steps. A single larger delta is refused before mutation. `history_status`
reports retained undo/redo counts, bytes, total evictions and dirty snapshot
count. Save-copy leaves the source and pending history intact; dirty means a
page was edited in this session, including a page later restored with undo.
`edit_formatted` accepts canonical Qt HTML, mapped selection outlines and
validated style fields as one atomic undo step; Qt owns visible formatting.
Three Rust tests and denied-warning Clippy/release pass. The focused formatted
result test verifies grouped undo/redo and oversized outline-delta rejection
without changing the row, revision or retained history. The development-only
synthetic persisted proof now covers two pages too.
Native UI/IME/cursor formatting, richer command groups,
processing-result application and durable overwrite/recovery remain open.

## Manual text and linked content

`item_state(object_id)` returns the current neutral rendered item.
`add_manual_text(item: rmpv::Value, block: rmpv::Value)` inserts both records in
one undo step. The caller supplies the stable UUID, the canonical Qt item state,
and a `{type: "textblock", data: {...}}` block with the same `object_id`, plain
`translation`, and nil `story_generated_translation`. Qt/default settings stay
in the caller. The original Python encoder stores `TextBlock.__dict__`: geometry
uses `xyxy` (normally a numpy.ndarray tag, int32 shape[4]); the defaults include
nil `bubble_xyxy`, `segm_pts`, `lines`, empty source `text`, `texts`,
`skipped_small_texts`, empty tuple `tr_origin_point`/`font_color`, angle zero,
emotion `normal`, line_spacing one, empty alignment/source_lang/target_lang/script/
direction, min/max_font_size zero, layout_overflow false, and nil
`story_previous_translation`. The caller's complete block is retained as supplied.

`remove_text(object_id, previous_plain_text)` removes the rendered item and its uniquely linked block,
if one exists. OCR blocks with no matching object stay untouched. Multiple matching
blocks are refused before any mutation. Undo restores both records at their exact
original positions, including unknown values and provenance.
The optional previous plain text enables the same legacy association used by
content edits; removal resolves it before touching either collection. Undo
restores the original legacy record without inventing an ID. The native
legacy regression covers deleting/restoring before any geometry/content edit.

`edit_text(object_id, fields, TextContentEdit, previous_plain_text)` applies validated
geometry/style fields and optional canonical source/translation together in one
undo step. `TextContentEdit` groups `html: &str`, `plain_text: Option<&str>`,
`source_text: Option<&str>`, and `selection_outlines: rmpv::Value`. A supplied
plain text updates canonical Qt HTML/outlines and the linked block's plain
`translation`. `plain_text: None` preserves the existing canonical translation
and rendered HTML/outlines exactly, including absent fields; explicit validated
geometry/style fields still apply. Optional source text updates only block `text`,
leaving OCR line/skip metadata, AI/story baselines, manual flags and unknown fields
untouched. Supplying source text requires an existing linked or legacy region.
An unlinked legacy rendered item can still receive translation/format edits
without inventing an OCR block. `edit_formatted` remains compatible and changes
rendered formatting only.

`text_region_index(object_id, plain_text) -> Result<Option<usize>>` reads the same
stable link or retained legacy association without assigning an ID or changing
revision/history. `edit_region_text(index, expected_object_id, source_text,
translation)` edits an existing canonical region with no rendered object creation
or rendered HTML/style changes. Empty expected IDs accept legacy missing/nil/empty
identities without assigning one. Both optional text fields preserve values when
absent. Region edits validate tag, map, identity, duplicate target fields and the
complete undo budget before mutation. A no-op leaves history and redo intact.
The UI routes a region with a rendered item through `edit_text` so translation
and rendering share one command.

The same 256-step/1 MiB history owns all operations: field deltas have explicit
item/block targets, and structural deltas retain only inserted/removed records.
Every target and the full history byte budget is validated before mutation.
No page/image clone is retained by history, and save-copy still writes every dirty
page through the existing atomic storage publication.

CLI actions include `add_manual_text` with `item_msgpack`/`block_msgpack` paths,
`remove_text` with `object_id`, and `edit_text` with `object_id`, `html` and
optional `plain_text`/`source_text`, with optional `fields` defaulting empty.
Existing string `plain_text` actions remain compatible. `edit_region_text` accepts
`index`, `expected_object_id`, and optional `source_text`/`translation`. Neutral
input files are bounded to 1 MiB/depth128 and reject trailing bytes. The CLI content action uses empty outlines; the live Qt caller supplies
its canonical layout outlines through the library.

`edit` and `edit_text` accept optional previous plain text from the Qt caller.
When an old rendered object has no linked ID, the document matches unlinked blocks
using the retained origin/angle, whitespace-normalized translation and nearest
box policy. A geometry edit establishes the link before changing position or
rotation, keeping translation untouched. The new block ID and geometry/content
share the command; undo restores the original empty/missing ID. Blocks already
linked to another object are excluded. The delta retains the resolved block
index so undo still addresses it after removing the newly established link.
Unknown non-string block identities are also preserved rather than reassigned.
No associations are guessed on opening or loading a page.

Six Rust tests, denied-warning Clippy/release and the updated eight-check Python
codec/session proof pass at `build/native-manual-text-proof-03`. The legacy
rotation→content→remove regression covers exact undo/redo and unknown record
preservation. The native editor proof additionally compares its legacy match with
the actual Python helper on the owner project; source text/AI baselines remain exact.

Observed 15 October 2026: five Rust tests, rustfmt, strict all-target/all-feature
Clippy with `-D warnings`, and release build pass after the combined content/field
API change. [Synthetic oracle](../../../docs/rust-migration/tools/verify_native_manual_text.py)
report `build/native-manual-text-proof-02/report.json` passes insertion → combined
width/bold/HTML/plain translation → removal → undo/redo → native save/reopen, plus
actual Python codec and `ProjectSession.open/save`. Tagged int32 geometry, orphan
OCR, unknown binary/extensions/tables, source input and asset bytes remain exact.
Duplicate insertion refuses publication. Unit tests additionally preserve an AI
draft baseline and reject ambiguous links, invalid geometry, and oversized content
deltas without changing the row/revision/history. No owner project was written.
This is document/storage evidence; live Qt creation/deletion and physical IME
acceptance belong to the editor integration.

## Additive detector regions

`block_views() -> Result<Vec<BlockView>>` returns owned serializable processing
views indexed by the actual stored block list. Each includes its optional bounds,
stable ID (empty for legacy unlinked OCR), source/translation, text class, angle,
bubble bounds and RGB font color. Unknown/malformed records retain their index
and an `error`; reading views never repairs, drops or rewrites stored records.
Bounds decode existing plain/tuple/numpy int32/int64/float32/float64 geometry and
require finite ordered coordinates within int32 limits. An invalid block-list
container itself returns an error.

`new_text_block(object_id, xyxy: [i32;4], source_lang, target_lang)` constructs the
same neutral tagged defaults as Python `TextBlock`, including its exact little
endian int32 ndarray geometry. The Qt caller supplies UUIDs and languages; it can
set detection class/bubble/font fields in the neutral block before insertion.
Manual creation and detection can share these defaults without adding Qt or model
dependencies to the document crate.

`add_detected_blocks(Vec<rmpv::Value>) -> Result<usize>` appends valid new regions in
one bounded undo step and returns the number added. Exact decoded xyxy matches
against existing/pending regions are skipped; repeated detection is a no-op.
No IoU/fuzzy matching, source replacement or text-object creation happens here.
Existing manual objects, unrendered OCR, unknown records, metadata and assets stay
untouched. A genuinely new bounding box must have a new nonempty identity that
conflicts with neither stored blocks nor text objects. Every input is validated
before mutation, including duplicates; at most4096 candidates and the existing
1MiB serialized history budget apply. Multi-insert undo walks structural deltas
in reverse order after reference-only prevalidation, restoring the exact old list.

CLI `add_detected_blocks` accepts a `blocks_msgpack` path to a neutral array.
The additive policy is the owner's initial native detection integration choice;
Python's replace-all detector flow and the complete processing plan remain
separate unfinished work.

Observed15 October2026: nine Rust tests pass, including the prior legacy
link-before-geometry/content/removal regression. rustfmt, strict all-target/
all-feature Clippy with `-D warnings`, and release build pass.
[Synthetic region oracle](../../../docs/rust-migration/tools/verify_native_region_append.py)
report `build/native-region-append-proof-01/report.json` passes all eight checks:
multi-insert one-step undo/redo, repeated exact-bbox no-op, exact native save/reopen,
actual Python tagged int32 decoding, preserved orphan/manual/unknown records,
exact other page rows/tables/assets, invalid later candidate no publication, and
unchanged source. Unit tests additionally reject ID conflicts,4097 candidates and
oversized deltas atomically, and verify malformed read views leave bytes unchanged.
No model inference, Qt editor integration or owner project write is claimed here.

## Complete OCR source results

`apply_ocr(Vec<OcrBlockEdit>) -> Result<usize>` applies all source results as one
bounded undo step and returns the number of changed blocks. Each edit addresses
its captured stored `index` and `expected_object_id`; empty expected IDs accept
legacy missing/nil/empty IDs without assigning one. The editor must check the
captured page and revision before calling. Duplicate indices, changed IDs, unknown
block tags, invalid metadata and excessive count/history budgets are rejected
before mutation. A no-op preserves revision, history and redo.

Only `text` and explicitly supplied `texts`/`skipped_small_texts` change. `None`
preserves optional metadata; an explicit empty array clears it. Translation,
manual HTML/styles, AI baselines, geometry, IDs, unknown values and unrelated
orphan records stay exact. No rendered item is required for source-only updates.
At most4096 block edits and128 entries per optional line/skip list are accepted;
the existing256-step/1MiB history budget still applies to the complete command.

Processing views additionally expose direction, source language, script and
optional typed lines (`TextLine::Rectangle`/`Quad`). Reading supports plain/tuple
line lists and tagged ndarray N×4/N×4×2 geometry with int32/int64/float32/float64
values, including individual tagged ndarray lines. At most128 lines and finite
coordinates are accepted. Malformed line geometry reports the view's error while
retaining its index and other decoded fields. These are owned read views only;
the stored ndarray dtype, bytes and tags are preserved.

CLI `apply_ocr` accepts `edits` with `index`, `expected_object_id`, `text`, optional
`texts`, and optional `skipped_small_texts_msgpack` neutral array path. This keeps
Paddle metadata and tagged coordinates out of JSON conversion. The development
oracle `docs/rust-migration/tools/verify_native_document_ocr.py` uses a synthetic
two-page project to check exact Python decoding, all-block undo/redo across pages,
manual/legacy/orphan preservation, save/reopen and invalid later targets.


Clean-patch admission uses `apply_clean_patches(Vec<CleanPatchEdit { bbox, png }>)`
on the current page. The caller encodes and fully decodes each PNG using the shared
native codec, validates page bounds, and passes owned bytes. Document admission
checks positive checked bbox extents, PNG signature/IHDR dimensions and byte/count
limits. It computes `png_hash = SHA256(PNG)` and the retained cache identity
`hash = SHA256(PNG + UTF8("[x, y, w, h]"))`. Duplicate cache identities are a no-op;
pre-existing/manual patch records and unknown fields survive untouched.

Each page application is one undo step containing appended records and the prior
patch-list length/field presence. No full page or PNG pixels enter the 256-step,
1 MiB undo history. Native storage owns immutable staged content-addressed assets
with a separate 256 MiB total budget. `DocumentPage::project().blob_bytes()` sees
staged assets immediately, so the existing Qt page compositor needs no alternate
patch path. Collection after each commit keeps assets referenced by the current
page, all dirty snapshots, and retained undo/redo; truncated/evicted unreachable
assets are released. Original database blobs are always preserved. Save-copy
writes only staged assets referenced by saved rows, in the same transaction as
those rows; undo-only blobs remain session-only. Publication refuses overwrite.

The development CLI action is `{"action":"apply_clean_patches","patches":[{"bbox":[3,4,2,3],"png_file":"INPUT.png"}]}`.
Input filenames are development transport only and never enter patch records.
`verify_native_document_clean.py` generates synthetic pages, obtains PNG bytes and
cache identity from the actual Python `PatchInsertCommand`, checks two-page
undo/redo/dedup/preservation/save/reopen, and compares the saved native compositor
against exact source PNG pixels. No model, owner project or owner image is needed.
The initial source handoff adds these tests without claiming an executed build.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_document_clean.py --binary rust/spikes/document/target/release/moxzk-document-spike.exe --qt-binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --output build/native-document-clean-new
```

Paired source/translation source changes add regression tests for source-only
preservation when canonical translation differs from the rendered text, combined
one-step undo/redo, read-only legacy association followed by exact link undo,
orphan region edits without rendered creation, and invalid identities/duplicate
fields/tags/maps/oversized command atomicity. The existing test call sites now use
`TextContentEdit`. The prior paired-edit checkpoint passed all 18 document tests;
root integration additionally passed nine App tests, strict checks and a GUI check.
No model inference or owner project writes were performed for that checkpoint.

## Canonical translation foundation

`translation_request(source_lang, target_lang) -> Result<TranslationRequest>`
captures the current stored page key and document revision, explicit languages,
and ordered canonical TextBlocks. Snapshot IDs are `block-{stored_index}` so
missing, empty or repeated real object IDs cannot collide. These IDs are request
identities only: neither reading nor applying persists them or changes real IDs.
Each canonical envelope/data map and unique target key is validated. Source text,
translation and AI provenance accept strings or legacy missing/nil values, mapped
to empty source/translation and absent baseline. Other types are rejected without
rewriting stored data. The shared translation contract admits up to 256 regions
per page request.

`apply_translation(result: &TranslationResult, cancel: &AtomicBool) -> Result<usize>`
reconstructs the complete current source/translation/provenance snapshot and calls
`moxzk_translation_spike::apply_result` against a temporary `PageState`. Manual
protection, selection and result policy stay in the shared translation crate.
Only a successful nonstale, noncancelled result can become one bounded document
command. Changed canonical `translation` and `story_generated_translation` fields
share undo/redo; source text, previous-story fields, unknown metadata, real IDs,
manual data and every rendered item remain exact. Unchanged drafts leave revision,
undo/redo and retained bytes intact. Invalid target data and oversized complete
commands fail before document mutation.

The caller must additionally guard its project epoch and invalidate jobs when
languages/provider settings change. Document revision protects ordinary edits,
including edit then undo; full source/provenance comparison also catches a changed
snapshot at the same revision. The caller holds document ownership during apply
and shares the worker cancellation flag.

`apply_translation` remains the **canonical-only foundation**. The original
workflow subsequently updates translated text items. Its optional atomic lettering
entry point is described below; callers still own real wrapping and fitting.
No CLI or GUI translation action is added by the document API itself.

Three new source tests use the actual offline `decode_response` and shared apply
policy: whole-page atomic undo/redo with manual/legacy shielding; stale
source/provenance/revision, cancellation, oversized history and no-op redo
preservation; malformed/duplicate fields and legacy nil handling without mutation.
Root verification passed all21 document tests, formatting and strict
all-target/all-feature Clippy after refreshing the lockfile offline. The shared
translation library also passed its38 tests; App release regression9 tests and
strict release Clippy passed with the refreshed App lockfile. Document debug checks reused
`rust/spikes/translation/target`; no models, live provider calls or owner project
files were used. These checks do not prove GUI lettering or worker integration.

## Atomic translation and prepared lettering

`TranslationTextEdit { id: String, block_index: usize, previous_plain_text: String,
html: String, selection_outlines: rmpv::Value, layout_overflow: bool }` carries Qt-prepared lettering for
one existing rendered item. `apply_translation_with_text(result, Vec<TranslationTextEdit>,
cancel) -> Result<usize>` applies canonical translations/AI baselines and these
rendered HTML/outlines and overflow warning state in the **same bounded undo command**. `apply_translation`
delegates with an empty lettering list and keeps its previous canonical-only
behavior.

Every rendered ID must be unique within the command. Each supplied block index
must match the existing stable or retained legacy association resolved by
`text_region_index(id, previous_plain_text)`, and that block must actually change
under shared `apply_result` policy. A baseline-only shared change may include
prepared lettering; unchanged/manual-protected blocks cannot receive it. Multiple
existing rendered items may share one legacy block if their independent
associations resolve to it. No text item creation or legacy ID assignment occurs.
Rendered target fields must be unique; existing rendered-field validation checks
HTML size and outline array shape. All targets and the total history budget are
checked before mutation, including a later invalid item. Geometry, style metadata,
source, unknown fields and real identities remain exact. History uses explicit
stored indices for multiple rendered targets and its existing reverse command
ordering for undo/redo.

`page_snapshot(ordinal) -> Result<PageSnapshot>` reads an owned page snapshot,
preferring current unsaved state, then retained dirty snapshots, then storage.
It never navigates, changes history or writes data. Context capture can therefore
include unsaved edits on other pages.

The caller may preview shared `apply_result` against an owned snapshot to prepare
Qt wrapping/fitting, then submit prepared lettering here for fresh guarded
application. This API does not generate HTML, perform fitting, or prove complete
GUI/worker integration; those remain caller responsibilities.

Three additional source tests cover exact canonical plus two-rendered-item
undo/redo (including an unlinked legacy ID that remains unassigned), later invalid
association/duplicate ID/duplicate field/outlines/size/manual-target atomicity,
and current/dirty/stored page snapshot precedence without navigation. The previous
21 tests remain. Root verification now passes all24 document tests and strict
all-target/all-feature Clippy; App release12 tests and strict release Clippy also
pass. No model inference, live provider request or owner-file write was needed.
These checks prove atomic data/history behavior, not GUI translation acceptance.

## Page language defaults

`set_languages(source, target, all_pages) -> Result<usize>` changes only the
current page's `image_state.source_lang`/`target_lang`, or every manifest page
when `all_pages` is true. It returns the changed page count. Names accept saved
or extension catalog entries: nonblank UTF-8, at most64 bytes, without control
characters. Missing/nil defaults are filled; duplicate relevant keys, malformed
page/state containers and nontext/nonnil defaults reject the entire batch before
mutation. Unknown fields, TextBlock languages/content, rendered lettering and
assets are preserved.

The operation reads current state, dirty snapshots, then storage through
`page_snapshot`, without navigating or loading images. Changed rows become dirty
and advance document revision once; a no-op advances nothing. It intentionally
adds no undo command, matching Python `save_src_trg`/`set_src_trg_all`. Existing
text undo/redo remains usable and retains the new page defaults. All pages are
admitted before publication; no owner-page count truncation is introduced.

Three new synthetic tests cover two-page current/dirty precedence, unknown
extensions and unchanged blocks/lettering, save/reopen, old undo/redo and no-op
preservation, invalid names and malformed later-page atomicity. These are document
checks; the editor owns language controls and input-direction defaults.
