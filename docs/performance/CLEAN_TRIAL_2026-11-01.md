# Existing clean pipeline and two-page trial — 1 November 2026

## Finding

Keep the saved LaMa / Resize 960 configuration for now. Uniform balloon cleanup works well on these samples. Neither raising Resize to 1536 nor choosing CTD globally fixes text over artwork. The most consequential problem is deciding which pixels belong to text: false detector regions can erase artwork; large outlined lettering needs a mask that includes its outline without swallowing the surrounding screentone. These are observations from two pages, not a dataset accuracy result.

No application source, model selection, registry setting, project, or original image was changed. This experiment adds only scripts, images, logs, and evidence.

## Actual saved configuration

Read selectively from `QSettings("Moxzk", "Moxzk")`:

- Inpainter: **LaMa**, local `lama-manga-dynamic.onnx`, ONNX backend.
- HD strategy: **Resize**, limit **960**.
- Use GPU: **true**; resolved device `cuda`. LaMa session lists CUDA then CPU fallback. Node placement was not profiled here; this is not a claim that every operator ran on GPU.
- OCR: **Windows OneOCR**.
- Detector UI label: **RT-DETR-v2**; actual weight `detector-v4-s_int8.onnx`, confidence 0.3. Existing name/weight ambiguity remains as recorded in the detector investigation.

AOT is the UI/source fallback, **not** the saved current selection. Available inpainter choices are LaMa, AOT, and MI-GAN; this trial holds LaMa fixed.

## Current implementation

1. `modules/utils/image_utils.py:438` builds the standard mask from grayscale/content analysis, connected components, 3×3 closing, and default 5×5 dilation repeated three times. Balloon-associated components are filtered and clipped against estimated balloon interiors to protect borders. This does not use OCR word polygons to trace individual glyphs.
2. `app/controllers/clean_preview.py:17` exposes that standard mask; its detailed option calls `modules/detection/ctd_mask.py`. CTD predicts glyph pixels at a 1024-square padded input, refines color components within detector regions, dilates 5×5 once, and clips balloon regions. CTD changes the mask, not the detector or OCR.
3. `pipeline/inpainting.py:497` tries flat filling on uniform balloon backgrounds. The uniformity guard requires 94% coverage within color tolerance 12, with spatial checks; balloon inset is 7. Nonuniform/remaining regions go to the selected neural inpainter.
4. `pipeline/inpainting.py:777` chooses merged patches versus full-page processing using estimated effective pixel cost and per-patch overhead. Resize 960 is applied to the image/crop that actually reaches the model, so it does not always mean the entire page is reduced to 960. Here logs show full-page Resize for the main comparisons.
5. `modules/inpainting/base.py:80` implements Resize, Crop and Original. Resize trades resolution for cost. Crop uses the crop margin and trigger size, both UI defaults 512; Original avoids that resize and can increase memory considerably. Crop and Original were inspected but not tested here.
6. Clean preview explicitly restores every pixel outside its editable mask. The saved experiment outputs use this same compositing rule. Batch differs: `pipeline/batch_processor.py:407` requires nonempty source OCR, nonempty translation and a renderable translation before cleaning. This trial does **not** claim to reproduce batch translation filtering.

## Controlled experiment

Inputs are the same two original WEBP pages as the detection trial, at 2037×2880 and 2030×2880. Paths and hashes are in [results.json](clean-trial-2026-11-01/results.json). Temporary input paths may expire; originals were not copied into the repository.

The existing RT-DETR engine ran once per page with GPU enabled, as saved in settings, and produced 13 and 4 blocks. Windows OneOCR ran once per page on those exact blocks. Every initial variant reused those blocks and OCR strings. The initial variants model **Clean preview with all blocks checked**, which permits cleaning even when OCR is empty.

Compared four variants on each page: standard mask / CTD mask, each at LaMa Resize 960 / 1536. Then compared two additional variants using only blocks with nonempty OneOCR text, at 960. This filter is experimental; it was not added to the product. It retained 8/13 blocks on page 1 and 4/4 on page 2.

| Variant | Page 1 masked pixels | Page 2 masked pixels |
|---|---:|---:|
| Standard, all detected blocks | 455,132 | 613,027 |
| CTD, all detected blocks | 266,173 | 226,223 |
| Standard, OneOCR nonempty only | 251,248 | 613,027 |
| CTD, OneOCR nonempty only | 111,706 | 226,223 |

