# Retained OCR geometry reuse probe

This isolated development executable measures reuse candidates. It has **not**
replaced the verified Manga/Paddle recognition spike or completed DB/quad OCR.

Rapid source is pinned to
[`8d4a04c413074fb1457b8e506d4cc005cc6d32c3`](https://github.com/mg-chao/paddle-ocr-rs/tree/8d4a04c413074fb1457b8e506d4cc005cc6d32c3),
package `rapid-ocr-rs` 0.7.0, Apache-2.0. The private DB/vision algorithm modules
are extracted here with test modules omitted, formatting applied and one redundant
`into_iter` removed for Clippy (no geometry change). The config
and error shims retain only the image/container contracts those modules require.
Algorithm file provenance and hashes are in [SOURCE_MANIFEST.json](SOURCE_MANIFEST.json).
The [upstream Apache license](licenses/rapid-ocr-rs-Apache-2.0.txt) is preserved.

The second crop-only candidate is `pure-onnx-ocr` 0.3.1 at
[`59a6c2c33c72e4dc8e7e5500f544d6674b0e6643`](https://github.com/siska-tech/pure-onnx-ocr/tree/59a6c2c33c72e4dc8e7e5500f544d6674b0e6643).
Its Cargo manifest declares Apache-2.0 but this checkout has no LICENSE/NOTICE
file. `pure_crop.rs` extracts its crop algorithm for development measurement;
distribution notice verification remains open. Tract inference is not imported.

All requests explicitly select the pure Rust vision path. Inference uses our
existing pinned ort rc10 dynamic loader and CPU session, with no model resolver,
downloader, provider picker or alternate-provider fallback code. The detector is
Moxzk's exact registry-pinned cached v5 mobile artifact. Its original absence and
earlier accidental fetch are recorded in P0_OCR; this probe downloaded no models.

The GNU build initially failed because `clipper-sys` hardcodes libstdc++ while
LLVM MinGW uses libc++. The tracked copy under `rust/vendor/clipper-sys-0.8.0`
preserves that C++ link recipe through this crate's local Cargo patch.
[Provenance and license details](../../vendor/clipper-sys-0.8.0/PROVENANCE.md)
record the pinned upstream source and unchanged development patch. No preparation
script or ignored Clipper source is required. Other compiler targets remain unverified.
Use shell-local `CC/CXX` pointing to LLVM MinGW, `CXXSTDLIB=c++`, the existing
clang/LLD Rust linker flags and `CARGO_BUILD_JOBS=1`. This experiment adds a
`libc++.dll` runtime dependency; shipping it is not proved.

```text
cargo build --manifest-path rust/spikes/ocr-reuse/Cargo.toml --locked --offline --release
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_ocr_reuse.py --binary rust/spikes/ocr-reuse/target/release/moxzk-ocr-reuse-probe.exe --recognizer rust/spikes/ocr/target/release/moxzk-ocr-spike.exe --output-directory build/NEW_REPORT
```

Add `--candidate pure-onnx-crop` for the second crop-only comparison. Put the
LLVM bin directory on that command's local PATH for libc++. No global environment
changes are needed. All fixtures and outputs are under ignored `build/`.

The oracle reports exact equality, shape drift, changed-value count and maximum
absolute drift per stage. It records differences rather than counting matching
text as parity. Native RGB→detector input→actual inference is checked separately
from DB geometry fed identical probability maps. Reused crop pixels also enter
the existing native recognizer, compared with source crops through the unchanged
Python engine using the same recognition models and dictionaries.

Probe bounds: source and crop dimensions ≤2048, 16 quads, request JSON ≤64 KiB,
input/raw-output guards ≤64 MiB, model file ≤128 MiB. ORT arenas/model working
memory and upstream internal temporary allocations are not globally limited.
The extracted upstream code includes unsafe optimizations and degenerate inverse
fallbacks; it is not promoted into the production crate's unsafe-free boundary.
