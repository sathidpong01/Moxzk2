# Fit selected lettering together

10 November 2026: the next bounded section-3 editing checkpoint after group movement commit `ef28c56e`. The existing Fit action now calculates independent font sizes for all current-page selected lettering, using the unchanged `TextFitting.FontSizeToFit` measurement.

## Behavior and ownership

Properties and floating T-in-corners buttons share the command and scope-aware tooltip/accessibility name. Native pointer and keyboard activation remain in use. No extra toolbar, mandatory dialog or fit-on-selection is added.

Calculation uses immutable selected objects on a worker thread, with cancellation checked between frames and before publication. The UI stays navigable. The shared Stop button cancels; changing document content/selection/page, saving a new snapshot or closing/replacing the project invalidates unpublished work. Publication additionally checks document lifetime/revision, file-operation readiness and active canvas gestures. No partial result publishes on cancellation/failure. Cancellation can wait for the current native text measurement to finish.

Each frame receives its own size, never a shared template size. Already fitting frames, blank text and fonts already below the 12-source-pixel automatic floor retain the existing policy. If a frame cannot fit, it keeps its original value; status counts those failures while applying other successful reductions. Red overflow warnings and export rejection remain active. Source crops/links, output/source text, frame geometry, all other typography, layer order, artwork, patches, context and other pages remain untouched.

The plain document command validates the complete selected-ID/font-size set before an immutable replacement. Accepted size changes create one history edit, restoring originally mixed sizes and selection with Undo/Redo. No-op/repeated fitting creates no revision/history. The result uses existing format-8 `FontSize` values with no schema/dependency/release changes.

## Verification

`GroupFitChecks` covers independent Thai/Latin sizes, originally smaller fonts, impossible-frame retention/count, unselected fields/pages and original processing targets, actual native pointer/keyboard controls, one-step Undo/Redo, no-op fitting, atomic validation, Stop, page/selection/manual-edit/document/shutdown cancellation, saved unfinished projects, overflow rejection preserving an existing destination, and PNG/ZIP parity. Earlier single-frame and multi-typography checks are updated for asynchronous availability without removing their assertions.

The first background check exposed thread-affine access to the shared native underline decoration. `PageDrawing` now creates the same native underline per layout instead of sharing `TextDecorations.Underline` across threads; the [pinned Avalonia source](https://github.com/AvaloniaUI/Avalonia/blob/5825bf8c66fba0c11e67c980d8ece6444576bffa/src/Avalonia.Base/Media/TextDecorations.cs) confirms its static collection. The existing Thai/Latin clipped-versus-complete glyph matrix continues checking appearance. An integrated export check also caught Fit availability staying disabled after a file operation; `RefreshFitState` now runs through file-state updates and gesture completion, as well as ordinary document refresh.

Build output: `C:/Users/ZAYHIII/AppData/Local/Temp/moxzk-group-fit-20261110`. Logs: `artifacts/group-fit-restore.log`, `artifacts/group-fit-build.log`, `artifacts/group-fit-focused.log`, `artifacts/group-fit-smoke.log` and `.exit`. Focused invocation: `--group-fit artifacts/smoke/group-fit`; standard smoke follows README.

Result: locked restore passed; final Release build passed with zero warnings/errors. The final focused check and full standard smoke suite both passed (exit 0), including existing single-frame fitting/export reveal, Thai/Latin glyph parity, outlines/underlines, typography, multi-selection/movement, cloud/context contracts, local OCR and Clean ownership, pages/search and save/export. Inspected `artifacts/smoke/group-fit/partial-group-fit.png` at 1100×650: selected frames retain mixed state, both Fit commands are available, and the unresolved tiny frame remains red with an accurate one-frame status count. The suite skipped owner-image detection and optional actual LaMa inference because their environment switches were not enabled. No speed benchmark or new live cloud request was run.

Native owner acceptance, mixed-DPI and Narrator remain pending. Controlled cloud responses and optional model inference are separate from this interaction change. Thai aesthetic line breaking and the owner-deferred Clean mask speed issue remain unchanged.
