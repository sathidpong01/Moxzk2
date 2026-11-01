# GPU detector trial and tuning — 1 November 2026

## Verdict

CUDA materially changes the performance assessment of the larger models on this owner machine. The X model with mixed FP16 takes about 0.19 seconds per image including preparation and output filtering, while the current S INT8 file performs better on CPU than CUDA. ogkalu YOLO and kitsumed segmentation also benefit from CUDA. This is runtime/precision tuning, not evidence that GPU improves detection accuracy. The previous two-page quality limitations remain. No application code, settings, provider selection or installed application dependencies were changed.

## Hardware and method

- NVIDIA GeForce RTX 3050, **8 GiB dedicated VRAM**, AMD Ryzen 5 3500. Actual CUDA provider availability and execution were verified.
- Existing application ONNX Runtime 1.30.0 and installed CUDA 13/cuDNN 9 runtime were reused. CPU Torch/Ultralytics helpers from the isolated trial environment perform YOLO preparation/postprocessing; **the ONNX session itself runs on CUDA**. Ultralytics logs may say CPU during initial predictor setup; that initial session is replaced before warmup and measurement. Saved provider lists and kernel profiles, rather than that setup message, establish actual execution.
- Original owner images and model hashes are retained in the result files and `model-manifest.json`. Model sources are in the preceding trial report. No image was uploaded to an inference service.
- Per model: CPU, CUDA FP32 and CUDA FP16 variants were loaded; current INT8 has CPU and CUDA mixed-partition variants only. Two warmup calls per variant, then five measured rounds per page, **alternating variant and page order**. All 110 reported timed page calls completed with stable repeated box arrays.
- Profiling runs cover warmup only; profiling ended before reported timing. Preliminary current/X runs that still included profiling were discarded and rerun. Times include image preparation, synchronous session execution, detection filtering and YOLO mask polygon extraction. Excluded: file decode, model/session load, cold algorithm search, artifact rendering, OCR, translation, cleaning and GUI work.
- Four CPU inference threads. CUDA uses `cudnn_conv_algo_search=EXHAUSTIVE`, `cudnn_conv_use_max_workspace=1`, and a 2 GiB ORT arena limit **per session**. This limit is not a cap on all application/driver/device allocations. CPU/GPU inputs, thresholds and postprocessing are paired for each model.
- CPU runs are comparable against their paired CUDA configuration here; older CPU numbers used different runtime environments and are not substituted. Desktop load was present (initial system CPU around 33%, sampled GPU around 10%), so these are owner-desktop observations, not isolated GPU specifications.

## Tuning that was tested

1. Current INT8 graph: profiling shows CPU `DynamicQuantizeLinear`, `ConvInteger` and `MatMulInteger` despite the CUDA provider being active. Cross-provider transfers add work; do not treat this file as a full-GPU detector.
2. ogkalu `.pt` was exported to static 1024 ONNX on CPU using Ultralytics, opset 17, no simplification. Original weights are unchanged.
3. GPU FP32 convolution algorithm trials compared HEURISTIC and EXHAUSTIVE. A separate forced-DEFAULT probe triggered cuDNN fallback warnings and poor performance; **that forced-DEFAULT probe is not the application default** and its cold/profiled numbers are not a measured app speedup. HEURISTIC/EXHAUSTIVE were similar on small YOLO models; EXHAUSTIVE was retained consistently for the final run. Raw exploratory timings are in `tuning.json`.
4. FP16 keeps float32 graph I/O, allowing identical preparation and postprocessing. A generic converter failed type validation on X/kitsumed; ONNX Runtime’s float16 converter plus topological sorting produced valid graphs. ogkalu used onnxconverter-common. These are local derived test artifacts, not newly trained models.
5. X naive FP16 sent `GridSample` to CPU. The final **mixed FP16** graph keeps `GridSample` in FP32 while reducing the remaining eligible float computations. Warmup profiling then confirms no CPU GridSample; heavy convolution/sampling computation executes on CUDA, with small shape operations still on CPU.

## Results

Median over both pages (10 timed samples per variant), with min–max. These are complete detection calls as defined above, not raw GPU kernel latency.

