# Rust migration — paused checkpoint, 21 October 2026

**PAUSED BY OWNER.** The owner stopped the migration because its remaining time cost is not worthwhile for this personal project. Preserve this work for possible continuation; do not resume implementation or AI tests without a new owner request. This checkpoint is not a release or a claim that all migration gates passed.

## Git checkpoint

- Archive branch: `codex/rust-migration-paused-2026-10-21`.
- Parent: `a566f0683d5bba16b75e64f925c1aa3fddc03277` on `codex/rust-migration-plan`.
- This branch preserves migration source, native bridge, vendored source, tests, packaging, contracts, historical plans and existing Python oracle changes. Those Python changes have not been independently selected for merging into `main`.
- `main` and the original migration branch are not reset or merged. The working checkout stays on the archive branch.
- Build outputs, SDKs, models, graph caches and owner fixtures are local resources, not included in this checkpoint. Existing local changes/deletions in `image tester` and `graphify-out` are deliberately left unstaged. Do not restore them automatically: some fixture removals were the owner's decision.

## What actually passed before the final unfinished edit

| Area | Evidence and limit |
|---|---|
| Core saved-project compatibility | Storage 35 tests, document 51 tests and app 57 tests passed; app has 2 explicit hardware-test ignores. Strict Clippy and release builds passed before the final live-preview work. These results do not apply to the current unfinished source as a whole. |
| Kiwi saved-project lane | Native edit/undo/redo, limited page navigation, v3 Save/reopen, PNG and selected ZIP passed. Independent audit preserved 33 pages, 463 blobs, unrelated tables including 1 batch report and 1,431 fingerprints, history/unknown values, and all 32 unedited pages. Corrected real dimensions, empty canonical IDs and moved/rotated legacy translation association. |
| Full raw chapter | Actual 28-image import and Detect/OneOCR/Translate/Clean/Render, Story tail, manual edit/undo, v3 Save/reopen and ZIP passed in the bounded run. 33 actual Ollama requests: 26 translation + 7 Story, `gemma4:31b-cloud` only. Independent non-colour association/ZIP and Story audits passed. This is not complete owner acceptance or a physical UI/IME/device certification. |
| Owner manual check | Owner confirmed a newly saved file reopens. Owner also found the two canvas problems below. |

Historical detailed commands/errors remain in `PROGRESS.md`. Small copied reports in `checkpoints/2026-10-21/` survive outside ignored `build/`; their referenced binaries and full artifacts remain local. Reports record prior tested binaries, not a successful build of the paused commit.

## Current known failure and unfinished changes

1. **FAIL: sidebar translation edits do not repaint the canvas before Apply/Save.** The canvas contains a flattened image. Reproduced with a new assertion that compares scene pixels before and after typing, before Apply/Save.
   - Actual command: `build/native-live-red-stage-20261021-01/moxzk-native-app.exe --self-test-canvas "build/native-kiwi-basic-20261021-02-driver/Kiwi bubble tea.mxpr" build/native-live-red-20261021-01`.
   - Native exit **1**: `sidebar typing did not update canvas before Apply or Save`.
   - The diagnostic C++ DLL build exited 0; the diagnostic stage combines that DLL with the previous app. Its inherited release manifest is not valid evidence for the mixed stage.
2. **FAIL: direct canvas text editing is unavailable.** Double-click currently selects the object and focuses the sidebar. The former canvas test asserted sidebar focus; it did not prove in-place editing.
3. **IMPLEMENTED NOT VERIFIED: partial fix, deliberately preserved.** `rust/spikes/qt-text/src/page.rs` adds rendering with exactly one selected text item excluded. `rust/app/src/main.rs` adds read-only `preview_text`, validates epoch/revision/page and calls a new `moxzk_editor_preview` ABI. `native/page.cpp` + new `native/page_text.hpp` extract the existing text-item factory, outline setter and composition callback.
4. **Integration missing:** `native/editor.h` and `native/editor.cpp` do not yet declare/export `moxzk_editor_preview`, manage an editable selected text overlay, sync sidebar/canvas drafts or route double-click to that item. The Rust caller therefore has no matching C++ export; expect linking to fail until this is completed or the partial fix is reverted as a coherent unit. No merged build, fmt/Clippy or green regression was run after these edits.
5. Planned bounded fix: preserve the normal final renderer; request a background excluding only the active selected item, overlay the same Qt text item, synchronize guarded drafts and keep one typing session as one document Undo. IME preedit stays local until committed. No per-key canonical mutation. Replace the misleading direct-edit test with actual viewport event routing and prove live pixels, selection/caret, composition, single Undo and Save/reopen. This is a continuation note, not authorization to implement it now.

## Other open acceptance work

- Physical Thai/Japanese/Chinese IME and direct caret/selection: **MANUAL REQUIRED**. Synthetic tests are not physical evidence; only Thai and English input methods were installed when checked.
- Cancellation/recovery, partial Story failures, GPU fault/fallback and resource bounds: remaining mandatory scenarios are not all closed. Historical same-provider GPU results do not establish universal CPU/GPU equality.
- Detector GPU: owner accepts comparison against legacy Python on the same provider, with separate quality review. Keep cross-device differences visible; do not relabel the historical exact-equality failure.
- Colour-only differences between text engines: owner accepts these as nonblocking diagnostics. Text, geometry, data and asset preservation still matter.
- Generated fallback canonical IDs: plain re-export is covered, but IDs derived from legacy ordinal positions may change after deletion/reordering/adoption; existing rendered UUIDs are preserved. Lifetime stability is an open limitation.
- Reproducible fresh checkout and toolchain provisioning: **NOT VERIFIED**. Current app and OCR manifests point to checked-in `rust/vendor/clipper-sys-0.8.0`, superseding the older build-directory patch warning, but that alone does not close the gate. Qt SDK/compiler/runtime/model assets still live under local ignored `build/`.
- Windows installer: scripts exist; final notices/model/Qt/OneOCR distribution rights, release rebuild, upgrade and rollback acceptance remain open.
- Clean Windows 10 and 11 without Python: **NOT RUN / MANUAL REQUIRED**. Owner has no clean VMs yet and requested a kit for later; see `packaging/native/CLEAN_MACHINE.md`. This gate was not waived.
- Whole-product owner acceptance: **NOT COMPLETE**. Do not describe W0–W9 or the migration as fully verified.

## If the owner resumes later

Start from this branch and read this file, `USAGE_SCOPE.md`, `PLAN.md` §0 and the end of `PROGRESS.md`. Inspect the actual diff and local toolchain before commands. First resolve or coherently revert the incomplete preview ABI, then rebuild and run the red canvas regression plus saved-project preservation checks. Keep owner `.mxpr`/images immutable; use ignored `build/` copies. Any live AI tests remain restricted to Ollama `gemma4:31b-cloud` unless the owner changes permission.

Local last verified pre-preview stage: `build/native-kiwi-stage-20261021-01`; app SHA256 `e0017b285df753c8fdcd22d7f92c2d40fa0e54acadefebf44618976b9bf3d11c`, DLL SHA256 `48e10e9e9a099f2f7e0b86e0ad645f0c783082237f171571bdfe99ed5ab32c22`. It still exhibits the canvas bugs. Original Kiwi SHA256: `446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285`.
