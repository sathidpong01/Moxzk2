# Native Qt text bridge experiment

This separate G1 probe preserves Qt text primitives while Rust owns UTF-8 input,
RGBA output buffers and result files. It uses a checked C ABI DLL around
QTextDocument/QTextLayout/QPainter from **Qt 6.11.2**. No Python, PySide, QML or C++ object crosses the runtime boundary.
The page follow-up also uses QtWidgets QApplication/QGraphicsScene internally. This is a raster experiment,
not toolkit adoption or an editor/physical IME acceptance result.

The fixed four cases are the same as the Parley oracle: Thai combining/continuous
text, mixed rich text, 25-degree rotation and a vertical paragraph. Canvas is
800×400; font size is 32px, horizontal width 540px, line spacing 1.2. English is
bold/red/underlined. The vertical function is a focused port of the app's
CharacterStyle and LineLayoutNode policies for the fixture, using Qt's metrics,
outlines, shaping and rasterization. It does not implement the complete vertical
document, hit testing or rich-style model.

## Observed result

The staged Rust executable ran with PATH restricted to Windows system directories.
The existing Qt 6.11.2 MSVC/PySide application remains the development-only oracle.
The native MSVC-compatible bridge gives **12/12 pixel-exact images** across
Tahoma, MN Kha Ki and Layiji TaMaiTine1, including rich text and color emoji.
Every reported line metric/range matches. Latest strict evidence is ignored
build/native-qt-msvc-compare-{tahoma,mnkha,layiji}-03, after the compiler metadata
and same-thread lifecycle corrections. The images were inspected.

The initial LLVM/UCRT SDK gave pixel-exact Thai, rotation and vertical images
(9/12 cases). Mixed text line ranges, advance/ascent/descent/height and paragraph
positions are exact, but 1,814 pixels per font differ exclusively within emoji
glyphs; RGB mean absolute error is 0.148885. All comparisons remain strict.

