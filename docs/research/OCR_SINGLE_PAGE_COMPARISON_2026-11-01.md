# Moxzk OCR versus Xiaomi-OCR-0 — 1 November 2026

**Follow-up:** Xiaomi's official Hugging Face checkpoint has now been executed locally. See [actual Xiaomi inference and memory results](XIAOMI_OCR_0_LOCAL_RESULTS_2026-11-01.md). The unexecuted-Xiaomi limitations below describe the initial investigation, not the final state.

The current Windows OneOCR path has a demonstrated vertical-column ordering problem on this page. PP-OCRv6-small preserves the intended order in several long dialogue balloons, but produces more unwanted text outside clean dialogue. Xiaomi-OCR-0 is a candidate for a controlled recognition test, not a demonstrated upgrade: it was researched but not executed here.

## Scope and method

- Only the owner's attached `codex-clipboard-d2b5d22c-1770-4d0f-90b9-e4c895a96da1.webp` was used. Actual file dimensions are 2037×2880; the chat preview is smaller.
- Read only three saved tool settings: `tools/ocr=Windows OneOCR`, `tools/detector=RT-DETR-v2`, `tools/use_gpu=true`. The tests explicitly used CPU and did not change these settings.
- Ran the existing production RT-DETR-v2 ONNX detector, including its heuristic line annotation, then the existing OneOCR and PP-OCR implementations on the same 13 detected regions.
- Separately ran both recognizers on six manually selected dialogue crops, with production heuristic line annotation. These isolate recognition from detector geometry; they are not a second image dataset.
- OneOCR runtime: 11.2607.23.0. Chinese Default selects `PP-OCRv6_small_rec.onnx` despite the legacy `PPOCRv5Engine` class name. Explicit Chinese was used rather than automatic script classification.
- Raw outputs, bounding boxes, dimensions and source SHA-256 are saved in [single-page-results.json](../performance/ocr-single-page-2026-11-01/single-page-results.json). The source image hash was checked unchanged after inference. No source image is copied into the report.
- Final inference run completed without engine errors. Two earlier collection attempts failed when the ad hoc collector tried to serialize heterogeneous heuristic lines as a rectangular NumPy array. That collector issue was removed; production code was unchanged.
- No timed comparison, peak-memory measurement, translation, cleaning, GUI acceptance, save write, external image upload, or Xiaomi inference was performed. The Windows host has an RTX 3050 with 8 GB VRAM, but these CPU outputs establish no GPU performance result.

## What this image tests

The dialogue is predominantly Traditional Chinese, printed vertically in columns read from right to left. Stylized Japanese sound effects and short isolated marks add a separate recognition problem. The useful outcomes for this page are complete dialogue, correct column order, preservation of Traditional Chinese, and resistance to artwork being recognized as text.

Character recognition, column order, detector coverage and sound-effect recognition must be assessed separately. A model that reads most characters but permutes columns can still provide misleading translation input.

## Actual local observations

| Page location | Visible reading | Current OneOCR, automatic regions | PP-OCRv6-small, same regions |
|---|---|---|---|
| Upper-left large dialogue | `我不是說了，今天要由我來主導嗎!?` | Starts `今天要由我`, then `我不是說了,`, then `來主導嗎 ??`: column order is wrong. | `我不是説了，今天要由我來主導嗎！？`: intended order is preserved, with a glyph variant and punctuation differences. |
| Upper-left short middle dialogue | `沒有` then `可是!!` | `沒有` then `可` then `是` then `!!`: content remains understandable but line grouping differs. | `沒有可是！`: content order preserved, one exclamation mark lost. |
| Middle-right long dialogue | `不聽話的孩子，看來得好好懲罰一下呢` | Starts `看來得好好`, then `懲罰一下呢`, then `不聽話的孩子,`: column order is wrong. | `不聽話的孩子，看來得好好懲罰一下呢`: intended order and visible characters preserved. |
| Small middle dialogue with nearby drawn marks | Short hesitant dialogue plus punctuation | Adds two `0` lines from nearby marks and moves the hesitant opening after the main phrase. | Preserves the main phrase order but appends `00`. |
| Stylized lettering / other regions | Mixture of effects, short marks and detector noise | Five of 13 detected regions return empty text; another produces a Tamil-script fragment unrelated to the visible lettering. Empty text alone is not proof of a missed real text region. | All 13 return some text, including `111231`, `1aoMA`, `C` and `2_e` on difficult regions. More nonempty output does not establish better recognition. |

The six manual crops also show OneOCR column-order errors. Tightening the balloon box alone therefore did not solve ordering in this test. PP-OCRv6-small still has an unwanted prefix in the upper-right balloon. Neither local recognizer is clean across this page.

The detector also returns large free-text regions over artwork. Recognition changes cannot by themselves establish that these regions should have existed. The result set includes detector false positives as well as recognition failures; 13 regions is not a ground-truth text-region count.

## Xiaomi comparison and adoption decision

Xiaomi-OCR-0 is a Qwen3.5-derived 0.8B vision-language model. Its normal page path produces Markdown; its two-stage path uses a separate PP-DocLayoutV3 detector before recognizing crops. This differs from Moxzk's positioned, editable TextBlocks. Retain Moxzk's region geometry and block identities if experimenting with Xiaomi as a recognizer. [Official repository](https://github.com/xiaomi-research/Xiaomi-OCR-0), [source details and runtime caveats](XIAOMI_OCR_0_SOURCES_2026-11-01.md)

The published document benchmark scores do not establish accuracy on Traditional Chinese vertical manga or stylized Japanese effects. The inspected sources provide no explicit evaluation for this combination. Context-aware recognition may improve ordering, but that remains a hypothesis on this page. [Technical report](https://arxiv.org/html/2609.36136v1), [evaluation procedure](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/main/evaluation_pipeline/README.md)

Xiaomi's default image preparation caps the longest edge at 2048, reducing this full page to approximately 1448×2048. Its full-page result and original-resolution dialogue crops must therefore be evaluated as different inputs. It is not valid to assume a fair pixel-for-pixel full-page comparison with the local run above. [Image preparation source](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/b1a9bb4c07060c453785e9151715ccda6b96f0b1/evaluation_pipeline/cropping.py)

The documented Ollama route is experimental and its roughly 1.8 GB package size is not a VRAM requirement. The installed application environment has ONNX Runtime but no installed Torch/Transformers/Accelerate distributions; the local Ollama model list contains only cloud-model entries, not Xiaomi. Running the official checkpoint would require a separate model/runtime setup. No new model or dependency was installed. [Ollama notes](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/main/OLLAMA.md)

For this image, the evidence supports investigating OneOCR ordering first and treating PP-OCRv6-small as a useful local alternative for clean Chinese dialogue. It does not support replacing the entire OCR/detection flow with Xiaomi. The decisive next Xiaomi test is the same six crops, plus a separate full-page run, scored for visible characters, column order, omissions and invented text. No result from a different image is needed or claimed.
