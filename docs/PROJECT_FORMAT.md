# Moxzk project format, version 2

Implemented 5 November 2026. Extension: `.moxzk`. This is the Avalonia editor's own format; it does not read Python `.mxpr` projects or settings.

## Container and data

A standard ZIP contains exactly `project.json` and one `artwork/{pageId:N}.image` entry for each page. Artwork entries store the imported bytes unchanged; their original codec is detected from content. There are no external image paths to resolve and no ZIP entries are extracted into directories.

`project.json` is UTF-8 JSON with `format: "moxzk"`, `version: 2`, and an ordered `pages` array. Each page contains `id`, display `name`, `pixelWidth`, `pixelHeight`, ordered `texts`, and ordered `regions`. The page ID determines its artwork entry name. Page identity and order are independent of filenames; duplicate filenames are allowed.

Text fields: `id`, `x`, `y`, `width`, `height`, `source`, `text`, `fontFamily`, `fontSize`, `lineSpacing`, `bold`, `alignment`, `color`. Coordinates and font size use source-image pixels; geometry is finite and within the page. Alignment values are 0 = left, 1 = center, 2 = right. Color is an unsigned ARGB integer. Line spacing is a percentage of font size: 100 means a line height of one font-size unit.

Font names are preserved, but font files are not embedded. Rendering uses available fonts/fallbacks on the current machine. Source artwork, source text and page text remain separate, editable data; saving does not flatten text into the artwork.

Region fields: `id`, `x`, `y`, `width`, `height`, `source`, `textId`. A region has finite source-pixel geometry within the page, with width/height at least one pixel. `textId` is null until lettering exists, or names one text object on the same page. A text can be linked to at most one region. Linked lettering keeps its `source` field empty: the region owns accepted source, and selecting either item edits that one value. Standalone text keeps using its own `source` field.

Region geometry does not follow lettering movement/resize and lettering does not follow region movement/resize. Translation can create the first linked text using the region's current geometry, as one undoable edit. Later translations preserve lettering geometry/style. Removing the region transfers its accepted source to the retained text; removing lettering clears the link and retains the source region. These are document commands, not reader-side cleanup of invalid links. Region outlines are editor overlays and are never rendered by page export.

Selection, viewport, Undo history, application settings and credentials are not stored. Open establishes a new document lifetime, selects the first page and starts a clean history.

## Validation and limits

- Version and format are checked; unsupported versions and unknown JSON members are rejected.
- No more than 1,000 pages, 1,000 text objects per page or 1,000 regions per page. Page IDs are nonempty/unique; all text and region IDs are nonempty and mutually unique. Region links cannot be duplicated, dangling or point across pages.
- Manifest: at most 16 MiB. Each image: at most 64 MiB and 32 million decoded pixels. Total embedded artwork: at most 512 MiB. Total text/font characters, including region source, are bounded before serialization; individual source/page text fields cannot exceed one million characters.
- Entry names must be unique and the entry count must match the manifest. Image entry lengths are bounded before and during decompression.
- Width/height in metadata must match decoded artwork. Text geometry, finite numeric values, font names, size (1–999), line spacing (50–300) and alignment are validated before replacing the current project.

These are file/data bounds, not a memory or performance promise at their maximum values. Large-page/chapter hardware acceptance has not been benchmarked.

## Existing Avalonia projects

Read versions 1 and 2; write only version 2. Version 1 pages lack `regions`; the reader supplies an empty region collection, preserving original text/source, IDs, typography, page order and artwork without inventing crops or links. Merely opening a version 1 file does not rewrite it or mark it dirty. Its next successful Save/Save As uses version 2. A version 1-only build rejects the newer version rather than dropping source-region data. Use Save As to keep a separate version 1 copy if an older build is still needed.

Version 2 requires the region collection, even for pages with none. A missing/null collection or an invalid region/link rejects the project before replacing current work. No `.mxpr` reader or Python-settings migration is included.

## Save and open behavior

Save captures immutable content and its document lifetime after committing current edits. Compression/serialization runs outside the UI thread. A unique sibling temporary file is written, flushed and closed before replacing the destination; failed/cancelled writes leave the previous destination in place. Temporary-file cleanup does not mask the underlying failure.

Only a successful save updates the saved-content baseline. Later edits remain dirty; a completion belonging to another document lifetime is ignored. Undo back to saved content becomes clean. Export never marks the editable document saved.

Open reads/validates the archive, decodes all images and checks text layout before replacing current work. Failure retains the current project. Unsaved changes offer Save, Discard or Cancel; a failed/cancelled Save or a newer edit during Save prevents replacement/close.

## Export

PNG renders the chosen page at its original pixel dimensions using a 96-DPI, one-pixel-per-document-unit surface. ZIP contains numbered PNGs in captured page order; names are safe, unique even for duplicate source names, and preserve Thai characters. Export shares `PageDrawing`/text layout with the canvas, including wrapping/clipping, and excludes selection handles and other editor overlays.

Each export also replaces its destination through a completed temporary sibling. Cancelling a multi-page ZIP does not publish a partial ZIP. Native encoding/decoding finishes its current image before the next cancellation boundary.
