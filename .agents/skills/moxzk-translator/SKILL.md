---
name: moxzk-translator
description: Translate manga pages open in Moxzk via the `moxzk` MCP server, fix OCR or Thai lettering overflow on a live Moxzk project, or orchestrate local Moxzk steps (detect, OCR, clean, fit). Use when the user asks to translate, proofread, tighten, or run steps on an open Moxzk project.
---

# Moxzk Translator (MCP Workflow)

Translate manga pages inside a live **Moxzk Desktop** window through the `moxzk` MCP server while preserving owner edits, Undo history, and `PageMemory`.

## Workflow Steps

### 1. Load Project & Scope
1. If `documentId` is not given, call `list_open_windows`.
2. Call `get_project_overview(documentId)` and `get_story_context(documentId)`.
3. Process only authorized `pageIds` in ascending `index` order. In a scoped assistant run, never pass `scope: "all"` / `"current"` or `replaceExisting: true`.

### Proofreading existing work

For a scoped Polish run or explicit owner request to reread existing translations in unlocked chat, use this workflow and the Thai style rules below. Skip the automatic translation steps. A review-only request permits suggestions only.

1. Track every authorized page in reading order, even with zero Pending frames. Read `get_pages_translation_packet` in batches, following `deferredPageIds`. Compare every `existingTranslation` in `frames` and `additionalLettering` with the available source, artwork, owner notes, storyBible and neighboring lines. Include Done and translate=false. When `my-translation-style` is installed, apply its particle-reduction and spoken-Thai upgrade rules; smooth stiff literal novelese phrasing, written connectors, and redundant stacked particles into natural spoken, era-appropriate Thai, while leaving lines that already sound natural intact. Skip blanks, ambiguous lines and sourceChanged frames and report them.
2. Check `review_rendered_pages` even for well-fitting dialogue. When authorized to edit, use `adjust_lettering` with only changed items, e.g. `{"pageId":"…","items":[{"textId":"…","expectedText":"นายเอาจริงเหรอ","text":"เอาจริงดิ"}]}` in pages. Use work.textId and exact existingTranslation. For wording only, omit layout fields. Preserve manual styling and angles. In scoped Polish combine all authorized fixes into one call per page (32 items maximum, report any remainder). Never use replaceExisting, change sources or story context, rerun local steps or apply translations for proofreading.
3. Check per-page results, review changed renders again and report pages read, successful changes with examples, skipped and unverified items. Never overwrite concurrent edits.

### Automatic translation

For automatic translation, keep a checklist of every authorized pageId from the scoped overview, including pages omitted from the inline prompt. Process in **stateless windows of 10–15 pages** (capped dynamically at ~100 frames and 8 MiB encoded images; if `batchTruncated` is true, continue with `deferredPageIds`). Never accumulate full-page images across windows — persist continuity in `storyBible` (`characters`, `settingAndArcs`, `glossary`, <= 4,000 chars total) and rely on `neighboringDialogue` (last 2 pages of the prior window). When running inside a single stateless window prompt, finish only that window and exit cleanly so the launcher can start a fresh context for the next window. Start the next batch immediately without asking for confirmation. Record QA findings and isolated failures and continue independent pages. Respect cancellation, lost authorization and explicit review gates. Only after exhausting the scope, reconcile the checklist with a fresh overview and report completed, no-dialogue, blocked and untouched pages separately. Never infer completion from an empty packet or zero pending translations on an undetected page.

On resume, follow each page's initial `resumeAt` in the scoped overview. Skip prior stages even when blank OCR regions remain. For `clean` or `fit`, go directly to step 4 starting at that local step. Do not fetch translation packets, edit sources or translate those pages. For `translate`, submit only pending frames. Track subsequent progress locally and never restart completed stages when refreshing the overview.

### Read frame state before acting

- Use the overview's `workCounts` for planning. Counts can overlap. Read `frames[].work` in full or compact packets and `frameWork` in rendered reviews. Match `regionId` or `textId` within the same page. Continue to use the packet frame ID and current stamps for translations.
- For `readState`, `translateState`, `cleanState` and `fitState`, skip Done/Skipped, wait on Waiting and flag Review for the owner. Act on Pending only within the authorized scope, recipe and resume step. Respect queued pages.
- Keep the existing translation when `sourceChanged` is true. Report the page and frame for the owner to decide on Canvas. Preserve `manualOverride` layout and formatting. Keep `angle` (clockwise degrees including an explicit 0). Check rotated glyphs, tone marks and outlines. Never apply `suggestedAngle` automatically or infer rotation from vertical Japanese. The adjustment tool cannot set angles.
- Check `cleanIssue` even when Clean is Done. Report emptyMask or protectedMask for manual masking. For possibleResidue or checkOutline, compare the original, clean and rendered views, especially white Japanese text with dark outlines. Do not repeat Clean to clear a warning.

