# Native document editing checkpoint —14 October2026

16 October: `TextContentEdit` groups actual rendered and optional canonical
source/translation content. Omitting plain translation preserves HTML/outlines
and canonical translation exactly, while explicit source still updates in the
same delta. `text_region_index` reuses existing ID/legacy resolution read-only;
`edit_region_text` validates the existing tag/map/identity/duplicate fields and
complete budget before an atomic canonical-only edit. It creates no rendered
item. No-op edits preserve redo. AI/story and OCR metadata remain untouched.
All18 document tests, strict Clippy and release pass, including the old16 tests,
source-only/combined/legacy/orphan/invalid/oversize/exact-undo checks. The editor
independent source-codec/export proof is `native-editor-paired-content-03` in P2.

15 October clean patch admission now passes16 document tests,11 storage tests,
strict Clippy and release builds. `apply_clean_patches` stages immutable PNG
blobs and appends records as one bounded undo command, preserving prior patches,
manual data and unknown values. Cache identity uses encoded PNG plus Python's
list-bbox representation; blob identity is encoded-PNG SHA256. Duplicate records
add no history. Invalid dimensions/batches/count/history fail before mutation;
staged blob retention includes current/dirty pages and undo/redo references.
Independent `build/native-document-clean-01/report.json` passes actual source
PatchInsertCommand codec/hash, exact undo, cross-page redo, deduplicated blob,
save/reopen, unknown table/extension preservation and two pixel-exact compositor
pages. The missing staged field in an old storage test constructor was fixed
before rerunning. Editor Clean UI verification now passes both engines in P2_NATIVE_EDITOR.

15 October OCR application adds typed rectangle/quad line views and
`apply_ocr(Vec<OcrBlockEdit>)`: captured index/expected-ID validation, supplied
source-only fields, one bounded undo for multiple blocks, no history on no-op,
and no dependency on a rendered text object. Translation/HTML/styles/manual/AI
baselines, legacy IDs, unknown values, geometry and original line tags remain.
Thirteen Rust tests, strict all-target Clippy and release pass, including a
malformed-source guard so an unknown nonstring source is not treated as empty.
Independent
`build/native-document-ocr-02/report.json` passes10 synthetic cross-page/save/
Python-codec/atomic-refusal checks. Actual editor OCR is tracked separately in P2.

[Document library/CLI](../../rust/spikes/document/README.md) reuses native storage
snapshots and save-copy. It edits existing geometry and plain-text style fields
by stable rendered-object identity, with atomic validation and bounded field-only
undo/redo. OCR TextBlocks remain separate; no source/translation/manual ownership
or model state is changed by these edits.

Actual owner proof at ignored `build/native-document-proof-02/report.json`:

- Source hash unchanged before/after; no owner input writes.
- Geometry edit, exact value-level undo, redo and native/Python codec reopen pass.
- Every unrelated table, asset, page, unknown value, block and history reference
  remains exact; only the addressed rendered object fields change.
- Edited copy and generated plain-style copy each render pixel exact against the
  retained full Python export compositor.
- Missing/duplicate IDs, invalid fields/numbers/points, redo invalidation,
  history admission, existing destination and failed destination publication
  retain strict failure assertions. Synthetic extension-table data survive.
- Two Rust tests, fmt, all-target/all-feature denied-warning Clippy/release and
  the persisted synthetic Python test passed.

The first proof stopped on a1ULP y-coordinate difference. Default serde_json
parsing rounded105.39148416473317 to105.39148416473316. Enabling float_roundtrip
fixed persistence; the regression checks exact IEEE754 bits, including negative
zero and small numbers. The original failed copy/error remains retained.
The initial Python synthetic fixture collided with the schema helper's existing
extension-row ID; adding a second row corrects setup without removing the
unknown-table preservation assertion.

Additional owner proof at `build/native-document-multipage-01/report.json` passes
two actual pages (ordinals0/1), retained dirty edits across navigation, cross-page
undo/redo, all-dirty atomic save-copy and native/Python reopen. Both copied pages
render with zero RGB pixel differences against the full Python compositor.
Untouched page rows remain byte exact; unrelated tables/assets remain exact.
300 edits remain editable with44 oldest undo entries evicted. Undoing all256
retained entries preserves the earlier edits; an oversized single delta is
refused before changing document state. Status exposes counts/bytes/evictions.
The core's explicit formatted-result API groups canonical Qt HTML, mapped
selection outlines and validated style metadata into one atomic undo delta.

P1/P2/P3 remain partial. This core now keeps lazy dirty page snapshots by stable
stored page key and retains256 edits/1MiB serialized history through eviction.
This proof does not establish live native editor acceptance, rich HTML cursor
formatting, text/content operations, processing apply bridge,
overwrite/autosave/recovery or physical Windows IME acceptance yet. CLI proof
does not close those gates. It adds no model/provider calls or Python runtime.

15 October content/structure follow-up adds manual item+TextBlock insertion,
uniquely linked removal and HTML/plain translation commands using the same
bounded delta history. Six Rust tests/strict Clippy/release and the actual Python
codec/session eight-check proof pass at `native-manual-text-proof-03`.
Legacy association before geometry and its exact undo is covered too.
[P2_NATIVE_EDITOR](P2_NATIVE_EDITOR.md) records the integrated content check on
the owner save; manual creation/deletion controls, processing apply and durable
overwrite/autosave/recovery remain unfinished.

Region application follow-up adds owned block views and non-destructive detector
append with exact-bbox deduplication, full validation before mutation and one
bounded undo step. Structural multi-insert undo reverses entry order. Nine Rust
tests, strict Clippy and release pass; the independent synthetic source-codec
check at `build/native-region-append-proof-01/report.json` passes eight checks:
undo/redo, dedup, native reopen, Python int32 geometry, existing manual/orphan/
unknown preservation, unrelated rows/assets, invalid-later rejection and source
immutability. The caller-supplied-ID constructor shares canonical TextBlock
defaults. Native editor detection/background job integration is now recorded in
P2_NATIVE_EDITOR; full OCR/clean apply and durable save/recovery remain open.
