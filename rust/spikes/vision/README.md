# Native CPU vision spike (P0)

This standalone Rust executable loads the existing detector, LaMa and AOT ONNX
artifacts through an explicitly supplied ONNX Runtime DLL. It has no Python
worker, GUI, downloads or provider calls. Native raster mode handles resize,
normalization, padding, model inference and cleaner composition. Python supplies
the development reference only. The spike supports CPU and HD Original/Resize/Crop;
full detection geometry/mask production, broader Crop corpus and GPU remain G4.

The current [scope](../../../docs/rust-migration/USAGE_SCOPE.md) excludes Webtoon,
PDF and PSD runtime. [P0 evidence](../../../docs/rust-migration/P0_NATIVE_VISION.md)
records the tested artifacts, results and remaining gates.

## Build and check

Use a Windows Rust toolchain with its working linker. The manifest declares Rust
1.89 after adding the shared imageproc contour dependency; the recorded run uses
Rust 1.99.0 on `x86_64-pc-windows-gnu`. MSVC and older
Rust versions have not been tested. `ort` is pinned to `2.0.0-rc.10` with dynamic
loading, and Cargo.lock pins transitive dependencies. No runtime is downloaded
by Cargo. Model/DLL distribution rights remain a separate release check.

From the repository root:

```powershell
cargo fmt --manifest-path rust/spikes/vision/Cargo.toml --check
cargo test --manifest-path rust/spikes/vision/Cargo.toml --locked
cargo clippy --manifest-path rust/spikes/vision/Cargo.toml --all-targets --all-features --locked -- -D warnings
cargo build --manifest-path rust/spikes/vision/Cargo.toml --release --locked
```

## HD Crop replay (14 October)

Cleaner HD JSON now also accepts `"hd_strategy":"Crop"`, optional
`hd_strategy_crop_margin` (default512, 0–16384) and
`hd_strategy_crop_trigger_size` (default512, 1–16384). The existing required
resize-limit field and Original/Resize behavior remain compatible. Crop uses the
shared imageproc border adapter, the reference's odd-size/edge context policy,
one reused ORT session, original pixels for every overlapping crop, and ordered
paste. Empty masks above the trigger have zero inference calls and unchanged
pixels; equality with the trigger uses the existing full-image path.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_hd_crop.py --binary rust/spikes/vision/target/release/moxzk-vision-spike.exe --ort-dll .venv/Lib/site-packages/onnxruntime/capi/onnxruntime.dll --output-directory build/native-hd-crop-check-01
```

The native CPU proof passed8/8 LaMa/AOT cases (14 actual forward calls): edge
context/127–128 thresholds, nested overlapping bounds, empty mask and trigger
equality. All prepared/raw tensors and final pixels were exact. Four malformed
margin/trigger settings exit1 before input/model access and create no output.
Fourteen native tests, strict formatting/Clippy/release and six existing default
raster engine cases passed after the shared-session change. Reports are under
ignored build/native-hd-crop-02, native-hd-crop-guards-01 and
native-images-after-crop-01. The first oracle was interrupted by NumPy endpoint
JSON serialization; its directory is retained, and normalization has a regression
test. Release SHA-256:
`0d6a692bebbc6f4b7a0848255e86d47e890699c03dc4c82b69be6e67f3932202`.

Crop evidence is separate per crop. Admission is at most1024 crops and256MiB of
estimated padded input tensors, in addition to existing per-inference caps.
The proof processes one crop at a time but writes raw debugging evidence; it is
not the production worker's RAM/disk/cancellation budget. The final crop manifest
is written only after every crop completes; partial diagnostic directories can
remain on a failed run. Real masks/quality, wider corpus and device/G8 gates remain.

## Compare with the current Python implementation

With the existing `.venv`, local model cache and matching DLL, run:

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_vision.py `
  --binary rust/spikes/vision/target/release/moxzk-vision-spike.exe `
  --ort-dll .venv/Lib/site-packages/onnxruntime/capi/onnxruntime.dll `
  --image "image tester/Midnight/Midnight-00.jpg" `
  --output-directory build/vision-check-01
```

The destination must be new and inside ignored `build/`. `--image` can repeat;
without images, the asymmetric synthetic case still runs for all three models.
The tool verifies the existing model registry hashes and never downloads models.
It retains prepared inputs, Python outputs and native outputs locally. Real-page
cleaning uses 256×128 crops with synthetic masks; this does not test full HD
strategy, actual text-removal masks or visual quality. Detector postprocessing
and cleaner pixel conversion still run in Python for the comparison.

