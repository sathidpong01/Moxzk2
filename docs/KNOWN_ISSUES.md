# Open owner-reported issues

## Thai word breaking and line layout quality

The owner reported awkward Thai word/line arrangement during native lettering tests. Overflow warnings, initial/single/group Fit and export blocking retain the full text. The 13 November checkpoint now uses Windows ICU dictionary opportunities plus native font measurement in the shared canvas/Fit/export path, preserving original text and manual newlines. See [Thai layout checks](verification/thai-layout.md), [fitting verification](verification/lettering-fit.md) and [group Fit](verification/group-fit.md).

Status: dictionary-wrapping implementation/controlled rendering checks delivered, owner acceptance pending. Existing frames may require Fit/resizing under word-aware wrapping. Names/slang/ambiguity, balanced lines and automatic balloon boundaries remain quality limits; dictionary wrapping does not guarantee editorial typography. Older/unavailable system ICU retains the native path and OS versions may produce different segmentation. No layout-speed improvement is claimed. This is separate from the explicitly deferred Clean issue below.

## Clean mask responsiveness

Reported 8 November 2026 after the owner confirmed the complete translation/context flow works. Clean mask is functionally usable but too slow in the owner's workflow. Defer optimization while developing other parts of the app, as requested.

No duration, frame count or hardware measurement was supplied. The slow phase is not yet isolated: mask suggestion, painting/review, and Clean preview inference must be timed separately before choosing a fix. Do not treat this report as a measured LaMa/ONNX regression or promise a speedup. Preserve the current explicit review, cancellation, source ownership and Undo behavior when investigating.

Status: open, deferred by owner. No performance change or benchmark in this checkpoint.
