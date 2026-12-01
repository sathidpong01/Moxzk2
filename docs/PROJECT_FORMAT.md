# Moxzk project format, versions 9 and 10

Recovery copies use this same `.moxzk` format under `%LOCALAPPDATA%/Moxzk/Avalonia/recovery/<session-id>/`. There is no format migration for recovery. Separate exclusive session leases prevent offering an active window's checkpoint to another window. Restore validates ordinary project data and opens a new unsaved document; the checkpoint path never becomes its Save destination. Recovery files exclude credentials, UI/Undo history, processing queues and unaccepted drafts, just like ordinary projects. See [recovery verification](verification/recovery.md).

Version 10 adds per-page Paint tiles. Version 9 adds an optional workflow recipe. Version 8 added outline width/color. Version 7 added per-text italic and underline flags. Version 6 introduced the accumulation switch and per-page automatic context. Version 5 introduced owner-authored project Story context. Version 3 introduced accepted Clean patches. Files from the short-lived numbered version-4 prototype still open. Layer captions derive from actual text. The Avalonia format uses the `.moxzk` extension.

## Container and data

A standard ZIP contains `project.json`, one `artwork/{pageId:N}.image` entry for each page, one `patches/{patchId:N}.png` per accepted Clean patch and one `paint/{pageId:N}/{x}-{y}.png` per Paint tile. Artwork entries store the original imported bytes. The reader identifies the codec from the content and reads entries directly from the archive.

`project.json` is UTF-8 JSON with `format: "moxzk"`, `version` 9 or 10, a required `story` object and an ordered `pages` array. Each page contains `id`, display `name`, `pixelWidth`, `pixelHeight`, ordered `texts`, ordered `regions` and ordered `patches`. Version 10 requires a `paint` array on every page, including pages with empty Paint. The page ID determines its artwork entry name. Page identity and order are independent of filenames, and duplicate filenames are allowed.

`story` contains plain-text `notes` and `glossary`, each limited to 8,000 UTF-16 code units, boolean `accumulate` (default true), and `memories` (default empty). A memory record stores `pageId`, `sourceStamp`, `prefixStamp`, `ownerStamp`, `summary` and `terms`. Summaries are bounded to 2,000 code units; at most 32 unique case-insensitive source terms per record, each source/translation bounded to 128 code units. At most 1,000 unique-page records are allowed; IDs must refer to present pages and stamps must be 64 hexadecimal characters. Dependency mismatches make a valid record unusable for new translation; they do not destroy owner work. Removing a page removes its own memory in the same Undo edit. Turning accumulation off retains data. Automatic context is used without confirmation; owner fields remain separately editable. A missing/invalid model summary may be stored as labeled original-source context within the same record limits. Explicit nulls, oversized values and unknown fields are rejected before replacing the current project. Notes may be saved without pages. Context is immutable project content included in history and saved snapshots, not application preferences, credentials or image-export content.

Text fields: `id`, `x`, `y`, `width`, `height`, `source`, `text`, `fontFamily`, `fontSize`, `lineSpacing`, `bold`, `alignment`, `color`, `italic`, `underline`, `outlineWidth`, `outlineColor`. Italic and underline are booleans defaulting to false when absent; nulls or other types reject the file. `outlineWidth` is a finite nonnegative outer-stroke radius in source pixels, default 0 (off), bounded only by the largest double strictly below decimal.MaxValue so the native numeric editor can display it safely. `outlineColor` is unsigned ARGB, default white. Missing fields use these defaults; nulls, wrong types and invalid ranges reject the file. Width is independent of font size and grows outside the text frame. Coordinates and font size use source-image pixels; geometry is finite and within the page. Alignment values are 0 = left, 1 = center, 2 = right. Color is an unsigned ARGB integer. Line spacing is a percentage of font size: 100 means a line height of one font-size unit.

Layer captions are previews of actual lettering/accepted source and are not stored separately. The ordered `texts` array remains the sole back-to-front drawing order; object IDs retain selection/processing ownership. For files already saved by the numbered prototype, the reader accepts and ignores the exact obsolete integer `layerNumber` field without retaining it in the document or writing it again. Other unknown members remain rejected.

Font names are preserved, but font files are not embedded. Rendering uses available fonts/fallbacks on the current machine. Source artwork, source text and page text remain separate, editable data; saving does not flatten text into the artwork.

Region fields: `id`, `x`, `y`, `width`, `height`, `source`, `textId`. A region has finite source-pixel geometry within the page, with width/height at least one pixel. `textId` is null until lettering exists, or names one text object on the same page. A text can be linked to at most one region. Linked lettering keeps its `source` field empty: the region owns accepted source, and selecting either item edits that one value. Standalone text keeps using its own `source` field.

Region geometry does not follow lettering movement/resize and lettering does not follow region movement/resize. Translation can create the first linked text using the region's current geometry, as one undoable edit. Later translations preserve lettering geometry/style. Removing the region transfers its accepted source to the retained text; removing lettering clears the link and retains the source region. These are document commands, not reader-side cleanup of invalid links. Region outlines are editor overlays and are never rendered by page export.

