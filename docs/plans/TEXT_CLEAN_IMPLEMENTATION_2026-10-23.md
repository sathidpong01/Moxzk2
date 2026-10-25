# Text and Clean implementation

Owner authorized all four recommendations and subsequent model cleanup on 23 October 2026. Python/PySide stays active; existing `.mxpr`, owner images, manual text and current model selections must survive.

## Workflow and checkpoints

- [x] Ground. Read actual selection/format/overflow, patch/undo and task queue flows and previous six-image evidence.
- [x] Sketch. Prefer extending existing text identities/commands and a modal mask preview over a parallel document model. Prefer existing ORT/imkit for optional CTD over adding OpenCV. Validate adapted masks against the real decorative example before adopting.
- [x] Implement and verify Clean residual ownership with neighboring/overlapping bubbles and P6.
- [x] Implement and verify group formatting, marquee/movement, named presets and Undo/Redo.
- [x] Implement and verify current-layout overflow plus explicit refit, preserving Thai text.
- [x] Integrate selectable/editable mask preview, optional CTD, result preview and page-bound undoable patch application.
- [x] Verify real application gestures, six-image results, save/reopen/export and cancellation/page binding. Review the final patch. Native page gestures and component persistence/Webtoon checks are distinguished in the results.
- [x] After checks, delete finite verified unused model/cache paths, verify preserved hashes and measure actual drive free bytes.
- [x] Update README, domain terms where required, and final results. Scrap a candidate if it fails real-image or persistence checks.

See [implementation evidence and remaining limits](../research/TEXT_CLEAN_IMPLEMENTATION_RESULTS_2026-10-24.md). Final broad-suite results are recorded there separately from these feature checkpoints.

## Throughput checkpoint

- Blocking first steps. Shared fixture/model inventory and read-only baseline precede mutations; deletion waits until runtime checks finish.
- Independent workstreams. Text group owner edits controller/canvas interaction/format commands. Overflow owner edits text item/layout and a fit helper. Clean core owner edits inpainting/mask provider/model registry. Root owns preview/controller integration, workspace wiring, docs and final cleanup.
- Shared mutable state. Disjoint file ownership, shared helper contracts and existing task queue serialize processing. Owner settings and originals are never test fixtures.
- Smallest safe decomposition. Four concrete workstreams reuse existing Undo, PageState and on-demand model downloader; no new save schema, global cleanup framework or translation provider.

## Data and interface

Text operations use existing selected text objects and stable `object_id`; one user action produces one Undo macro. A preset contains style values in QSettings and an explicit saved-size or fit action. Overflow is the existing `layout_overflow` state refreshed from current layout.

Mask preview owns copied RGB inputs, copied TextBlocks and one uint8 mask. Selection and brush edits invalidate its computed Clean result. Work receives snapshots; page/stack/geometry identity must still match before applying. Results become existing InpaintPatch commands. Cancel never mutates the project. CTD is optional and downloads only when chosen.

Cleanup uses an explicit inspected file list. It preserves active runtime assets, source images/projects, trial evidence and Rust archive. Logical file bytes and actual freed drive bytes are separate measurements.
