# P0 native raster / detector / cleaner evidence

Date: 13 October 2026. Scope is [USAGE_SCOPE.md](USAGE_SCOPE.md). This extends
the [historical prepared-tensor proof](P0_NATIVE_VISION.md) to native raster
preprocessing and image postprocessing. G4 remains partial; the final application
is not yet integrated.

[Rust spike](../../rust/spikes/vision/README.md) reads PNG/JPEG/WebP, resizes and
normalizes RGB/masks, pads symmetric edges, invokes the supplied native ORT DLL,
and returns detector boxes or cleaned RGB. It performs no Python calls, model
downloads, provider calls or project writes. Python is a development oracle only.

Implemented CPU policies:

- Detector: Pillow-compatible bicubic 640×640, RGB CHW `/255`, original `[w,h]`,
  exact current confidence threshold/class grouping/integer conversion.
- LaMa: modulo-eight symmetric padding, mask `>0`, exact uint8 output conversion.
- AOT: minimum 128/modulo-eight padding, mask `>=128`, `[-1,1]` normalization and
  masked zeroing, NumPy-compatible ties-to-even output rounding.
- Cleaners: current saved HD Resize 960, rounded aspect dimensions, native image/
  mask resize, float64 mask composition and uint8 truncation, bicubic restore,
  original pixels preserved where the original mask is below 127.
- Optional explicit HD configuration supports Original and Resize with a validated
  limit. AOT additionally bilinear-resizes padded inputs above 1024 using Python
  ties-to-even dimensions, then bilinear-restores decoded output to the padded
  input size before cropping/composition. Model output dimensions need not equal
  odd AOT inference dimensions; this restoration follows the existing forward.

The adapter validates raster sizes, mask type/dimensions, combined tensor budget
and finite model outputs. Maximum dimension 16,384, decoded raster 16 million
pixels, compressed input 128 MiB, input tensors combined 64 MiB. Model/session RAM
is not bounded by those checks. Audit input/output dumps retain additional copies;
they are development evidence and should not be kept in the production pipeline.
Resize output uses exclusive file creation. Existing output directories are refused;
`image-result.json` is the raster completion marker after successful writes.

## Actual results

[Oracle](tools/verify_native_images.py) calls the current Python detector and
cleaner `__call__` with HD Resize 960, not just `forward`. It independently checks
decoded pixels, exact normalized tensors, raw outputs, detector geometry, final
cleaned pixels and actual runtime build information. Python model sessions are
released after copying evidence, before launching native inference.

`build/native-images-proof-03/summary.json`: **24/24 cases passed**. Three engines
each process odd 257×129 and small 49×17 synthetic images, direct JPEG/WebP owner
corpus pages, independently decoded lossless PNG equivalents, and 257×129 page
crops. Full 777×1087 pages exercise Resize 960; masks include 0/127/128/255.
All prepared floats and raw outputs were exact, detector boxes were exact, and
cleaner output pixels had maximum error **0**, with **0** differing channels.
The direct JPEG yielded one bubble and two text boxes identically. WebP/synthetic
zero-box cases are not evidence of detection quality.

That report identifies executable SHA256
`e14b9479246e72b25a5ea061ce772da4126d8b58fa351f712c22a59ec1350c18`.
After the CMYK/budget/exclusive-resize corrections, the replay executable is
8,445,952 bytes, SHA256
`64a0b96cdf47c09d05b4ef18e3da85d74a03069af43ae74a98f2a212bc3142b3`.
Full image replay of this executable completed: **24/24 passed** in
`build/native-images-proof-04`, again with exact inputs, raw outputs, boxes and
cleaner pixels. [Frozen sanitized evidence](fixtures/native-images-cpu.json)
records this binary identity; the earlier report is not relabeled.

A subsequent resize utility correction explicitly flushes its buffered PNG
writer so final write failures propagate. Its rebuilt executable is 8,446,464
bytes, SHA256 `66a2d35336501defc165fdaff82d6073c8203ae94a8c426df5c2cc927ec4f473`.
Fmt, 11 tests, strict Clippy and release build passed; actual RGB/progressive/
gray/CMYK CLI golden checks and existing-file preservation passed (5/5,
`build/native-raster-flush-final`). Image inference was unchanged; the full
24-case replay above identifies the earlier binary explicitly.

The later HD-configured build, SHA256
`94a134877b93a96d666cc8f15476a91cec1e4995b4184558a6a02be3793382cc`, passed
**6/6** independent Python/native cases on a 1025×129 synthetic RGB raster:
LaMa and AOT each with Original, Resize 512 and Resize 128. Inputs/raw outputs
and final pixels were exact. [Frozen HD evidence](fixtures/native-hd-settings-cpu.json)
identifies that build (`build/native-hd-settings-proof-03`). Two failed preceding
reports remain preserved: first omitted AOT's inner 1024 bilinear resize; second
incorrectly required odd AOT output dimensions to equal input dimensions. The
existing AOT forward resizes model output to its padded input dimensions. The
correction preserves strict raw tensor and final pixel comparisons.

Thirteen native tests/fmt/strict Clippy/release build passed for configurable HD,
and 18 Python oracle tests passed. Six actual malformed HD configurations were
rejected before image/model access and created no destination. The oracle CLI
accepts `--engine lama --engine aot`, `--hd-strategy Original` or `Resize`, and
`--hd-resize-limit N` for reproducing the relevant policy without other engines.