Selection, viewport, Undo history, application settings and credentials are not stored. Open establishes a new document lifetime, selects the first page and starts a clean history.

Patch metadata: `id`, integer `x`, `y`, `width`, `height`; image bytes live in the corresponding PNG entry. Patches are ordered raster layers with transparency outside the painted area. They compose above original artwork and below lettering, remain after deleting a source region/text, and do not alter original bytes used by OCR. Temporary masks and generated-but-unaccepted previews are never serialized. Each accepted patch is one Undo edit during the current session.

Paint metadata stores integer `x` and `y` tile origins aligned to a grid of 256 source pixels. The PNG has a transparent background and measures 256 × 256 pixels, cropped to the page at its right and bottom edges. Paint composes above Clean and below lettering for Canvas and export. Only completed strokes contribute to the saved layer.

The optional `workflow` object stores numeric policies `detect`, `read`, `translate`, `clean`, `fit` (0 Skip / 1 Review / 2 Automatic), `reader` (0 Local / 1 Google), `images` (0 None / 1 legacy crops-only / 2 full page), `readOverview` (boolean, independent of translation images), and `traversal` (0 ByStage / 1 ByPage). The old value 1 is accepted and translates text only, so an old crop permission cannot enable full-page upload. Value 2 previously included the full page with crops and now sends the page alone. Missing/null uses machine defaults. The recipe contains no key, model, run overwrite authorization or machine path. Editing a remembered recipe participates in document Undo/Redo and dirty/save snapshots. Versions 1–8 have no recipe. Unknown fields and invalid enums reject the file.

## Validation and limits

- Version and format are checked; unsupported versions and unknown JSON members are rejected.
- No more than 1,000 pages, 1,000 text objects, 1,000 regions or 128 patches per page. Page IDs are nonempty/unique; all text, region and patch IDs are nonempty and mutually unique. Region links cannot be duplicated, dangling or point across pages.
- Manifest: at most 16 MiB. Original images: at most 64 MiB and 32 million decoded pixels each. Patches: PNG only, at most 4 MiB and 1024 × 1024 pixels each, integer bounds within the page, actual decoded size matching metadata. Total original and patch bytes: at most 512 MiB. Total text/font characters, including region source, are bounded before serialization; individual source/page text fields cannot exceed one million characters.
- Paint tiles require distinct origins inside the page, exact decoded dimensions and PNG entries of at most 1 MiB. The 512 MiB image total includes Paint. Entry names must be unique and the entry count must match the manifest and stay within 262,144. Image entry lengths are bounded before and during decompression.
- Width/height in metadata must match decoded artwork. Text geometry, finite numeric values, font names, size (1–999), line spacing (50–300) and alignment are validated before replacing the current project.

These are file/data bounds, not a memory or performance promise at their maximum values. Large-page/chapter hardware acceptance has not been benchmarked.

## Existing Avalonia projects

The editor reads versions 1–10, including the numbered prototype's version 4. Save writes version 9 if every page has empty Paint and version 10 when any page has Paint. Versions 1–9 open with an empty Paint layer. Versions 1–4 supply empty owner context, and versions 5–10 require a non-null `story` object. Format-5 owner notes and glossary and format-6 automatic memory and switch values are preserved. Versions before 6 supply empty automatic memory and accumulation on. Older files without italic/underline fields open with both off. Each loaded project supplies its own context. The reader supplies empty regions for version 1 and empty patches for versions 1 and 2. Prototype version-4 files retain their actual text/source, identities, geometry, styles, page/layer order, artwork and patches. Opening leaves the original file untouched. Previous builds reject versions they do not support.

Versions 2–10 require regions, versions 3–10 require patches and version 10 requires Paint, even when the collections are empty. Missing/null required collections, invalid links, malformed images, duplicates or extra archive entries reject the project before replacing current work.

## Save and open behavior

Save captures immutable content and its document lifetime after committing current edits. Compression/serialization runs outside the UI thread. A unique sibling temporary file is written, flushed and closed before replacing the destination; failed/cancelled writes leave the previous destination in place. Temporary-file cleanup does not mask the underlying failure.

Only a successful save updates the saved-content baseline. Later edits remain dirty; a completion belonging to another document lifetime is ignored. Undo back to saved content becomes clean. Export never marks the editable document saved.

Open reads/validates the archive, decodes all images and checks text layout before replacing current work. Failure retains the current project. Unsaved changes offer Save, Discard or Cancel; a failed/cancelled Save or a newer edit during Save prevents replacement/close.

## Export

PNG renders the chosen page at its original pixel dimensions using a 96-DPI, one-pixel-per-document-unit surface. ZIP contains numbered PNGs in captured page order; names are safe, unique even for duplicate source names, and preserve Thai characters. Export shares `PageDrawing`/text layout with the canvas, including wrapping/clipping, and excludes selection handles and other editor overlays.

Each export also replaces its destination through a completed temporary sibling. Cancelling a multi-page ZIP does not publish a partial ZIP. Native encoding/decoding finishes its current image before the next cancellation boundary.
