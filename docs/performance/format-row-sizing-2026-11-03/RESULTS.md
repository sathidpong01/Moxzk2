# Formatting row sizing — 3 November 2026

The owner requested use of the spare right-hand space, outline beside fill color and equal button heights.

- Order: fill color, outline, left/center/right alignment, bold, italic, underline, line spacing.
- Buttons share the available row width through layout stretch instead of fixed narrow widths plus an unused trailing spacer. Alignment receives three shares for its three buttons.
- All nine controls have a 32-logical-pixel height. Alignment buttons use the compact Dayu size; the scoped formatting QSS overrides its otherwise conflicting min/max height. Color has the same outer height.
- Numeric input frames, tooltips, popup commands and Undo behavior remain intact.

Native offscreen captures: [Thai dark](native-th-dark-1-tools.png), [Thai light](native-th-light-1-tools.png), [DPR 1.5](native-th-dark-1.5-tools.png). Earlier captures are preserved in their own directories.

Validation: the focused same-row regression and popup Apply/Cancel test both passed (2 tests). The geometry check includes equal actual heights, left-to-right order with outline beside fill, and use of the row through the font-size field's right edge. Scoped `git diff --check` passed. No full-suite rerun or installer build; the previously reported repeated-window native Qt crash remains an unresolved verification limit.
