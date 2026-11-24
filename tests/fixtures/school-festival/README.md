# School Festival — Avalonia manga test set

Original synthetic manga images created on 21 November 2026 with the built-in image_gen tool for **Moxzk Avalonia**. Two male school students discuss festival preparations and café duties; distant students and offscreen chatter provide secondary text. Each page combines English, Simplified Chinese and Japanese. Import the four PNGs in filename order.

| File | Difficulty | Targets |
| --- | --- | --- |
| [01-easy-balloons.png](01-easy-balloons.png) | Easy | Four regular panels, large horizontal dialogue in white balloons, narration, small crowd chatter and isolated effects. |
| [02-medium-tones.png](02-medium-tones.png) | Medium | Mixed dialogue sizes/directions, signs, tone gradients, light artwork overlap and white-on-dark lettering. |
| [03-hard-overlap.png](03-hard-overlap.png) | Hard | Narrow/vertical dialogue, angled outlined effects, text over clothing/artwork, gradients and inverse lettering. |
| [04-extreme-dense.png](04-extreme-dense.png) | Extreme | Dense crowd/sign text, small handwriting, crosshatching, overlapping effects and mixed contrast, alongside readable anchor balloons. |

Difficulty describes the intended visual challenge; it is not a measured ranking of detector/OCR performance. The generated pixels are the fixture. [PROMPTS.md](PROMPTS.md) preserves every generation prompt; requested text/layout can differ from the actual image. [manifest.json](manifest.json) records the saved files' dimensions, sizes and SHA-256 hashes.

## What this set can establish

Use it for repeatable import, detection review, reading-order correction, OCR review, manual source entry, translation, Clean mask/preview, lettering, Undo and save/export checks. It is a small synthetic regression set, not representative evidence of accuracy on all real manga.

**Current recognition boundary (24 November 2026):** Local Auto now detects scripts and selects optional multilingual recognizers, including Chinese/Japanese. English/Latin is bundled; the script classifier and other recognizers download separately when reading starts or from Settings. Vertical/tiny/overlapping text remains challenging. Automatic runs collect uncertain/empty readings for review after all selected stages finish; they do not stop in the middle unless the owner explicitly chose a Review stage. Keep recognition quality separate from completion/routing: the selected Chinese crop can include an extra detected digit and Japanese punctuation can differ. An image alone still does not test downstream translation quality. See [current verification](../../../docs/verification/auto-multilingual-and-final-review.md).

The prompts are **not ground truth** and this set has no full independently verified region annotations, masks or transcripts. A [partial pixel transcription](READING_ANNOTATIONS.json) now records three selected readable crops for the Google trial; it is not a full-page ground truth set. Before reporting precision/recall, character error rate or text accuracy, manually annotate the actual saved pixels and keep the same annotations between runs. An intentional tiny or occluded fragment can remain unreadable to a human. Clean quality over a character cannot be scored against an unseen original background; inspect it visually.

## Owner workflow

1. Start a new Avalonia document and import all four PNGs. Check page order, thumbnails, zoom/pan and that switching pages retains the correct artwork.
2. Run Detect on one page or use the multi-page queue. Review each page before accepting. Record missed dialogue, merged/split boxes, spurious artwork detections and ordering corrections; inspect detached effects and crowd text separately.
3. Run OCR on accepted English regions, then inspect and accept/correct the drafts. Try Chinese/Japanese regions to record limitations without treating their output as accepted source automatically. Use manual source for their translation checks.
4. If translation is in scope, use the same model, target language, context settings and accepted source in both runs; review the resulting Thai lettering. This uses the configured Google account. Local image/processing checks can be run without translating.
5. For Clean, choose the same source region, inspect Suggested mask, correct it, preview and accept. Include a white balloon, screentone, gradient, solid-black background, and text overlapping a uniform. Check remaining strokes and damage to faces, fabric lines and tone texture. Undo/Redo the accepted patch. Large crops may need splitting to fit the existing 1024 × 1024 context limit.
6. Save a separate .moxzk under ignored artifacts/, reopen it, and compare page order, accepted source, lettering and Clean patches. Export PNG/ZIP; check all four original resolutions and that review overlays stay out of exports. Keep fixture PNGs unchanged.

Starting a new processing queue can replace session drafts; use a disposable test document and finish or discard those drafts deliberately.

## Comparing performance

Use the same committed PNG bytes, app build/configuration, machine/power mode and page/region/mask selection. Finish model downloads before timing; record model identity, CPU, memory, Windows version, image dimensions, chosen operation and cancellation/error status. Separate import, Detect, OCR, mask preparation, Clean inference, translation/network, save and export timings.

Report the first operation after app launch separately from at least three subsequent identical runs. Restore the same starting document and accepted regions for each run so existing regions/patches do not change the work. Record individual elapsed times and median; describe exactly where the timer starts/stops. For OCR, also record the number of regions processed. For Clean, record crop/mask dimensions and pixels, model and thread settings. A slower run doing more work is not directly comparable.

For each observation, record:

| Build / file SHA-256 | Page and region | Operation / settings | Cold or repeat | Elapsed time | Result / visible defects |
| --- | --- | --- | --- | --- | --- |
| Fill per run | File + source-pixel bounds | Model, page/region count, mask | First / 1 / 2 / 3 | Seconds | Include failures/cancellation |

Asset validation and build/smoke evidence are recorded in [VALIDATION.md](VALIDATION.md). These files provide test inputs; they do not establish a speedup or recognition score by themselves.
