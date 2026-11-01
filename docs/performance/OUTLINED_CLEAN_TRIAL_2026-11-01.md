# Outlined lettering reconstruction — 1 November 2026

The same LaMa checkpoint can produce a substantially cleaner result on the second sample's large outlined lettering when the mask covers the white outline and inference retains local detail. This is a successful focused demonstration, not a production-ready automatic setting or a guarantee of no retouching on other pages.

The previous trial left a white glyph silhouette with CTD, or erased too much surrounding screentone with the standard mask. This trial freezes the previous RT-DETR detector box and Windows OneOCR result. No new detection or recognition model is involved.

## Trial

Input: original second WEBP from [the previous results](clean-trial-2026-11-01/results.json), 2030×2880. Text box `[158,102,790,978]`. Only this large-text region is tested for reconstruction improvements.

Use the saved CTD mask within that detector box. Expand it with square dilation kernels of 17, 33 and 49 pixels (additional radius 8, 16 and 24 pixels). These are experimental pixel values at this input resolution, not portable settings for every comic. The original CTD mask already includes its own dilation.

Process a detector-relative context crop `[94,38,950,1138]` (856×1100). This uses 64 pixels of left/top context and 160 pixels right/bottom; this specific context was selected for the experiment and has not been generalized into a product policy. Compare LaMa Original against Resize 960 with the same 33-pixel expanded mask. Compare installed AOT with the same 33-pixel mask/crop; AOT internally limits its longer side to 1024 even with Original selected.

All model sessions requested CUDA through existing app device resolution. No new weights, dependencies, app settings, or application source were changed. No speed claim is made; these are single-run quality experiments. The original LaMa project reports periodic-structure reconstruction as a capability, but that does not establish quality of this manga checkpoint or this sample: [official LaMa project](https://advimman.github.io/lama-project/).

## Observed results

| Variant | Visual result |
|---|---|
| LaMa, expanded kernel 17, local Original | White glyph silhouettes still remain; insufficient outline coverage. |
| **LaMa, expanded kernel 33, local Original** | **White silhouettes removed and screentone continues through the edited region substantially better than the prior full-page baseline.** Some generated texture and interrupted decorative lines remain imperfect. |
| LaMa, expanded kernel 49, local Original | Also removes lettering, but modifies more surrounding content; no compelling visual reason to prefer the larger mask. |
| LaMa, expanded kernel 33, local Resize 960 | Removes lettering, but tone/texture continuity differs visibly from Original. Supports keeping the local image detail for this case. |
| AOT, expanded kernel 33, local Original | Conspicuous blurred/pale patch remains; worse than LaMa for this particular region. |

There is no clean ground truth under the letters. LaMa synthesizes a plausible continuation rather than recovering hidden original pixels. In particular, lightning/decorative line segments occluded by the text are not all reconstructed continuously. This limits a claim of perfect reconstruction or guaranteed no manual correction.

## Product direction

Retain LaMa and the existing RT-DETR/OneOCR. A focused improvement should treat outlined free text differently from flat speech balloons: cover the full outline, keep the mask out of adjacent artwork, and process a context crop with enough native detail. The outline expansion must adapt to font/outline scale; blindly applying a fixed 33-pixel kernel to all regions would erase small text neighborhoods and image detail. Ordinary balloons should retain the existing flat-fill path.

Before adopting an automatic policy, validate automatic outline-width estimation and context selection on other outlined text, including negative examples near panel borders/faces. Then run preview, Apply/Undo, batch and saved-project checks. These product changes have not been implemented by this experiment.

## Artifacts and checks

- [Before/after at readable scale](outlined-clean-2026-11-01/before-after.jpg): source / previous standard whole-page 960 / new local LaMa demonstration.
- [All candidate crops](outlined-clean-2026-11-01/comparison.jpg), [chosen full-size crop](outlined-clean-2026-11-01/lama-k33-original.png), and its [mask](outlined-clean-2026-11-01/lama-k33-original-mask.png).
- [Combined full-page demonstration](outlined-clean-2026-11-01/page-2-combined-demo.png). This combines the tested upper crop with the previous standard-clean results for the other three blocks. The upper panel outside the chosen crop is restored from source, so broad collateral edits from the previous large-text mask are not retained. It involves no hand painting, but is an experimental composite rather than a complete production pipeline run.
- [Reproduction script](outlined-clean-2026-11-01/run.py), [parameters/results](outlined-clean-2026-11-01/results.json), and runtime log are alongside the images. The reproduction script regenerates the five candidate crops and their comparison, not the combined presentation composite.
- In-memory results: finite, source-sized crop dimensions, exact outside-mask preservation for all five candidates. Saved LaMa crops and the combined demonstration were reopened and checked for exact outside-mask preservation. Input hashes/model identities remain those of the previous trial. No original files were written.
- Not checked: larger evaluation set, ground-truth reconstruction accuracy, automatic parameter selection, full GUI application cycle, speed/VRAM benchmark, alternate LaMa weights, or advanced texture reconstruction methods.
