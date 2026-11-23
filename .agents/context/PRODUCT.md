# Product

## Register
product

## Users and purpose
Moxzk Avalonia is the owner's Windows desktop manga translation and lettering workspace. The interface supports English/Thai. Owners import pages, review source regions and readings, translate accepted text with Google, clean artwork, fit lettering and save editable projects or export images.

## Product direction
Keep editing direct and preserve manual work, cancellation, originating-page ownership and Undo. The existing Moxzk interface is the initial reference, with its compact dark workspace, familiar controls, contextual inspector and one application Settings window. Follow `docs/UI_BASELINE.md`, `docs/APP_FLOW.md` and the existing AXAML resources; this context is not a new visual direction.

## References and anti-references
Use the current workspace screenshot in `docs/reference/current-ui.png` and the shipped Settings categories as the reference. Avoid decorative dashboard cards, inactive placeholders, duplicated settings surfaces, implementation jargon in ordinary workflow copy and automatic network calls on opening a screen.

## Accessibility
Retain readable English/Thai labels, accessible action names, keyboard operation, scrolling settings content and the fixed Save/Cancel footer. Headless checks are distinct from physical Windows/DPI/IME/screen-reader acceptance. Computer Use remains disabled by the owner.

## Current authorized addition
Optional CUDA for Clean and mask only, an on-demand verified runtime, automatic VRAM planning, unavailable controls on unsupported hardware and CPU fallback. Keep the base installer CPU-only and the owner's images at their original processing resolution.
