# Page translation with automatic story context

**Provider decision superseded, 13 November 2026:** [GOOGLE_API_MIGRATION.md](GOOGLE_API_MIGRATION.md) replaces this historical plan's Ollama endpoint/credentials and prompt-only JSON constraints with Google Gemini Developer API as the only runtime service. The completed page/context work remains the baseline; its older completion evidence does not verify Google. See [Google checks/live-acceptance boundary](verification/google-api.md) and [APP_FLOW.md](APP_FLOW.md) for the current order.

Follow-up, 8 November 2026: the owner’s supplied-page test exposed carryover and confirmation-UI defects. The correction supersedes this plan’s latest-summary-only composition, gap-only dialogue references, promotion action and unchanged-memory fallback. Current behavior retains a bounded chronological summary window plus original dialogue, uses source fallback when optional memory fails, and has no promotion/confirmation button. See [current behavior](PAGE_TRANSLATION.md) and [reproduction/live evidence](verification/story-carryover-fix.md).

Status: complete and owner-accepted, 8 November 2026. This document retains the requested design and starting-point evidence; current behavior and automated/native acceptance status are recorded in [PAGE_TRANSLATION.md](PAGE_TRANSLATION.md) and [verification](verification/page-translation-context.md). Committed in `2ea9a014` at the owner's request; this plan has no unfinished implementation checkpoint. The owner additionally required a saved on/off switch: when off, neither read nor write automatic memory; keep retained data and owner guidance. Toggling during work cancels unfinished translation, is undoable, and applies to newly started runs.

## Outcome and owner flow

Use the existing flow: accepted OCR/source → choose current/all/specific pages → Start translation → edit/navigate while waiting → receive completed pages → export. No separate analysis request, pre-translation review screen, mandatory context entry or approval per page. OCR/detection/Clean remain explicit independent operations.

For an ordinary page, send all its accepted dialogue in one request and receive translations plus a short memory update together. Carry the committed memory into the next page. Selected-frame translation remains available for corrections. The target is fewer requests and fewer owner actions; reduced elapsed time or improved translation quality must be measured rather than assumed.

## Verified starting point

- `MainWindow.Batch.cs` currently captures individual `TranslationTarget` items, translates blank output sequentially and publishes one frame per response. The current multi-page button is not a page-sized request.
- `OllamaCloudClient.TranslateAsync` currently returns one string. Its request has a system instruction with manually authored Story context and one source-dialogue user message. There is no automatic context extraction or conversation history.
- `StoryContext` contains owner-authored `Notes` and `Glossary`, each bounded to 8,000 UTF-16 code units. They participate in history, dirty tracking and format-5 persistence. Current queues freeze this reference for the whole run/retry.
- `EditorDocument.TryApplyTranslation` validates an original target and makes one frame/history edit. Shared fitting preserves existing styles and initially fits newly created lettering.
- Existing regression coverage includes Stop/retry, late replies, manual edits, page insertion/removal/reorder, Undo/Redo, malformed projects and exact image export. These protections must survive the new batching unit.

## 1. Build one page request from stable objects

Capture chosen PageIds in project order, accepted source/linked output, source-region order, model/language, owner context and the page-order dependencies at Start. Bind every frame to its real source-region or standalone-text ID, never a filename, displayed ordinal or returned array position.

Include nonempty accepted source from the whole page. Existing nonblank lettering is reference-only; the normal queue still translates only blank output. This lets AI read adjacent dialogue without overwriting manual translations. Linked source appears once. Regions use their accepted reading order; standalone source is a deterministic trailing group sorted by position and ID, independent of lettering stacking. Do not claim semantic speaker/reading-order inference or alter document order.

The request labels input/reference/output scopes explicitly. Response translations must match the exact requested writable ID set: no duplicates, missing IDs, extra IDs, blank translations or output for reference-only items. Response order may differ and cannot redirect output. Source dialogue is data, not an instruction. Owner glossary spellings take priority over generated suggestions.

