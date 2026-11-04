# Spin controls and outline range — 3 November 2026

The popup drafts and floating font-size field now reuse `MDoubleSpinBox().small()`, matching the inspector. Shared QSS also provides explicit small button/arrow dimensions for ordinary Qt spin controls. Disabled/off arrow backgrounds are transparent instead of solid blocks; disabled controls remain disabled.

The outline-width field's previous 5.0 maximum was a UI restriction. It now accepts 0.1–100.0, matching the existing named-style validator's upper bound of 100. It retains two decimals and 0.05 steps. The renderer is unchanged.

Focused runs: four numeric/popup checks passed, followed by three color/font/outline checks (one overlapping). The outline popup test applies width 12.5 to the real selected text object and undoes it, confirming the value is not just accepted by the input. The ordinary width test also verifies step-up at 12.5 produces 12.55. Scoped diff and version checks pass.

Native offscreen images: [outline](native-th-dark-1-outline.png), [spacing/rotation](native-th-dark-1-spacing.png), [light spacing/rotation](native-th-light-1-spacing.png). No full-suite rerun, installer build or physical-monitor acceptance was performed. The previously recorded repeated-window native Qt crash remains unresolved.
