$ErrorActionPreference = 'Stop'
$documentRoot = (Resolve-Path "$PSScriptRoot/../../..").Path
$env:CARGO_HOME = "$documentRoot/build/rust-tools/cargo"
$env:RUSTUP_HOME = "$documentRoot/build/rust-tools/rustup"
$env:CARGO_BUILD_JOBS = '1'
$documentLlvm = "$documentRoot/build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64"
$env:PATH = "$documentLlvm/bin;$env:CARGO_HOME/bin;$env:PATH"
$env:CC = "$documentLlvm/bin/clang.exe"
$env:AR = "$documentLlvm/bin/llvm-ar.exe"
$documentSelf = "$env:RUSTUP_HOME/toolchains/stable-x86_64-pc-windows-gnu/lib/rustlib/x86_64-pc-windows-gnu/lib/self-contained"
$env:CARGO_ENCODED_RUSTFLAGS = @('-C', "linker=$documentLlvm/bin/clang.exe", '-C', 'link-arg=-fuse-ld=lld', '-L', "native=$documentLlvm/x86_64-w64-mingw32/lib", '-L', "native=$documentSelf") -join [char]31
$documentManifest = "$PSScriptRoot/Cargo.toml"
cargo fmt --manifest-path $documentManifest
if ($LASTEXITCODE) { throw 'document fmt failed' }
cargo test --manifest-path $documentManifest
if ($LASTEXITCODE) { throw 'document test failed' }
cargo clippy --manifest-path $documentManifest --all-targets --all-features --locked -- -D warnings
if ($LASTEXITCODE) { throw 'document clippy failed' }
cargo build --manifest-path $documentManifest --release --locked
if ($LASTEXITCODE) { throw 'document release failed' }