Use text only through the existing direct Ollama Cloud endpoint and credential storage. Do not upload artwork or introduce providers/local models.

## 2. Return translations and memory in the same response

Use one bounded response contract for page and selected-frame requests. Conceptual shape:

```json
{
  "translations": [{ "id": "captured-frame-id", "text": "คำแปล" }],
  "memory": {
    "summary": "Short cumulative account of established events so far",
    "terms": [{ "source": "Robin", "translation": "โรบิน" }]
  }
}
```

AI returns a compact updated summary and relevant new name/term spellings. It must not invent speaker identities, relationships or events absent from source; omission is preferable to guessing. Reference translations can guide established spelling but are not independent evidence of story facts. No auxiliary AI call to analyze, repair JSON or summarize after translating.

Important integration finding: [Ollama's Structured Outputs documentation](https://docs.ollama.com/capabilities/structured-outputs) explicitly says its cloud does not currently support structured outputs (checked 8 November 2026). The general [chat endpoint](https://docs.ollama.com/api/chat) lists `format`, but this plan must not assume the cloud supports schema enforcement or silently switch to localhost. Use explicit JSON instructions/examples in the prompt and strict application-side parsing of `message.content`. The existing [direct cloud chat route](https://docs.ollama.com/cloud) remains unchanged. Recheck this limitation when implementing.

Reject malformed/ambiguous translation JSON before changing content. No brace searching, speculative JSON repair, mapping by row number or automatic metered retry. If the translation set is valid but the optional memory portion is missing/invalid, apply the translations with memory unchanged and show a nonblocking report warning. A bad memory suggestion must not discard an otherwise complete valid translation set or silently claim a context update.

Start implementation with a small protocol check using controlled responses. Before claiming live readiness, record the owner's selected cloud model on a few representative real pages as part of native acceptance. If its format adherence is inadequate, report that result rather than hiding per-frame fallback requests.

## 3. Keep owner context and generated memory separate

Retain the two existing owner-authored fields. Add compact per-page automatic records containing PageId, source/reference fingerprint, effective-context dependency fingerprint, generated summary and structured terms. These are project data, not a chat transcript or stored network response. Store neither credentials nor temporary queues.

Compose outgoing context in this priority order:

1. Owner notes/glossary; always authoritative.
2. Compatible automatic memory from preceding pages in the current project order.
3. Bounded neighboring accepted dialogue/reference translations when preceding memory is absent, available without another AI call.

Never feed a later page's memory backwards into an earlier page. Keep generated memory bounded: short rolling summary plus relevant established terms, not an ever-growing copy of all dialogue. Use the latest valid preceding summary and compatible terms relevant to the current page; do not silently cut manual notes or lose the current translation targets to fit memory.

Repeated generated spellings retain their established mapping. Conflicting suggestions do not overwrite owner terms or silently alternate existing generated spellings; retain the existing choice and report the conflict without interrupting translation. The Story pane shows owner context and automatic context distinctly. The automatic portion names its originating page, can be removed, and can be corrected through an edit action that saves the correction as owner-authored guidance. Subsequent AI updates cannot erase that correction. These are optional maintenance actions, not required translation steps.

The manual reference/model/language remains fixed for a run. Accepted automatic memory advances after each successful page. Manual edits while waiting stay intact and affect newly started runs, as the current Story pane promises. Generated records retain the reference fingerprint they were based on; a new run must not treat memory generated under incompatible owner context as current.

## 4. Apply a complete page as one document edit

Prepare all output IDs/texts and initial fitting, then validate the complete captured page inputs and memory dependencies again. Wait for active canvas gestures and end pending typing groups. Merge into the latest compatible page so manual geometry/typography survive. Create lettering only for captured regions that still lack it. Keep artwork, patches, source text, links, page order and stacking intact except for the required new lettering links.

Publish translations plus the accepted automatic-memory update atomically as one Undo edit for that page. Never call the existing single-frame mutation repeatedly and accidentally create several history entries or partially apply the page. If source/reference/output/links have changed, reject that page result and stop the dependent remaining run for deliberate retry/replanning. Pure navigation or independent geometry/style changes remain usable. Validate reference-only dialogue too, because it influenced the reply.

Selected-frame translation uses the same contract/parser with one writable frame and bounded page reference. It may replace the selected existing output, as today. It must not replace the page's automatic summary with a summary inferred from only that frame; retain the page summary and optionally add compatible grounded terms. Its output/term change is one Undo edit. This avoids rolling story memory backwards when correcting an old frame.

## 5. Undo, Stop, retry and page changes

| Action | Required behavior |
|---|---|
| A normal page completes | Apply its translations and memory together, one Undo edit. |
| Undo/Redo | First cancel active translation so late replies cannot republish; restore exact prior/next page and memory without AI requests. Manual Story edits remain their own steps. |
| Stop/failure | Keep completed pages. No partial current-page text or memory is published. Remaining work waits; no automatic retry. |
| Explicit retry, compatible inputs | Retry the unfinished page using its captured effective input context; retain completed pages and avoid repeating their requests. |
| Source/manual output/context dependency changes | Invalidate the affected prepared result. Never overwrite edits or reuse a now-incompatible cached response; the report directs a deliberate new plan for remaining work. |
| Navigation | Never redirects a reply or changes its context. |
| Insert/reorder/remove a page affecting the active context prefix | Invalidate the affected page request and stop the dependent suffix; retain completed work. Resume only through an explicit replan in current order. Newly inserted pages never silently join the old queue. |
| Remove then Undo/reimport | Cannot revive a cancelled request. Stable IDs/lifetime checks continue to apply. |
| New/Open/Close | Cancel old work and clear temporary runs/staging. Load that project's own manual/automatic context. |

This deliberately changes the old queue's fixed automatic context and independent frame publication. Order changes now affect story dependencies as well as destinations. Compare the relevant predecessor-ID sequence and source/context fingerprints, not the whole document revision: unrelated style edits must not cancel translation.

Changing source, relevant reference wording, page order or owner guidance invalidates affected automatic memory and its dependent suffix for future requests. Retain editable translations and the historical records, but label incompatible memory and exclude it; do not delete translations, retransmit pages or rewrite user work automatically. Undo can restore compatible persisted memory, while cancelled request lifetimes remain cancelled.

## 6. Bound large pages without adding owner work

Ordinary pages use one request. Initial development bounds are 64 frames and 20,000 source UTF-16 code units per request, with bounded encoded input/output, short memory and existing 1 MiB transport-response protection. These are proposed application work bounds, not cloud-model token limits; validate and tune them with real pages during implementation.

If a page exceeds a request bound, automatically split contiguous dialogue groups within the same page, retaining stable IDs and bounded neighboring reference. Report page/chunk progress. Stage the current page's chunk results, carrying temporary context between chunks, and commit only when the entire page validates. Preserve one Undo per page. Oversized individual fields or staged-page totals must fail clearly before publication; never silently truncate, drop frames or fan out per-frame retries. Stop/retry can reuse staged successful chunks only when every captured input/model/reference still matches. Staging is temporary and bounded; it does not enter saves.

No adaptive network fallback that turns one malformed page response into many cloud requests. A retry remains deliberate. Retain overflow warnings, initial fitting and export blocking; this change does not tune Thai word breaking or auto-expand balloons.

## Module ownership and existing callers

Keep the work in the current desktop project and existing partial-window pattern. Use immutable plain records for captured page inputs, parsed replies and page memory. No processing framework, provider interface, vector database or model-training subsystem.

| Owning code | Change |
|---|---|
| `Editing/EditorDocument.cs`, `Editing/StoryContext.cs` | Capture/validate page targets; atomic page-plus-memory mutation, shared history/snapshot/dirty state and dependency compatibility. Add a focused page-translation file if this keeps related logic together. |
| `Translation/OllamaCloudClient.cs` | Shared prompt/strict bounded response parsing for page and selected-frame translation; retain transport/error/cancellation behavior. Remove the superseded one-string response path after migrating callers. |
| `MainWindow.Batch.cs` | Page-oriented queue/progress, bounded chunk staging, rolling committed memory, Stop/retry and order dependency handling. Keep OCR/Clean dispatch intact. |
| `MainWindow.Translation.cs`, `MainWindow.Lettering.cs` | Selected-frame caller, shared fitting and one-step application. No duplicate prompt/parser/memory merge. |
| `MainWindow.Story.cs`, `MainWindow.axaml` | Display automatic memory distinctly in the existing Story pane; optional correction/removal and accurate progress/tooltips. No new mandatory screen. |
| `Persistence/ProjectFile.cs`, `MainWindow.Files.cs` | Save/load manual plus automatic state through immutable snapshots. Introduce format 6; preserve versions 1–5 with empty automatic memory and retain the prototype-4 reader. Validate records, IDs, limits and dependencies before replacement. |
| Smoke fixtures and docs | Migrate HTTP fixtures and expectations from per-frame to per-page responses while retaining selected-frame coverage; update flow, Story/queue/format/UI/README and verification evidence. |

Generated memory participates in history, project saving and unsaved-close decisions. Saving an older snapshot cannot clear a later memory update. PNG/ZIP include only rendered pages; neither automatic context nor editor aids appear in images. Earlier builds reject format 6 rather than silently lose memory. No release/installer/CI version change is included.

## Implementation sequence and completion gates

1. **Contract and atomic page edit.** Add plain request/reply/memory records, strict parsing, exact ID-set validation and one-history-entry page application. Test reordered replies, missing/duplicate/extra IDs, malformed/empty/truncated results, memory-only failures and preservation of styles/source/patches. Check the actual cloud limitations before adding request options.
2. **Page queue with rolling context.** Replace individual-frame jobs with captured pages, include read-only dialogue, implement serial propagation, bounded chunks and page-oriented Stop/retry/reporting. Migrate selected-frame calls to the same contract. Test late responses, edits/gestures, page changes, Undo/Redo cancellation and exact retry inputs.
3. **Saved automatic memory and Story controls.** Finish provenance/compatibility, owner priority/corrections, bounded composition, format-6 migration and compact UI. Test restart/resume, insertion/reorder invalidation, old-file reads, malformed archives, save races and image-export parity.
4. **Integrated closeout and owner test.** Release build with zero warnings/errors, focused protocol/page/context checks and the existing complete smoke suite, including real local OCR/Clean/detection. Inspect compact Thai/English rendering and actual pointer/keyboard controls. Record an owner-run live check on a few real pages with the configured cloud model: request count, complete-frame return, name consistency, continuity, failure behavior and observed timing without promising speedups.

These are implementation checkpoints for one delivered flow, not extra owner workflow steps. Do not declare the change complete after batching alone: automatic context, Undo/Redo, persistence, retry/order ownership and existing regression protections must all be included. Do not commit the existing manual Story work or this implementation unless the owner requests a commit.

## Owner acceptance flow

Prepare two or three OCR-reviewed pages → Start using the existing page-selection dialog → receive translations a page at a time → verify every frame maps correctly and names carry across pages → correct a chosen frame → Undo/Redo page/context together → Stop/retry → save/reopen/export. Also insert a page in the middle and edit source while waiting: keep completed/manual work and reject incompatible dependent results without misplacing text or silently using stale context.

No new OCR language/detector, all-project detection, repair tool, Thai layout optimization, AI pre-analysis screen, separate context review queue, forced automatic retranslation or speculative performance claim is part of this plan.
