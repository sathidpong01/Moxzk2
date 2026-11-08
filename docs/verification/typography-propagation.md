# Typography propagation

Follow-up: [italic/underline completion](text-styles.md) extends these original six fields and changes new saves to format 7. The evidence below records the preceding propagation checkpoint committed in `2ea9a014`.

8 November 2026. After accepting the automatic story context/translation flow, the owner requested deferring Clean mask speed work and developing another part of the existing flow. The formerly disabled formatting propagation button now applies the selected lettering's supported typography to the current page or whole project. This completes repeated formatting in APP_FLOW section 3; it adds no processing chain, settings framework or new dependency.

## Behavior

Select lettering, or a source region linked to lettering → stacked-layers icon beside **ข้อความและภาษา** → choose all lettering on this page or in the project. The six copied properties are family, size, color, bold, alignment and line-spacing percent. Source/output, frame geometry, region links/order, layer order, artwork, patches, Story and compatible context fingerprints stay intact. Empty output frames are included if they already have lettering; no new lettering is created for source-only regions. Each chosen scope is one Undo edit; an identical style is a no-op, preserving history. Pending typing is committed separately before propagation. Existing overflow detection/export rejection remain in force; no automatic shrinking changes the requested style.

The icon requires an available selected text and a usable workspace. The compact flyout names fields, scope and Undo/overflow behavior. Escape/outside close without selecting a scope changes no content. The Properties scroller now reserves 16 pixels of right padding: the previous overlaid scrollbar intercepted pointer clicks on the button in the 1100 × 650 window. Pointer input confirmed the corrected hit target rather than invoking the handler directly.

## Evidence

- `artifacts/typography-build.log`: Release build, zero warnings/errors.
- `artifacts/typography-checks.log`: focused checks passed through the actual document/window. Coverage includes page/project scope, unchanged source/geometry/links/order/artwork/context fingerprints, one-step Undo/Redo, no-op/new-branch history, pointer invocation, keyboard Enter, Escape dismissal, accessible names, compact bounds, save/reopen and byte-identical saved-project PNG versus page render.
- `artifacts/typography-smoke.log`: the complete smoke executable exited 0 with the supplied owner-image and real local LaMa flags. Existing OCR, detector, Clean/mask/batch, page/drop, search/layers, source/translation/context, persistence/export and compact editor checks passed alongside typography propagation. No cloud inference was requested by this run.
- `artifacts/smoke/typography/typography-scope.png`: inspected 1100 × 650 render; choices/notice fit and the scrollbar no longer covers the icon.
- Fixtures: `artifacts/smoke/typography/typography.moxzk` and `typography.png`. These contain synthetic artwork/text, not owner project data.

The focused check runs as `--typography <artifact-directory>` and is also included in the full smoke executable. The owner-reported Clean speed issue remains open in [KNOWN_ISSUES.md](../KNOWN_ISSUES.md); no timing or optimization claim is made here. Actual owner acceptance of this formatting action remains pending; headless pointer/keyboard/render checks do not establish hardware DPI, IME or Narrator acceptance. No release identity, installer or project format changed, and no commit was made.
