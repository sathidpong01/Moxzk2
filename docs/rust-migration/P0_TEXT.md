# P0 native text / G1 evidence

Date: 2026-10-13. G1 remains open. This is an isolated no-Python Rust experiment,
not a production editor integration or owner acceptance result.

Verified on this host: `cargo fmt -- --check`, all-feature Rust tests (12 passed,
0 ignored), all-target/all-feature locked Clippy with `-D warnings`, and the
development oracle's Python tests (4 passed), and the locked all-feature release
build. Build/run commands and the portable
GNU clang/LLD environment are in the prototype README. This host uses Rust 1.99;
the installed eframe 0.36.2 manifest requires at least Rust 1.95.

The synthetic CLI and optional eframe shell share Parley 0.11.1 layout and Swash
0.2.6 raster code. Native test coverage exercises legacy UTF-16 to byte offset
validation, surrogate/Thai mark/emoji ZWJ boundaries, Parley selection geometry
and deletion, transient compose/commit/cancel semantics, inverse rotation, and
synthetic document undo/redo/save-new/reopen. Composition tests directly call
Parley APIs; they do not exercise Windows input events.

## Actual Qt reference comparison

The development-only oracle uses the current application's TextBlockItem and
VerticalTextDocumentLayout, 800×400 QImage, 32-pixel text (24 pt at this host's
96 DPI), width 540, line spacing 1.2, and matching English bold/red/underline
spans. Requested fonts are checked in both engines rather than silently treating
a missing requested font as successful fallback.

All 12 native cases across Tahoma, MN Kha Ki, and Layiji TaMaiTine1 produced
nonempty rasters with zero missing glyphs and zero clipped pixels. All 12 Qt
comparisons report pixel_exact=false. These checks establish runnable shaping
and raster paths, not appearance parity.

| Family | Thai native/Qt lines | Thai native/Qt bounds | Different Thai RGB pixels |
|---|---|---|---|
| Tahoma | 3 / 3 | [70,35,584,160] / [70,35,589,161] | 9,533 |
| MN Kha Ki | 2 / 2 | [70,35,445,112] / [70,35,444,113] | 5,553 |
| Layiji TaMaiTine1 | 2 / 2 | [70,36,550,109] / [70,36,550,110] | 7,434 |

Latest release evidence is under ignored build/native-text-g1-tahoma-01,
build/native-text-g1-mnkha-01, and build/native-text-g1-layiji-01. Each contains native,
Qt and side-by-side PNGs plus result.json and comparison.json. Side-by-side images
were inspected. Thai line UTF-16 ranges now match Qt exactly: Tahoma lengths
[30,37,2], MN Kha Ki and Layiji [30,39]. Earlier Tahoma used two lines; earlier
MN/Layiji used different ranges. The correction retains Qt's observed
WrapAtWordBoundaryOrAnywhere policy instead of Parley's dictionary breaks inside
continuous Thai. Windows ascent/descent selection and proportional spacing now
match these single-family fixtures. Mixed fallback baseline/line spacing still
differs. Zero missing glyphs alone does not establish
correct emoji ligation or fallback consistency. Actual fallback family choices
are recorded and can vary with host fonts.
The previous forward rotation produced holes. It now samples an inverse transform
with premultiplied-alpha bilinear interpolation; the inspected rotated images no
longer have those holes. Advance widths and raster coverage still differ from Qt.
For example, Tahoma's rotated source line width is 400.406 versus Qt 406 pixels.

The vertical prototype now uses the retained application's CJK reference box,
1.15 letter spacing, variable column wrapping, rotated brackets and selected
centered punctuation. The original fixed eight-grapheme columns were incorrect.
Latest native/Qt vertical bounds are Tahoma [621,29,653,369]/[620,30,651,373],
MN [621,29,653,368]/[620,30,651,374], and Layiji
[621,29,653,371]/[594,30,651,354]. Layiji's final circle still remains in the
first native column while Qt wraps it. Diagnostic geometry identifies a reference
cell height of 27.875 native versus 28.25 Qt, accumulating across the column.
Skrifa's declared glyph bounds and Swash outline bounds give the same height here;
using declared bounds alone did not fix the mismatch. Do not infer a successful
vertical port from the improved appearance. This adapter covers one synthetic
paragraph and a limited punctuation set. The current app's vertical painting also
produces black glyphs in this fixture despite the requested blue render color;
the native candidate remains blue. The oracle deliberately records the actual
retained paint path rather than recoloring either image to improve its score.