## Direct native execution

Raster mode reads PNG/JPEG/WebP and an L8 grayscale cleaner mask:

```powershell
rust/spikes/vision/target/release/moxzk-vision-spike.exe image `
  "C:/runtime/onnxruntime.dll" "C:/models/lama-manga-dynamic.onnx" lama `
  "C:/captures/input.png" "C:/captures/mask.png" "C:/captures/new-image-result"
```

Engine names are `detector`, `lama`, `aot`; the detector ignores the mask argument.
Cleaner calls can append an HD configuration JSON file containing exactly
`{"hd_strategy":"Original","hd_strategy_resize_limit":960}` or
`{"hd_strategy":"Resize","hd_strategy_resize_limit":512}`. Without this file,
the existing Resize 960 behavior remains. Limits must be 1–16,384; an extreme
aspect ratio that rounds a dimension to zero is rejected before inference.
Crop is not implemented in this spike and is rejected rather than substituted.
AOT retains its model-specific inner 1024 bilinear resize and output restoration,
including ties-to-even aspect dimensions. Configurable Original/Resize proof is
recorded separately in [native image evidence](../../../docs/rust-migration/P0_NATIVE_IMAGES.md).
`image-result.json` is the raster completion marker, written after tensor dumps
and raster outputs. It includes original/inference dimensions, runtime build
information and native boxes. `decoded.png` and prepared tensors are diagnostic
outputs of the spike, not a proposed production export format. Compressed input
is limited to 128 MiB, decoded images to 16 million pixels, and tensors to 64 MiB.
These limits do not bound native model/session memory. Existing destinations
are rejected; retry with a new directory after any partial write.

The native raster/HD oracle exercises odd/small synthetic images, real-page
crops, direct JPEG/WebP and full-page Resize 960:

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_images.py `
  --binary rust/spikes/vision/target/release/moxzk-vision-spike.exe `
  --ort-dll .venv/Lib/site-packages/onnxruntime/capi/onnxruntime.dll `
  --image "image tester/Midnight/Midnight-00.jpg" `
  --image "image tester/Midnight/Midnight-14.2.webp" `
  --output-directory build/native-images-check-01
```

It requires exact decoded/prepared pixels and exact final cleaner pixels, plus
the existing raw tensor tolerance and exact detector geometry. It closes the
Python reference session before native execution so two HD sessions are not
resident together. Exceptions and native stderr stay in the ignored case folder.
No failed case can become a passing result by choosing only PNG input.

JPEG uses statically linked libjpeg-turbo to match Pillow's pixel decoding;
PNG/WebP use `image` 0.25.10. Building the JPEG dependency also requires CMake,
a C compiler and build generator. The recorded local setup uses portable CMake
4.4.4/Ninja with LLVM-mingw clang/LLD. NASM/SIMD is absent in this host build;
JPEG performance is not established. See [notices](THIRD_PARTY_NOTICES.md).

Prepared-tensor replay remains available for isolating the ORT boundary:

```powershell
rust/spikes/vision/target/release/moxzk-vision-spike.exe `
  "C:/runtime/onnxruntime.dll" "C:/models/detector-v4-s_int8.onnx" `
  "C:/captures/manifest.json" "C:/captures/new-native-result"
```

The manifest has one `inputs` array. Each entry contains `name`, `dtype` (`f32`
or `i64`), positive integer `shape`, and a relative `file`. Files contain contiguous
little-endian tensor values. Inputs have a combined 64 MiB ceiling, rank 1–8,
exact byte lengths, unique names, finite float values and no path escapes.
The supplied model and DLL must be trusted local artifacts.

The binary selects CPU execution with four intra-op threads, one inter-op thread,
sequential execution and all graph optimizations. It initializes the specified
runtime **before tensor allocation**. It refuses an existing output directory.
`result.json` is written only after all output binaries and includes output tensor
descriptors, loaded runtime build information and inference time. A failed output
write may leave a partial directory without `result.json`; use a new destination
when retrying. The 64 MiB checks cover serialized tensors, not model/session RAM.

The same exact adapter is also a reusable native library: see
[the library/cancellation boundary](../../../docs/rust-migration/VISION_LIBRARY.md)
for `VisionSession`, owned results and fresh per-job ORT termination options.

OCR, full geometry/mask generation, GPU profiles, application stale-result
handling and clean-machine packaging remain P0/P5 work.
A successful replay must not mark G4 or G7 passed.
