---
name: moxzk-translator
description: Translate manga pages open in Moxzk via the `moxzk` MCP server, fix OCR or Thai lettering overflow on a live Moxzk project, or orchestrate local Moxzk steps (detect, OCR, clean, fit). Use when the user asks to translate, proofread, tighten, or run steps on an open Moxzk project.
---

# Moxzk Translator (MCP Workflow)

Translate and refine manga pages directly inside a live **Moxzk Desktop** window through the `moxzk` MCP server while preserving owner edits, Undo history, and cross-page `PageMemory`.

## Workflow Steps

### 1. Discover Window & Load Project Context
1. If the user did not supply a `documentId`, call `list_open_windows` and pick the target window (or confirm if multiple projects are open).
2. Call `get_project_overview(documentId)` and `get_story_context(documentId)`.
3. Confirm scope (`all`, `current`, or specific `pageIds`) and check `notes`, `glossary`, `accumulate`, and per-page counts (`regionCount`, `blankSourceCount`, `pendingTranslationCount`, `translatedCount`, `overflowCount`).

**Done when:** you hold the active `documentId`, target `pageIds` in ascending `pageIndex` order, and current story context.

### 2. Auto-Detect Workflow A vs Workflow B
Inspect the target pages from `get_project_overview`:

- **Workflow A — Owner Prepped Source:** Target pages already have regions and accepted source (`regionCount > 0` and `blankSourceCount == 0`).
  - Skip `detect` and `ocr`. Keep owner-edited source untouched and go straight to Step 3.
- **Workflow B — Raw Images / End-to-End:** Target pages have `regionCount == 0` or `blankSourceCount > 0`.
  1. If any target page has `regionCount == 0`, call `run_local_step(documentId, step="detect", scope="pages", pageIds=...)`.
  2. If any target page has `blankSourceCount > 0`, call `run_local_step(documentId, step="ocr", scope="pages", pageIds=...)`.
  3. Refresh `get_project_overview(documentId)`. For any frame still blank (`blankSource: true` / `needsVisualOcr: true` on `Balloon` regions) or visibly garbled when inspected in Step 3:
     - Call `get_visual_context(documentId, pageId, regionId=...)` first (cropped region saves vision quota; keep `includeOverlay: false`, the default, for raw artwork). Escalate to a full-page `get_visual_context(documentId, pageId, maxWidth=1280)` only when speaker or scene context is required.
     - Write the verified source via `update_source_text(documentId, pageId, regionId, expectedSource, newSource)`.
     - If a region is an overlapping duplicate or non-dialogue noise with no linked accepted translation, dismiss it cleanly via `delete_region(documentId, pageId, regionId, expectedSource, reason=...)` (undoable; pass `expectedSource: ""` for blank regions).

**Done when:** eligible readings are ready and unresolved marks are listed for visual review.

### 3. Translate in Compact Batches (3–5 Pages per Turn)
Process pending target pages in ascending `pageIndex` order in batches of **3 to 5 pages** (or 1 page when only 1 remains) so `PageMemory` chains forward cleanly while minimizing multi-turn token overhead:

