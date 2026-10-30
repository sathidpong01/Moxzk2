# Moxzk Core Domain

The core domain model for Moxzk V2, governing comic and manga translation projects, page state, and document persistence.

## Language

**ProjectSession**:
The headless in-memory document model for independent processing and tests. The desktop application's live pages and `.mxpr` saves use Moxzk's image_files and image_states; ProjectSession is not a second live copy.
_Avoid_: ProjectController, StateStore, DocumentService, MoxzkState

**PageState**:
The complete domain state of an individual page, containing its source path, detected/translated text blocks, inpainting patches, and language settings. Editing and processing use page-local coordinates; there is no combined multi-page canvas mode.
_Avoid_: ImageState, PageData, ImageDict

**PageId**:
An immutable unique identifier (UUID) for a page within a project, persisting across file renames, temporary extraction paths, and page reordering.
_Avoid_: PageIndex, FilePathKey

**Dirty Revision**:
A monotonic revision counter tracked by the project session, incremented upon any structural or content change to determine unsaved state.
_Avoid_: ManualDirty, IsModifiedFlag

**Page lifetime**:
The identity of one page occurrence in an open document. Reordering keeps its lifetime.
Removing a page and importing the same source again creates a different lifetime.
It is separate from a page's position, source path, image bytes and TextBlock identities.

**Page target**:
The originating document and page lifetime to which a command or processing result belongs.
A content-sensitive target also records the page inputs against which the result was computed.
An obsolete target cannot publish into a replacement page or overwrite later edits.

**TextBlock**:
A localized region of text on a page, tracking bounding polygon, detected source text, translation, rendering style, and reading direction.
_Avoid_: Box, RectItem, TextItem

**Text object**:
An editable piece of rendered text on one page. Its persistent `object_id` identifies it through overlapping positions and save/load cycles; `z_value` determines its order above other text objects on that page. A manually added text object also has a TextBlock so search and translation edits can find its text.
An OCR TextBlock may exist without a rendered text object, including in older
projects. OCR review can restore that object's layout from the saved translation
or translate the current source first, retaining the original TextBlock.
A placed OCR source preview is not a completed translation, even though it has
an editable text object on the page.

**InpaintPatch**:
A raster patch representing inpainting or clean artwork generated to cover original text bubbles.
_Avoid_: PatchDict, InpaintResult

**Layout target**:
The intended width and height available to a text object, saved as optional `layout_target_size`. This differs from its rendered glyph bounds. Current document metrics determine `layout_overflow`; fitting changes font size, while explicit area expansion changes the target. Older projects can derive the target from their TextBlock.

**Clean preview**:
A temporary snapshot of source artwork, current patches, copied TextBlocks and an editable mask. Region selection and mask edits invalidate the generated result. Applying a current preview creates InpaintPatch commands only while the originating page and undo state still match. The preview and mask are not a second persistent page model.

**OCR review suggestion**:
An on-demand AI reading compared with an existing TextBlock's source, or a
possible missing text with an optional bounding box on the original page.
Missing-text positions come from local detector regions, read by AI using labelled
crops and stable candidate keys. Model-proposed coordinates are not used. Valid
readings survive partial responses; unlocated suggestions remain reviewable.
Text and positions need human review. Coloured, numbered markers are temporary
editor aids; they are not text objects and are not saved or exported.

**Pending translation**:
Accepted page source that has no usable translation, or differs from the source
and target language associated with its last translation. It belongs to the
TextBlock and survives page changes and project saves. An unaccepted OCR
suggestion does not change accepted source. Legacy translations without a
recorded input remain usable until the source is edited or retranslation is requested.

**Project workflow preferences**:
The project's Manual/Automatic mode and preference to reuse existing text regions.
They restore the editing context without restarting processing. Readiness of an
action follows the page's content, rather than a single sequential step for the page.

**ProjectStorage**:
An adapter for serializing and deserializing a project session to persistent media such as SQLite `.mxpr` containers or in-memory stores.
_Avoid_: StateStore, DatabaseManager, ProjFileWriter

**StoryMemory**:
The cumulative narrative summary generated across translated pages to preserve context and character voice across a project.
_Avoid_: AutoStoryMemory, LLMMemory