The first oracle run failed because Qt's offscreen Windows plugin returned no
system font families. The oracle now defaults to the Windows platform plugin on
Windows and still paints to QImage without opening a window. Explicit environment
overrides remain honored. Font and wrapping discrepancies have not been hidden
with relaxed comparisons or image alignment. The installed reference is Qt 6.11.2.
Its documented [Windows versus typographic metrics policy](https://doc.qt.io/qt-6.11/qfont.html)
helps explain the original Layiji ascent mismatch (18.17 native versus 27 Qt).

## Actual native DirectWrite probe

The optional `directwrite` feature calls Windows COM directly through windows
0.62.2, with a small checked unsafe boundary in directwrite.rs. It measures the
three horizontal fixture strings with GDI classic and GDI natural modes. All 18
measurements executed successfully in build/native-text-dwrite-tahoma-01,
build/native-text-dwrite-mnkha-01 and build/native-text-dwrite-layiji-01.
[CreateGdiCompatibleTextLayout](https://learn.microsoft.com/en-us/windows/win32/api/dwrite/nf-dwrite-idwritefactory-creategdicompatibletextlayout)
provides these measuring modes. Tahoma GDI natural gives the same 406-pixel
rotation-source advance as Qt, establishing a concrete metrics path worth testing.
However, both DirectWrite modes wrap Thai to lengths [41,28] for Tahoma; MN gives
[60,9], and Layiji [50,19]. Those differ from the Qt ranges above. Default
DirectWrite text layout is therefore not a drop-in replacement for the app's
paragraph policy. This probe measures layout only; it does not render or integrate
Windows text input. A native QtGui bridge is being researched separately before
expanding a custom replacement renderer.

## Native Qt bridge follow-up

The isolated [native Qt experiment](../../rust/spikes/qt-text/README.md) now builds
and runs a Rust-owned UTF-8/RGBA interface to Qt6.11.2 QTextDocument/QTextLayout/
QPainter through a checked C ABI. The final route uses the official Qt MSVC SDK with portable Clang targeting its
ABI; no PySide runtime DLLs or Python process are used by the native renderer.
The earlier LLVM/UCRT route is recorded separately as historical evidence. SDK
archives, hashes, compiler versions, PE imports and license/SBOM retention are
documented in its README. This does not select Qt as the replacement toolkit.

Strict comparisons against the existing Qt6.11.2 MSVC application are pixel exact
for Thai, rotation and vertical across all three fonts: **9/12 cases**. The Layiji
circle now wraps to the exact reference column. Mixed rich line ranges and every
reported line metric also match; only emoji painting differs (1,814 RGB pixels
per font, MAE0.148885). Images were inspected. The official LLVM SDK disables
DirectWrite COLRv1 while the checksum-verified official MSVC SDK enables it.
That feature gap matches the observed flat-versus-gradient emoji difference;
the fixture was not recolored, aligned, masked or relaxed. Qt's
[actual configure test](https://raw.githubusercontent.com/qt/qtbase/v6.11.2/src/gui/configure.cmake)
checks paint APIs and defective MinGW headers. The successful follow-up uses the
official MSVC6.11.2 SDK with portable Clang23.1.3 targeting its ABI and Microsoft
CRT 14.44/SDK 10.0.26100 headers/libs extracted by xwin. **All 12/12 strict fixture
images are now pixel exact**, including mixed rich emoji. The Rust GNU executable
is unchanged and talks only through the C ABI. Latest evidence is
build/native-qt-msvc-compare-{tahoma,mnkha,layiji}-03; images were inspected.
Same-thread Qt initialization/destruction is verified by the boundary test and
successful process exits. No Python/PySide binaries are used by this native path.
This staged executable still relies on the host's VC redistributable and Windows
system ICU DLLs; a clean-machine packaging test has not run.
Default DirectWrite/Parley custom layout expansion is paused in favor of this
stronger reuse evidence.

## Integration contract and remaining work

Keep one layout/style renderer for interactive preview and raster export, with
explicit font resolution, pixel size, paragraph width/line spacing/alignment,
rich byte spans and local-to-page transforms. Convert persisted Qt UTF-16 spans
at import boundaries; validate ranges against Unicode boundaries before editing.
Project TextBlock/text-object identity and z_value remain the storage model's
responsibility. The synthetic JSON snapshot does not define a new project format.

The shell's editable field uses egui TextEdit; its canvas is a Parley raster.
Selection/caret/IME geometry are not yet connected to that raster. Before G1
acceptance, use one authoritative layout for editing and export, wire Windows
composition events/candidate positioning/focus cancellation, test real IME and
clipboard/selection on the canvas, and resolve the Thai wrap/fallback metrics
against owner fixtures. Persisted rich styles, font import, outlines, alignment,
vertical paragraph layout and old `.mxpr` rendering still require parity work.
Undo groups currently follow GUI frame changes rather than production command
transactions. The fixed 800×400 canvas can clip long text and reports clipping;
it is not a page compositor. No owner files or external APIs were used.

See [prototype usage](../../rust/spikes/text/README.md) for build/run commands.

## Retained page text compositor (2026-10-14)

The follow-up now accepts arbitrary bounded page artwork and the application's
actual `text_items_state` fields through a separate C ABI. A narrow native
QGraphicsTextItem subclass preserves HTML, horizontal plain/rich paragraph
styles, direction/alignment, source-resolution scene clipping, rotation/scale,
transform origin, z/insertion order and cloned-document UTF-16 selection outlines.
QtWidgets (official Qt6.11.2 MSVC SDK, 6,497,080-byte DLL) is added to Core/Gui.
Rust continues to own buffers, storage reads and output artifacts; no Qt objects
or Python/PySide runtime cross the C ABI. This is a text compositor slice, not
full export or toolkit/physical IME acceptance.

Strict independent ImageSaveRenderer comparisons pass **8/8 pixel exact** in
build/native-page-text-02 (plain, rich paragraphs/emoji, partial outline,
rotation/scale/origin, off-page clipping, overlap/z/insertion, RTL, tiny styles).
Outline and rotation side-by-side images were inspected. The original fixed
12 text fixtures were rerun after QtWidgets/QApplication addition and remain
pixel exact across Tahoma, MN Kha Ki and Layiji TaMaiTine1, under
build/native-qt-msvc-after-page-{tahoma,mnkha}-01 and
build/native-qt-msvc-after-page-layiji-02.

The native `--project-text` command uses existing storage Project::open/page/
page_image reads only. It converts neutral persisted qcolor/layoutflag/
alignmentflag/tuple/selection_outline_info values without flattening HTML or
introducing a project format. First owner checks cover zero-based pages 0/43/87
with 9/20/2 actual saved text objects: **31/31 text objects, three pixel-exact
pages** in build/native-owner-page-text-compare-02. The owner project's SHA-256
before/after remained 88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5.
These comparisons use the native decoded baseline on both sides, and therefore
prove the saved-text rendering slice rather than independent image decode parity.

Native compilation passes warnings as errors; Rust locked tests pass 2/2,
all-target locked Clippy with -D warnings and locked release build pass. Bounds
cover page pixels, input bytes, item/outline counts, text length, geometry,
RGBA capacities, metadata lengths and UTF-16 outline positions (including
surrogate splitting). Background decoding has dimension/allocation limits.
All Qt initialize/render/shutdown calls remain on one calling thread.

Vertical page text fails explicitly because the retained custom multi-paragraph
rich layout is not yet ported; its existing fixture-only primitive remains
unchanged. Owner patches/repair strokes/adjacent-page spanning, independent
image decoding, native editing/undo/save/reopen, physical Windows IME/clipboard
and clean-machine distribution still require implementation/acceptance.
See [native bridge README](../../rust/spikes/qt-text/README.md) and
[page oracle](tools/verify_native_page_text.py) for reproducible commands.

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
$ownerPageOrdinals = 0..87
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_page_text.py --binary build/qt-text-stage-msvc/moxzk-qt-text-spike.exe --output build/native-full-owner-new --project 'image tester/Passing love.mxpr' --full --pages $ownerPageOrdinals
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

The owner's webtoon_mode is false. Webtoon/spanning runtime is removed by latest
scope; legacy conversion applies only if actual owner data requires it.
Retained custom vertical rich layout still requires its implementation/oracle;
vertical remains an explicit error. The editor, physical IME,
clipboard, clean-machine packaging and owner interactive acceptance have not
been claimed by this raster proof. Current native asset decoding enables PNG
and WebP, which cover these saved owner assets.

Final baseline edge-case evidence: build/native-full-baseline-cases-01/comparison.json
(4/4 passed). Final native allocation/boundary guards were checked with repaired
owner pages 9/17/44 in build/native-owner-full-page-final-02 (3/3 pixel exact).
The final Core/Gui/Widgets/qwindows/bridge stage totals 27554016 bytes of DLLs, plus a 9889792-byte Rust executable.
PE imports include no Python/PySide runtime; existing host VC runtime/system ICU
and clean-machine packaging limitations remain.

## Selected raster/ZIP follow-up

The same full compositor now publishes selected edited images and ZIP from a
same-directory temporary file without replacing an existing destination.
Final `build/native-export-final-02/comparison.json` proves9/9 repaired owner-page
outputs across PNG/JPEG/WebP, exact JPEG75 quantization/420 sampling, WebP80 byte
equality on three pages, and ZIP Stored compression/names/selection order with
edited images only. Duplicate names survive with suffixes; existing sentinels,
bad-page failure and absent encoder-plugin failure publish no replacement.
Four native JPEG import fixtures match Pillow RGB/grayscale/CMYK pixels.
Owner hash remains unchanged. [Commands and final hashes](../../rust/spikes/qt-text/README.md).

The native warnings-as-errors build,3 Rust tests, all-target/all-feature strict
Clippy and locked release passed. A root test initially lacked runtime DLL paths
(STATUS_DLL_NOT_FOUND); stage/native/plugin paths corrected the environment before
rerunning. Neither that setup failure nor the initial LLVM emoji discrepancy was
counted as a pass. JPEG/PNG compressed bytes are not claimed identical.

P6 is still partial: live dirty-document/cancel/checkpoint integration, broader
encoding/import corpus and installer remain. P3 vertical/rich editing and G1
physical IME/editor acceptance remain separate from persisted image/ZIP output.

## Retained rich formatting API (14 October, persisted formatting proof)

The reusable `moxzk_qt_text_spike::format` API accepts the actual neutral stored
text item, ordered typed toolbar setters and an optional end-exclusive UTF-16
selection. `apply_format` returns one complete item with canonical Qt HTML in the
retained `text` field and original unrelated fields preserved. Font, point size,
bold, italic, underline, color, left/center/right alignment, proportional line
spacing and direction use QTextDocument/QTextCursor. Ordered character setters
clear selection exactly as TextBlockItem does; alignment retains it, while line
spacing and direction apply globally. Selected setters preserve whole-item
metadata. Global color preserves existing inline span colors.

`moxzk_qt_format` bounds JSON input at 8 MiB, output at the caller capacity (Rust
uses 16 MiB), text at one million UTF-16 units and changes at 64. All changes are
validated before applying any setter; invalid/surrogate-splitting ranges fail.
No Qt objects cross the ABI, and only a completed result is returned. Existing
Qt applications are reused on their application thread; calls from another thread
return an error. The application owner retains explicit same-thread shutdown.
The later vertical implementation/formatter is documented in
[P3_NATIVE_VERTICAL.md](P3_NATIVE_VERTICAL.md); the old vertical refusal is retired
after its independent saved-page and formatting evidence.

The development-only strict oracle is
`docs/rust-migration/tools/verify_native_format.py`. It covers 38 cases: Thai,
mixed styled paragraphs, emoji, whole/partial/full selection, each retained
setter, ordering/selection clearing, plain text and invalid final changes. It
compares exact canonical HTML and stored metadata, native/PySide RGB pixels and
returned-state reopen rendering. Native warnings-as-errors compilation/linking,
3 Rust tests, strict Clippy and locked offline release passed. Final parent proof
`build/native-format-03/comparison.json` passes38/38 exact HTML/metadata and
zero persisted RGB differences both for the Rust CLI in separate processes and
for the native ABI inside the reference's long-lived Qt application. Invalid
final changes publish no result. The development ctypes path is an oracle only;
the final runtime stays Rust/native Qt.

The first failed report at `build/native-format-01` remains retained. It compared
persisted native images with selected live Python documents, including selection
highlights, and also observed1–16 antialiased pixel differences with unmatched
Qt process/cache history. Focused same-application reproductions were exact;
the final oracle retains separate cold-process/live/reopened measurements and
asserts exact cold-process and same-application persisted output. No tolerance
was introduced. Ten live-versus-persisted cases remain different; direction-only
has1326 differing pixels in the retained source itself (live direction set after
HTML versus direction before HTML on reopen). This is not a claim that live
selection/direction or physical IME behavior is already equivalent.

The first native manual editor slice and its independent saved-data/export
checks are recorded in [P2_NATIVE_EDITOR.md](P2_NATIVE_EDITOR.md). Full vertical,
live cursor/outline and physical IME acceptance remain open.

15 October update: the stronger [vertical/formatting checkpoint](P3_NATIVE_VERTICAL.md)
passes19 saved layouts with exact pixels/bounds/all-text-unit coverage and57
horizontal/vertical setter cases with exact canonical HTML/metadata/persisted
pixels. Both reference Unicode truncation and underline-cache bugs are fixed,
with failed reports/regressions retained. Native font controls use this API;
direct canvas caret/hit-testing and physical IME remain unverified.