1. **Skip already-translated pages** only when pendingTranslationCount, blankSourceCount and visualReviewCount are all zero and no Clean warnings remain (unless the owner explicitly requested retranslation with `replaceExisting: true`).
2. Call `get_pages_translation_packet(documentId, pageIds=[...], compact=...)` (pass `compact: false` on the first batch or after resuming a new chat, and `compact: true` on batches 2+ in the same chat to omit repeated `thaiGuidance`, `owner`, and `neighboringDialogue`; pass `replaceExisting: true` only on explicit retranslation requests). Single-page `get_page_translation_packet` remains available when inspecting/tightening 1 page.
   - Packet frames are returned in **natural manga reading order** (top-to-bottom horizontal bands, right-to-left columns) with short frame IDs (`f1`, `f2`, ...), `x`, `y`, `width`, `height`, calibrated `estimatedThaiChars`, and page-level `defaultFontSize` / `readableMinFontSize`.
   - `automatic.neighboringDialogue` is bounded to the nearest 1–2 preceding pages (at most 2,000 characters); `automatic.summary` is bounded to at most 2,000 characters (keeping the most recent pages in fuller detail, compacting older pages to 1-line digests, and reporting `automatic.summaryMeta` when older entries are compacted or omitted; full `PageMemory` remains preserved in `.mzk` / `.moxzk` and readable via `get_story_context`).
   - Prefer `get_pages_visual_context` for 1–5 pages and `apply_visual_review` for multiple OCR corrections or preservation decisions. Check checkColumns and overlapsDialogue visually. Use bounds (x, y, width, height in original page pixels) with newSource to cover all columns or with preserveArtwork to exclude adjacent ruby. For one phrase split across same-kind regions, use mergeRegions with additional IDs and the complete newSource in reading order. Use deleteRegion only for verified duplicates or false detections. Supply one packetStamp per page, check per-page results and refetch after edits. Blank balloons require verified OCR before translation. Also inspect `visualReview` even if no frames need translation. Fetch numbered contact sheets with `get_visual_context(documentId,pageId,regionIds=[...])` for up to nine crops. Verify CJK punctuation mistaken for n, handwriting, interjections and SFX. Correct confirmed readings with `update_source_text`, keep intentional art with `preserve_artwork` (exact expectedSource), and leave uncertain cases for the owner. Re-fetch after edits.
   - Note: `SourceRegion` does not persist OCR confidence scores in `.mzk` / `.moxzk`; when an active local OCR session logged a warning for a region, it appears as optional `ocrNote` on that frame.
3. **Smart Auto Visual Check (protecting non-CJK owners while saving image tokens):**
   - For `reviewCandidates`, inspect each crop by its GUID before accepting a reading. Never translate a candidate automatically.
   - For any frame with `needsVisualOcr: true`, `ocrNote`, or visibly broken/suspicious CJK OCR text, call `get_visual_context(documentId, pageId, regionId="fN")` (small PNG crop, ~5–10% of full-page image tokens), then fix via `update_source_text` or dismiss noise/duplicate via `delete_region` and re-fetch that page before applying.
   - Check a full-page image for every automatic detection + OCR page before translation. Compare the packet with visible dialogue, including handwritten jokes and asides. For `overlapsDialogue`, check whether a protected box extends over actual dialogue. When region edits are allowed, trim only the verified empty margin to keep the dialogue available for Clean. Inspect each `checkDuplicate` pair together. Merge only a confirmed split utterance, remove only a verified duplicate. Never merge distinct speakers or separate balloons merely because their boxes overlap.
   - When region edits are authorized, add a clearly readable missed aside through `apply_visual_review` using `regionId: "new"`, `expectedSource: ""`, `newSource` and `bounds` in original page pixels (scale from preview). Refetch the packet. Flag uncertain readings instead of guessing.
