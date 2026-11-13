# Open owner-reported issues

## Thai word breaking and line layout quality

The owner reported awkward Thai word/line arrangement during native lettering tests. Overflow warnings, initial/single/group Fit, retained full text, and export blocking have since been implemented and tested; fitting inside the rectangle does not establish natural Thai word breaks, balanced lines or readable sizes. The current shared renderer uses Avalonia text wrapping, with no separate Thai layout-quality pass established. See [fitting verification](verification/lettering-fit.md) and [group Fit](verification/group-fit.md).

Status: open quality backlog. The revised [13 November plan](APP_FLOW.md) places the [Google-only API migration](GOOGLE_API_MIGRATION.md) first and this Thai layout work second. Use representative owner pages/fonts and check Thai marks, text completeness, manual typography/history and matching canvas/PNG/ZIP output. No word-breaking algorithm/library has been selected and no new layout or performance change was made in this documentation update. This is separate from the explicitly deferred Clean issue below.

## Clean mask responsiveness

Reported 8 November 2026 after the owner confirmed the complete translation/context flow works. Clean mask is functionally usable but too slow in the owner's workflow. Defer optimization while developing other parts of the app, as requested.

No duration, frame count or hardware measurement was supplied. The slow phase is not yet isolated: mask suggestion, painting/review, and Clean preview inference must be timed separately before choosing a fix. Do not treat this report as a measured LaMa/ONNX regression or promise a speedup. Preserve the current explicit review, cancellation, source ownership and Undo behavior when investigating.

Status: open, deferred by owner. No performance change or benchmark in this checkpoint.
