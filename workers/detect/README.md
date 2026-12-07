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
