# Xiaomi-OCR-0 official checkpoint: local results — 1 November 2026

**Implementation follow-up:** [Moxzk 2.3.0 integration and validation](XIAOMI_OCR_INTEGRATION_2026-11-01.md) adds the optional recognizer, first-use installer and isolated worker. The standalone experiment below preceded application integration.

**Verdict:** the official model runs on the owner's RTX 3050 / 8 GB. On this page, it improves the long vertical Chinese dialogue ordering that Windows OneOCR gets wrong. It still reverses one short cropped dialogue, misses or misreads stylized effects, and does not establish correct manga panel reading order. These results support its feasibility as an optional recognizer; they do not justify an automatic whole-app replacement.

## Source and execution

- Source requested by the owner: [xiaomi-research/Xiaomi-OCR-0](https://huggingface.co/xiaomi-research/Xiaomi-OCR-0), revision `bbd8cf8d21f256b3644b44cb860f3a7cecb93c30`.
- Used the original `model.safetensors` (1,746,937,856 bytes), tokenizer, processor configuration and chat template. Downloaded file sizes and large-file SHA-256 values were verified against Hugging Face's repository metadata. No GGUF conversion or weight quantization was used for inference.
- Native `AutoModelForImageTextToText` / `AutoProcessor`, BF16 on CUDA, SDPA attention, greedy decoding, `enable_thinking=False`, official document/text task prompts. This follows the official model-card interface, with BF16 matching the stored weights. The card's example uses FP16 on CUDA; FP16 equivalence was not tested.
- Isolated runtime: `build/xiaomi-native-2026-11-01`, Torch `2.11.0+cu128`, Transformers `5.8.1`. Moxzk's `.venv`, source, settings and projects were not changed. Native execution is in a separate process.
- Only the single supplied image was used. No image was sent externally. Its SHA-256 matches the earlier local baseline and was checked unchanged after inference.
- First run: 6 manual crops, 1 page at the repository's 2048-pixel long-edge cap, and the same 13 detector boxes used for OneOCR/PP-OCR (20 requests). Second run repeated these and added a full original-resolution page (21 requests). No engine errors or output-token-budget truncation in either completed run.
- Optional Flash Linear Attention / causal-conv1d fast kernels are absent; Transformers reports that it uses its PyTorch implementation. This is an observed working Windows configuration, not an optimized cross-engine speed benchmark.

The initial Ollama package download was interrupted because of slow registry transfers. A community GGUF fallback was also interrupted when the owner requested the official source. Neither package was used for inference. Large temporary `.download` files from these attempts were removed. The official checkpoint and isolated native runtime remain under ignored `build/` for reproduction.

## Actual hardware footprint and diagnostic latency

| Operation | Input before processor patch alignment | Peak CUDA tensor allocation | Diagnostic elapsed time |
|---|---|---|---|
| Weights loaded | No image | 1.62 GiB current allocation | Loading/import time excluded from subsequent calls |
| Cropped regions | Same original-resolution boxes as local baseline | About 1.66–1.69 GiB | Around 0.4–2.7 seconds per crop across the two runs |
| Full page, repository size cap | 1449×2048 | 2.52 GiB | 7.44 seconds first run; 6.63 seconds second run |
| Full original-resolution page | 2037×2880 | 4.58 GiB | 9.83 seconds, one run |

Allocation is measured with `torch.cuda.max_memory_allocated()` after resetting peak statistics per call and synchronizing CUDA around the measured region. It includes the resident model and tensors, but excludes CUDA-driver/context overhead and other applications. The JSON also records allocator reservation and process RSS. In particular, 4.58 GiB is not a promise that every driver/application combination needs only that much total device memory.

Times include processor preparation and generation with already-loaded weights; imports, model loading and downloads are excluded. There are only two runs for the common inputs and one for original resolution, with no alternating, equally configured timing of OneOCR/PP-OCR. Thus the evidence establishes that this workload completes on the machine, not that Xiaomi is faster or slower than another engine. Image token processing and autoregressive generation perform the work in the timed region; all generated outputs were decoded and inspected.

## Recognition comparison on this page

| Location / issue | Windows OneOCR | PP-OCRv6-small | Official Xiaomi-OCR-0 |
|---|---|---|---|
| Upper-left long dialogue | Reorders columns: starts `今天要由我`, then `我不是說了`, then the ending. | Correct phrase order, with `説` instead of visible `說`. | `我不是說了， / 今天要由我 / 來主導嗎!?`: phrase order and main visible characters preserved. |
| Middle-right long dialogue | Reorders the beginning to after the rest of the sentence. | Preserves intended phrase order and main characters. | `不聽話的孩子， / 看來得好好 / 懲罰一下呢`: intended phrase order and main characters preserved. |
| Short `沒有 / 可是!!` balloon | Preserves character order in automatic-region output, with awkward line splitting. | `沒有可是！`: order preserved, punctuation changed. | **Crops:** `可是沒有!!`, wrong order in both manual and automatic boxes. **Full page:** `沒有` then `可是!!`, correct within this balloon. |
| Small middle hesitant dialogue near drawn marks | Adds two zero-like marks to output and reorders the opening. | Adds `00` in automatic-region output. | Omits the unwanted zeros, but interprets some ellipses as `：`. |
| Two small `哈啊` regions | One returns unrelated Tamil-script text; one is empty. | One incorrect character and one correct reading. | Both return `哈啊`. |
| Stylized / noisy non-dialogue regions | Several empty outputs; not all empties are actual misses. | Spurious strings including `111231`, `1aoMA`, `C`. | Returns empty for two noisy/artwork regions, but also produces wrong `得` and `Killy` elsewhere. |

The common crop outputs repeat identically across the two Xiaomi runs. Correct long-balloon ordering is therefore a repeated observation on this page, but not a general manga accuracy claim. No character-accuracy percentage is assigned: punctuation, glyph variants, region validity and reading order are distinct issues, and this is only one page.

## Full-page limits and product implication

Both full-page outputs begin with the upper-left panel rather than the upper-right panel. They therefore do not establish the intended right-to-left manga panel order. Full-page output also omits the stylized Japanese sound effects rather than supplying reliable transcriptions for them. Increasing from the 2048 cap to original resolution raises peak allocation and latency without resolving these visible limits on this page.

The full-page model produces a text/Markdown sequence, while Moxzk needs text bound to editable regions. Using existing Moxzk boxes and stable block identities with Xiaomi as the recognizer is the smaller integration direction. That avoids relying on the model's global panel order, but the demonstrated `可是沒有` crop reversal would still require review. No application integration or default-setting change was requested or implemented in this comparison.

## Reproduction and evidence

Executed from `D:/Project/Moxzk V2`:

```powershell
build/xiaomi-native-2026-11-01/Scripts/python.exe build/ocr-comparison-2026-11-01/run_xiaomi_native.py
```

- [First native run: 20 calls](../performance/ocr-single-page-2026-11-01/xiaomi-native-first-run.json)
- [Final native run: 21 calls, including original resolution](../performance/ocr-single-page-2026-11-01/xiaomi-native-results.json)
- [Pinned source and file hashes](../performance/ocr-single-page-2026-11-01/xiaomi-model-provenance.json)
- [Isolated runtime versions](../performance/ocr-single-page-2026-11-01/xiaomi-runtime.txt)
- [Original OneOCR / PP-OCR outputs and boxes](../performance/ocr-single-page-2026-11-01/single-page-results.json)

No other image, translation-quality test, package build, GUI integration, sustained chapter workload or relative speed benchmark was used. Native checkpoint loading and 41 actual inference calls verify this standalone experiment.
