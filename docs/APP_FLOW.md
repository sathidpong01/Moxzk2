# New application flow

Design direction, 4 November 2026: build a fresh Avalonia application around the owner's workflow. Use the current Moxzk UI as the initial visual reference. Old `.mxpr` files, the Python data model's serialization details and Python settings do not need compatibility or migration.

These flows describe the target application. Manual editing, independent source regions, reviewed current-page detection, new/open/save project, PNG/ZIP export, selected-region/chosen-page English/Latin OCR with review, selected-source translation, manual mask/preview/accept Clean, page insertion/reordering/removal and a chosen-page queue translating existing source into blank output are implemented. The owner reports a successful selected translation using a real API key. Batch detection and the other flows remain planned. This document does not claim the whole application works yet.

## 1. Start a project

Open the app → import page images → create a Project with ordered PageIds → select the first page. Starting image work does not require AI configuration. Reopening saved work uses the app's `.moxzk` format.

If input cannot be read, identify the failing file and keep the current workspace usable. Replacing an open Project with unsaved edits offers Save, Discard or Cancel.

## 2. Manage pages

Add images at an insertion position → select/switch pages → reorder or remove pages. Commit pending typing before leaving a page. Selection and viewport changes do not dirty the document. PageState uses source-image coordinates; page identity is independent of position.

Removing a page removes it from the Project, not the original file. A background result targeting a removed page cannot publish into a subsequently imported page.

Implemented after manual Clean: append through existing import actions, or insert before a selected page through the bottom page-list toolbar. Insertion captures that page's identity before the picker opens, rather than its current index. Up/down icons and list-scoped Alt+Up/Down move the selected page; the remove icon and list-scoped Delete remove it. Each action is undoable. All page content stays together, and numbering, persistence and ordered ZIP export reflect the current collection. Removing a page cancels its active OCR/translation/Clean preparation; Undo cannot revive that cancelled request. See `verification/page-management.md` for the translated-pages/middle-insertion regression and native-check limits.

Page-list drag/drop extends the management flow: drag files to a visible insertion line, or drag an existing thumbnail to move its page. Multiple external images sort by numeric filename order, while picker imports retain their supplied order. Hovering at either edge scrolls the list. Hover/leave/cancel do not edit the document; an accepted drop is one Undo step. External drops copy image content and never move source files. The same import/validation path handles picker and drop failures.

## 3. Edit text and typography

Owner-requested selection follow-up: drag a rectangle from empty space in Select mode to select intersecting lettering, with live blue preview and Ctrl-drag union. Release selects; Escape/capture loss or changing page cancels without changing the previous selection. This uses the same current-page typography selection and adds no project fields/history. See `verification/multi-typography.md`.

Implemented next owner-approved checkpoint, 9 November: select a current-page lettering subset using canvas Ctrl+click, canvas/Layers Ctrl+A or native Layers Ctrl/Shift selection → open Properties → edit shared typography fields → Undo/Redo the group. Only explicitly edited fields change; mixed values are presentation state. Source crops stay exclusive and ambiguous single-frame actions are unavailable until a plain click selects one frame. Existing whole-page/project style copying remains a separate single-template operation. No batch detection, processing chain or Clean performance work is added. See `verification/multi-typography.md`.

Display page → zoom/pan → select or add a Text object → type/move/resize → adjust typography → inspect overflow. Canvas, inspector and floating toolbar act on the same document edits and Undo history. Focus and text input decide whether a key belongs to typing or a shortcut.

Typography previews update live; Undo reverses document changes. Mixed values are presentation state. Check Thai glyph positioning, caret/selection, wrapping, outlines and screen/export agreement before treating text layout as complete.