**General translation preferences**:
Optional user instructions shared across stories and stored in application settings.
The built-in default translation instructions apply when these are empty.

**Story notes**:
User-maintained project context describing characters, speaker/listener voice,
situations and story periods, with uncertainty stated explicitly. Notes apply
only within their stated scope and take precedence over automatic memory.

**Rules for this story**:
Project-specific translation instructions stored in the existing `llm_extra_context`
field. They override general preferences and are cleared when starting a new project.
A reviewed correction guideline is saved as a story note or glossary entry only
after the user accepts it; it does not change existing translations automatically.

**PipelineEngine**:
The headless vision and translation engine coordinating text detection, OCR, and language translation. Inpainting is handled by the batch processors; requesting it from PipelineEngine returns an unsupported-stage result.
_Avoid_: MoxzkPipeline, BatchHandler, PipelineController

**PageTask**:
An immutable specification of a processing unit, bundling a page image array, input text blocks, and pipeline configuration.
_Avoid_: PageJob, ProcessRequest

**PageResult**:
The immutable outcome of executing pipeline stages on a page, containing detected blocks, OCR text, inpaint patches, or translations.
_Avoid_: ProcessResponse, DetectionOutput

**PipelineConfig**:
The configuration parameters governing an execution of the pipeline, specifying model engines, languages, device, and options.
_Avoid_: SettingsDict, ToolConfig

**PipelineStage**:
An enumeration of processing phases (Detection, OCR, Inpainting, Translation, or All) that a task can request. PipelineEngine rejects Inpainting until that stage has an implementation.
_Avoid_: PipelineStep, ProcessPhase

**TranslationService**:
The headless domain service coordinating comic dialogue translation, LLM prompt synthesis, glossary matching, story context aggregation, and cache management.
_Avoid_: TranslationHandler, TranslatorProcessor, TranslationController

**TranslationConfig**:
The immutable typed configuration specification for translation engines, capturing engine keys, credentials, model parameters, glossary entries, and story memory flags.
_Avoid_: SettingsDict, LLMSettingsDict, SettingsPageShim

**TranslationRequest**:
An immutable task contract describing text blocks to be translated, page context, target languages, and optional image array.
_Avoid_: TranslationTask, TranslateJob

**TranslationResult**:
The immutable outcome of a translation execution, containing updated text blocks, applied cache status, and any error message.
_Avoid_: TranslationOutput, TranslatedBlocks

**StoryContinuityContext**:
The synthesized narrative context extracted from nearby pages, project glossary, and story memory used to ground LLM translations.
_Avoid_: RequestContext, LLMPromptContext

**StoryMemoryCheckpoint**:
Source-backed AI observations, exact source quotes, current scene and unresolved
references extracted from a group of up to four pages. Each page stores its
observations and source digest in `story_facts`; older observations survive
later checkpoints, and changed source invalidates its observations. These are
fallible interpretations, not authoritative user story notes.

**AI translation draft**:
A block's `story_generated_translation` records the last AI text. Retrospective
review may correct it using later evidence only while the current text still
matches that draft; manual edits and legacy text without ownership are kept.
The previous AI text is retained as `story_previous_translation` after a correction.

**StrokeData**:
The structured representation of a vector drawing stroke on a canvas, capturing path geometry, pen color, stroke width, and semantic kind (mask, repair, or segmentation).
_Avoid_: PathDict, PathProps, PathPropertiesDict

**StrokeKind**:
An enumeration defining the functional purpose of a canvas stroke (`MASK` for inpainting text removal, `REPAIR` for manual artwork touch-up, `SEGMENTATION` for bubble boundary filling).
_Avoid_: StrokeTypeString, PathTag

**StrokeRasterizer**:
The specialized rendering component responsible for rasterizing vector canvas strokes into binary mask arrays or composite RGB artwork patches.
_Avoid_: MaskRenderer, DrawingRasterizer, CanvasBake

**Page export**:
Rendered page artwork, with Text objects, InpaintPatch content and Repair strokes, excluding temporary editor overlays. The supported outputs are an ordered ZIP of pages and an image of the currently open page. Saving an editable `.mxpr` project is a separate operation.
