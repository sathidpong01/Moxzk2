# Moxzk domain

These terms guide the new application's workflow. Implemented: ordered pages with stable IDs, artwork, independent source regions, linked/standalone text objects, typography, selection, revisions, grouped Undo/Redo, `.moxzk` persistence, PNG/ZIP export, selected-region local English/Latin OCR with review and selected-source translation through Ollama Cloud. Cleanup, batch processing and the other terms below remain design concepts.

- **Project**: an ordered collection of comic pages with translation context and workflow preferences.
- **PageId**: a stable identity independent of filename and page position.
- **PageState**: source artwork, text blocks, rendered text objects, cleanup patches and page-local settings. Coordinates belong to the source page.
- **Page lifetime**: one page occurrence in one open document. Removing and reimporting a source creates a new lifetime.
- **Page target**: originating document, page lifetime and relevant input revision. Stale processing results cannot overwrite replacement pages or later edits.
- **Translation target**: the original source region or standalone text object together with the source dialogue, linked lettering and existing output chosen for translation. Changing either text or removing the region/link makes a pending result outdated; moving or formatting a frame does not. Choosing another object does not redirect the request.
- **OCR target / suggestion**: the originating document, page, region, crop geometry and accepted source captured before reading. Source/crop changes or deletion invalidate the suggestion. Reading original artwork returns temporary recognized text and a crop preview; only explicit acceptance updates source, as one history edit. Lettering changes and navigation do not redirect or invalidate the crop. Suggestions are not project content and are never saved/exported.
- **Source region (TextBlock)**: a detected or manually drawn area of source artwork with accepted source text. Its crop geometry is independent of lettering. It can exist without a rendered text object and does not appear in export.
- **Lettering link**: a source region's optional association with one text object on the same page. Both selections refer to the region's accepted source. Deleting a region keeps the lettering and accepted source; deleting lettering leaves the source region available for another translation.
- **Text object**: editable text on a page with stable identity, typography and front-to-back order. Editing and export use the same layout semantics.
- **Layout target**: available text width/height, distinct from glyph bounds. Line spacing is a percentage; 100% means a multiplier of one.
- **InpaintPatch**: raster artwork covering original lettering. Temporary masks and previews are excluded from saved/exported artwork.
- **Edit revision**: a monotonically increasing edit counter within a document lifetime, captured with snapshots/results. Unsaved state compares content, so an increased revision alone does not imply dirty content after Undo.
- **Project snapshot**: document lifetime, captured revision and immutable page/text state taken after committing current edits. Saving this snapshot never reads later mutable UI values.
- **Saved content**: the last successfully written snapshot of the current document lifetime. Unsaved state compares current content against it, so Undo to saved content is clean. A completed old save does not clear newer edits or publish into another document lifetime.
- **Undo command**: an edit bound to its originating document and page. Selection changes do not redirect an existing command.
- **Pending translation**: source text lacking a usable translation, or changed since its last translation. Manual translations retain ownership.
- **Story notes / glossary / story memory**: project context supporting translation. User-reviewed context has priority over generated observations.
- **Page export**: artwork plus patches and text, excluding selection handles and other editor overlays. Export and editable project saving are separate operations.

Project persistence writes `.moxzk` format version 2 and reads versions 1 and 2: UTF-8 JSON and embedded artwork in ZIP, with sibling-temporary-file replacement after a complete write. Version 1 text/artwork is preserved without guessing source crops. `docs/PROJECT_FORMAT.md` specifies the data and limits. Viewports, selection and Undo history are session state. The owner waived compatibility with old `.mxpr` files and Python settings on 4 November 2026; no Python-project reader or conversion path is required.
