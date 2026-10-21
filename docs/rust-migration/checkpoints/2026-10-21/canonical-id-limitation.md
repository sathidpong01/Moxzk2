# Canonical legacy block-ID stability — read-only review

**Result: confirmed persistence limitation in the converter; not loss of an existing legacy rendered UUID.** The current fix provides nonempty/unique public IDs and deterministic unchanged re-export. It does not provide persistent canonical block identity after structural or identity-adoption edits to legacy rows. No code/tests/docs were changed by this review; no Cargo/native/Qt/model processes were run.

## Contract and interpretation

- `PROJECT_SAVE_V3_PLAN.md` §2 (lines75–86) explicitly requires zero data loss and unknown-field preservation. Its public text-layer example (line166) has a block `id`, but the document does **not explicitly specify generated legacy-ID lifetime across deletion/reordering**. Do not quote that requirement as an explicit sentence from this file.
- Owner `AGENTS.md` requires preserving existing project data and IDs. This unequivocally protects the six real block IDs and 367 rendered UUIDs already present in Kiwi; synthetic IDs do not exist in the original input.
- `GLOSSARY.md:28` explicitly defines persistent `object_id` identity across overlap and save/load for **rendered text objects**. Synthetic `TextBlockV3.id` and an existing rendered UUID are distinct identifiers in the current compatibility representation.
- A canonical v3 block ID is nevertheless presented as an entity identifier, and consumers may retain it as a reference. Changing it for an otherwise retained block makes the canonical layer unstable. Treat this as an open canonical-identity defect/limitation requiring a focused design decision before claiming full editable v3 identity acceptance, while keeping unchanged re-export tests reported at their actual scope.

## Concrete source paths

1. `storage/src/v3/convert.rs` export text-block loop (around lines263–355) reserves explicit `object_id`s, then derives missing IDs from current block ordinal (`block_{ordinal}` plus collision suffix). It retains no prior public canonical-ID association.
2. The same converter's import legacy branch (around lines943–974) unpacks `record.extra["legacy_raw_row"]` and returns it. It does **not read and attach the corresponding public text-layer IDs** in this branch. By contrast, native-v3 import (around lines1035–1065) writes `TextBlockV3.id` into `object_id` and preserves native field bags.
3. `document/src/lib.rs::remove_text` (around line2251) removes its uniquely linked canonical block with `EntryDelta { block:true, index:i, insert:false }`. Every following empty-ID legacy block shifts ordinal. The document's `save_copy_v3` (around line2967) passes the edited page snapshot to the converter, which calculates new IDs from the shifted order.
4. `document/src/lib.rs::link_fields` (around line2439) adopts an existing rendered UUID by writing it into the matched block's formerly empty `object_id`. A later export prefers that explicit UUID over the previous synthetic canonical ID. This is intended preservation/adoption of rendered identity, but changes the separate public canonical identity.

Deterministic static examples (not runtime reproductions):

- Initial legacy blocks `[A(id=""),B(id="")]` export as `[block_001,block_002]`. Removing A makes B export as `block_001` although B itself survives. Reordering `[B,A]` swaps the association.
- A legacy block initially exporting as `block_001` adopts rendered UUID `uuid-X` during an edit; next export uses `uuid-X` as its canonical ID.
- Even without deletion, adding an explicit `block_001` elsewhere makes a prior fallback `block_001` choose a suffix on the next export. Reserving explicit IDs prevents duplicates but cannot preserve prior associations without a durable map.

## Smallest robust preservation proposal

Keep raw legacy data exactly as it is, and carry canonical identity **beside** it in the existing page snapshot/domain lifecycle:

1. Add a page-side canonical-ID vector/map outside `PageSnapshot.row`. On v3 import, initialize it from public text-layer block IDs aligned with that package's preserved raw block order. On initial v1/v2 import, create the collision-free IDs once in the private snapshot; do not write owner input or insert internal marker fields into raw legacy records.
2. Carry this sidecar with page snapshots and clone/save handoffs. Apply insert/delete/reorder to it in the same atomic document entry operation and undo/redo record that changes blocks. Existing IDs stay attached to surviving entries; inserted blocks receive unused IDs. Merely adopting a rendered UUID changes the legacy/rendered association but retains the sidecar canonical ID.
3. Export public canonical IDs from this sidecar; preserve the edited or untouched legacy row separately. The existing public text-layer IDs plus parallel raw order are sufficient to reconstruct the association on reopen, so a second redundant persisted ID list is unnecessary unless future schema permits different public/raw block order. Preserve existing explicit IDs on initial import and validate sidecar length/nonempty/uniqueness before any write.

This needs a reviewed storage/document interface handoff (`Project`/`PageSnapshot`, edit-entry history, converter), not another string-generation tweak inside `convert.rs`. The current raw-equality test can remain exact because the sidecar is outside `row`.

Avoid matching by translation, geometry, whole-record hashes, or current ordinal on every save: text/style/geometry are editable and repeated blocks can be identical, so none reliably identifies a surviving edited entity. Adding `_moxzk_v3_json` directly to raw blocks would break the exact legacy-row preservation contract unless paired with explicit clean/raw views, which is a larger change than a sidecar.

Required focused acceptance before closing this gap: initial conversion, delete preceding block, reorder survivors, edit text/geometry, adopt rendered UUID, insert an ID colliding with a previous fallback, undo/redo each operation, and two save/reopen generations. Assert surviving public IDs, original explicit/rendered IDs, public/raw association, and exact untouched raw records. Current unchanged-generation public-schema test does not prove these edit cases.

Read-only commands: PowerShell `Get-Content` and `rg` source/contract queries exited0 except one query naming nonexistent `P1_DOCUMENT_MODEL.md`/`P1_DOCUMENT_STORAGE.md` (exit2); subsequent discovery/read used actual `P1_DOCUMENT.md`. All conclusions above are static source analysis. Original owner save was not opened or modified in this follow-up.
