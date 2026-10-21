# Further reusable ports: bounded source search, 15 October 2026

สรุป: **มี Rust implementation ใหม่ที่ใช้เป็นชิ้นส่วนได้ แต่รอบนี้ยังไม่พบ
port ที่แทน heuristic lines, anchored bubble masks หรือ fast bubble clean ของ
Moxzk ได้ตรง ๆ**. ตัวที่ใกล้ที่สุดคือ `visioncortex` สำหรับ connected components
และ `inpaint` สำหรับ Telea; ทั้งสองยังต้องมี adapter/fixture และไม่ลดงาน policy
ของ Moxzk. อย่าเปลี่ยน detector/OCR/Qt compositor ที่พิสูจน์แล้วเพียงเพราะ repo
ใหม่มีชื่อโมเดลหรือ feature คล้ายกัน. งาน custom ที่เหลือควรเป็น policy เล็ก ๆ
บน imageproc/Qt/ORT ที่มีอยู่ มากกว่ายก editor/pipeline อื่นเข้ามาทั้งชุด.

This is a research-only follow-up to [PLAN](PLAN.md), [USAGE_SCOPE](USAGE_SCOPE.md),
[PROGRESS](PROGRESS.md), [earlier search](RUST_REUSE_RESEARCH.md) and
[14 October follow-up](RUST_REUSE_FOLLOWUP.md). Scope remains Rust on Windows,
editable `.mxpr`, retained models, no shipped Python worker/runtime; native
Qt/C++/ORT libraries are allowed. No Webtoon/PDF/PSD first-release runtime.
Only this note was created: no source changes, installs, builds, downloads of
models, inference, live translation calls or writes to owner data.

## Practical decisions

“Potential saving” below is an architectural estimate, **not measured adoption**.
No candidate was compiled or run in this round. All new candidates remain outside
the proven reuse recorded in PROGRESS.

| Component | New candidate | Inspected license | Actual fit / Windows evidence | Potential work saved | Decision |
|---|---|---|---|---|---|
| Binary connected components used by masks/line grouping | visioncortex 0.9.3 | MIT OR Apache-2.0 manifest; license files | Real pure Rust `BinaryImage::to_clusters(diagonal)` with pixels/bounds/area. CI inspected is Ubuntu only; no Windows run here | Generic component enumeration, if existing imageproc primitive is insufficient | **Conditional probe only**; existing imageproc/local policy wins unless a failing primitive justifies this |
| Small classical image repair | inpaint 0.1.7 | EUPL-1.2 manifest and LICENSE | Actual Rust Telea port from Pyheal; ndarray API, optional image/Python bindings. Default Rust path does not enable Python. No Windows CI/build established | A Telea implementation if the owner actually chooses that operation | **Reference / conditional candidate**, not retained LaMa/AOT/MI-GAN or fast-fill replacement; license differs from permissive candidates |
| Fast bubble cleanup / classical repair | OxiMedia image 0.2.1 | Apache-2.0 workspace manifest | Actual Rust grayscale Telea, diffusion, sampled-patch filling; extra image-sequence/core/compression/FFT dependencies; relevant native Rust CI is in `workflows.disabled` | Limited grayscale repair kernel, after separate quality decision | **Skip current integration**; different algorithm and larger dependency boundary |
| Magic wand, healing, smudge and pixel kernels | Scumble `crates/px` | GPL-3.0-only crate manifest | Real Rust kernels with Windows-hosted WASM checks and Electron packaging. Public ABI includes WASM 32-bit pointer arrays; not a ready native Windows Rust library | Kernel reference for a future specific failing manual-repair operation | **Reference only**; reuse would require license/ABI/pixel-policy work, not an editor transplant |
| Adaptive comic cleaning orchestration | Libre Manga Translator 1.0.1 | AGPL-3.0-or-later manifest and LICENSE | Real adaptive fill/denoise/Telea/LaMa source, but TypeScript/browser/ORT Web rather than Rust native | Algorithm structure only; translating it introduces more policy than it removes | **Skip** as native dependency; no copy/import in this task |
| Whole comic pipeline/editor | retcom; igun997 manga-translator; hackermen0 Manga-Translation-Tool | MIT; MIT; GPL-3.0 respectively | First two Python; third Python backend + Svelte/Electron frontend. No new Rust pipeline in these results | None toward the no-Python final runtime | **Incompatible as replacements** |
| Search/settings/jobs/brush UI | Existing Qt bridge and native ORT facilities | Existing project's Qt/ORT license handling | Current Moxzk already uses Qt paths/documents/widgets; earlier notes establish native reuse only at measured boundaries | Avoid a second UI/job framework | **Keep existing direction**; Moxzk document/undo/search/cancel policy still needs porting |

## Source pins and API boundaries

### visioncortex: a genuine, small Rust primitive

