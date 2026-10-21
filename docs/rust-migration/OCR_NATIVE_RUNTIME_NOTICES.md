# OCR development runtime files —15 October2026

The OCR editor uses native code and the retained model cache. The development
stage does not include a Python interpreter or NumPy package. Native artifacts
copied from the development environment are distinct from those packages.

| Staged file | Actual local source | Notice retained beside the file |
|---|---|---|
| `libc++.dll`, `libunwind.dll` | Portable LLVM-MinGW20261006 MSVCRT x86_64 `bin/` | Distribution `LICENSE.TXT` copied verbatim as `llvm-libcxx-LICENSE.txt`; Apache2 with LLVM exceptions and distribution third-party text |
| `moxzk-openblas.dll` | NumPy2.5.3 wheel `numpy.libs/libscipy_openblas64_-ed4f167a5330424524f45258e7ca2c8d.dll` | Entire wheel `licenses/LICENSE.txt` copied verbatim as `openblas-bundled-NOTICES.txt`, including OpenBLAS, LAPACK and bundled runtime notices |
| Linked Clipper6.4.2 and clipper-sys0.8.0 | Existing development `build/ocr-reuse-clipper-sys` source | Crate and bundled Clipper licenses copied separately; this is the pre-existing LLVM C++ link-recipe patch |
| `onnxruntime.dll` | Existing CPU native development runtime1.30 | Existing `onnxruntime-LICENSE` and `onnxruntime-ThirdPartyNotices.txt` |

OpenBLAS is accepted only at SHA256
`ed4f167a5330424524f45258e7ca2c8d7f03c0cba1f30ee4985553ac1f88ecf8`;
the existing loader checks its ILP64 symbols, version/config and one-thread cap.
Renaming the copied DLL does not change its bytes. Its PE import table names
Windows UCRT/system libraries. `libc++.dll` additionally imports `libunwind.dll`,
which is therefore staged too. These observations use local source notices and
`llvm-readobj --coff-imports`; they are not clean-machine execution evidence.

Final distribution still needs the complete dependency/model/Qt notice manifest,
reproducible dependency build recipe (the current GNU Clipper patch is ignored
development material), model redistribution checks and clean-machine installer
verification. Copying notices alone does not close those gates. No new package,
model download, remote inference or OS credential access was needed here.