Other checks passed:

- **11 Rust tests**, fmt, strict Clippy all targets/features and locked release.
- **16 Python tests**: new pixel/mask oracle checks and existing prepared oracle.
- **12/12** direct JPEG/WebP decode/resize comparisons: unchanged size, 640×640,
  33×21, 719×960, bicubic/bilinear/Lanczos; every pixel exact.
- Final release independently generated RGB 4:2:0, progressive RGB 4:4:4,
  grayscale and CMYK JPEG regression fixtures: byte-exact Pillow decoding.
  Actual existing-file resize attempt exited 1 and preserved sentinel bytes.

ORT DLL/runtime and all three model identities remain those in the historical
proof: DLL SHA256 `a473c05fb61d5ad61f91b3df8139494af5011e0951213905f9bf3e99ecb53ff4`,
ORT 1.30.0 Release build `f2c39fe2f`; registry model hashes verified before replay.
These are parity checks on a busy host, not performance or RAM benchmarks.

## Failures corrected

The first resizer candidate differed by up to 25 levels. Its intermediate/order/
precision differed from Pillow, so it was removed. The required u8 convolution
now follows Pillow's horizontal-first clipping/rounding and 22-bit coefficients,
with an independent high-contrast golden and the Pillow notice retained.

The image-rs JPEG decoder differed by up to four levels on a direct JPEG page
and changed model results. JPEG now uses statically linked `turbojpeg` 1.5.1 /
`turbojpeg-sys` 1.2.0 / bundled libjpeg-turbo 3.1.0. Pillow uses libjpeg-turbo
3.1.4.1 here; observed RGB/grayscale/progressive/CMYK pixels match despite the
version difference. Direct CMYK-to-RGB requests initially failed; decode native
CMYK then apply Pillow's Adobe inversion/rounded conversion. YCCK uses the same
conversion path but has no independent YCCK corpus yet. No custom JPEG codec.

The first cleaner oracle imported `ensure_uint8` from the wrong imkit namespace
and failed before native execution. It now imports `imkit.utils.ensure_uint8`.
An intermediate HD run kept Python/native model sessions resident together; it
was interrupted and its artifacts retained. Later runs release the reference
session before native execution. Two early probes used an old/missing CLI because
build/test completion was misunderstood; actual executable builds were awaited
before rerunning. Failed artifacts remain under ignored build, not passing reports.

Local portable CMake 4.4.4/Ninja/LLVM clang build the static JPEG dependency.
Verified download SHA256: CMake ZIP
`bace36e94b31c68ab6fa295f26dfa11219e0701cf7c94b0284a7d1cb13dac536`,
Ninja ZIP `07fc8261b42b20e71d1720b39068c2e14ffcee6396b76fb7a795fb460b78dc65`.
No persistent PATH changes. NASM/SIMD is absent in this JPEG build; no speed claim.
[Third-party notices](../../rust/spikes/vision/THIRD_PARTY_NOTICES.md) include the
Pillow and static libjpeg-turbo notices. Tools are not application dependencies.

## Native HD Crop follow-up (14 October)

The existing LaMa/AOT artifacts now run native HD Crop with a shared ORT session
and existing exact preprocessing. Reused imageproc0.27 borders are selected in
Moxzk scan order; the shared adapter separately passed545/545 full ordered-point
comparisons. Context uses the original odd-size/floor/edge compensation policy,
reads the original page for every crop, and pastes in the original order.

`build/native-hd-crop-02/report.json` passed **8/8 cases, 14 model calls**:
LaMa/AOT each edge/threshold, nested overlap, empty mask and trigger equality.
Every prepared tensor, raw inference value and final RGB channel is exact
(largest error0). The old default image adapter rerun passed6/6 detector/LaMa/AOT
small/odd cases after extraction. Four malformed Crop settings reject before
image/model access and create no destination. Fourteen native tests, strict
Clippy/fmt/locked release and the oracle fixture/JSON regression checks passed.
No models or owner data were downloaded/changed; no API calls.

The new executable SHA-256 is
`0d6a692bebbc6f4b7a0848255e86d47e890699c03dc4c82b69be6e67f3932202`;
historical24-case and HD6-case results keep their own binary hashes. Frozen
numeric evidence is [native-hd-crop-cpu.json](fixtures/native-hd-crop-cpu.json).
[Reproduction tool](tools/verify_native_hd_crop.py) reads cached registry artifacts
only. The first replay completed one LaMa comparison then stopped because its
NumPy crop endpoints could not serialize to JSON; that directory/error remains.
The fixed oracle normalizes integers and has an independent regression check.

Probe admission limits1024 crops and256MiB of estimated padded inputs are not
measured peak model RAM or production disk limits. Raw per-crop evidence still
writes files; native editor jobs need bounded/cancellable buffers and checkpoints.
Small synthetic masks do not establish visual cleaning quality on real comics.

## Remaining G4 / P5 / G7 / G8

Broader HD Crop limits/corpus, automatic text-removal mask production, sliced detector
geometry/heuristic lines/reading order/segmentation/fast clean, complete retained
OCR corpus and Paddle routing, required CUDA/DML profiles and fallback, download
installation/version errors, production worker/session/pixel budgets and cancellation,
stale-result rejection/checkpoints, editor application, no-Python clean Windows and
installer/rights remain unverified. Small synthetic masks do not approve real comic
cleaning quality. No owner `.mxpr` or input raster was overwritten.
