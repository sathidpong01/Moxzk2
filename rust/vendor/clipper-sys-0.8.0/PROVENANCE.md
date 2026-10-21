# Vendored clipper-sys 0.8.0

Source: crates.io package `clipper-sys` 0.8.0, repository
<https://github.com/lelongg/clipper-sys>, upstream revision
`4bcac6546b4687bafe6c3c35fd4573054df9a255` (registry `.cargo_vcs_info.json`).
The cached registry archive SHA256 is
`b5141c32419064aef7322f754b92fd4ea53c360c1ad984ec38b58af533eba3ac`.

The 14 upstream files retained here are Cargo.toml, build.rs, README.md,
LICENSE.txt, clipper/{clipper.cpp,clipper.hpp,wrapper.cpp,wrapper.hpp,LICENSE.txt},
generated/bindings.rs, and src/{lib.rs,clipper.rs,debug.rs,tests.rs}.
Cached markers, VCS metadata, CI, Nix environment files, contributing guidance,
Cargo.toml.orig and the unused CMake recipe are omitted.

Only build.rs differs from the extracted registry source. This preserves the
existing development patch from build/ocr-reuse-clipper-sys unchanged: add
`.cpp_link_stdlib("c++")` to cc::Build and change the explicit stdc++ link to c++.
It retains the verified LLVM-MinGW build recipe and the libc++.dll runtime
dependency; it does not establish MSVC, Linux or Android portability. The current
recipe selects libc++ unconditionally through cc and also changes the shared
Linux/Windows GNU/Android link arm. Review and test those targets before claiming
support. No polygon implementation, bindings or public API was changed.

Upstream build.rs SHA256:
`f8abc736ef75343550d8731e55ce5df7b5f89a2b23bac06d9df61de45e8e31c1`.
Vendored build.rs SHA256:
`b03cb5df4971c95161ff2f83849e557f44928dfaf06d12f0a53a41afb645ac1d`.

The wrapper uses ISC (LICENSE.txt, copyright 2019 Easymov Robotics); bundled
Clipper 6.4.2 uses Boost Software License 1.0 (clipper/LICENSE.txt). Keep both
licenses and source copyright headers. Release packaging must retain the wrapper
notice and the project's Clipper notice bundle; libc++/libunwind notices remain
separate runtime obligations.

The app, OCR spike and OCR reuse probe patch crates.io to this directory. They no
longer require prepare_native_ocr_reuse.py or the ignored development copy. The
old helper remains historical tooling and must not be used to update this vendor
copy without reviewing source identity and the build patch.

To roll back, restore all three Cargo.toml patch paths together to the retained
build/ocr-reuse-clipper-sys copy (../../build from app, ../../../build from each
spike). Keep the old copy until replacement build and parity checks pass.
