# Text and Clean implementation results

Implemented the four accepted recommendations in the Python/PySide application. Existing source artwork, manually edited translations and project format v2 are preserved. No Rust work or new runtime dependency was added.

## Behavior

1. Hybrid cleaning protects masks belonging to neighboring unfilled text. In P6, all 596 diagnostic glyph pixels reach LaMa, compared with 348 before the fix. The actual P6 result removes the brown remnants while retaining the bubble outline.
2. Marquee selection, additive selection, group movement and typography controls operate on selected text objects. Each group action has one Undo step. Named presets persist in application preferences and offer saved-size or fit behavior. Cancelling resize, rotate or group movement restores its starting state without marking the project dirty.
3. Preview text clean opens copied artwork and blocks, preselects matching text regions, permits mask painting/erasing, and requires a generated result before Apply. Mask edits invalidate results. Cancelled or stale worker results cannot modify another page or undo stack. Apply inserts existing undoable patches. The optional CTD mask uses ONNX Runtime and independently implemented component refinement; no upstream GPL refinement code was copied.
4. Overflow follows current document metrics. Explicit fitting respects configured font limits and preserves Thai text. Explicit area expansion keeps font size and grows the layout target. `layout_target_size` persists separately from rendered glyph bounds; old projects derive their target from their TextBlock. Badges do not appear in exports.

## Evidence

- Six real CTD/LaMa page outputs: `build/text-clean-trial-2026-10-23/production-clean-results.json`. Output and mask pixels outside each declared allowed region are zero. P1 still has a shirt ghost; P3 lettering beyond detected regions is missed; P4 retains some smudging. CTD remains optional and requires preview inspection.
- Native Windows acceptance used isolated settings and copied images. Actual gestures exercised marquee selection, group drag and Undo, group bold, saved preset, Thai fit, selected-region Standard/LaMa preview, Apply, Undo/Redo and Save. `build/text-clean-implementation-2026-10-23/check_live_evidence.py` checks captured item positions, unchanged unselected items, one-step Undo and preserved text. Session ended with no recorded errors and the owner's settings hash unchanged. The saved fixture is `live-acceptance.mxpr` in that directory.
- Component integration exercises actual `.mxpr` save/reopen/export, stale callbacks, failure/no-change results and TaskRunner cancellation. Webtoon tests exercise real coordinate conversion and per-page patch application with unequal page widths using a supplied visible snapshot. This does not establish full native Webtoon gesture acceptance.
- Independent final review found an incomplete geometry-cancellation path. The fix restores captured geometry and clears gesture state; 11 focused group tests pass, including eight resize/rotate cancellation cases. Review used the same available model family, not a cross-family review.

## Final checks

The broad suite completed with **511 passed, 87 subtests passed and one failure** in 395.43 seconds. The failure was the old `test_layout_warning.py` assertion that clearing overflow removes the badge child. Current layout refresh reuses that child and hides it. The assertion now checks hidden visibility and cleared overflow state. No production change was needed for this failure.

The final focused run after that correction passed **66 tests and 2 subtests**, covering layout warnings, group tools and cancellation, Thai fit, Clean masks, preview widgets/controller, OneOCR runtime and worker lifecycle. Its 25 warnings are existing `QFontDatabase` deprecations. The full suite was not repeated after this test-only assertion correction; do not describe the broad run as wholly green. Logs are `build/text-clean-implementation-2026-10-23/pytest-full.log` and `pytest-final-focused.log`. `git diff --check` and the native evidence assertions passed. A prior interrupted-session run had emitted a Windows COM diagnostic; the captured broad and focused reruns did not reproduce it.

The decision trail at `build/text-clean-implementation-2026-10-23/decisions.tsv` was started retrospectively from retained evidence during continuation. Its timestamps record writing time, not historical execution time. Build the Lever shaped the repeatable native assertions and finite cleanup script; Prove It Works shaped real before/after OneOCR requests and model-hash checks.

## Attention

Reviewed by an independent agent from the same available model family. It rechecked all 24 retained hashes, absent cleanup targets, arithmetic, native evidence assertions and preview binding. Its two documentation flags were resolved: checked plan items now match completed evidence, and the disk-allocation explanation is stated as a possible influence rather than a measured cause. Cross-family review was unavailable. Native gesture and packaging limits remain below.

## Storage cleanup

Deleted only the four inventoried paths in `build/model-cleanup-2026-10-23/cleanup-results.json`: rejected Indra HF cache and experiment environment, inactive OneOCR 11.2605.38.0, and the duplicate research CTD file. Logical files removed total **538,314,520 bytes, 513.38 MiB**. The newly retained canonical CTD model is 94,669,756 bytes, so the model-storage reduction against the pre-integration inventory is **443,644,764 bytes, 423.09 MiB** before small source/evidence additions.

Free bytes measured immediately around deletion increased by **107,220,992 on C:** and **428,490,752 on D:**, totaling **535,711,744 bytes, 510.89 MiB**. Allocation and concurrent disk activity can affect this difference from logical bytes; their individual contributions were not measured. These measurements describe deletion, not a performance benchmark.

All 24 retained inventory asset hashes, active OneOCR selection and canonical CTD hash were verified before and after deletion. A real P4 OneOCR request returned 44 characters before and after cleanup using active runtime 11.2607.23.0. Canonical CTD resolution and SHA256 also matched. Owner images/projects, main environment, supported app models, archived Rust work, and trial images/JSON/scripts remain.

## Limits

No installer was rebuilt. Native CTD brush editing and full Webtoon gestures were not repeated end to end; widget/controller tests and real six-page model outputs cover those constituent paths. Model redistribution rights have not been established, and CTD weights are downloaded on demand rather than bundled. Expanded text areas and decorative lettering still require visual review.
