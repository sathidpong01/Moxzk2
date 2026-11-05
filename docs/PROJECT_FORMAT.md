# Moxzk project format, version 1

Implemented 5 November 2026. Extension: `.moxzk`. This is the Avalonia editor's own format; it does not read Python `.mxpr` projects or settings.

## Container and data

A standard ZIP contains exactly `project.json` and one `artwork/{pageId:N}.image` entry for each page. Artwork entries store the imported bytes unchanged; their original codec is detected from content. There are no external image paths to resolve and no ZIP entries are extracted into directories.

`project.json` is UTF-8 JSON with `format: "moxzk"`, `version: 1`, and an ordered `pages` array. Each page contains `id`, display `name`, `pixelWidth`, `pixelHeight`, and ordered `texts`. The page ID determines its artwork entry name. Page identity and order are independent of filenames; duplicate filenames are allowed.

Text fields: `id`, `x`, `y`, `width`, `height`, `source`, `text`, `fontFamily`, `fontSize`, `lineSpacing`, `bold`, `alignment`, `color`. Coordinates and font size use source-image pixels; geometry is finite and within the page. Alignment values are 0 = left, 1 = center, 2 = right. Color is an unsigned ARGB integer. Line spacing is a percentage of font size: 100 means a line height of one font-size unit.

Font names are preserved, but font files are not embedded. Rendering uses available fonts/fallbacks on the current machine. Source artwork, source text and page text remain separate, editable data; saving does not flatten text into the artwork.

Selection, viewport, Undo history, application settings and credentials are not stored. Open establishes a new document lifetime, selects the first page and starts a clean history.

## Validation and limits

- Version and format are checked; unsupported versions and unknown JSON members are rejected.
- No more than 1,000 pages or 1,000 text objects on an individual page; page IDs and text IDs must be nonempty and unique.
- Manifest: at most 16 MiB. Each image: at most 64 MiB and 32 million decoded pixels. Total embedded artwork: at most 512 MiB. Total text/font characters are also bounded before serialization; individual source/page text fields cannot exceed one million characters.
- Entry names must be unique and the entry count must match the manifest. Image entry lengths are bounded before and during decompression.
- Width/height in metadata must match decoded artwork. Text geometry, finite numeric values, font names, size (1–999), line spacing (50–300) and alignment are validated before replacing the current project.

These are file/data bounds, not a memory or performance promise at their maximum values. Large-page/chapter hardware acceptance has not been benchmarked.

## Save and open behavior

Save captures immutable content and its document lifetime after committing current edits. Compression/serialization runs outside the UI thread. A unique sibling temporary file is written, flushed and closed before replacing the destination; failed/cancelled writes leave the previous destination in place. Temporary-file cleanup does not mask the underlying failure.

Only a successful save updates the saved-content baseline. Later edits remain dirty; a completion belonging to another document lifetime is ignored. Undo back to saved content becomes clean. Export never marks the editable document saved.

Open reads/validates the archive, decodes all images and checks text layout before replacing current work. Failure retains the current project. Unsaved changes offer Save, Discard or Cancel; a failed/cancelled Save or a newer edit during Save prevents replacement/close.

## Export

PNG renders the chosen page at its original pixel dimensions using a 96-DPI, one-pixel-per-document-unit surface. ZIP contains numbered PNGs in captured page order; names are safe, unique even for duplicate source names, and preserve Thai characters. Export shares `PageDrawing`/text layout with the canvas, including wrapping/clipping, and excludes selection handles and other editor overlays.

Each export also replaces its destination through a completed temporary sibling. Cancelling a multi-page ZIP does not publish a partial ZIP. Native encoding/decoding finishes its current image before the next cancellation boundary.
