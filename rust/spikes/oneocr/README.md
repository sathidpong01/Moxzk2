# Native Windows OneOCR helper (P0 / G3)

This standalone x64 Windows Rust helper loads the locally installed Snipping
Tool OneOCR artifacts. It has no Python runtime, worker, network client or model
download. It preserves the existing `WindowsOneOCREngine` crop, padding and
reading-order behavior. It is not yet connected to the editor or model installer.

## Build and check

Use a Windows Rust toolchain with a working native linker; Cargo.lock pins the
dependency versions. The measured host uses Rust 1.99.0 Windows GNU and
LLVM-mingw clang/LLD. MSVC and the manifest minimum Rust 1.88 remain untested.

```powershell
cargo fmt --manifest-path rust/spikes/oneocr/Cargo.toml --check
cargo test --manifest-path rust/spikes/oneocr/Cargo.toml --locked
cargo clippy --manifest-path rust/spikes/oneocr/Cargo.toml --all-targets --all-features --locked -- -D warnings
cargo build --manifest-path rust/spikes/oneocr/Cargo.toml --release --locked
```

The host's bundled GCC linker produced a startup access violation after adding
Windows job-object imports. The tested local GNU setup uses the full LLVM linker
and LLVM CRT search path before the Rust GCC support libraries:

```powershell
$env:CARGO_HOME = Join-Path $PWD 'build/rust-tools/cargo'
$env:RUSTUP_HOME = Join-Path $PWD 'build/rust-tools/rustup'
$oneocrLlvm = Join-Path $PWD 'build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64'
$oneocrRustLib = Join-Path $env:RUSTUP_HOME 'toolchains/stable-x86_64-pc-windows-gnu/lib/rustlib/x86_64-pc-windows-gnu/lib/self-contained'
$env:PATH = "$oneocrLlvm/bin;$env:CARGO_HOME/bin;$env:PATH"
$env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER = "$oneocrLlvm/bin/x86_64-w64-mingw32-clang.exe"
$env:CARGO_ENCODED_RUSTFLAGS = "-Lnative=$oneocrLlvm/x86_64-w64-mingw32/lib" + [char]31 + "-Lnative=$oneocrRustLib"
```

These environment changes apply only to this shell. No toolchain ships with the
helper. Use the commands above after setting the environment.

## Request protocol

```powershell
rust/spikes/oneocr/target/release/moxzk-oneocr-spike.exe `
  'C:/trusted/oneocr-runtime' 'C:/captures/request.json' 'C:/captures/new-output'
```

The trusted runtime directory must contain nonempty `oneocr.dll`,
`oneocr.onemodel` and matching `onnxruntime.dll`. Request JSON:

```json
{"width":800,"height":160,"rgb_file":"image.rgb","boxes":[[0,0,800,160]]}
```

`rgb_file` is an exact contiguous RGB8 buffer relative to the request file,
without path traversal or symlink escape. The helper validates a 64 KiB request,
64 MiB input, positive dimensions and at most 1,000 boxes. Crop coordinates clamp
as in the Python worker; reversed/outside bounds fail, zero-area crops become
white images. Crops smaller than 50 pixels in either dimension receive centered
white padding. The SDK accepts crops at most 10,000 pixels per dimension.

The installed SDK's `recognize_pil` keeps RGB byte order while adding alpha,
despite its BGRA comment. This helper matches those observed RGBA bytes and
native image `type=3`; it does not claim the undocumented native pixel contract
is RGBA. A future change to that mapping needs separate colored-image evidence.

`result.json` contains `texts` in request-box order, `crops[].lines` with UTF-8
text and eight bounding-rectangle coordinates, and `inference_ms` (model startup
plus crop inference). The output directory must be new. Line text/geometry errors
fail explicitly instead of returning an apparently successful empty OCR result.
Results have an 8 MiB content/line-structure budget and a 64 MiB JSON ceiling;
native model allocations are not covered by these limits.

## Native isolation and comparison

The executable supervises another instance of itself. `CreateProcessW` creates
the hidden worker suspended and assigns its kill-on-close Windows job atomically
through `PROC_THREAD_ATTRIBUTE_JOB_LIST`, before the primary thread resumes.
The job/process/thread handles are non-inheritable and owned; errors before or
after resume close the job and wait for process exit. A 120-second deadline kills
the entire job and waits for the worker. The process module exposes a caller
cancellation closure, polled every 25ms, for later job integration. Termination
waits are bounded at five seconds and OS errors fail explicitly. This startup
requires Windows 10 or newer and does not fall back to uncontained startup.
RAII releases results, process options, pipeline and init options before
the DLL unloads, including Rust error returns. Only successful worker exit
publishes `result.json`. Failed requests can leave a partial output directory
without that success marker. `--worker` is an internal entry point,
not a separately bounded public service.

Dynamic loading uses `LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR` and
`LOAD_LIBRARY_SEARCH_DEFAULT_DIRS`; it does not set a global DLL search directory.
The explicit artifact directory must be trusted. Signature/hash verification and
supported-version selection belong in the final installer/runtime manager.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_oneocr.py `
  --binary rust/spikes/oneocr/target/release/moxzk-oneocr-spike.exe `
  --image 'image tester/Midnight/Midnight-00.jpg' `
  --image 'image tester/Midnight/Midnight-01.jpg' `
  --lifecycle --output-directory build/oneocr-check-new
```

Python is only the development oracle. Four generated language cases always run;
optional real images use bounded 1,200×1,600 crops. `--lifecycle` uses development
psutil to kill an actual native worker and supervisor during busy requests,
checks that the child exits without a published result, and requires exact OCR
recovery in a new request. These are forced termination checks, not injected
DLL-internal faults. Rust tests exercise the same process module's timeout and
cancellation with real sleeping Windows processes. The output stays in ignored
`build/`, with source/recognized text kept out of tracked artifacts. Results and
remaining gates are recorded in [P0_ONEOCR.md](../../../docs/rust-migration/P0_ONEOCR.md).

ABI signatures and initialization parameters follow installed
[oneocr 1.0.12](https://github.com/AuroraWright/oneocr), whose package metadata
declares MIT. This does not grant rights to redistribute Microsoft DLLs/models;
the spike neither copies them into the repository nor bundles them in a release.