Following the owner's clipped-Thai export report, new linked lettering uses shaped-text fitting within its initial crop-sized frame. Existing lettering has an explicit shrink-to-fit icon with one-step Undo. Font reduction stops at 12 source pixels (or the user's already smaller font). Manual geometry/typography and OCR crops remain independent. Shared glyph-ink measurement/placement protects marks/bold edges. Export rejects remaining overflow and reveals the first offending frame; project saving still retains unfinished work. This does not calculate balloon boundaries or auto-expand frames. See `verification/lettering-fit.md`.

Typography follow-up: the previously disabled I/U controls now toggle italic/underline for an entire lettering object. The inspector and floating toolbar share document state/history. Propagation includes these two flags. Shared drawing/fitting measures slanted ink and underline strokes for canvas/PNG/ZIP, while existing project files open with the new flags off. See `verification/text-styles.md`.

Next completed typography slice: the existing Outline icon opens live outer width/color controls. Zero disables the stroke; nonzero width outlines shaped lettering/underline without changing source crops, text or balloon geometry. The shared canvas/export renderer retains glyph offsets and fallback runs, while the owner-requested exterior outline leaves native text placement/wrapping/fitting unchanged and is clipped only at the page edge. Propagation includes outline width/color as part of its single history edit. Format 8 preserves them; versions 1–7 open with outline off. See `verification/text-outline.md` and `verification/font-controls.md` for automated checks and native acceptance limits. This continues the existing section-3 editing flow; the separate page/context plan is already complete.

After the owner accepted the context/translation flow and deferred Clean mask optimization, typography propagation completed the existing control in section 3: select a lettering style → choose current page or whole project → apply the supported typography fields as one Undo edit, now including italic/underline. It preserves source/output, frame geometry, links, stacking, artwork and context. There is no fixed expansion roadmap; this removes repeated per-frame formatting in the existing owner flow.

The owner subsequently accepted the flat font-size stepper appearance and requested its use for outline width/line spacing, with horizontal sliders. Each popover edits the same saved numeric field through the existing live-edit/history path; numeric entry, step buttons, slider dragging/keyboard and Undo/Redo synchronize. Outline slider range expands for larger typed values without adding a width cap or changing text placement. Slider range itself is temporary UI state. This follow-up is included in the requested typography commit.

## 4. Process a page manually

Choose a region or whole page → detect/draw TextBlocks as needed → OCR or edit source → translate pending source → place/edit Text objects. Cleanup is available when needed, not a mandatory step for every page.

After owner acceptance of batch OCR, the next bounded checkpoint fills the missing beginning of this manual-page flow: detect original current-page text locally → review numbered crops → exclude false positives/arrange order → explicitly add included regions as one Undo edit. Existing regions and their source/order/lettering/patches remain intact; the new crops append in reviewed order. OCR and translation stay separate explicit actions. Captured page/artwork/region geometry rejects stale results; navigation/insertion/reorder cannot redirect them, and page removal invalidates even across Undo. Preview offers wheel/keyboard zoom, right/middle-drag/keyboard pan and fit. The pinned 11 MB detector has explicit download/local install, a 256-candidate bound and a 3.5:1 aspect-ratio limit. No automatic Clean mask or semantic reading-order claim is added. See `DETECTION.md` and `verification/detection.md`.

Readiness follows the selected content. Retranslating a page and processing a whole Project have explicit scopes. Failed or empty results retain existing work and allow a scoped retry. User edits keep ownership.

## 5. Process multiple pages

Implemented development checkpoint, 8 November: [page translation with automatic story context](PAGE_TRANSLATION.md), following [the requested plan](PAGE_TRANSLATION_CONTEXT_PLAN.md). Ordinary pages send their accepted dialogue together, retaining nonblank translations as reference-only. A complete page and its compatible automatic memory publish as one Undo edit. Owner guidance/model/language freeze per run; automatic memory advances per page. The saved on/off switch disables reading/writing generated memory without deleting it. Stop/retry, staged large-page chunks, history cancellation and preceding-order dependency checks protect original targets. No pre-analysis/review step is added. The owner subsequently confirmed complete context/translation flow acceptance after the carryover correction; see `verification/story-carryover-fix.md`. Clean mask speed is deferred separately in `KNOWN_ISSUES.md`. The first-operation description below records the earlier per-frame implementation.

