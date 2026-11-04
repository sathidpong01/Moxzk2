# Line spacing percentages and compressed-text clipping — 3 November 2026

Line-spacing popovers display 100% for the existing multiplier 1 and 50% for 0.5. The range remains equivalent to the previous 0.1–5 (10–500%), with 10% arrow steps and integer-percent typing. Conversion occurs at the popup boundary; hidden canonical controls, render defaults, named styles, Undo and saved projects retain their original multiplier representation. Numeric tooltips display percentages too. No project migration or format change.

## Reproduced defect and fix

The failing native test rendered Thai text at 50% with Tahoma 32pt. Qt reported a 112-pixel document/item height while glyph ink extended to y=125. The graphics cache/scene clipped that ink at the reported bounds. Direct unbounded painting exposed the mismatch. The original `tests/test_line_spacing_bounds.py` failed at 50% before the fix and passed at 80%, providing a targeted regression signal.

For horizontal spacing below 100%, TextBlockItem now includes the laid-out blocks' full line rectangles in its drawing bounds. It announces geometry changes before changing spacing. Selection shape and hit testing use the corrected bounds too; overflow/fit measurement includes that height. Vertical layout and spacing at or above 100% keep their existing geometry paths. Glyph positions and the requested line spacing are unchanged.

Native before/after images restore only the previous QGraphicsTextItem geometry methods in an isolated capture process for the baseline. They use identical text/font/width/50% spacing and selected-item painting: [before](before-50-percent.png), [after](after-50-percent.png). The corrected item height is 134 pixels, containing all glyphs. [Percentage popup](native-th-dark-1-spacing.png).

## Verification

- Native raster/bounds/hit-test/export regression at 20%, 50%, 80%, 100%, 150%; export reconstructs saved TextItemProperties and compares the last ink row with unbounded painting.
- Existing outline rendering and vertical-Unicode checks: combined with the above, **16 passed**.
- Live percentage editing, 50% → multiplier 0.5, sequential Undo, stale-page rejection and saved-page flow: **4 passed**.
- Text fit, Thai project save/reopen/export and reopening manual edits: **7 passed**.

`git diff --check` passes for the affected files. These are controlled native offscreen checks using synthetic data. No installer, live provider or physical mixed-DPI test was performed. The previously recorded repeated-window native Qt construction crash remains outside this fix and is not claimed resolved.