| Model | CPU | CUDA FP32 / current INT8 | Tuned CUDA FP16 |
|---|---:|---:|---:|
| Current S INT8 file | 0.287s (0.270–0.374) | 0.371s (0.362–0.436) | not available from this quantized file |
| V4-X Manga109-s v2 | 3.346s (3.177–3.719) | 0.287s (0.283–0.301) | 0.186s (0.183–0.190) |
| ogkalu YOLOv8-M text regions | 0.851s (0.807–1.048) | 0.099s (0.093–0.125) | 0.072s (0.069–0.098) |
| kitsumed YOLOv8-M segmentation | 0.432s (0.417–0.463) | 0.072s (0.061–0.084) | 0.063s (0.050–0.069) |

Per-page medians and every sample are in the individual `*-results.json` files. Current/X return text regions; kitsumed returns balloon masks. **Direct checkpoint inspection corrected the earlier interpretation of ogkalu**: it has `0: text_bubble`, `1: text_free`, not balloon-outline classes. The source model-card wording alone was insufficient. The CPU report now includes this correction.

## Precision and quality checks

Every selected GPU variant retained the CPU reference detection count on both pages: current 13/4, X 9/4, ogkalu 8/4, kitsumed 7/2. This does not mean equal accuracy between models. A one-to-one, same-class overlap check compares each GPU result against its own CPU reference; it is a numerical consistency check, not ground-truth evaluation.

- Candidate CUDA FP32 boxes match CPU within about 0.05 original-image pixels.
- Final candidate FP16 boxes differ by at most about 2.1 pixels; minimum matched-box IoU is at least 0.965 across the three candidates.
- kitsumed’s FP16 union-mask IoU versus its CPU mask is 0.99786 / 0.99598 on the two pages; FP32 union masks match exactly in this trial.
- Current INT8 mixed CPU/CUDA differs more: a face false-positive box shifts up to about 14.9 pixels; minimum matched IoU is 0.9493 on page 1. It fails the exploratory 0.95 overlap criterion there and is **not recommended as an improvement**. The check is recorded rather than hiding this result.
- X still merges/duplicates some text groups and misses a small phrase at confidence 0.5; ogkalu still admits the upper light effect and misses large free text in page 2; kitsumed still misses free text. GPU/FP16 does not remove these model-quality limitations.

[Page 1: selected configurations](bubble-gpu-trial-2026-11-01/page-1-gpu-comparison.jpg) · [Page 2: selected configurations](bubble-gpu-trial-2026-11-01/page-2-gpu-comparison.jpg)

## Limits and memory

No out-of-memory error occurred. `device_used_baseline_bytes` / `device_used_peak_bytes` are sampled **whole-card** memory, including the desktop, other applications, and both GPU precision sessions held together for interleaving. They are not per-model VRAM requirements. In the X comparison the whole-card peak was about 3.9 GiB, but that cannot be read as X-alone memory. No normalized VRAM comparison is claimed.

The current file remains an INT8 S-named artifact. A source FP16/FP32 S checkpoint was not available in its publisher’s listed files, so no dequantization/reconstruction was used to pretend there is an equivalent floating-point S model. A larger labelled image set and the owner’s actual GUI flow are still needed before choosing a replacement. No threshold or image-size quality sweep was performed in this GPU round.

## Saved evidence and reproduction

The `bubble-gpu-trial-2026-11-01` subdirectory contains final raw results, environment versions, quality checks, model hashes, comparison images, conversion/benchmark/verification scripts, exploratory tuning and gzip-compressed **selected warmup ORT profiles**. The large weights remain under `build/bubble-model-trial-2026-11-01` and `build/bubble-gpu-trial-2026-11-01`, plus the original application model cache; original models were not overwritten.

Run archived `prepare_gpu.py` using the application `.venv/Scripts/python.exe`; it reuses the isolated trial libraries. Then run `compare_gpu.py current`, `x`, `og`, `kit`, followed by `verify_results.py` and `render_gpu.py`. Scripts resolve their outputs/weights to the retained build folders. Owner inputs refer to temporary clipboard files and need path updates if those expire. Conversion warnings and failed preliminary probes remain under the build folder for diagnosis; they are not included in successful timing samples.

No full application tests were run because no application source changed. Remaining uncertainty: larger datasets, cold-start experience, normalized VRAM, packaged GUI performance, and whether improved detection quality justifies a model switch.
