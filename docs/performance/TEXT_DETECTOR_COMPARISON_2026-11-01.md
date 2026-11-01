# Text detector trial — 1 November 2026

## Verdict

On the two owner-supplied pages, keep RT-DETR as the primary detector for now. This is a small qualitative trial, not a general accuracy leaderboard. RT-DETR groups the major text more usefully here but also admits two character-face regions as text on page 1. CTD block output misses several regions. PP-OCR mobile fragments bold lettering and admits artwork.

## Method

- Original local WebP inputs: 2037×2880 and 2030×2880. Images were processed locally; no image was uploaded to an inference service. Input and model SHA-256 hashes are in `results.json`.
- Python 3.12.14; ONNX Runtime 1.30.0; AMD Ryzen 5 3500, 6 logical processors. CPUExecutionProvider, sequential, four intra-op threads for all sessions. Initial sampled system CPU use was 34.2%, so this is a desktop trial, not an isolated hardware benchmark.
- One warmup per page/model, then five timed runs each, alternating model order forward/reverse. Detection coordinates matched the warmup on every run; zero failures. Timings include preprocessing, actual synchronous model inference and box postprocessing. They exclude disk image decode, session loading, rendering, OCR recognition, app TextBlock enrichment, translation and cleaning.
- RT-DETR calls the shipped `_detect_single_image`, confidence 0.3, 640×640 resize; bubble detections are excluded from reported text-box counts. Neither page meets the app tall-image slicing threshold.
- CTD uses the installed `comictextdetector.pt.onnx`, 1024×1024 bottom/right black letterbox, unfiltered bilinear resize, BGR float input /255, raw `blk` head, objectness × class probability >0.4 and class-aware NMS IoU 0.35. This follows the upstream block-head preprocessing/postprocessing. **It does not run upstream line-map recovery, `group_output`, or segmentation refinement; it cannot establish the best accuracy of the complete upstream CTD pipeline.** NMS duplicate suppression and cross-class retention have assert-based checks in the harness.
- PP-OCR uses the shipped mobile detector, existing preprocessing and DB postprocessing: threshold 0.3, box threshold 0.5, unclip 2.0, no dilation. Its `limit_type=min` keeps these images near original resolution (page 1 input 2880×2048); it is not a 960-pixel max-side test. Only the session thread settings are standardized. Output is line-level, not grouped translation blocks.
- The different resolutions, grouping levels and quantization mean these are configuration timings, not an architecture-speed ranking. No parameter sweep or GPU trial was performed.

## Measured results

Median seconds, with min–max over five runs. More boxes does not mean better accuracy.

| Configuration | Page 1 text boxes | Page 1 seconds | Page 2 text boxes | Page 2 seconds |
|---|---:|---:|---:|---:|
| RT-DETR v4-s INT8 | 13 | 0.331 (0.291–0.403) | 4 | 0.297 (0.285–0.375) |
| Comic Text Detector (blocks) | 6 | 1.168 (1.121–1.273) | 3 | 1.217 (1.121–1.307) |
| PP-OCRv5 mobile (lines) | 37 | 2.202 (2.077–2.301) | 30 | 2.208 (2.171–2.375) |

Session load times (excluding download): RT-DETR v4-s INT8: 0.513s, Comic Text Detector (blocks): 0.220s, PP-OCRv5 mobile (lines): 0.108s.

## Visual findings

### Page 1

- RT-DETR: captures the main dialogue groups, both small stacked text groups, the lower punctuation and two prominent sound-effect regions. Boxes 11 and 13 are character-face false positives. Several other sound effects remain undetected.
- CTD blocks: merges two adjacent upper-left dialogue groups into one box; misses the two small stacked text groups and the sound-effect regions. The lower punctuation is detected.
- PP-OCR: splits vertical dialogue into columns; produces tiny overlapping detections around faces, hand/artwork, effects and the page number. It is not ready to replace grouped regions directly.

[Compare page 1](detector-comparison-2026-11-01/page-1-comparison.jpg)

### Page 2

- RT-DETR: one coherent box around the large upper-left lettering, both lower-right dialogue groups, and lower-left question mark. Misses the large central sound effect and small lower-right sound effect.
- CTD blocks: detects the two lower-right text groups and lower-left question mark, but misses the large upper-left lettering and both sound-effect regions.
- PP-OCR: fragments the large upper-left lettering, misses the lower-left question mark, and admits mouth detail as text. It does locate the small lower-right sound-effect area, with overlapping regions, which RT-DETR misses.

[Compare page 2](detector-comparison-2026-11-01/page-2-comparison.jpg)

## Timing interpretation and verification

A separate, unreported stage-check run wrapped each session to confirm inference really executed. `stage-check.json` records actual ORT calls and tensor sizes; model execution dominates each measured configuration. A cProfile attempt did not reliably expose the CTD native call, so the explicit wrapper is the evidence used. PP-OCR processes far more pixels than the other configurations; changing its max-side limit would be a separate accuracy/speed experiment. Do not infer a universal model ranking or expected GUI latency from these numbers.

The retained harness can be rerun from the repo root using `.venv/Scripts/python.exe docs/performance/detector-comparison-2026-11-01/compare.py`. Input paths point to temporary clipboard files and need updating if those files expire.

## Sources

- [CTD inference and block thresholds](https://github.com/dmMaze/comic-text-detector/blob/master/inference.py)
- [CTD letterbox](https://github.com/dmMaze/comic-text-detector/blob/master/utils/imgproc_utils.py)
- [CTD class-aware NMS](https://github.com/dmMaze/comic-text-detector/blob/master/utils/yolov5_utils.py)
- [Current detector model card](https://huggingface.co/ogkalu/comic-text-and-bubble-detector)

No application behavior, settings, project saves or model files were changed. No full GUI, OCR recognition, model tuning or full upstream CTD pipeline was verified.
