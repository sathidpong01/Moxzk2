# Reviewed OCR across existing regions

Implemented after translation queues and lettering correction: select pages, read their existing regions with blank source locally, review/edit suggestions, then explicitly accept one/all compatible results. Existing accepted source and lettering remain untouched. This extends the existing English/Latin runtime, not language coverage, detection or automatic Clean/translation. See [verification](verification/batch-ocr.md).

The owner has reported testing the delivered workflow successfully in the actual app, including export and Undo/Redo. This checkpoint is ready for commit; it does not select the next feature automatically.

Reuse page selection in the batch dialog and crop/current-source/editor controls in OCR review. Keep navigation responsive, process sequentially and support Stop, report/reopen and explicit retry of failed/waiting items. Hold at most 256 crop suggestions per run (previews are at most 320×180); show this bound before Start. A larger selection reads its first 256 eligible regions in project/region order. Accepted regions leave the blank-source scope for a later run.

Capture document/page/region/geometry/source, validate before reading/review/accept, and reject removed/changed targets. Removing a page invalidates its work even across Undo. New/Open/Close cancel and clear the old session. Applying each accepted suggestion is one existing document history step, preserving output/styles/artwork and sending no cloud request. Reading/editing a suggestion alone does not dirty/save/export project content. A reopened report retains draft review edits; New/Open clears them.

Check real multi-region OCR, partial success, review edits and explicit accept-one/all, Stop/retry, stale geometry/source, page insertion/reorder/removal/Undo/replacement, unchanged lettering, history/persistence/export and compact modal layout. Record native/manual and controlled checks separately. Do not choose a later feature from the owner's list of missing capabilities.