Choose pages and processing options → validate required configuration → queue work → show progress per page → apply valid results → summarize success/failure/cancellation.

Keep navigation responsive. Apply a result only to its original Page target and compatible input revision. Cancellation stops pending work and prevents late results from being applied. Retain completed work; retry targets failed/pending work. Select the processing implementation when the first real processing flow is built.

First implemented operation after page management: choose pages → count existing source with blank output → explicit sequential Ollama Cloud translation → per-frame/page report → deliberate retry of compatible unfinished items. Existing nonblank translations are retained, not retranslated. Capture original target/content and model/language; later page insertion/reorder cannot redirect replies or add work to the run. Page removal cancels/invalidates its work even across Undo, while other pages continue. Stop keeps completed results; the first request failure stops the remaining queue. Reports/queues are session state. See `BATCH_TRANSLATION.md` and `verification/batch-translation.md`. This does not run OCR, detection, Clean or automatic whole-page processing.

## 6. Review OCR and story context

The next implemented operation extends the same page-selection dialog: choose local OCR → select pages → read up to the first 256 existing blank-source regions → compare/edit suggestions → explicitly accept one/all compatible results. Reading and draft review leave project content unchanged. Closing/reopening the report retains drafts; starting a new OCR run replaces them, with notice before Start. Stop retains successful suggestions; deliberate retry reads only failed/unread compatible items. Existing accepted source, lettering and patches remain unchanged. Removal or source/crop changes invalidate unfinished work even across Undo; inserting/reordering pages cannot redirect results. Each acceptance is a separate source-only history edit. Save includes accepted source only; New/Open/Close clears temporary results. Translation remains a separate explicit action after source acceptance. See `BATCH_OCR.md` and `verification/batch-ocr.md`. This does not detect regions, extend OCR language coverage or batch Clean images.

Request a suggestion → compare against accepted source → accept/reject → translate the resulting pending source → review output. Suggestions do not edit the Project before acceptance. Implemented for a selected source crop using local English/Latin OCR: original crop preview, editable recognition, previous source and explicit acceptance/cancel. Acceptance preserves existing lettering and does not launch translation. Changed crop/source, deletion or project replacement reject old suggestions. Navigation and independent lettering edits remain usable; review names the original page. Review waits until active gestures and file/unsaved decisions finish.

Project notes/glossary provide owner-authored guidance in the existing Story tab, bounded to 8,000 characters per field. Live edits share project Undo/Redo and dirty tracking, including saving before image import. Page translation also generates bounded per-page summaries/terms in the same request, with an explicit saved accumulation switch. Compatible earlier notes and accepted original dialogue are used automatically without confirmation. Missing/invalid model memory uses labeled source context. The preview follows the current page or nearest preceding record; records with changed dependencies remain inspectable and removable. Manual fields stay directly editable and are never overwritten by AI. New/Open restore the appropriate project data; credentials/preferences remain separate. See `STORY_CONTEXT.md` and `verification/story-carryover-fix.md`.

## 7. Preview cleanup and repair

Choose a region → edit a temporary mask → generate preview → compare → Apply or Cancel. A changed mask invalidates the previous preview. Apply checks the original Page target and current inputs, then creates an undoable document edit.

Cancel leaves artwork unchanged. Failure returns to an editable preview state. Temporary masks and selection visuals do not appear in saved artwork or export.

Implemented 6 November after the owner approved this next checkpoint: select a source region → open its artwork/context crop → paint/erase a temporary mask → local LaMa preview → compare before/after → Apply or Cancel. Mask changes invalidate/cancel old previews; Apply validates original document/page/patch state, region geometry and mask revision. One accepted transparent patch is one Undo edit. Original artwork remains for OCR; accepted patches compose in order below lettering and persist/export. First use explicitly downloads the pinned 206 MB model or installs the same verified weights from a user-selected file; later inference is local. The owner has reported successful manual Clean and export for the supplied white-balloon sample; broader native acceptance and texture quality remain open. See `verification/manual-clean.md`. This checkpoint adds no automatic masks or batch processing.

