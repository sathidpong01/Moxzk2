# Manual processing: next implementation

**Historical checkpoints:** the Ollama selection and proposed next steps below record November implementation history, not the current roadmap. Google Gemini Developer API replaced that runtime path on 13 November 2026. [GOOGLE_API_MIGRATION.md](GOOGLE_API_MIGRATION.md) supersedes provider/credential/response-contract decisions here; [APP_FLOW.md](APP_FLOW.md) owns the current order and [Google verification](verification/google-api.md) separates controlled checks from real-account acceptance.

Design and implementation checkpoints, updated 6 November 2026. Selected-source translation, source regions and reviewed OCR are implemented; the owner reports completing the basic per-region flow. The owner then approved manual Clean as the next bounded checkpoint. Its mask/preview/accept flow is implemented and automated checks pass; the owner also reports successful manual Clean and export with a supplied white-balloon sample. See `verification/manual-clean.md` for the exact acceptance boundary. The owner reports that their earlier short manual persistence/export check passed; preceding automated evidence remains in `verification/projects-and-export.md`.

## First checkpoint: translate selected source

Add/edit a text object → enter source in the existing inspector → configure Ollama Cloud if needed → explicitly translate the selected text → edit the translation on the page → Undo/Redo → save/reopen/export.

Start here because `TextObject` already stores `Source` and `Text`, and the inspector, rendering, history and persistence already use them. This proves real processing without first introducing OCR models, a new page schema or an abstract processing framework. It is an intermediate checkpoint on the way to the full one-page OCR/translation flow.

Use Ollama Cloud as the initial translation implementation, following the owner's earlier preference. Configure it independently of imported pages. Use the direct cloud API from C#; no Python process, local Ollama installation or localhost server is needed for this flow. Do not pin a model from an old screenshot or assume a `-cloud` suffix works with the direct cloud endpoint.

## User interaction

- Enable a clearly scoped translate action for one selected object with nonblank source. Keep page/project batch actions disabled until they exist. Selecting a text object is sufficient; no mandatory OCR step.
- Add only the required settings: API key, available cloud model and output language. Default output to Thai. Reuse the existing icon, tooltip, accessible-name and dialog styles. Save the secret in Windows Credential Manager, separately from ordinary application preferences and project content.
- Fetch model names from the cloud API. Preserve the selected name, show failures explicitly and allow retry; do not silently substitute a different model. A model listing alone does not prove inference entitlement or translation quality.
- Send source text and the chosen output language. Do not upload the page image for this text-only checkpoint. Do not log credentials, source dialogue or full request/response bodies.
- Show progress and Cancel while keeping navigation, zoom and editing responsive. Use the existing footer/status conventions without shifting the canvas. No automatic retry that could duplicate a metered inference.
- A deliberate Translate action may replace the captured translation as one undoable edit. Source edits never launch translation automatically. Empty, failed, cancelled or stale results leave existing text intact. The result is committed when complete; streamed partial text does not mutate the document.

## State and ownership

Capture document lifetime, page ID, text ID, source, existing output and language/model settings before starting. Publish by these identities, never by whichever object is selected when the reply arrives.

Compare the relevant captured inputs and existing output before applying. Changed source/output, a missing target, a replaced document or a cancelled operation rejects the result. Navigation and unrelated typography edits should not invalidate useful work. Apply only the returned output to the current target record, retaining its current geometry and style.

Wait for an active text drag to finish before publishing, then end active typing groups. Keep the result as a separate Undo step, and preserve the user's current selection when updating an off-screen target. Undo/Redo must not trigger network requests. A late response after cancellation cannot publish even if the transport finishes successfully.

Start with one translation request at a time. File operations and translation need coordinated status/cancellation ownership: do not reuse the file-operation flag as a document-edit lock. Saving during translation captures current completed content; a result arriving later makes it dirty. Successful New/Open/Close invalidates the old operation. Cancelling a project-replacement decision retains current work.

The existing document-wide `Revision` is too broad as the sole acceptance check: editing a different object would reject the result. Compare the relevant captured content at the document mutation point. Do not add stored processing revisions or a pending-translation state until a flow actually needs them.

## Places the first checkpoint must reach

| Place | Change |
| --- | --- |
| `Editing/EditorDocument.cs` | Update an explicitly identified target with expected input/output checks, one history edit and no selection redirection. Keep mutations independent of controls/network. |
| New focused translation module | Direct `HttpClient` request, bounded response parsing, timeout/cancellation and sanitized failures. Return translated text; never mutate the window/document. No provider factory. |
| Application preferences and credential storage | Selected model/output language outside `.moxzk`; API key in Windows Credential Manager. No Python settings import. |
| `MainWindow.axaml` and a processing partial | Minimal settings, selected-object command, readiness, progress/cancel and result application on the UI thread. Coordinate with `MainWindow.Files.cs`. |
| Smoke checks | Contract failures and actual window/document lifecycle, using controlled responses without consuming cloud quota. |
| README and flow documentation | Actual configuration/use, data sent to cloud, implemented scope and remaining disabled actions. |

Keep the existing single desktop project. `.moxzk` version 1 needs no change for this checkpoint: source and output already persist. Existing canvas/export rendering remains the consumer of the output.

## Acceptance checks

