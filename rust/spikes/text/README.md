# Native text feasibility experiment

This isolated Rust executable investigates G1. It is not the replacement Moxzk
editor and does not open or modify `.mxpr` files. Python/Qt is only a development
oracle. The executable uses Parley 0.11.1 (complex scripts), Swash 0.2.6 and an
optional eframe 0.36.2 shell; Skrifa 0.37.0 supplies diagnostic glyph bounds.
The optional DirectWrite measuring probe uses windows 0.62.2. Dependencies are
pinned in Cargo.lock.
The full GUI feature requires Rust 1.95 or later according to the installed
eframe manifest; this host validates with Rust 1.99 Windows GNU. Parley, Swash,
image, eframe, Skrifa and windows declare MIT/Apache-2.0 licenses in their installed manifests.

From the repository root with a configured Rust/linker environment:

This host uses the ignored portable tools below; these settings affect only the
current PowerShell process and preserve LLVM library ordering ahead of Rust's
GNU self-contained imports:

```powershell
$env:CARGO_HOME = "$PWD/build/rust-tools/cargo"
$env:RUSTUP_HOME = "$PWD/build/rust-tools/rustup"
$textLlvm = "$PWD/build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64"
$env:PATH = "$env:CARGO_HOME/bin;$textLlvm/bin;$env:PATH"
$env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER = "$textLlvm/bin/x86_64-w64-mingw32-clang.exe"
$env:CARGO_ENCODED_RUSTFLAGS = "-Lnative=$textLlvm/x86_64-w64-mingw32/lib" + [char]31 + "-Lnative=$env:RUSTUP_HOME/toolchains/stable-x86_64-pc-windows-gnu/lib/rustlib/x86_64-pc-windows-gnu/lib/self-contained"
$env:CARGO_BUILD_JOBS = '2'
```

```powershell
cargo test --manifest-path rust/spikes/text/Cargo.toml --all-features --locked
cargo clippy --manifest-path rust/spikes/text/Cargo.toml --all-targets --all-features --locked -- -D warnings
cargo build --manifest-path rust/spikes/text/Cargo.toml --all-features --release --locked
rust/spikes/text/target/release/moxzk-text-spike.exe build/native-text-new 'MN Kha Ki'
rust/spikes/text/target/release/moxzk-text-spike.exe --gui build/native-text-snapshot-new.json
rust/spikes/text/target/release/moxzk-text-spike.exe --directwrite build/native-text-dwrite-new Tahoma
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_text.py --binary rust/spikes/text/target/release/moxzk-text-spike.exe --output build/native-text-compare-new --family Tahoma
```

The CLI requires a new output directory and an installed font family. It renders
Thai combining marks/continuous Thai, mixed English/Thai/CJK/Korean/emoji with
bold/red/underline English, rotation, and a diagnostic vertical candidate. It
rejects missing glyphs, empty rasters and clipping, and records resolved families.
The Qt oracle paints the actual application's TextBlockItem into a QImage at
32-pixel font size and reports bounds, line counts and pixel differences. On
Windows it uses the Windows platform plugin because this host's offscreen plugin
exposes zero system fonts; no Qt windows are shown. It also records UTF-16 line
ranges, resolved Qt glyph-run fonts, and both engines' vertical geometry.

The renderer retains the observed Qt continuous-Thai overflow policy and Windows
line metrics for the focused font fixtures. Rotation uses an inverse bilinear
transform. The vertical adapter uses the app's CJK reference box/spacing and
selected bracket/punctuation rules. Exact glyph advances, mixed-run spacing and
vertical column boundaries still differ from Qt; the oracle reports those errors.
The DirectWrite command measures the three horizontal strings with both native
GDI compatible measuring modes and writes directwrite.json. Its COM boundary is
isolated and validates text size and returned array counts. It demonstrates a
metrics alternative, not a replacement renderer or input implementation.

The optional GUI edits a synthetic text document, font family, width, rotation
and the fixed English style span. Its raster uses the same layout/render code as
the CLI. Undo/redo cover document changes and reopening; save creates a new JSON
snapshot and refuses to overwrite an existing file. Restart with another unused
snapshot path for a second save. This is experimental persistence, without the
project codec or atomic project-save protocol.

The input field is egui TextEdit, separate from the Parley canvas. Native Windows
IME composition, canvas caret/hit testing and selection are **not validated by
the GUI build or headless tests**. Rich spans are synthetic, not a Qt HTML import
or complete Moxzk style model. The vertical candidate shapes isolated graphemes
under a limited retained-layout adapter; the Layiji fixture still wraps its final
circle into the wrong column. It must not be used for project migration.
See [the evidence report](../../../docs/rust-migration/P0_TEXT.md).