Implemented 7 November after owner authorization of the next plan: an explicit mask-assistance icon finds text-line polygons in the current composed Clean crop using the bundled OCR detector, expands them by two source pixels and clips them to the selected source region. Suggestions add to the temporary mask, retaining manual strokes. The owner can erase/paint before generating the existing LaMa preview, compare and explicitly accept. No recognition, image upload, new model, automatic generation/application or history edit occurs during mask preparation. Stop/failure/no new pixels retains the mask and compatible preview; manual edits cancel pending assistance, while original target and mask revision reject late/stale results. See `CLEAN_MASK_ASSIST.md` and `verification/clean-mask-assist.md`. This single-region loop precedes any future multi-region Clean queue.

After the owner confirmed using mask assistance and authorized the next plan, chosen-page processing gained a separate Clean operation: prepare masks for up to 32 captured existing regions → review independent drafts/inclusion → explicitly generate selected previews sequentially → compare → atomically accept selected ready patches as one Undo edit and end the run. Retained crops/masks/results are bounded to 64 MiB, and limits/replacement notice appear before Start. Closing/reopening report retains drafts; Stop retains completed work; retries prepare failed/unread inputs or generate included masks without a ready preview. Overlapping masks are rejected. Page/artwork/patch/crop changes invalidate unfinished work even across Undo; navigation/insertion/reorder cannot redirect it. Original artwork/source/lettering remain intact, and accepted patches persist/export. No automatic chaining or persistent queue is added. See `BATCH_CLEAN.md` and `verification/batch-clean.md`.

## 8. Find, replace and arrange text

Search within the Project → select a result and reveal its Text object → replace one/all matching occurrences → review and Undo if necessary. Arrange text front-to-back through the same editing rules.

Search results refer to stable object/page identities. Deleted or changed results must be refreshed rather than redirected to a different object.

After acceptance and commit of the multi-region Clean queue, the next bounded checkpoint implements project-wide literal search/replacement in the existing magnifier tab. Ctrl+F opens Source/Lettering search; results show frame/occurrence counts and reveal stable targets, with F3/Shift+F3 navigation. Source uses accepted region text once plus standalone text source. Replace one changes every occurrence in the selected frame; Replace all includes every project match, including rows beyond the 500-frame display bound. Preparation runs off-thread and requires an unchanged document snapshot before atomic application as one Undo edit. Artwork, patches, geometry, typography, links and order stay intact; search refreshes on edits and clears on project replacement. There is no automatic translation or layout change. Layer arrangement is not part of this checkpoint. See `TEXT_SEARCH.md` and `verification/text-search.md` for bounds and evidence.

The arrangement portion of section 8 is now implemented as the next checkpoint after owner acceptance of Search. In Layers, select lettering and use one-step forward/backward or frontmost/backmost icons; the focused list also accepts Alt+Up/Down and Alt+Shift+Up/Down. Source regions retain their order and have no stacking commands. Lettering rows show frontmost first while document storage, rendering, hit testing, project persistence and export continue sharing the existing back-to-front text array. Each command is one Undo edit, retaining all text fields, source links, patches and other pages. Captured processing targets remain on their original objects. See `LETTERING_LAYERS.md` and `verification/lettering-layers.md`.

Per the owner's clarification, layer captions now show actual lettering/accepted source rather than generated names or numbers. Long text uses a one-line ellipsis and full-text tooltip; edits refresh the caption immediately. The selected-object caption follows the same rule. Moving a row retains its object identity and actual wording; no separate layer-name metadata is stored.

## 9. Save, export and close