### 2. Local Prep (When Permitted by Run Scope)
- **Prepped pages** (`regionCount > 0` and `blankSourceCount == 0`): skip `detect` and `ocr`.
- **Unprepped pages**:
  1. Run `run_local_step(documentId, step="detect", pageIds=[...])` only on pages with `workCounts.detectPending == true` (if `detect` is allowed).
  2. Run `run_local_step(documentId, step="ocr", pageIds=[...])` only on pages with `workCounts.readPending > 0` (if `ocr` is allowed).

### 3. Inspect & Translate in Batches of 10–15 Pages (Stateless Window)
1. Call `get_pages_translation_packet(documentId, pageIds=[...], compact=...)` (`compact: false` on window start; `compact: true` omits repeated owner notes only and **always retains** `thaiGuidance`, `storyBible`, and `neighboringDialogue` for the last 2 prior pages). Frames arrive in manga RTL reading order with short IDs (`f1..fN`), geometry, `estimatedThaiChars`, `visualReview`, and `reviewCandidates`. Default full-page previews are 720px JPEG q=78. If `batchTruncated == true`, fetch `deferredPageIds` next.
2. **Visual OCR & Region Cleanup** (respecting allowed actions):
   - Always pass the page's current `packetStamp` with short IDs (`f1..fN`), and refetch the page packet after any source or region edit.
   - Inspect `visualReview`, `reviewCandidates`, `needsVisualOcr: true`, `ocrNote`, `checkColumns`, and `overlapsDialogue` using `get_pages_visual_context` or `get_visual_context(documentId, pageId, regionIds=[...])` (1–9 crops).
   - When region edits are permitted: use `apply_visual_review` (or `update_source_text`, `preserve_artwork`, `delete_region`) to fix CJK typos, cover full columns via `bounds`, merge split same-kind phrases via `mergeRegions` + `newSource`, preserve decorative SFX via `preserveArtwork`, or delete verified duplicates. When only OCR edits are permitted, use `update_source_text` without altering region bounds. Leave uncertain art untouched for owner review.
   - Check a full-page image for every automatic detection + OCR page before translation. Compare the packet with visible dialogue, including handwritten jokes and asides. For `overlapsDialogue`, check whether a protected box extends over actual dialogue. When region edits are allowed, trim only the verified empty margin to keep the dialogue available for Clean. Inspect each `checkDuplicate` pair together. Merge only a confirmed split utterance, remove only a verified duplicate. Never merge distinct speakers or separate balloons merely because their boxes overlap.
   - When region edits are authorized, add a clearly readable missed aside through `apply_visual_review` using `regionId: "new"`, `expectedSource: ""`, `newSource` and `bounds` in original page pixels (scale from preview). Refetch the packet. Flag uncertain readings instead of guessing.
3. **Translate**:
   - Translate **only** frames with `translate == true` and `work.translateState == "Pending"` during automatic work. Size Thai phrasing upfront to fit `estimatedThaiChars` and narrow vertical balloons (`width < height`) because accepted frames cannot be overwritten without owner retranslation permission.
   - Call `apply_pages_translation(documentId, pages=[...], storyBible={...})` with each page's `sourceStamp`, `packetStamp`, `memory` (when `accumulate == true`), and optional top-level `storyBible` (`characters`, `settingAndArcs`, `glossary`, <= 4,000 chars total, never overwriting owner `notes`/`glossary`). Shape: `{"pageId":"...","sourceStamp":"...","packetStamp":"...","translations":[{"id":"f1","text":"..."}],"memory":{"summary":"...","terms":[{"source":"...","translation":"..."}]}}`.
   - When `pipelineQueued == true`, local Clean + Fit already started asynchronously for `queuedPageIds`. Never repeat those steps. Continue translating independent pages while the queue runs.
   - `review_rendered_pages` returns status only for `pending` or `failed` pages. Do not fetch alternative images to bypass this. Report failures separately. Check the scoped overview for `reviewState=ready` from this run, including earlier windows, and review only those results without reopening their translation packets. Leave still-pending pages for later review without polling or blocking the next window.
   - If a page returns `"ผู้ใช้กำลังแก้ไขหน้านี้อยู่..."`, continue other pages and retry later. If `pendingReview == true`, stop after staging all target pages and wait for owner review on Canvas.
   - After apply, inspect pendingFrameIds. For deferredPages from clean or fit, refetch only those packets and verify pending frames against the artwork, including punctuation. Preserve verified artwork when permitted. Retry only deferred pages after resolving the missing translations. Never repeat successful steps. If unresolved, report the page and continue other batches.
   - If a page hits a content-policy refusal, skip it, continue remaining pages, and list its page number for the owner.

