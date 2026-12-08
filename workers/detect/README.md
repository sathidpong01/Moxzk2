# Local processing worker

Build this worker using the command in the [project README](../../README.md#ตรวจจับกรอบต้นฉบับด้วย-detect). It calls the pinned Moxzk Avalonia implementation and keeps its CPU model settings, local model catalog and crop logic.

## Read a source crop

```text
Moxzk.DetectWorker.exe --read request.json original.png reply.json
```

The input is the encoded original page. A v1 request identifies one rectangle and a local reader.

```json
{
  "version": 1,
  "width": 600,
  "height": 400,
  "region": {"x": 20, "y": 40, "width": 550, "height": 100},
  "kind": "balloon",
  "reader": "local"
}
```

Use `local` for Local Auto. The other local routes are `english`, `japanese`, `chinese` and `one_ocr`. For detected outside-balloon text, pass `text_shape` as four points with absolute `x` and `y` in their detected order.

Exit 0 writes a draft in `reply.json` with `version`, `text`, `status`, `script` and `language`. Both `readable` and `empty` return a cropped preview in `reply.png`. An error returns exit 1 and a JSON error. A Windows OneOCR setup failure also returns `error_code: "one_ocr_setup_required"` so an OCR queue can pause and keep its completed drafts. The worker produces suggestions and previews in the caller's temporary directory.

Pass the optional final `--watch-parent` flag when launching with piped standard input. Closing the parent end requests cooperative cancellation. The read timeout is 120 seconds, matching Avalonia's local reader.

## Prepare and preview a Clean patch

```text
Moxzk.DetectWorker.exe --clean request.json input.png reply.json
```

Every v1 request includes `operation`, the original page `width` and `height`, and a `region` rectangle. Rectangles have integer `x`, `y`, `width`, and `height` in page pixels. The optional `kind`, `balloon`, and `text_shape` describe the same detected region used by OCR. `balloon` uses a rectangle and `text_shape` is four points in page coordinates.

| Operation | Input | Reply |
| --- | --- | --- |
| `prepare` | Original encoded page. Optional `patches` lists already accepted patch rectangles in paint order. Stage their PNG files beside the request as `request.patch-0.png`, `request.patch-1.png`, and so on. | `area` and the cropped `reply.png`. The area includes up to 96 pixels of context on each side, clipped to the page and limited to 1024 × 1024. Prior Clean patches are composited over the original. |
| `suggest` | Crop PNG from Prepare and its returned rectangle as `area`. | `area` and `reply.mask` with one byte per pixel in row order. Values are 0 or 255. An empty suggestion is valid. |
| `manual` | Prepared crop, `area`, and nonempty binary mask at `request.mask`. | `area`, `backend`, a transparent `reply.patch.png`, and the composited preview in `reply.png`. Uses CPU LaMa with the full prepared crop. |
| `detected` | Same input as Manual, with the region metadata retained from Detect. | Same reply as Manual, using Avalonia's flat fill, adaptive LaMa or full-context LaMa. Values for `backend` are `flat_fill` and `cpu`. |

All sidecar names use the stem of the supplied request or reply JSON. Exit 1 returns a v1 JSON error. Stage inputs and outputs in a fresh directory per job. The worker accepts the optional `--watch-parent` flag with piped standard input and cancels on EOF. Clean operations have a 15-minute deadline to accommodate the first LaMa download. A mask byte of 0 produces a transparent pixel in the patch. The caller controls review, acceptance, and project updates.

### Reuse the Clean model during review

Rust uses `--clean-session <absolute staging directory>` for interactive Clean and for its batch. The worker sends `MZC1` when ready. The parent stages the same files documented above in a fresh directory named `clean-` followed by 16 ASCII letters or digits, then sends the directory name plus LF over standard input. The worker handles one request at a time and writes a status byte `0` or `1` after it finishes writing the reply files. Close standard input to cancel the active request and exit, including when the parent closes. The standalone `--clean` command is available for running one fixture.

The Clean session retains Avalonia's CPU model caches and still uses Avalonia's model-file and hash checks on each operation. A manual preview that cannot prepare the LaMa model reports `error_code` as `clean_setup_required` so the caller can pause the pass and retain masks and existing previews. Prepare, Suggest, and Generate have parent deadlines of 5, 2, and 15 minutes respectively. After an interrupted or broken exchange, Rust closes that session and starts a fresh one for the next request. Opening or starting another project releases the previous project's Clean session.

### Optional NVIDIA processing

Add `--gpu` to the Clean session command to enable the pinned Avalonia NVIDIA controller. The worker reuses the existing verified Avalonia optional runtime. GPU inference runs in its own process and keeps the same adapter selection, VRAM budgeting, model caches, and CPU fallback as the reference. The default Clean session uses CPU. Detect and OCR keep their separate worker entry points.

Send a request with `version: 1` and `operation: "probe_gpu"` to check or recheck readiness. A successful reply includes `gpu.ready`, `gpu.installed`, and `gpu.message`. Suggest and Generate replies include the actual `backend` and also include `gpu` status when NVIDIA is enabled. Rust displays the provider after each returned result. Cancelling a request closes the session and its GPU worker without retrying the cancelled crop on CPU.

### Check and prepare model files

A Clean session accepts `check_models` to verify the pinned Detect, LaMa, Local Auto and NVIDIA files. The reply lists each set's `health`, `bytes`, `verified`, and `files`. NVIDIA reports one verified add-on, with `bytes` representing its total download size. The request includes `version: 1`.

Use `install_model` with `model` set to `detect`, `lama`, `auto_ocr` or `nvidia`. A ready set is reused when no local file is supplied. Detect and LaMa accept `from_file: true` with the ONNX file at `artwork` in the job staging directory. The pinned installers validate content before publishing. Install returns the checked status of the selected set. Close standard input to cancel. The session gives model operations up to an hour.