- A real configured request returns a usable Thai translation; the displayed result survives save/reopen and appears in export. Record the tested model and outcome without recording secrets or private dialogue.
- Missing credentials/model/source, authentication errors, quota/rate limits, network failure, timeout, oversized/malformed/empty replies and cancellation retain existing work and explain how to recover.
- Switching page/selection during a reply updates its original target. Editing its source/output prevents replacement. Editing style or a different object remains intact. New/Open/Close and late cancellation cannot publish into replacement work.
- One Undo removes the applied translation; Redo restores it without another request. Failed requests create no history edit. A save completed before a later translation does not clear its dirty state.
- Build/smoke checks pass, followed by a native check of typing focus, progress, Cancel and the configuration dialog. Controlled-response tests do not count as live cloud verification.

## Second checkpoint: read a source region

Implemented foundation: draw/select/move/resize an independent source region, enter accepted source, translate it into linked lettering, and save/reopen/export. Regions have no placeholder output. The Layers list selects both kinds; the inspector edits their shared source and the selected frame's geometry. Deleting a crop retains lettering/source as standalone content; deleting lettering retains the crop for another translation. Both undo. In-flight results validate the original region/link and wait for active crop gestures before applying.

The source-region checkpoint introduced `.moxzk` version 2 with strict region/link validation. The subsequent Clean checkpoint now writes version 3 and reads versions 1/2 without inventing crops/patches or losing existing content. Older version 1/2-only builds cannot reopen new saves; Save As can retain the earlier copy. See `PROJECT_FORMAT.md`. The legacy `.mxpr` waiver does not authorize silently losing new Avalonia projects.

Connected on 6 November 2026: draw/select a source region → local OCR → compare crop/current source and review/edit recognized text → accept → translate → create/update linked lettering. RapidOcrNet 4.2.0 runs its bundled PP-OCRv5 Latin pipeline in C# using ONNX Runtime 1.29.0 and existing SkiaSharp. The current recognizer supports English/Latin only; no Japanese/Chinese/Korean/Thai OCR claim is made. Models ship beside the build rather than downloading at runtime. Regions remain editor overlays excluded from export.

The Python reference uses local ONNX OCR with preprocessing, language dictionaries and CTC decoding; running an ONNX file alone is not equivalent to that OCR flow. Its detector implementation loads `detector-v4-s_int8.onnx` despite RT-DETR-v2 class names. Use these as behavior/model references, not Python dependencies.

The real C# pipeline reads the owner's `ARE YOU AWAKE?` crop including punctuation; larger crops capturing balloon borders produce stray characters. Explicit review is therefore part of the implemented flow. OCR captures document/page/region/geometry/source, rejects changes to those inputs, waits for active gestures and defers review during file/unsaved decisions. Accepting source creates one Undo step, preserves existing output and does not start a cloud request. Cancel/failure changes nothing. See `verification/selected-ocr.md` for exact evidence and limits; vertical Japanese/Chinese model evaluation remains undone.

## Third checkpoint: manual Clean

Approved by the owner after comparing remaining work against the direction to complete manual page processing before automation. Select an existing source region → paint a temporary mask in its context crop → generate a local LaMa preview → compare → Apply/Cancel. Keep original artwork separate from accepted patches and lettering. Mask edits invalidate output; applying validates page/patch/crop ownership and mask revision. A patch creates one Undo step and survives project roundtrip/export. The scope is a context crop up to 1024 × 1024, at most 128 patches per page, CPU inference and the single pinned Apache-2.0 manga LaMa model. See `verification/manual-clean.md`.

Following the Clean checkpoint, the owner approved completing page management before multi-page orchestration: middle insertion, reordering and removal with history, processing ownership, project persistence and export checks. Existing translations/source regions/Clean patches and their internal order must stay with their original page when new images are inserted. See `verification/page-management.md`.

After page management, the owner requested starting the next plan phase. Its first bounded operation is the selected-page translation queue described in `BATCH_TRANSLATION.md`: existing accepted source with blank output, explicit page selection, sequential requests, safe result ownership, progress/report, Stop and deliberate retry. Nonblank output is retained. This implements one multi-page operation, not automatic OCR/translation/Clean chaining.

Subsequent checkpoints added reviewed batch OCR (`BATCH_OCR.md`, owner accepted), reviewed current-page detection (`DETECTION.md`), explicit mask assistance (`CLEAN_MASK_ASSIST.md`, owner used successfully) and a reviewed multi-region Clean queue (`BATCH_CLEAN.md`). Owner-authored Story notes/glossary and page translation with optional automatic memory are implemented (`STORY_CONTEXT.md`, `PAGE_TRANSLATION.md`). Batch detection, automatic retranslation and additional providers remain outside this checkpoint. Each earns its own usable checkpoint; earlier missing-feature observations do not authorize all subsequent features.

## Sources checked

- Local reference: `D:/Project/Moxzk V2/app/controllers/manual_workflow.py`, `modules/translation/service.py`, `modules/translation/llm/ollama_provider.py`, `modules/ocr/ppocr/engine.py`, `modules/ocr/ppocr/preprocessing.py`, `modules/detection/rtdetr_v2_onnx.py`. Inspected read-only; Python worktree remains separate.
- [Ollama Cloud](https://docs.ollama.com/cloud): direct authenticated chat, cloud model discovery and no local installation requirement.
- [Ollama chat API](https://docs.ollama.com/api/chat): message response and non-streaming request option.
- [ONNX Runtime C#](https://onnxruntime.ai/docs/get-started/with-csharp.html): managed inference entry point; this does not validate any particular OCR model.
- [Windows CredWriteW](https://learn.microsoft.com/en-us/windows/win32/api/wincred/nf-wincred-credwritew): per-user credential storage entry point; isolated native roundtrip/rollback checks are recorded in the verification document.
