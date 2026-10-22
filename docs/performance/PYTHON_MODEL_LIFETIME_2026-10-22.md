# Python model lifetime — 22 October 2026

S3 implementation retains existing model instances between desktop batches and bounds each detection/OCR/translation factory to its current configuration. The initial sections record offline development checks; the subsequent actual hardware gate passed in the [final acceptance report](PYTHON_OPTIMIZATION_RESULTS_2026-10-22.md): whole chapter, ten repeated one-page batches, fixed-image release/reload parity and a 4K copied input. Owner files/preferences remain unchanged.

## Ownership and release

- Successful, failed and cancelled batch completion no longer unconditionally destroys every model cache. The existing inpainter cache continues to reuse its model/backend/device identity; it already replaces that instance when those settings change.
- Detection, OCR and translation factories retain one configuration each. A different existing cache key evicts the previous engine before initializing its replacement. Eviction and explicit release call an available `close()` method; this is essential for the reusable OneOCR subprocess. Close failures are logged and the stale cache entry is still removed. Detection wrappers and OCR processors obtain the current engine from their factory for each call, so their retained wrappers do not pin the previous configuration. Headless pipeline wrapper dictionaries also retain one key each.
- Desktop `run_threaded` and `run_threaded_immediate` callbacks enter `MoxzkPipeline.model_operation()`. The operation lock serializes these callbacks with model release and configuration replacement. Idle/project reset never waits for the long operation lock on the GUI thread: explicit reset records a pending release, and the operation's `finally` releases resources when the last active operation exits, including failure/cancellation.
- A GUI timer polls every 30 seconds and releases retained models after 120 seconds without completed worker activity. The **120-second interval is provisional**, chosen as a small internal retention window, not measured as optimal. There is no new menu, saved setting or startup warm-up. Idle checks during active work do not schedule a release after that work, preserving a fresh retention window.
- `reset_model_state()` invalidates automatic-review markers and requests release when the project changes. The project clear-state integration is owned by the root change in `app/controllers/image.py`. Explicit Story clear/rebuild also clears these markers. This does not clear facts or translations as part of model eviction.
- Shutdown stops the timer and calls `close_model_state()`, which also rejects queued worker callbacks that reach the operation lock after shutdown. Active work receives the existing cancellation request; reusable OneOCR additionally receives `cancel()` to reap its child promptly, while the engine can restart on a later normal request. Model teardown remains deferred until an active operation exits.

The lock covers existing desktop worker entry points; unrelated external/headless callers sharing global factory caches must serialize their own inference/release operations. This change does not add a general engine lease framework. Modern Ollama now closes the active request connection on cancel; other providers retain their existing response/timeout behavior. Allocators may reserve RAM/VRAM after references are released.

## Offline verification

```powershell
.venv/Scripts/python.exe -m pytest tests/test_model_lifecycle.py tests/test_pipeline_engine.py tests/test_inpainting_device.py tests/test_story_memory_rebuild.py tests/test_translation_factory_ollama.py tests/test_retranslation.py tests/test_ocr_review_recovery.py tests/test_oneocr_worker_lifecycle.py tests/test_oneocr_runtime.py -q
```

Result: **67 passed, 2 subtests passed in 8.88 s**. The OneOCR lifecycle suite runs real subprocess/pipe/file boundaries against a synthetic native module, not the OCR DLL or live provider. An earlier command used the nonexistent filename `tests/test_oneocr_engine.py` and collected nothing; the corrected command above passed.

Focused regressions verify ten consecutive operations reuse one inpainter, idle retention/release boundaries, no repeated idle cleanup after release, reset during active work without closing its resources, release after an exception, one cached factory configuration through ten switches, actual Ollama model-setting cache replacement, explicit `close()` calls on eviction/release, cancel without eviction, handler/script/translation-service reference cleanup, guarded controller callback arguments/results, Story marker reset and rejection of queued work after shutdown. Existing device-change checks verify CPU → CUDA replaces the inpainter.

## Original real resource gate and final result

Run the serialized model lane on the owner's RTX 3050 8 GiB with the actual page/mask inputs. Capture LaMa session-init counts, wall time and identical-provider output hashes for first and repeated batches; RSS and actual GPU VRAM at rounds 1/2/5/10 and their peaks; cache sizes and OneOCR child count across config changes; cancellation/failure/idle/project-close behavior. Include the visible UI and chapter image workload before accepting the memory budget. Do not substitute RSS for VRAM or assume reserved GPU memory must immediately become zero.

The final hardware run created two ONNX sessions across the whole chapter and ten repeats. RSS peak was 1.91 GiB; total device VRAM max 2720 MiB (1298 MiB imported baseline). A separate fixed-image check measured LaMa 12.410 s fresh / 1.230 s warm / 12.347 s after release with identical output pixels. These are measured samples on this machine, not a universal memory ceiling or chapter speedup comparison. The 120-second idle interval remains provisional.
