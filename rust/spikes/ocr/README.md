# Native MangaOCR Mobile CPU proof

The retained implementation also exports a caller-owned native library with
owned results and shared ORT cancellation. See [OCR_LIBRARY](../../../docs/rust-migration/OCR_LIBRARY.md).

This development spike accepts a decoded RGB8 page plus stable block IDs and
integer crop boxes, then runs the retained MangaOCR Mobile encoder/init/step
ONNX models and vocabulary locally. Python is only a development oracle.
No model download, Python worker or interpreter exists in the Rust executable.

The current default Japanese factory selects these mobile models, not the older
base/int8 MangaOCR artifacts. This spike does not implement the other Default
script routes or Japanese free-text override, which still require Paddle OCR.

## Build and verify

Use the local GNU LLVM-mingw environment from the
[OneOCR build instructions](../oneocr/README.md), with `CARGO_BUILD_JOBS=1`.

```powershell
cargo fmt --manifest-path rust/spikes/ocr/Cargo.toml --check
cargo test --manifest-path rust/spikes/ocr/Cargo.toml --locked --offline
cargo clippy --manifest-path rust/spikes/ocr/Cargo.toml --all-targets --all-features --locked --offline -- -D warnings
cargo build --manifest-path rust/spikes/ocr/Cargo.toml --release --locked --offline
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_ocr.py `
  --binary rust/spikes/ocr/target/release/moxzk-ocr-spike.exe `
  --image 'image tester/Midnight/Midnight-00.jpg' `
  --image 'image tester/Midnight/Midnight-01.jpg' `
  --output-directory build/native-manga-check-new
```

The oracle checks cached model hashes before constructing the existing Python
implementation, and forbids downloader calls. Reports/pixels/source text stay
in ignored build directories. See [P0_OCR.md](../../../docs/rust-migration/P0_OCR.md).

## Protocol and bounds

```powershell
rust/spikes/ocr/target/release/moxzk-ocr-spike.exe ONNX_DLL MODEL_DIRECTORY RGB_REQUEST_JSON NEW_OUTPUT_DIRECTORY
```

```json
{"width":377,"height":91,"rgb_file":"image.rgb","blocks":[{"block_id":"stable-id","xyxy":[0,0,377,91]}]}
```

Request paths must be relative without traversal or resolved escape. Input is
limited to 64 MiB, dimensions to 16384, request JSON to 64 KiB and blocks to 128.
Duplicate/empty IDs fail. Invalid/outside/zero-area crops return empty text with
`valid_crop=false`, matching the existing engine's crop policy. Geometry and IDs
return unchanged in request order. No clipping or expansion is added.

Valid RGB crops use the shared vision spike's Pillow-compatible bilinear resize,
white centered 224-square letterbox and f32 CHW /255 normalization. Recognition
runs sequentially with one-thread CPU sessions. Fixed caches cap generation at
256 tokens, position IDs at 127; `ended=false` exposes a sequence limit result.
Native errors fail explicitly instead of adopting the Python engine's swallowed
exception/empty-text behavior. Results are staged before publication.

The default `engine` is `manga`; its model directory contains the Mobile export.
Explicit `paddle-ja`, `paddle-ch`, `paddle-en`, `paddle-ko`, `paddle-latin` and
`paddle-ru` use the OCR cache root containing `ppocr-v5-onnx` and `ppocr-v6-onnx`.
Paddle blocks accept `lines: [[x1,y1,x2,y2], ...]`, `direction`, `source_lang`
and `script`. Native handles rectangle
clipping/rotation, Lanczos BGR normalization, exact-width ONNX buckets, CTC,
confidence and Japanese small-line filtering. Quad lines and the no-lines DB
branch require an explicit absolute `lapack_dll` request field pointing to the
verified OpenBLAS ILP64 artifact. The loader checks its SHA256, version, ABI,
exports and one-thread cap, and includes its identity in the result. Missing or
different artifacts fail; rectangle/Manga requests still need no LAPACK path.
No-lines Paddle runs the retained v5 mobile detector, shared exact Lanczos input,
imageproc contours with the shared Moxzk start/order adapter, float64 minimum
rectangles, mahotas coverage/float32 scores and Clipper round offsets. Detected
quads use NumPy-compatible float32 crop dimensions and Pillow perspective
sampling before the existing recognition buckets. Containment and adaptive
reading order map recognized detections to the original stable block IDs.
Width is capped at 2048 and valid lines at 128; tensor
and output buffers have 64 MiB guards. ORT internal allocations remain separate.

Run the offline development oracle with `--paddle` to cover all six routes and
actual native error diagnostics. It rejects downloads, verifies local registry
hashes and compares exact raw preprocessing, inference output, final text and
geometry. Detailed evidence and limitations are in
[P0_OCR.md](../../../docs/rust-migration/P0_OCR.md).

The request boundary intentionally starts after image decoding. JPEG/PNG/WebP
import should use the shared native raster adapter during application integration.
Python decoding of the optional natural fixtures is not native importer evidence.
ONNX internal allocations/model arenas are not limited by the explicit buffer
caps. Production cancellation, revision rejection and crash isolation remain G8.

The DB input's resized sides are capped at 2048. The exact retained recognizer
hashes are checked before using their stride-eight output allocation bounds.
The no-lines result includes detector input/map files, quads and model identity;
`detections` holds recognition diagnostics while `blocks` preserves original IDs.
An invalid request or failed model/DLL produces no published `result.json`.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_paddle_flow.py `
  --binary rust/spikes/ocr/target/release/moxzk-ocr-spike.exe `
  --lapack-dll 'EXPLICIT_ABSOLUTE_VERIFIED_OPENBLAS_DLL' `
  --output-directory build/native-paddle-flow-new
```

The development reference currently uses NumPy 2.5.3's bundled OpenBLAS
0.3.34.106.0 ILP64 DLL (SHA256
`ed4f167a5330424524f45258e7ca2c8d7f03c0cba1f30ee4985553ac1f88ecf8`).
Native does not run NumPy/Python; the DLL supplies only bounded DGESV matrix
solves. Standalone packaging, runtime CPU tuning and clean-host proof remain G7.
The GNU Clipper build uses the development-only LLVM libc++ recipe described in
the [reuse probe](../ocr-reuse/README.md); that dependency also needs packaging.

## Notices

Character mappings follow installed jaconv 0.5.0, copyright 2014 Yukino Ikegami,
MIT: [license](licenses/jaconv-MIT.txt). Filtering preserves the current Python
engine's literal rules, including its existing mojibake expressions.
The resampler is reused from the vision spike; see its
[Pillow notice](../vision/THIRD_PARTY_NOTICES.md).
Perspective sampling preserves the [Pillow license](licenses/Pillow.txt).
Polygon score filling adapts installed mahotas 1.4.18's `polygon.py`;
[BSD license](licenses/mahotas.txt). The narrow native matrix seam preserves
[OpenBLAS and LAPACK notices](licenses/OpenBLAS-LAPACK.txt).
Model weight/export licensing and final installer dependency notices remain G7
work; local cached hashes are not redistribution permission.