Pin **`0062088c89645aac76c00e066deb7e8f53980dd7`**, GitHub commit timestamp
2026-08-14. Its [manifest](https://github.com/visioncortex/visioncortex/blob/0062088c89645aac76c00e066deb7e8f53980dd7/Cargo.toml)
declares 0.9.3, edition2021 and only bit-vec0.6, num-traits0.2 and flo_curves0.3
as direct dependencies. [License files](https://github.com/visioncortex/visioncortex/tree/0062088c89645aac76c00e066deb7e8f53980dd7)
and the manifest provide the MIT/Apache choice; the GitHub badge alone shows only
Apache and is less precise than the manifest.

[`to_clusters`](https://github.com/visioncortex/visioncortex/blob/0062088c89645aac76c00e066deb7e8f53980dd7/src/clusters.rs)
performs a scanline labeling/merge pass and returns `Cluster { points, rect }`.
`size()` is the point count; `diagonal` selects connectivity behavior. It keeps
every foreground coordinate and an internal label map, rather than returning
imkit's label/stat/centroid arrays directly. This matters for page-sized masks
and owner batch memory budgets. Source contains a 512×512 checkerboard test for
more than 16-bit label counts; this is upstream source evidence, not a local
test result. [CI](https://github.com/visioncortex/visioncortex/blob/0062088c89645aac76c00e066deb7e8f53980dd7/.github/workflows/rust.yml)
runs build/test on Ubuntu only. Pure Rust dependencies make a Windows probe
plausible, but do not establish one has passed.

Moxzk `modules/detection/heuristic_lines/mask.py` needs 8-connected stats,
centroids, component medians and ordering; `modules/utils/image_utils.py` uses
4-connected background regions selected from a **seed rectangle**, then rejects
leaks, clips and insets. A component library does not implement either policy.
Compare connectivity, touching diagonals, holes, label/order, empty masks and
memory before replacing any existing primitive. Concrete findings were sent to
the active mask agent during this search.

### inpaint: real Telea, optional Python rather than required Python

Codeberg redirected the historical `gillesvink/inpaint` repository to
`olivebowl/inpaint`; `git ls-remote ... HEAD` resolved
**`b770d5d9a5d582db36939f34ee480e3cab24c2a5`**. The pinned
[manifest](https://codeberg.org/olivebowl/inpaint/src/commit/b770d5d9a5d582db36939f34ee480e3cab24c2a5/Cargo.toml)
and [LICENSE](https://codeberg.org/olivebowl/inpaint/src/commit/b770d5d9a5d582db36939f34ee480e3cab24c2a5/LICENSE)
declare EUPL-1.2. Edition2024; ndarray0.16, glam0.30, image0.25 optional,
image-ndarray0.1, thiserror2, num-traits0.2. `python-bindings` alone enables
PyO3/numpy; default feature is `std`. The actual
[Telea source](https://codeberg.org/olivebowl/inpaint/src/commit/b770d5d9a5d582db36939f34ee480e3cab24c2a5/src/telea.rs)
cites Pyheal and uses a priority queue, distance propagation and local weighted
pixel reconstruction. `telea_inpaint` accepts mutable 3D image array plus 2D
mask and radius, and checks image/mask dimensions. This is a genuine Rust port,
not merely a Python wrapper. [Published API](https://docs.rs/inpaint/0.1.7/inpaint/)
confirms image helpers are optional.

That saves writing Telea only if Telea is actually needed. Current
`pipeline/inpainting.py::_fast_fill_block` estimates a guarded background color,
selects anchored components, blurs the allowed region, blends rounded RGB and
clears only successfully applied residual pixels; upstream Telea does none of
that routing. Replacing retained neural models or fast cleanup would change
behavior and requires a separate quality/owner decision, not automatic adoption.
No published performance ratio is claimed for Moxzk. EUPL is not silently
treated as MIT/Apache; distribution terms need to fit the intended artifact
before importing code. No Windows source CI was verified in this bounded check.

### OxiMedia: inspect the algorithm behind the label

Pin **`5263510374761ec8ef02dace5d26d62fb20e405b`**, timestamp 2026-08-12.
[Workspace manifest](https://github.com/cool-japan/oximedia/blob/5263510374761ec8ef02dace5d26d62fb20e405b/Cargo.toml)
declares Apache-2.0, Rust1.87 and edition2021. The
[image manifest](https://github.com/cool-japan/oximedia/blob/5263510374761ec8ef02dace5d26d62fb20e405b/crates/oximedia-image/Cargo.toml)
also brings core/bytes/serde/half, sequence codecs, oxiarc compression, memmap2,
FFT and native Rayon threading. Do not confuse the entire workspace dependency
list with the image crate's reachable dependency tree; no Cargo resolution was
performed here.

[`inpaint_patchmatch`](https://github.com/cool-japan/oximedia/blob/5263510374761ec8ef02dace5d26d62fb20e405b/crates/oximedia-image/src/inpainting.rs)
takes **single-channel grayscale u8**, sorts masked pixels by boundary distance,
samples known coordinates at `max(known_count/64, 1)`, compares patch SSD and
copies the selected center value. Despite a preceding randomized-search
description, inspected implementation is deterministic sampled search; it does
not implement a propagated nearest-neighbor field with shrinking randomized
search. The Telea path is also a grayscale weighted-neighbor fill. These can be
useful algorithms, but neither is proved equivalent to OpenCV Telea or Moxzk
neural/flat-fill outputs. Relevant Rust build/test workflows are under
[`workflows.disabled`](https://github.com/cool-japan/oximedia/tree/5263510374761ec8ef02dace5d26d62fb20e405b/.github/workflows.disabled);
active publishing jobs do not establish Windows image-kernel parity.

### Scumble: useful source, different kernel and editor contracts

Pin **`5c98cec1781ab0ad364c4634f1f45ac2a4e8a3d3`**, timestamp 2026-10-14.
[`px/Cargo.toml`](https://github.com/DenRakEiw/scumble/blob/5c98cec1781ab0ad364c4634f1f45ac2a4e8a3d3/crates/px/Cargo.toml)
declares GPL-3.0-only, unpublished `cdylib`, miniz_oxide/adler2. The
[ABI](https://github.com/DenRakEiw/scumble/blob/5c98cec1781ab0ad364c4634f1f45ac2a4e8a3d3/crates/px/src/lib.rs)
explicitly targets WASM linear memory, including arrays of u32 pointers for
composition. A native 64-bit consumer cannot copy that ABI unchanged. The
[Windows workflow](https://github.com/DenRakEiw/scumble/blob/5c98cec1781ab0ad364c4634f1f45ac2a4e8a3d3/.github/workflows/build.yml)
checks Rust WASM kernels and packages Electron; it does not test a native Rust
Qt library.

[`flood.rs`](https://github.com/DenRakEiw/scumble/blob/5c98cec1781ab0ad364c4634f1f45ac2a4e8a3d3/crates/px/src/flood.rs)
uses one RGBA seed, per-channel tolerance including alpha, and 4-connected
scanline fill with caller-owned stack/retry. Moxzk uses a grayscale histogram
mode within a seed rectangle and unions its selected labels; these are different
pixel-selection contracts. Healing/smudge kernels are actual source, but Moxzk
already paints saved strokes with Qt `QPainterPath` in
`app/ui/canvas/drawing_manager.py`. Retaining that engine avoids introducing a
second brush rasterizer. No Scumble source was copied.

## Orchestration and search: two concrete traps

[Libre manifest](https://github.com/mrdhnto/libre-manga-translator/blob/62b3c0b520c4d74a8b37247be39acced61b63f48/package.json)
and [license](https://github.com/mrdhnto/libre-manga-translator/blob/62b3c0b520c4d74a8b37247be39acced61b63f48/LICENSE)
show AGPL-3.0-or-later since stable1.0.0, despite historical MIT beta tags. Its
[actual ladder](https://github.com/mrdhnto/libre-manga-translator/blob/62b3c0b520c4d74a8b37247be39acced61b63f48/src/lib/inpaint/ladder.ts)
uses fill→denoise→Telea for Fast and a separate LaMa-first Quality path. This is
substantial comic-cleaning code, but browser TypeScript with different policy,
not a newly found native Rust port. Searches also surfaced
[retcom](https://github.com/imifume/retcom/tree/c161b9041991c5c5a3106baed3111be333ec1358),
[igun997's Python package](https://github.com/igun997/manga-translator/blob/1397af38e3464cdf4931c705857b8bef015030dc/pyproject.toml)
and [Manga-Translation-Tool](https://github.com/hackermen0/Manga-Translation-Tool/tree/908326c9cf32b7191160b760b4ff9aeebd2aa199).
Their source/package trees require Python; matching feature descriptions do not
make them substitutes for the final runtime. Koharu/XianScan and the earlier
Rust manga-image-translator port are already covered by the previous notes;
this round supplies no measured reason to replace proven Moxzk components.

For editor search, current `app/controllers/search_replace.py` wraps even
literal **whole-word** queries in `(?<!\w)(?:query)(?!\w)` and supports Python
regex replacement conversion/expansion. The standard Rust
[regex API](https://docs.rs/regex/1.13.1/regex/) explicitly excludes look-around
and backreferences, so a direct `regex` swap would break that built-in pattern.
Qt [QRegularExpression](https://doc.qt.io/qt-6/qregularexpression.html) is an
existing native PCRE2 candidate, not a proved Python-regex replacement. Preserve
fixtures for Thai/Unicode word boundaries, case folding, capture replacement,
empty matches and UTF-16 highlight offsets before selecting an engine. Settings,
undo and job primitives remain the earlier Qt/ORT recommendations; no new
framework was justified by this search.

## Limits and next action

Search covered Rust comic/manga translation, bubble/line grouping, flood-fill,
classical inpainting and manual-repair kernels, then inspected relevant source,
manifests/licenses and visible CI. GitHub metadata and source were read remotely;
the Codeberg HEAD was pinned without cloning. This is a bounded discovery pass,
not proof that no suitable private/unindexed/new implementation exists. Some
web fetches failed; direct primary source reads supplied the cited inspections.
No transitive license audit, native Windows build, pixel comparison, quality
benchmark, installer or physical editor/IME check was performed.

Continue the active Moxzk policy port using existing imageproc/Qt/ORT. Probe a
new primitive only when a concrete missing/failing operation makes its savings
larger than adapter, license and parity costs. Existing measured results remain
valid only within their documented boundaries; this search closes no gate.
