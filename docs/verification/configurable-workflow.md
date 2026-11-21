# Configurable workflow and Google image input

Implemented 21 November 2026 on `codex/avalonia`, following the owner-approved [plan](../CONFIGURABLE_WORKFLOW_PLAN.md). This is local development work, not a packaged release or production deployment. Ollama is not used by this Avalonia workflow; the separate Python implementation was not changed.

## Using the flow

1. Import pages, click ▶, and choose current/individual/all pages.
2. Set Detect / Read / Translate / Clean / Fit independently to Skip, Review or Automatic. Detect-only processes the whole selection and stops at region review without OCR/Google/Clean.
3. By-stage traversal is the default. Advanced → By page completes each captured page before the next, like the earlier Python flow. Advanced also offers source comparison, explicit replacement of existing translations and an undoable remembered project recipe. These overwrite choices are per run, not stored as standing authorization in a recipe.
4. Review drafts in the report. Accept Detect for each page, then Back to correct region geometry on the workspace before Continue. Read captures the corrected regions. Read review supports source comparison, corrected drafts, accept/skip per region and grouped page acceptance. Unclear/empty Google readings always require review. Translate review accepts one page before later pages use its context.
5. Clean suggests a mask, generates a preview and keeps it separate from artwork until accepted. Review supports mask paint/erase, brush size, Suggest, Preview, original comparison and inclusion per region. Changing a mask invalidates its generated patch. Automatic acceptance requires disjoint masks. Fit only touches lettering produced by this run when Translate is enabled; Fit-only uses existing lettering. Automatic fitting never shrinks below the existing 12 px floor; remaining overflow still blocks export.
6. Back hides the report. Clipboard reopens it; Stop cancels pending work; Retry retries failed/unfinished work without rerunning accepted jobs. End retains accepted content. The workflow owns one Undo per page/stage; editing/accepting one reading remains its own explicit edit.
7. After accepting a stage, “Check gaps” explicitly sends the original page to Google. Google selects from up to 64 stable local-detector candidate IDs and can describe other uncovered text. Candidate boxes are shown for owner selection; descriptions require a manually drawn region. No model-generated coordinates are applied, and coverage is not guaranteed.

Earlier individual queues remain under Advanced → Single operation. Their existing batch limits remain; the new workflow continues across those legacy OCR/Clean queue boundaries.

## Settings and storage

Main gear or Ctrl+, opens the single Settings window; the model gear opens the same form. Its categories expose Google key/model/language/thinking, per-stage defaults/traversal/timeout, image reading and translation image policy, crop/payload limits, installed local models and recovery. The fixed Save/Cancel footer applies to the whole draft. Test text/Test selected crop use current form values and send only on an explicit click.

Google Read and translation images are independent. Read selects Local English/Latin OCR or Google; its page-overview checkbox is separate from Translate's None / Crops / Crops + overview. Crops use original artwork, preserving crop pixels/aspect; only an optional overview is resized. Encoding runs off the UI thread. Image groups split when their encoded size exceeds the app budget; an oversized individual crop pauses with an actionable error. The default budget is 4 crops, 8 MiB per encoded request, 300 seconds and one Google request at a time. No automatic retry, model switch or provider fallback is performed.

`settings.json` in `%LOCALAPPDATA%/Moxzk/Avalonia` is the sole preference file after Save. If absent, the Google values from `translation.json` are read, preserving the existing credential target. Python settings are not imported. Secrets stay in Windows Credential Manager or the process-only development override supplied by `scripts/dev.ps1`; settings, projects, run manifests and reports contain no key.

Format 9 `.moxzk` stores accepted content plus an optional recipe. It reads formats 1–9. Recipe edits participate in dirty/save snapshots and Undo/Redo. Pending drafts/status are hashed local blobs under `workflows/<hash-of-normalized-project-path>`; Save As copies this cache and switching a saved project restores pending status without starting processing. A failed cache move does not undo a successful project save. Unsaved-project drafts are session data until first Save; moving only a project file to another computer does not transfer pending drafts. Blob hashes are checked, each blob is at most 16 MiB, each project-path cache is capped at 1 GiB, and malformed/stale drafts cannot replace accepted document content. No cache pruning deletes pending work automatically. Use Open data folder to inspect local cache storage when full.