These counts measure edit extent, **not accuracy**. A smaller mask can miss outlines; a larger mask can destroy artwork. Resize does not change the input mask.

### Page 1

- Main white speech balloons clean well with the existing flat-fill path and either mask. Logs confirm flat-fill decisions and routing of a nonuniform region to neural inference.
- Cleaning all detector regions with the standard mask visibly damages two false face regions. CTD preserves more of the artwork, especially the lower face, but still removes some facial detail in the upper false region. CTD is not a reliable false-detection rejection rule.
- OneOCR returns empty strings for five regions, including some genuine small text/SFX and the upper false face. Filtering empties protects that upper face but leaves those genuine text regions untouched.
- The lower false face is read as `1`. Therefore a nonempty-OCR gate still permits its destruction with the standard mask. It is not safe to interpret successful OCR alone as proof that a region should be erased.
- Increasing Resize to 1536 does not repair the wrong mask; the false face reconstruction can become visibly different/worse.

### Page 2

- Both masks remove ordinary smaller text sufficiently to inspect, but inspecting the free-text region also reveals texture/seam changes. This is not a perfect-restoration claim.
- Standard masking around the large upper-left lettering includes a large amount of surrounding screentone. LaMa produces a conspicuous pale/blurred patch; increasing to 1536 still leaves an obvious damaged area.
- CTD restricts edits more closely to dark glyphs, preserving more surrounding texture, but leaves white letter-shaped borders/silhouettes. Its current dilation/refinement does not cover the full white outline.
- OneOCR reads all four blocks, so the nonempty filter cannot change these failures. Some punctuation is absent from the OCR string even though its detector block remains part of cleanup.

## Recommendation and tuning order

1. Keep **LaMa / Resize 960** as the baseline for these pages. Do not globally switch to CTD or raise the default to 1536 on this evidence.
2. For ordinary white balloons, retain the existing flat-fill and border guards. These sample balloons do not justify a larger inpainting model or resolution.
3. Review selected blocks and the red mask before Apply, especially detector regions over faces. Use OCR as supporting information, not an automatic approval rule; remove false regions and manually include real unread text when wanted.
4. For large outlined text, the next focused tuning target is including the white outline in the glyph mask while excluding screentone. Enlarging every mask globally would reintroduce the standard mask's collateral damage. This was identified, **not implemented**.
5. After a suitable mask is established, compare a local crop at adequate resolution with the same fixed mask. Crop/Original and alternate inpainters remain untested; no winner among those can be claimed here.

## Artifacts and checks

- [All four variants, page 1](clean-trial-2026-11-01/page-1-comparison.jpg) and [page 2](clean-trial-2026-11-01/page-2-comparison.jpg).
- [OneOCR-filtered comparison, page 1](clean-trial-2026-11-01/page-1-ocr-comparison.jpg) and [page 2](clean-trial-2026-11-01/page-2-ocr-comparison.jpg).
- [Large outlined lettering detail](clean-trial-2026-11-01/page-2-large-text-detail.jpg).
- Original-size PNG results and mask PNGs accompany the comparison images. [run.py](clean-trial-2026-11-01/run.py), [filter_ocr.py](clean-trial-2026-11-01/filter_ocr.py), runtime logs, [environment.json](clean-trial-2026-11-01/environment.json) with model hashes, and [results.json](clean-trial-2026-11-01/results.json) retain reproducible evidence.
- All 12 saved outputs were reopened and checked for matching dimensions, mask pixel counts, and exact preservation outside their respective masks. In-memory results were checked for finite values; source hashes were checked unchanged. This check proves containment, not that every masked pixel was appropriate.
- Timing fields are one illustrative run per combination with mixed cold/warm execution, not a performance benchmark. CPU load was 33%; RTX 3050 utilization was 6% and used memory 2260 MiB before the run. Do not rank speed from these fields.
- No clean ground truth, OCR accuracy score, large-page corpus, GPU node profile, full GUI Apply/Undo/save/reopen cycle, or batch translation run was checked. The current preview controller and model code were called directly, using existing installed runtimes. No tests or application settings were modified.