The official LLVM SDK disables `QT_FEATURE_directwritecolrv1`; the official MSVC
SDK enables it. Both enable DirectWrite and DirectWrite3. Qt's configure test
checks DirectWrite paint APIs and explicitly tests for defective MinGW headers.
This is a concrete build capability gap corresponding to flat native emoji versus
the oracle's gradient painting. Matching Qt version alone does not match build
features. Using the separate official MSVC Qt SDK with the same native C ABI
resolved this measured gap without altering the fixtures or rebuilding Qt.
See [Qt's configure source](https://raw.githubusercontent.com/qt/qtbase/v6.11.2/src/gui/configure.cmake).

Evidence: ignored build/native-qt-compare-{tahoma,mnkha,layiji}-01. A second run
after the lifecycle correction uses the `-02` directories. Images, strict numeric
comparison.json and native result.json are retained. No owner projects were used.

## Portable SDK and ABI

Installed PySide contains MSVC Qt DLLs and wrapper headers, not a usable Qt SDK.
The first proof therefore downloads a separate official Qt SDK and matching portable
LLVM-mingw UCRT compiler into ignored build/qt-text-sdk. The bridge and Qt DLLs
use that C++ ABI together; existing Rust GNU/MSVCRT talks only through the C ABI.

Sources and measured archive hashes:

| Artifact | Source | SHA-256 |
|---|---|---|
| Qt 6.11.2 LLVM qtbase | [Official SDK archive](https://download.qt.io/online/qtsdkrepository/windows_x86/desktop/qt6_6112/qt6_6112_llvm_mingw/qt.qt6.6112.win64_llvm_mingw/6.11.2-0-202608131017qtbase-Windows-Windows_11_24H2-Clang-Windows-Windows_11_24H2-X86_64.7z) | 2b9777d1e669c56f7c898d3b76e1db95aac2c84bc8fd0b8f4da0e482bf66689f |
| LLVM-mingw 20231128 UCRT compiler (Clang17.0.6) | [Upstream release](https://github.com/mstorsjo/llvm-mingw/releases/download/20231128/llvm-mingw-20231128-ucrt-x86_64.zip) | 7a344dafa6942de2c1f4643b3eb5c5ce5317fbab671a887e4d39f326b331798f |
| Qt-selected LLVM runtime | [Official runtime archive](https://download.qt.io/online/qtsdkrepository/windows_x86/desktop/qt6_6112/qt6_6112_llvm_mingw/qt.qt6.6112.win64_llvm_mingw/6.11.2-0-202608131017llvm-mingw-20231128-ucrt-x86_64-runtime.7z) | b68040ad20c73db70aaf6d2ba5edcb63810f07c64c49ba4104e18a2e7c5c9615 |

Qt archives also matched the official adjacent SHA-1 files. Compiler archive is
134,865,419 bytes. SDK/runtime are approximately 19MB/406KB compressed. The MSVC
Qt archive was separately checksum-verified, then extracted for the successful
MSVC-compatible proof. No permanent PATH change or
system installation was made. Qt's SDK reports Clang17.0.3 in qconfig.pri; its
published runtime package names the 20231128 toolchain, whose compiler is17.0.6.
The actual compile/link/run results, rather than that minor-version assumption,
establish this probe's usable ABI.

The successful route uses the [official Qt6.11.2 MSVC SDK](https://download.qt.io/online/qtsdkrepository/windows_x86/desktop/qt6_6112/qt6_6112_msvc2022_64/qt.qt6.6112.win64_msvc2022_64/6.11.2-0-202608131017qtbase-Windows-Windows_11_24H2-MSVC2022-Windows-Windows_11_24H2-X86_64.7z),
whose SHA-1 matches the published 1fca9483183d426c1a3a984f1382382fa51f48de;
measured SHA-256 is fd984b7264361b4dd3fd2a417702ca1258e4086268f2ee6a69b9a393d9c3f6bb.
Existing portable Clang23.1.3 targets x86_64-pc-windows-msvc and LLD's link flavor
links QtCore/Gui import libraries. [xwin0.10.0](https://github.com/Jake-Shadle/xwin/releases/tag/0.10.0)
downloads/extracts official Microsoft CRT14.44.17.14 and Windows SDK10.0.26100
headers/libs under build/qt-text-sdk/msvc-winsysroot, without installing them.
Its Windows tool archive is 3,074,443 bytes with verified published SHA-256
96e83665ef5c1406aabd0be603a8d08e67e604f36fda630b6807ee948a614e26.
Download cache reached 103,717,181 bytes. The first ordinary xwin splat failed
creating a version symlink despite --disable-symlinks; the retry with
--use-winsysroot-style --preserve-ms-arch-notation --disable-symlinks completed.
No privilege elevation or system setting change was needed.

The Rust GNU executable is unchanged between the two Qt SDKs. Exported C names
are represented by a generated GNU import library; no C++ ABI object crosses
into Rust. The MSVC stage has official QtCore/Gui/qwindows and the bridge DLL,
approximately 20,968,360 bytes of native DLLs, plus the 6,258,688-byte Rust executable.
Qt SPDX/CycloneDX source/binary SBOMs and licenses add roughly 17 MB. It relies on
this host's installed Microsoft VC runtime and Windows ICU/system DLLs; those
requirements remain part of a clean-machine packaging gate. No runtime DLL was
copied from PySide. PE imports and file/archive SHA-256 provenance are recorded in
build/qt-text-stage-msvc/{imports.txt,provenance.json}.

The earlier LLVM/UCRT stage required Core/Gui. That earlier stage includes Qt6Core.dll, Qt6Gui.dll,
platforms/qwindows.dll, libc++.dll, libunwind.dll and libmoxzk_qt_text.dll. Their
PE imports were inspected with llvm-readobj; other dependencies are Windows
system DLLs. Imports contain no Python/PySide. This host check does not replace a
clean-machine installer gate. System-installed fonts remain an explicit input.
That earlier LLVM/UCRT stage totals approximately 25MB before Rust.exe/licenses;
it is distinct from the final MSVC stage described above.

Qt's [licensing options](https://doc.qt.io/qt-6.11/licensing.html) apply separately
from Rust/CXX binding licenses. Staged licenses retain Qt LGPL3/GPL3 texts,
Qtbase SPDX/CycloneDX SBOMs, and LLVM libc++/libunwind license texts. Production
distribution still needs corresponding source/third-party notice and replacement
requirements handled; this experiment is not a licensing approval or package.

## Reproduce after extracting the SDK/compiler

For the final MSVC-compatible route, extract the official MSVC Qt archive into
build/qt-text-sdk/qt-6.11.2-msvc and acquire the portable Microsoft headers/libs:

```powershell
build/qt-text-sdk/xwin/xwin-0.10.0-x86_64-pc-windows-msvc/xwin.exe --accept-license --cache-dir build/qt-text-sdk/xwin-cache splat --output build/qt-text-sdk/msvc-winsysroot --disable-symlinks --use-winsysroot-style --preserve-ms-arch-notation
& rust/spikes/qt-text/build-msvc.ps1
```

The script uses pinned directory versions and compiles native code with
-Wall/-Wextra/-Werror, then produces the bridge and GNU C ABI import library.
Set MOXZK_QT_BRIDGE_DIR to build/qt-text-native-msvc for Rust. Stage the executable,
bridge and official MSVC QtCore/Gui/qwindows DLLs into build/qt-text-stage-msvc,
with the same qt.conf described below. Use that stage in oracle commands.

For reproducing the earlier LLVM/UCRT comparison:

From repository root in PowerShell, with the directories above already acquired:

```powershell
$qtSdkRoot = "$PWD/build/qt-text-sdk/qt-6.11.2-llvm"
$qtCompilerRoot = "$PWD/build/qt-text-sdk/llvm-mingw-20231128-ucrt-x86_64"
$env:PATH = "$qtCompilerRoot/bin;$env:PATH"
build/rust-tools/cmake/cmake-4.4.4-windows-x86_64/bin/cmake.exe -S rust/spikes/qt-text/native -B build/qt-text-native -G Ninja -DCMAKE_MAKE_PROGRAM="$PWD/build/rust-tools/ninja/ninja.exe" -DCMAKE_CXX_COMPILER="$qtCompilerRoot/bin/clang++.exe" -DCMAKE_PREFIX_PATH="$qtSdkRoot" -DCMAKE_BUILD_TYPE=Release
build/rust-tools/cmake/cmake-4.4.4-windows-x86_64/bin/cmake.exe --build build/qt-text-native
```

Set the Rust GNU clang/LLD environment from [the text README](../text/README.md),
then `MOXZK_QT_BRIDGE_DIR` to the absolute build/qt-text-native directory. The
current host shares `CARGO_TARGET_DIR=rust/spikes/text/target` to reuse dependencies.
Build with `cargo build --manifest-path rust/spikes/qt-text/Cargo.toml --release --locked`.
Copy its executable and native DLLs above into build/qt-text-stage. qt.conf has
`[Paths]`, `Prefix=.`, `Plugins=.`. Retain the SDK/runtime notices with that stage.

```powershell
build/qt-text-stage/moxzk-qt-text-spike.exe build/native-qt-new Tahoma
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_text.py --binary build/qt-text-stage/moxzk-qt-text-spike.exe --output build/native-qt-compare-new --family Tahoma
```

The Rust caller validates metadata lengths and owns live nonoverlapping buffers.
The bridge bounds input/outputs, catches C++ exceptions and returns UTF-8 errors.
The exported interface is `moxzk_qt_render(input, input_length, rgba, rgba_length,
metadata, metadata_capacity, metadata_length) -> int` plus
`moxzk_qt_shutdown()`. Input is bounded UTF-8 JSON with case/text/family; current
style/geometry remain the fixed fixture values above. The caller provides exactly
1,280,000 RGBA bytes and a metadata buffer (the Rust caller uses 100,000 bytes).
Neither buffer is retained or freed by C++. Status 0 means image plus JSON metrics;
1 means a caught native error in metadata; 2 means invalid buffer/input limits;
3 means insufficient metadata capacity. The caller checks status before using
pixels and checks returned metadata length. Successful JSON includes UTF-16 line
ranges, metrics, resolved families and vertical geometry. General page composition
would need explicit page dimensions/styles/transform and clipping contracts first.
All Qt initialization/render/shutdown calls must use one thread. NativeSession
destroys QGuiApplication before that thread exits. Initial unit-test bodies passed
but process exit access-violated when a static application survived the worker
thread; explicit same-thread shutdown corrected this actual lifecycle defect.

For tests, expose the stage DLL directory in process PATH and QT_PLUGIN_PATH;
run `cargo test --locked` and `cargo clippy --all-targets --locked -- -D warnings`
with the manifest above. One boundary test rejects a missing requested font and
empty text; the real 12-image oracle is the appearance test. Full project rich
format import, outlines/alignment, native editor/undo/save/reopen, physical IME,
clipboard and canvas selection integration are still outstanding.

Final MSVC-compatible route verification: native build script with warnings as
errors, Rust fmt check, boundary test (1 passed, process exits 0), locked Clippy
all-targets with `-D warnings`, locked release build, and the strict 12-image oracle.
The development oracle's Python tests remain 4 passed.

## Page text compositor follow-up (2026-10-14)

`--page STATE_JSON BACKGROUND_PNG NEW_OUTPUT_DIRECTORY` accepts the retained
`text_items_state` field names and returns page.png plus result.json. The background
is a separate Rust-owned RGBA buffer. Page dimensions are bounded to 16,384 per
axis and 64 megapixels; JSON is capped at 8 MiB, text objects/outlines at 4,096 each,
and each text at one million UTF-16 units. Output directories must be unused.
The new `moxzk_qt_compose` C ABI additionally accepts background bytes/length;
both background and output must contain exactly width*height*4 bytes. Existing
primitive `moxzk_qt_render` and its four fixtures are retained.

The page path uses the actual retained QGraphicsScene/QGraphicsTextItem rendering
contract: HTML imported without flattening, plain-text point-size attributes,
proportional spacing/alignment/direction, default color without overwriting rich
span colors, source-resolution clipping, item rotation/scale/origin/z/insertion
order, and UTF-16 selection outlines drawn from cloned rich documents with a
round pen at twice the stored outward width. Saved height does not clamp the
retained horizontal layout. Object IDs are carried into geometry metadata.

Strict ImageSaveRenderer comparison passes **8/8 pixel exact** in
build/native-page-text-02: plain, mixed rich paragraphs/emoji, partial outline,
rotation/scale/explicit origin, negative/off-page clip, overlapping z/insertion
order, RTL, and tiny bold/italic/underline. The oracle refuses to overwrite its
output and does not relax, align, mask or recolor comparison pixels:

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_page_text.py --binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --output build/native-page-text-new
```

The final MSVC native build now links Core/Gui/**Widgets** and stages official
Qt6Widgets.dll (6,497,080 bytes) from the same SDK archive. QApplication replaces
QGuiApplication on the same calling thread; shutdown remains explicit. No Qt
objects cross the C ABI. This adds one Qt library, without a Rust Qt binding
framework. The earlier LLVM/libc++ stage is historical, not the final package.

`--project-text READ_ONLY_MXPR ZERO_BASED_PAGE NEW_OUTPUT_DIRECTORY` uses the
existing storage crate's read-only Project::open/page/page_image API. It converts
retained qcolor/layoutflag/selection_outline_info tags, decodes the verified WebP
baseline, and emits text-state/background/result artifacts in the new output.
This command never calls save_copy or modifies a project. It renders the text
slice over the stored baseline; inpaint patches, repair strokes and adjacent-page
spanning are not part of this slice. Vertical text is explicitly rejected:
fixture-only primitive parity must not be mistaken for the full custom vertical
rich paragraph model. Native editing, real Windows IME/clipboard, full export,
font import and clean-machine packaging remain G1 integration work.

The complete owner text slice was then checked read-only: **88/88 pages,
757 saved text objects, pixel exact with zero different RGB pixels** in
build/native-owner-page-text-all-01/comparison.json. The same owner project hash
remained unchanged. Native decoded baseline artwork was shared with the oracle;
patches/repair/spanning and independent decode parity remain outside that result.
The final metadata includes requested-family availability and actual resolved
glyph-run families so host fallback is visible. Updated bridge/executable hashes
are in build/qt-text-stage-msvc/provenance.json; additional Widgets/bridge/exe
PE imports are in imports-page.txt. This does not close G1 editing/IME acceptance.

## Full persisted export raster follow-up (2026-10-14)

`--project-page READ_ONLY_MXPR ZERO_BASED_PAGE NEW_OUTPUT_DIRECTORY` now composes
the actual saved export page through the same native scene. The traced source
flow is ProjectController._build_all_pages_current_state/save_and_make_worker,
ImageController.load_image, v2 project loader and ImageSaveRenderer.apply_patches.
After persisted v2 loading, image_data is lazy None: the exporter chooses
image_history_refs[manifest.current_history_index[page_key]] when valid/readable,
then the original image_file_ref. It does not substitute image_data_ref for the
selected persisted history. Missing, invalid and unreadable history fall back to
the original, with a native diagnostic for unreadable selected assets. The small
policy helper lives in the compositor; storage exposes a read-only manifest view
and its existing verified blob reader, with no storage-format/write changes.

Rust decodes verified baseline and ordered patch assets. The retained export
reads RGB images (asset alpha is discarded, not blended), so native full export
sets alpha to 255. Native scene patch items remain children of the artwork at
z=0.5 in saved order; actual image dimensions are used, and bbox width/height do
not rescale patches. The exporter injects top-level saved repair strokes into
viewer_state; native redraws them in reverse saved order at z=0.7 with round
caps/joins, retaining M/L/C cubic path coordinates and ARGB pen color. Masks are
not drawn. The owner has 26 repair strokes requiring this path; they were not
assumed baked into the baseline. Text remains the same rich-item renderer.

The strict independent Python export oracle now decodes actual selected
baseline and each patch through the application's imkit path, injects repairs,
and calls ImageSaveRenderer.apply_patches/add_state_to_image/render_to_image.
**All 88 owner pages are pixel exact: 757 saved text objects, 724 ordered
patches and 26 repair strokes, zero different RGB pixels.** Independent baseline
decode also differs by zero pixels. Evidence is
build/native-owner-full-page-all-01/comparison.json. Owner source SHA-256 remains
88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5 before/after.
A page with repairs was visually inspected. This replaces the earlier bare-text
slice's decode/patch/repair limitation for this actual owner file.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_page_text.py --binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --output build/native-full-baselines-new --baseline-checks
$ownerPageOrdinals = 0..32
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_page_text.py --binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --output build/native-full-owner-new --project 'image tester/Kiwi bubble tea.mxpr' --full --pages $ownerPageOrdinals
```

Native C ABI input now packs page RGBA followed by bounded decoded patch RGBA
assets; validated patch metadata contains offsets, dimensions and positions.
Total assets are capped at 512 MiB, page output remains exactly width*height*4.
Repair paths reject unknown/truncated commands, non-finite/excessive coordinates
and excessive path tokens. Rust/native boundary tests cover patch clipping,
repair versus mask painting and truncated path rejection. Locked Rust tests,
all-target/all-feature Clippy -D warnings, release build and native warnings-as-
errors compilation pass. The separate selected-history fixture checks exercise
valid selection, negative/out-of-range indices, unreadable history fallback and
ignoring image_data_ref after persisted loading; all fixture sources stay unchanged.

The owner's webtoon_mode is false. Webtoon/spanning runtime is removed by
USAGE_SCOPE; legacy conversion applies only if actual owner data needs it.
Retained custom vertical rich layout now has its independent
[19-case saved-layout/57-case formatting proof](../../../docs/rust-migration/P3_NATIVE_VERTICAL.md).
Direct canvas caret/hit-testing and physical IME,
clipboard, clean-machine packaging and owner interactive acceptance have not
been claimed by this raster proof. Current native asset decoding enables PNG
and WebP, which cover these saved owner assets; the later JPEG import/encoding
checkpoint below expands that boundary.

Final baseline edge-case evidence: build/native-full-baseline-cases-01/comparison.json
(4/4 passed). Final native allocation/boundary guards were checked with repaired
owner pages 9/17/44 in build/native-owner-full-page-final-02 (3/3 pixel exact).
The final Core/Gui/Widgets/qwindows/bridge stage totals 27554016 bytes of DLLs, plus a 9889792-byte Rust executable.
PE imports include no Python/PySide runtime; existing host VC runtime/system ICU
and clean-machine packaging limitations remain.

## Selected edited image and ZIP checkpoint (14 October)

`--export-image PROJECT PAGE_ORDINAL NEW_IMAGE` and
`--export-zip PROJECT COMMA_SEPARATED_PAGE_ORDINALS NEW_ZIP` use the same full
page compositor. They publish a same-directory temporary file only after success,
never replace an existing target, and stream one selected page at a time.
ZIP uses Stored entries, selected order and retained sanitized filenames;
duplicate names receive suffixes rather than dropping a page. Originals are not
included. Unknown retained formats/absent encoder plugins return explicit errors.

Native Qt image writing preserves the actual imkit/Pillow policy: JPEG75/420,
WebP80 lossy, PNG lossless. Matching official Qt6.11.2 qjpeg/qwebp plugins are
staged; this does not silently turn all output into PNG/lossless WebP.

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_export.py --binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --project 'image tester/Kiwi bubble tea.mxpr' --output build/native-export-new
```

Final proof `build/native-export-final-02/comparison.json` passed9/9 decoded output
comparisons for repaired owner pages9/17/44 across PNG/JPEG/WebP. JPEG quantization
tables and420 sampling match; JPEG/PNG bytes need not match. WebP bytes matched
on all three tested pages. ZIP names/order/Stored compression and edited-images-
only content pass. Four independent JPEG import fixtures (RGB420/RGB444/gray/CMYK)
match Pillow pixels. Duplicate names survive, old image/ZIP sentinels remain
unchanged, and a bad second page or missing plugin publishes no destination.
Owner source hash is unchanged.

Native warnings-as-errors, three Rust tests, strict all-target/all-feature Clippy
and locked release pass. The first root cargo test omitted staged runtime DLL
paths and failed STATUS_DLL_NOT_FOUND; adding the stage/native paths and explicit
Qt plugin directories fixed setup. It was not reported as a passing test.
Historical export-checkpoint Rust.exe SHA256:
`93dde01d23a167d6eaae7cba4434e89e6e1dc363b27fa1990aea16b65994db54`;
bridge DLL SHA256:
`cc57760c948a4918d44f29dea62b047ceb1a2cd47ca85e8f1021028d13ed5a01`.
The current editor/import/format stage is documented in
[native editor](../../../docs/rust-migration/P2_NATIVE_EDITOR.md),
[native import](../../../docs/rust-migration/P2_NATIVE_IMPORT.md) and
[vertical formatting](../../../docs/rust-migration/P3_NATIVE_VERTICAL.md).
Wider encoding corpus, complete processing/job lifecycle and clean-machine
distribution remain separate requirements. Current staged hashes are recorded
in build/qt-text-stage-msvc/provenance.json; historical hashes above remain tied
to their original checkpoint.

## Fixed-size translation lettering

`translation::prepare` runs on the Qt application thread and returns literal
replacement HTML, preserved valid selection outlines, `layout_overflow`, wrapped
plain text and measured dimensions. It preserves saved style/geometry metadata;
the App supplies actual current bounds and commits only prepared lettering fields.
It follows the original manual flow's fixed font size. Invalid/stale outlines fail
the complete preparation instead of discarding formatting.

`thai::paragraphs` uses vendored native nlpo3/NewMM and the embedded original CC0
dictionary. It preserves typed spaces and blank paragraphs after normalizing line
endings, with16 KiB/4096-token admission limits. No Python binding, neural model
or runtime dictionary download is used. [Upstream provenance](../../vendor/nlpo3/UPSTREAM.md)
records the pinned source and compatibility changes. The library fixture compares
319 exact token/cluster cases; the independent25-case source layout oracle also
checks metrics, HTML, outlines, overflow and pixels.

The development CLI `--prepare-translation REQUEST_JSON NEW_RESULT_JSON` accepts
`item`, `translation` and `language`; it computes Thai tokens natively and refuses
an existing output. See `docs/rust-migration/tools/verify_native_translation_layout.py`
and the current App checkpoint in PROGRESS for actual workflow evidence and gaps.
