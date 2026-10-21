$ErrorActionPreference = 'Stop'
$translationRoot = (Resolve-Path "$PSScriptRoot/../../..").Path
$env:CARGO_HOME = "$translationRoot/build/rust-tools/cargo"
$env:RUSTUP_HOME = "$translationRoot/build/rust-tools/rustup"
$env:CARGO_BUILD_JOBS = '1'
$translationLlvm = "$translationRoot/build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64"
$env:PATH = "$translationLlvm/bin;$env:CARGO_HOME/bin;$env:PATH"
$translationSelf = "$env:RUSTUP_HOME/toolchains/stable-x86_64-pc-windows-gnu/lib/rustlib/x86_64-pc-windows-gnu/lib/self-contained"
$env:CARGO_ENCODED_RUSTFLAGS = @('-C', "linker=$translationLlvm/bin/clang.exe", '-C', 'link-arg=-fuse-ld=lld', '-L', "native=$translationLlvm/x86_64-w64-mingw32/lib", '-L', "native=$translationSelf") -join [char]31
$translationManifest = "$PSScriptRoot/Cargo.toml"
cargo fmt --manifest-path $translationManifest
if ($LASTEXITCODE) { throw 'translation fmt failed' }
cargo fmt --manifest-path $translationManifest --check
if ($LASTEXITCODE) { throw 'translation fmt check failed' }
cargo test --manifest-path $translationManifest --locked
if ($LASTEXITCODE) { throw 'translation test failed' }
cargo clippy --manifest-path $translationManifest --all-targets --all-features --locked -- -D warnings
if ($LASTEXITCODE) { throw 'translation clippy failed' }
cargo build --manifest-path $translationManifest --release --locked
if ($LASTEXITCODE) { throw 'translation release failed' }