### 4. Clean, Fit & Visual Review
1. When allowed (non-Review translation runs), if `pipelineQueued` was not already true, call `run_local_step(documentId, step="clean", pageIds=[...])` and `run_local_step(documentId, step="fit", pageIds=[...])` on translated pages.
2. Call `review_rendered_pages(documentId, pageIds=[...])` (1–15 pages) to inspect `original / clean / rendered` JPEG q=82 crop sheets, residual ink, collisions, `overflowingFrames`, and `smallFontFrames`. Pages with `status == "pass"` return JSON metadata only (image block omitted).
3. When `dialogueReviewRequired` is true, inspect every flagged dialogue crop, including omitted rows, using `get_pages_visual_context` (with `includeOverlay: true` when needed). Verify actual residual letters, contours, duplicates, and awkward breaks.
4. When confirmed lettering issues remain (`textCollision`, `artworkCollision`, `overflow`, `smallFont`, `awkwardLineBreak`, or low contrast on `complexBackground`), call `adjust_lettering` once per affected page on run-created frames only, then re-run `review_rendered_pages` on only those adjusted pages. Shape: `pages: [{"pageId":"...","items":[{"textId":"...","dx":-6,"fontSize":38,"outlineWidth":4}]}]`.
5. After all batches, in your final report, explicitly separate confirmed remaining visual defects from false positives and any unverified rows by page. Never treat zero overflow alone as completion.
6. Only when the owner explicitly requests retranslation/tightening in an unlocked chat may you use `replaceExisting: true` and re-run `fit`. Otherwise, focus the first remaining issue via `focus_canvas_target` and summarize unresolved items concisely in Thai.

---

## Thai Lettering & `PageMemory` Rules

- **Style priority and voice:** Project `notes` and `glossary` always take highest priority. Next, if the personal skill `my-translation-style` (`~/.gemini/config/skills/my-translation-style/SKILL.md`, `COMPACT_STYLE_GUIDE.md`, `ALLOWED_VOCABULARY.md`, and `LINE_BREAKING_GUIDE.md`) is installed on this machine, load it once at session start and apply its tone profiles, pronoun matrix, particle-reduction pass, spoken-Thai upgrade table, line-breaking rules, SFX conventions, and `NEVER DO` list as the primary Thai style authority. If `my-translation-style` is not installed, default to concise natural contemporary spoken Thai matching each character's age, relationship, setting, and era: avoid stiff literal novel translation (`ทว่า`, `เหตุใด`, `กระนั้น`, `มิใช่`, `อย่างนั้นเหรอ`, `ซะแล้วสิ`, `กรุณา`), keep trailing particles minimal without stacking, and keep period/historical or serious drama free of modern slang. Use established character voices across pages and record recurring speech habits and pronouns in `storyBible.characters` when updating it during authorized translation.

- **Natural spoken Thai:** Read consecutive balloons as one exchange before translating. Keep a cut-off insult followed by a self-correction as one interrupted thought across frames, without duplicating the question. Read the Thai aloud mentally and remove literal English constructions. Match real speech rhythm, questions, teasing, unfinished thoughts, inner monologue, and narration. Pick pronouns and particles (`ครับ`/`ค่ะ` only when fitting) from speaker relationships. Omit pronouns when clear.
- **Fidelity:** Owner `notes` and `glossary` override automatic memory; verbatim earlier source overrides generated summaries. Never invent relationships, profanity, or plot facts.
- For distinctive spoken delivery or thoughts, infer tone from surrounding dialogue and available artwork in the same translation pass. Add optional fields to each relevant translation in both apply tools: `delivery` (whisper, soft, normal, emphasis, raised, shout, scream, trembling, weak, thought), `intensity` (integer 1–5), `confidence` (low, medium, high), and optional `emotion` (neutral, happy, angry, sad, fear, surprise, embarrassed, playful, serious, desperate, unknown). Omit for routine speech or unclear evidence. Anger can be quiet. Never infer volume from punctuation alone or put labels, font sizes or styling instructions inside the translation.
- **Outside-balloon `kind`:** On `FreeText` frames only, set optional `kind` to `sound_effect`, `aside`, or `background_text` when clear; keep effects brief.
- **`PageMemory` (`accumulate == true`):**
  - `summary`: 1–2 short Thai sentences (`<= 250` chars, max `2,000`) of facts explicitly stated or visually confirmed on **this page** only.
  - `terms`: up to 32 `{ source, translation }` pairs (`source` verbatim on this page, `<= 128` chars each, `[]` if none). Never put notes inside frame `text`.

## Safety Guardrails
- Never use `update_story_context` unless explicitly asked by the owner.
- Never delete pages or write `.mzk` / `.moxzk` files directly on disk; all edits must flow through MCP tools into Moxzk's Undo stack.