Existing file limits remain: 1,000 pages; 1,000 regions/text objects and 128 patches per page; 512 MiB total accepted artwork/patch bytes. These are data bounds, not a hardware performance promise. Run preflight displays these limits and current accepted image bytes.

## Verification

Build and focused checks:

```powershell
dotnet build Moxzk.slnx -c Release --no-restore -warnaserror
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --automation artifacts/automation-checks-final
dotnet run --project tests/Moxzk.Smoke -c Release --no-build -- --automation-fixtures artifacts/automation-school-festival
```

Controlled automation checks cover 300 Google Read targets, 34 Clean targets, all five stages in page-wise order, stage-wide barriers, corrected Detect geometry, source/late-response preservation, explicit retry, strict response/coverage IDs, unclear-reading review, source/image independence, original-image input after Clean/lettering, grouped Undo, recipe history, Save/Open edited draft resume, corrupted blob rejection and whole-form Settings Save/Cancel. Controlled local processors isolate orchestration; they are not OCR/Clean quality measurements. Existing smoke checks separately exercise real pinned detection, English OCR and LaMa/masks, save/export, cancellation, stale targets, recovery and editor history.

The real four-page School Festival Detect-only check produced 12 / 16 / 14 / 15 candidates, all as unaccepted drafts, with no OCR/Google/Clean and a successful saved-project draft reopen. These counts are not accuracy or precision/recall scores. Evidence is under ignored `artifacts/automation-school-festival/`.

The full smoke suite passed with the installed detector/LaMa and the standard English processing fixture, including the new automation checks. The final focused automation repeat passed, also covering pending-only filtering, Clean/Fit review acceptance, independent Read overview settings and fallback to original-source context when any translation chunk lacks a usable summary. Headless render evidence is under ignored `artifacts/automation-checks-final/` and `artifacts/automation-final/`. Headless control input/rendering is not physical device acceptance.

Native Windows checks opened the workspace and Settings, switched to Workflow and verified the fixed footer and accessible controls. Computer Use was stopped at the owner's request and was not used afterward. Native import/workflow, DPI, IME and screen-reader acceptance are not claimed.

## Bounded live Google test

The owner-authorized local `.env` key was used without printing it. The image trial used `01-easy-balloons.png` and the partial pixel transcriptions in [READING_ANNOTATIONS.json](../../tests/fixtures/school-festival/READING_ANNOTATIONS.json). This is three selected readable samples, not a general language or dense-page accuracy benchmark.

| Model / thinking | Outcome |
| --- | --- |
| `gemini-3.8-flash` / low | Crop+overview Read timed out at 300 seconds before a response. Accepted content remained intact. No automatic retry was used. |
| `gemini-3.1-flash-lite` / minimal | Three crops + overview Read, text-only translation and image-assisted translation each returned HTTP 200. All exact region IDs were retained; English, Chinese and Japanese sample text matched the pixel transcription after whitespace normalization. |

For the passing single trial: image preparation 0.42 s; Read 4.61 s; text translation 3.81 s; image-assisted translation 4.35 s. These are individual observations, not a repeated performance benchmark. Both translation paths produced Thai for all three frames from the same accepted sources; phrasing differed. The test establishes request/response and selected-sample behavior, not that images improve translation quality. Sanitized reports remain in ignored `artifacts/live-google-check/vision-report.json` and `vision-flash-timeout-report.json`.

Dense/occluded text, vertical Japanese, effects, full-page missing-text accuracy and Google Clean quality have not received independent language/owner acceptance. The app never treats model-provided confidence as calibrated accuracy. No claim is made that every free-tier model is available or completes within the configured timeout.
