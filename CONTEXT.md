# Moxzk domain

These terms guide the new application's workflow. The first editing slice implements ordered pages with stable IDs, artwork, text objects, typography, selection, monotonically increasing revisions and grouped Undo/Redo in `EditorDocument`. Processing, persistence and the other terms below remain design concepts.

- **Project**: an ordered collection of comic pages with translation context and workflow preferences.
- **PageId**: a stable identity independent of filename and page position.
- **PageState**: source artwork, text blocks, rendered text objects, cleanup patches and page-local settings. Coordinates belong to the source page.
- **Page lifetime**: one page occurrence in one open document. Removing and reimporting a source creates a new lifetime.
- **Page target**: originating document, page lifetime and relevant input revision. Stale processing results cannot overwrite replacement pages or later edits.
- **TextBlock**: a detected or manually added text region with source text, translation, geometry and language information. It can exist without a rendered text object.
- **Text object**: editable text on a page with stable identity, typography and front-to-back order. Editing and export use the same layout semantics.
- **Layout target**: available text width/height, distinct from glyph bounds. Line spacing is a percentage; 100% means a multiplier of one.
- **InpaintPatch**: raster artwork covering original lettering. Temporary masks and previews are excluded from saved/exported artwork.
- **Dirty revision**: a monotonically increasing document revision used for unsaved state and result admission.
- **Undo command**: an edit bound to its originating document and page. Selection changes do not redirect an existing command.
- **Pending translation**: source text lacking a usable translation, or changed since its last translation. Manual translations retain ownership.
- **Story notes / glossary / story memory**: project context supporting translation. User-reviewed context has priority over generated observations.
- **Page export**: artwork plus patches and text, excluding selection handles and other editor overlays. Export and editable project saving are separate operations.

Project persistence will use a format chosen for the new app's actual data model. The owner waived compatibility with old `.mxpr` files and Python settings on 4 November 2026. The file extension, encoding and storage implementation are undecided; no legacy reader or conversion path is required.
