# Open owner-reported issues

## Thai word breaking and line layout quality

The owner reported awkward Thai word/line arrangement during native lettering tests. Overflow warnings, initial/single/group Fit and export blocking retain the full text. The 13 November checkpoint now uses Windows ICU dictionary opportunities plus native font measurement in the shared canvas/Fit/export path, preserving original text and manual newlines. See [Thai layout checks](verification/thai-layout.md), [fitting verification](verification/lettering-fit.md) and [group Fit](verification/group-fit.md).

Status: dictionary-wrapping implementation/controlled rendering checks delivered, owner acceptance pending. Existing frames may require Fit/resizing under word-aware wrapping. Names/slang/ambiguity, balanced lines and automatic balloon boundaries remain quality limits; dictionary wrapping does not guarantee editorial typography. Older/unavailable system ICU retains the native path and OS versions may produce different segmentation. No layout-speed improvement is claimed. This is separate from the explicitly deferred Clean issue below.

## Clean mask responsiveness

Reported 8 November 2026 after the owner confirmed the complete translation/context flow works. Clean mask was functionally usable but too slow in the owner's workflow. Initially deferred; the owner requested the speed fix on 23 November.

The original report supplied no duration, frame count or hardware measurement. The 23 November same-machine School Festival measurements isolate crop preparation, suggested mask and preview generation. Repeated native model initialization dominated preview generation. Clean now reuses one serialized LaMa session and one mask detector per application process, while retaining per-request model-byte checks, cancellation and independent results.

Status: repeated-preview speed fix delivered with measured regression coverage; owner acceptance pending. Median repeated previews on four fixed 352 × 352 crops improved from 8.15–8.31 s to 1.35–1.42 s. The first preview still pays model initialization (8.38 s observed after the change). This does not establish full-page/max-size performance or pointer-painting latency. See [measurement scope and checks](verification/clean-performance.md). Explicit review, source ownership and Undo behavior remain required.