Commit pending typing → capture a consistent Project revision → save an editable project in the new format, or export rendered pages. Export current page or an ordered ZIP; editable project saving is a separate action.

The new format writes `.moxzk` version 8, using JSON, original image bytes and accepted patch PNGs in ZIP, and reads versions 1–7 without losing actual content (preserving format-6 automatic context/switch values and format-5 owner context). Italic/underline default off and outline defaults to zero-width white in older files. Project round trips preserve independent source regions/lettering links, text, styles, positions, page/layer order, original artwork, patches, owner/automatic Story context and its accumulation switch; layer captions derive from text and need no separate metadata. Save failure/cancellation remains recoverable; completing an older snapshot does not clear newer edits' dirty state. See `PROJECT_FORMAT.md` for compatibility details.

On close or Project replacement: Save succeeds with no newer edits → continue; Discard → continue; Cancel or failed Save → keep the current Project open. No legacy reader, converter, `.mxpr` adapter or old-project fixture suite is needed.

## Ownership before implementation details

- Project editing owns document mutations, PageState, revisions and Undo invariants; document data stays independent of Avalonia controls.
- Canvas owns viewport, pointer interaction, hit testing and drawing, while document edits follow the same rules as the inspector.
- Background work captures its Page target and input revision; it returns results rather than writing directly into controls or arbitrary current pages.
- Persistence encodes the new application's document model and writes a complete temporary sibling before replacing the destination. Canvas and export share page drawing and text-layout semantics.

Keep these responsibilities together where they share invariants. `EditorDocument` owns immutable state, saved snapshots and history. `PageCanvas` owns viewport/input, `PageDrawing` shares document rendering with `PageExport`, and `MainWindow.Files` coordinates file pickers and unsaved-change decisions. `ProjectFile` reads/writes the new data format; `ImageImport` decodes images off the UI thread. These remain in one desktop project; no speculative provider/storage interfaces have been introduced.

## First implementation slice

Import images → choose/switch page → pointer-anchored zoom and temporary pan → add/edit/move a Text object → change typography → Undo/Redo → switch away and return with edits intact.

Implemented on 4 November 2026, with focused checks driving the actual window through Avalonia Headless. Native hardware acceptance remains pending; see `verification/editor-first-slice.md`. The editor also supports resize and keyboard alternatives to pointer placement/selection/geometry.

The owner requested a complete workspace UI pass before persistence. That pass now covers icon commands, dense inspector layout, shared format states, live popover keyboard behavior, layer navigation, empty/error/close states and compact rendering; see `verification/ui-workspace-polish.md`.

The initial commit checkpoint was the workspace and local manual-editing prototype. Translation settings, selected-region OCR review and project Search have since been connected. Detailed application Settings screens and repair dialogs remain open UI work; their disabled entry points are not completed screens. This checkpoint does not close the entire application's UI scope.

Implemented on 5 November 2026: new/open/save/save-as `.moxzk`, dirty-content tracking, Save/Discard/Cancel for replacement/close, and source-size PNG/ordered ZIP export. See `verification/projects-and-export.md`. Next: manual processing and its detailed configuration/review UI, then multi-page orchestration. This sequence does not require recreating all historical features.

The manual-processing design is recorded in `MANUAL_PROCESSING.md`. Selected-source translation connects directly to Ollama Cloud with configuration/model discovery, cancellation and document history. Controlled-response and headless interaction checks pass; the owner also reports receiving a translation after entering a real key. Independent source regions and lettering links are implemented and persisted. C# local OCR now reads those crops with explicit review/acceptance, tested on generated English dialogue and the owner's WebP. On 6 November the owner reported completing the basic per-region flow in the native app, with sequential OCR/translation, missing Clean and missing whole-page translation recorded as current limits. These observations do not set the next implementation task. See `verification/selected-translation.md`, `verification/source-regions.md` and `verification/selected-ocr.md`. Comprehensive native acceptance and broader language/model evaluation remain separate work.
