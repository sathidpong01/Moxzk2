# Xiaomi-OCR-0 integration — 1 November 2026

Moxzk 2.3.0 adds **Xiaomi-OCR-0 (Local)** as an explicit OCR choice. Existing OCR selection and project formats remain unchanged. This work is committed as source only; the owner requested no application build.

## User flow and supported runtime

Select Xiaomi in Settings > Tools > Text Recognition and click **Download and install**. Missing installations are rejected before the processing pipeline starts, with a message directing the owner to that page. A background installer shows phases and download progress, supports cancellation and reuses verified cached files and resumable `.part` downloads. It never changes OCR provider or starts metered requests automatically.

The first installation downloads 4,603,970,581 bytes (about 4.6 GB): a pinned standalone CPython 3.12.14, 37 Windows wheels, and the official model assets. A fresh installation requires 12 GiB free; retry checks account for assets already cached. A CUDA driver capability check rejects unsupported GPUs before downloading. The full checkpoint is then loaded on the GPU before activation, which also catches incompatible drivers and missing native dependencies.

This initial implementation supports Windows x64 and NVIDIA BF16-capable GPUs, with BF16 Torch 2.11.0+cu128 and Transformers 5.8.1. Xiaomi uses its isolated CUDA runtime independently of the ONNX **Use GPU** setting. CPU/AMD execution is not advertised or silently substituted.

The model is pinned to official repository `xiaomi-research/Xiaomi-OCR-0`, revision `bbd8cf8d21f256b3644b44cb860f3a7cecb93c30`. All archive, wheel and model URLs, sizes and complete SHA-256 values are checked into `modules/ocr/xiaomi/assets.json`. No model or runtime binary is stored in Git.

Installation uses the `pip` already bundled in the pinned standalone Python, in isolated mode against the verified local wheel directory, with hash checking, no dependency resolution, no package index and no second unpacked-wheel cache. The owner's system Python and Moxzk's `.venv` are not used or modified. This avoids the need to publish an unbuilt Moxzk-specific runtime bundle. The installed runtime retains dependency license metadata.

Assets and staged runtimes live under `%LOCALAPPDATA%\Moxzk`. The installer checks safe archive extraction, checksums, sizes and GPU readiness, then activates the staged directories. A Windows file lock prevents concurrent installations. The ready check uses recorded model sizes/mtimes rather than hashing the 1.75 GB model on the GUI thread. Cancellation before activation never marks a partial runtime ready. Inference uses `local_files_only=True` and offline Hugging Face settings.

## Processing and lifetime

The Xiaomi adapter implements the existing `OCREngine` interface. It sends original page pixels and existing region boxes to a persistent standalone Python worker, which recognizes each crop with the official text prompt. The model is loaded once per worker; automatic language buckets share the same Xiaomi instance. Page geometry, block IDs and translations remain the caller's data. No full-page Markdown/panel ordering is used to reposition text.

OneOCR and Xiaomi now share the existing process/pipe/file lifecycle in `LocalOCREngine`: request serialization, cancellation generations, complete-response validation, failure cleanup, and application of results under the lifecycle lock. OneOCR retains its packaged one-shot behavior. Xiaomi always uses its separate interpreter and supports persistent stdin in source and frozen-parent command construction. Switching engine, the existing idle/project lifecycle, cancellation and app close release the worker. Closing during installation requests cancellation and waits asynchronously for the install thread.

Worker errors, invalid counts or truncated generations do not apply a partial page response. A cancelled request preserves the previous source/translation, and a subsequent request can start a new worker. Recognition still has the short-phrase/order and sound-effect limitations recorded in the [single-page comparison](XIAOMI_OCR_0_LOCAL_RESULTS_2026-11-01.md).

## Validation and evidence

- Full repository sweep during implementation: **689 passed, 81 subtests passed**, 698.69 seconds. The 25 warnings are existing `QFontDatabase()` deprecations. Final additions/adjustments were checked in focused runs rather than repeating this long sweep.
- Final focused run: **39 passed**. Coverage includes first-install activation, checksum failure, offline reuse, cancellation/retry without downloading again, cached-space accounting, unsupported GPU rejection before download, install locking, archive traversal rejection, probe failure, UI cancellation/retry/status, missing-model preflight, factory language-bucket reuse, frozen-parent command construction, actual process cancellation and page/block identity. OneOCR's existing lifecycle regressions remain passing.
- Actual Windows installation downloaded and verified the pinned Python/wheels, reusing the official checkpoint already downloaded for the owner's experiment. The final bundled-pip installation path completed from verified cache, loaded the original checkpoint on the RTX 3050, and activated a portable runtime. The [installation observation](../performance/ocr-single-page-2026-11-01/app-installation.json) records 235.15 seconds for that cached setup, including installation and probe. This is a diagnostic observation, not a comparative installer benchmark.
- Actual `OCRProcessor` -> `OCRFactory` -> Xiaomi engine -> installed standalone worker acceptance on the owner's exact image: **13 regions**, worker reuse on a second request, cancellation preserving prior source, successful restart, process exit on close, unchanged block identities/translations and unchanged source SHA-256. [Engine evidence](../performance/ocr-single-page-2026-11-01/app-engine.json).
- That acceptance's first page took 27.06 seconds including worker startup/import/model load and 13 region generations. It is one run with no relative-speed claim. The [earlier model experiment](XIAOMI_OCR_0_LOCAL_RESULTS_2026-11-01.md) separates cropped/full-page GPU footprint and already-loaded inference.
- Version check passes at 2.3.0. Ruff passes for the new modules/tests and shared local-engine files. Thai catalog was regenerated, and an actual Qt translator check verified the Thai Xiaomi label, stable selection ID and ready status.

The first acceptance collector incorrectly required Windows `pid_exists()` to become false immediately after cancellation, while a completed request's traceback could still retain the terminated process handle. The collector was corrected to check the owned `Popen` process's exit state. Production cancellation was verified again, including restart and close; the successful acceptance evidence comes from that completed run.

Not performed: application/installer build, packaged executable launch, a clean Windows VM, full-chapter GPU acceptance, CPU/AMD support or an optimized relative-speed benchmark. The spec includes the standalone worker as data, and command construction is tested, but packaged behavior remains to be verified when a build is authorized. Existing owner project/image changes and graph artifacts are excluded from this commit.

The repository post-commit hook normally regenerates the graph in the background. This commit uses its documented `GRAPHIFY_SKIP_HOOK=1` switch to preserve the already-modified graph artifacts; no validation hook is disabled.