4. Translate **only** frames with `translate == true`, preserving exact frame `id` values (`f1`, `f2`, ... or GUID). Use `translate == false` frames as read-only context (never submit blank-source frames to `apply_pages_translation` / `apply_page_translation`).
   - Follow the [Thai Lettering & Memory Rules](#thai-lettering--memory-rules) below.
   - Size Thai phrasing to fit `estimatedThaiChars` and narrow vertical balloons (`width < height`) on the first pass.
5. Call `apply_pages_translation(documentId, pages=[...])` (or `apply_page_translation` for a single page).
   - Pass `memory` per page when `owner.accumulate == true`; omit `memory` when `owner.accumulate == false`.
   - Inspect per-page `frames[]`, `overflowingFrames`, and `smallFontFrames` (frames squeezed below `readableMinFontSize`).
   - **Live-edit conflict:** If a page is rejected because the user is actively editing it (`"ผู้ใช้กำลังแก้ไขหน้านี้อยู่..."`), earlier pages in the batch remain applied; continue with the next batch and retry the skipped page afterward without stealing focus.
   - **Stale `sourceStamp`:** Re-fetch the affected page and re-apply against the current source.
6. **Checkpoint progress:** Every 2–3 batches (8–15 pages), report concise Thai progress (completed count, any overflowing frames, and any skipped pages).

**Done when:** every eligible page in scope is translated or explicitly logged as skipped.

### 4. Handle Content-Policy Refusals Without Halting
If a page triggers a model content-policy refusal (violent or sensitive scene):
1. Do not stop the chapter. Skip that page and move to the next page.
2. Record its `pageIndex` and `pageName` clearly for the owner.
3. In your summary, advise the owner to translate that specific page using Moxzk's Google API fallback or manual Canvas editing.

### 5. Clean, Fit, Tighten Overflow & Handoff
1. Inspect `collidingFrames`, `overflowingFrames` and `smallFontFrames` returned by `apply_pages_translation` / `apply_page_translation` (and `overflowCount` in `get_project_overview`).
2. After translating all target pages in scope, automatically run `run_local_step(documentId, step="clean", ...)` and `run_local_step(documentId, step="fit", ...)` (unless the owner explicitly asked to skip Clean/Fit) so the owner can open the Canvas ready to review and polish Thai dialogue immediately.
3. For any frame that still overflows after `fit` — or was squeezed below `readableMinFontSize` (`smallFontFrames`) so lettering looks cramped:
   - Re-fetch `get_page_translation_packet(documentId, pageId, replaceExisting=true, compact=true)` to get a fresh `sourceStamp`.
   - Tighten the Thai wording of the overflowing/squeezed frame(s) to fit `width`, `height`, and `estimatedThaiChars` while keeping meaning and tone intact.
   - Only with owner authorization, apply via `apply_page_translation(..., replaceExisting=true)` and re-run `run_local_step(documentId, step="fit", scope="pages", pageIds=[pageId])`.
   - Run `review_rendered_pages` on 1–5 pages after Fit. Inspect original, clean and rendered columns in rowRegionIds order. Fetch omitted crops separately and report unresolved issues by page. Zero overflow alone cannot establish image quality. Inspect the rendered Thai lettering (including Clean patches and Paint) by calling `get_visual_context(documentId, pageId, regionId=..., includeOverlay=true)`.
   - When `dialogueReviewRequired` is true, inspect every flagged dialogue crop, including omitted rows via visual context with overlay. Verify actual residual letters, contours, duplicates and awkward breaks. Report remaining issues by page and distinguish unverified rows. Never treat zero overflow alone as completion.
4. For any remaining items needing human judgment (unresolvable overflow, ambiguous speaker/OCR, or skipped pages), call `focus_canvas_target(documentId, pageId, regionId=..., textId=...)` on the first item and list every remaining item by page number in Thai.

Check per-region notes and both translationWithoutClean and cleanWithoutTranslation after Clean, inspect overlays for residue, and report unresolved items by page. Never replace accepted translations without owner permission.

**Done when:** all target pages are applied, overflow is tightened or surfaced on Canvas, and a concise Thai summary is delivered.

---

## Auto-Resume After Disconnect or New Chat
When continuing a partially translated chapter in a fresh conversation:
1. Call `list_open_windows` → `get_project_overview(documentId)` → `get_story_context(documentId)`.
2. Skip pages only if pendingTranslationCount, blankSourceCount and visualReviewCount are all zero and no Clean warnings remain.
3. Resume Step 3 from the first pending page—Moxzk automatically supplies prior `PageMemory` and neighboring dialogue in `get_page_translation_packet`.

---


## Thai Lettering & Memory Rules

Read consecutive balloons together. Preserve interrupted speech and self-corrections across frames without repeating the question. Avoid literal English constructions.

### Thai Dialogue & Tone

- For distinctive spoken delivery or thoughts, infer tone from surrounding dialogue and available artwork in the same translation pass. Add optional fields to each relevant translation in both apply tools: `delivery` (whisper, soft, normal, emphasis, raised, shout, scream, trembling, weak, thought), `intensity` (integer 1–5), `confidence` (low, medium, high), and optional `emotion` (neutral, happy, angry, sad, fear, surprise, embarrassed, playful, serious, desperate, unknown). Omit for routine speech or unclear evidence. Anger can be quiet. Never infer volume from punctuation alone or put labels, font sizes or styling instructions inside the translation.
- Write Thai dialogue that sounds like people speaking in this scene, with natural Thai word order and rhythm.
- Keep questions, reactions, teasing, and unfinished thoughts in their original form.
- Distinguish spoken dialogue, inner thoughts, and narration.
- Choose pronouns, forms of address, and particles from the speaker, listener, and their established relationship. Omit pronouns when meaning stays clear. Use `ครับ`/`ค่ะ` only when the scene supports that level of politeness. Keep casual speech casual and preserve deliberate formality.
- Follow owner `notes` and `glossary` strictly; owner guidance overrides automatic memory, and verbatim earlier source dialogue is stronger evidence than generated notes or prior translations.
- Keep speaker identities, relationships, uncertainty, and details faithful to the source—never invent relationships, add unsupported slang/profanity, or change who did what. Translate idioms by meaning.

### Balloon Fit & Outside-Balloon `kind`
- Respect each frame's `width`, `height`, and `estimatedThaiChars`. For narrow vertical balloons, prefer crisp, concise spoken Thai over literal wordy expansions.
- For frames with `kind == "FreeText"` (outside balloons) only, set optional `kind` in `translations[]`:
  - `sound_effect`: actual sound or impact.
  - `aside`: detached spoken aside.
  - `background_text`: lettering integral to scenery (street sign, shop name).
  - Omit `kind` when uncertain and for story captions. Keep SFX and asides brief for the artwork space; never invent dialogue from OCR fragments.

### `PageMemory` Contract
When `owner.accumulate == true`, include `memory: { summary, terms }` with `apply_pages_translation` / `apply_page_translation`:
- `summary`: Thai, concise **1–2 short sentences (target <= 250 characters, hard limit 2,000 characters)**, recording only facts explicitly stated or visually confirmed on **this page**. Keep questions and speculation uncertain; do not infer waking, losing consciousness, remembering, or a hangover from an ambiguous fragment. Do not repeat earlier pages' notes (Moxzk retains them automatically).
- `terms`: up to **32** `{ source, translation }` pairs (`source` must appear verbatim on this page; `translation` is its preferred spelling; each field at most **128 characters**; use `[]` when none are needed). Retain established spellings and never paste memory text into frame translations.

---

## Safety Guardrails
- **Protect owner translations:** Keep `replaceExisting: false` by default. Set `replaceExisting: true` only when the owner explicitly requests retranslation or when tightening specific overflowing frames you just produced.
- **Protect owner Story fields:** Leave `update_story_context` unused unless the owner explicitly asks to update `notes`, `glossary`, or `accumulate`.
- **Always validate targets:** For every short frame ID, pass the exact per-page `packetStamp` for crop, focus, edit, deletion and translation (inside each batch page). Refetch the affected page after each edit or stamp mismatch. Never combine old IDs with a new stamp. Pass exact `documentId` and fresh `sourceStamp` on every `apply_pages_translation` / `apply_page_translation`, and exact `expectedSource` on every `update_source_text` and `delete_region`.
- **Non-destructive only:** Never attempt to delete pages or overwrite `.mzk` / `.moxzk` files on disk. `delete_region` refuses regions that already have linked non-blank translations; all MCP mutations enter Moxzk's normal Undo stack so the owner can review and save manually.
