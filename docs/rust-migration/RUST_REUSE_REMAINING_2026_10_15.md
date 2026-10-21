# Remaining Rust reuse: bounded source search, 15 October 2026

สรุป: **ไม่พบ port ใหม่ที่แทนส่วนที่เหลือได้ทั้งก้อนโดยรักษาพฤติกรรมเดิม**.
ตัวใหม่ที่มีประโยชน์จริงคือ native OneOCR binding สำหรับอ้างอิง และ Windows
credential-store สำหรับลดงาน Win32 plumbing แต่ทั้งสองไม่ใช่ drop-in replacement.
งานที่ประหยัดได้ชัดคือใช้ Qt ที่มีอยู่สำหรับ fonts/settings/deployment แล้วเขียน
เฉพาะ policy ของ Moxzk ที่ยังเหลือ ไม่เปลี่ยน engine/renderer ที่พิสูจน์แล้ว.
พบข้อควรระวังที่ลงมือแก้ได้: Rust keyring ค่าเริ่มต้นใช้ชื่อ target ต่างจาก Python
จึงอ่าน Ollama key เดิมไม่เจอหากย้าย API ตรง ๆ.

Research only; only this report was written. No application changes, builds,
installs, model downloads, inference, live API tests, owner project/image access,
or OS credential access. Read the research skill, USAGE_SCOPE, PLAN, current
PROGRESS and all three earlier reuse notes before this bounded follow-up.
No Python shipped; native Qt/C++/ORT allowed; no first-release PDF/PSD/Webtoon.

## Decisions that can save remaining work

| Remaining operation | Existing implementation inspected | License / dependency boundary | Work actually saved; decision |
|---|---|---|---|
| Native OneOCR | `wangfu91/oneocr-rs` 0.3.2, `d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3` | MIT; image0.25.8, windows-link0.2, thiserror2, serde; external OneOCR DLL/model remain separate | Real FFI/options/result reference, **reference only**: current proved helper already performs this work; changing it adds packaging/path/error-lifecycle work |
| Saved Ollama key | `windows-native-keyring-store` 1.1.0, `493ecaa5442c3cbd445253ad78b58f54382a9049` | MIT OR Apache-2.0; keyring-core1, byteorder1, windows-sys0.61.2, zeroize1; optional regex search | Avoid handwritten credential blob/Win32 ownership plumbing; **probe explicit-target compatibility only**, never assume default keyring target matches Python |
| Font list/import and preferences | Existing native Qt6.11.2 `QFontDatabase` / `QSettings` | Existing Qt deployment/license boundary; inspected headers offer commercial/LGPL3/GPL alternatives | **Adopt existing bridge boundary**: font discovery/application registration and settings persistence require no new Rust font database/config framework; retain application key/type/default policy |
| Windows Qt staging | Qt `windeployqt` | Existing Qt tooling; ORT/OpenBLAS/OneOCR and other third-party runtime files remain a separate manifest | **Use existing tool**, then validate full staged artifact; avoids writing a Qt dependency/plugin copier, does not prove complete installer |
| Heuristic lines, reading order, render bounds, image script classification | Existing Moxzk policies + proved imageproc/Pillow/ORT primitives | No new dependency justified | **Keep small local ports**. No new compatible Rust implementation found in this search; Unicode text classification and unrelated panel ordering do not replace the retained operations |

These are source-level recommendations, not adopted dependencies or measured
time savings. No percentage reduction or newly closed migration gate is claimed.

## OneOCR: actual native Rust code, but little incremental saving

The pinned [manifest](https://github.com/wangfu91/oneocr-rs/blob/d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3/Cargo.toml)
and [MIT license](https://github.com/wangfu91/oneocr-rs/blob/d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3/LICENSE)
confirm a native binding rather than a Python worker. Its
[FFI](https://github.com/wangfu91/oneocr-rs/blob/d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3/src/ffi.rs)
links `oneocr.dll` directly and defines packed image/bounding-box structures.
The [engine](https://github.com/wangfu91/oneocr-rs/blob/d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3/src/ocr_engine.rs)
submits RGBA image buffers and exposes maximum line count/resize resolution.
Its Windows workflow declares `windows-latest`, MSVC x64, build and tests;
this is **CI configuration**, not an inspected passing run or local Windows test.
[Workflow](https://github.com/wangfu91/oneocr-rs/blob/d1b3579efbf22f4c2f10f9a94f22487bd9e7d2f3/.github/workflows/rust.yml).

The engine locates `oneocr.onemodel` beside the executable and converts the path
with `to_string_lossy`; it offers no caller-provided model path in that constructor.
Initialization uses raw resources and early `?`/error returns before the completed
`OcrEngine` owns them, so its final `Drop` does not cover every partial-init failure.
These source observations are reasons to retain Moxzk's already proved helper,
not reports of a reproduced leak or failed Unicode path. The Rust MIT license
does not establish redistribution rights for Microsoft's DLL/model. Reuse only
missing FFI/result details if a concrete discrepancy appears; do not redo the
current adapter or substitute `Windows.Media.Ocr`, which is a different API.

## Credentials: useful crate, incompatible default target

Source-only inspection of installed
`.venv/Lib/site-packages/keyring/backends/Windows.py` found Python WinVault behavior:
read service target first, validate username, then try `{username}@{service}`;
decode UTF-16 with UTF-8 fallback; collision writes retain a compound target;
delete checks username on both targets. This inspection did **not** import the
backend or query Credential Manager. Current
[settings source](../../app/ui/settings/settings_page.py) defines service
`Moxzk.Ollama`, username `api_key`, and preserves environment fallback.

The Rust store's [constructor and modifiers](https://github.com/open-source-cooperative/windows-native-keyring-store/blob/493ecaa5442c3cbd445253ad78b58f54382a9049/src/store.rs)
default to `{user}.{service}` and accept an explicit `target` modifier.
Its [credential code](https://github.com/open-source-cooperative/windows-native-keyring-store/blob/493ecaa5442c3cbd445253ad78b58f54382a9049/src/cred.rs)
uses password encoding validation and Win32-backed get/set/delete;
[utilities](https://github.com/open-source-cooperative/windows-native-keyring-store/blob/493ecaa5442c3cbd445253ad78b58f54382a9049/src/utils.rs)
decode password blobs as UTF-16 little endian. Thus default target
`api_key.Moxzk.Ollama` does not find either Python target. Matching encoding for
normal writes is promising; Python's UTF-8 fallback and username/collision policy
still need compatibility code, not a library-name assumption.

The [manifest](https://github.com/open-source-cooperative/windows-native-keyring-store/blob/493ecaa5442c3cbd445253ad78b58f54382a9049/Cargo.toml)
requires Rust1.88 and lets `default-features=false` omit optional regex enumeration.
Both [MIT/Apache files](https://github.com/open-source-cooperative/windows-native-keyring-store/tree/493ecaa5442c3cbd445253ad78b58f54382a9049)
exist. The umbrella keyring4.2.0 has a broader platform surface;
its [manifest](https://github.com/open-source-cooperative/keyring-rs/blob/3f9d9dcb3396b42d0bdda28f9cfd229486cf8d65/Cargo.toml)
and [CI](https://github.com/open-source-cooperative/keyring-rs/blob/3f9d9dcb3396b42d0bdda28f9cfd229486cf8d65/.github/workflows/ci.yaml)
declare native Windows build/test jobs, not compatibility with Python entries.

Next boundary: a narrow adapter using this store's explicit target or existing
Windows bindings, preserving the two-target lookup, username checks, encoding,
not-found/errors, persistence and existing environment fallback. Test against
synthetic records in an isolated test namespace, preserving owner entries.
No new vault, DPAPI format or credential migration is needed merely
to remove Python.

## Fonts, settings and package: existing native facilities win

Pinned Qt6.11.2 [QFontDatabase header](https://github.com/qt/qtbase/blob/v6.11.2/src/gui/text/qfontdatabase.h)
provides family/writing-system enumeration, application fonts from file/data and
application font family resolution. Moxzk already uses those APIs in
`app/ui/main_window/tools.py` and settings. Keep font registration and fallback
inside the same Qt process/bridge as the exact renderer. Another Rust font
database offers no demonstrated saving and could select different families.
Neither the API nor this research proves font licensing or arbitrary Thai/IME parity.

Pinned [QSettings header](https://github.com/qt/qtbase/blob/v6.11.2/src/corelib/io/qsettings.h)
offers `sync`, `status`, atomic sync configuration and the existing storage API.
Preserve `QSettings("Moxzk", "Moxzk")`, group/key names, type conversions and
defaults across callers; credentials stay at their separate boundary.
Qt's header license alternatives apply, not a newly assumed MIT license.

The official [Windows deployment documentation](https://doc.qt.io/qt-6/windows-deployment.html)
describes `windeployqt` scanning an executable, deploying Qt libraries/plugins,
and dry-run/list/JSON options. It expressly excludes some third-party dependencies.
The live docs resolved to Qt6.12 during inspection: check options in the
**installed6.11.2 tool** before scripting them. Inspect the actual bridge DLL too
if the Rust executable loads it dynamically; executable import scanning alone
cannot be assumed to discover it. Keep the explicit non-Qt runtime manifest and
clean-machine smoke test. This search did not stage files or validate an installer.

## Negative findings that prevent unnecessary replacement

Actual [script detection](../../modules/detection/script_detection.py) runs
`osd_lstm.onnx` plus labels on the largest heuristic line, with height48 Pillow
bicubic, weighted grayscale, polarity/statistics normalization and CTC label
collapse. A Unicode script-from-string crate solves a different input problem.
No compatible new native Rust port of this exact pixel classifier surfaced.
Use retained ORT/artifacts/resampler and port the small normalization/selection
policy; native Tesseract OSD is not automatically the same model/output contract.

[get_best_render_area](../../modules/rendering/render.py) shrinks speech-bubble
bounds16% for Thai or30% for vertical source text, then applies the retained
size adjustment except for Korean/Chinese. Reading-order policy in
`modules/utils/textblock.py::sort_blk_list` is likewise application behavior.
A different bubble fitter or panel-order model changes that policy rather than
removing implementation work.

A newly surfaced MangaSensei reading-order implementation was inspected at
`80242f591a59655ab399cdde9486764252815084`: its
[actual source](https://github.com/Gyliardson/mangasensei/blob/80242f591a59655ab399cdde9486764252815084/backend/src/mangasensei/ocr/reading_order.py)
is **Python**, with tier/panel segmentation and precedence policies different
from Moxzk; the [repository license](https://github.com/Gyliardson/mangasensei/blob/80242f591a59655ab399cdde9486764252815084/LICENSE)
is GPL3. Skip as a native dependency. Existing Koharu/XianScan/usls/MangaOCR,
visioncortex/inpaint/OxiMedia/Scumble investigations were not repeated. No new
compatible manual-mask/repair kernel justified replacing the already active
Qt/imageproc/Mahotas/Pillow adaptations.

Searches covered native Rust OneOCR, image script identification, comic line/
panel reading order, native credentials and Qt font/deployment boundaries;
selected actual source/manifests/licenses/CI were inspected. Failed repository
URLs and absent search hits are not proof of ecosystem absence. No transitive
license audit, Windows build, pixel test, live credential read or benchmark was
performed. Continue current integration; probe only the explicit credential
compatibility boundary when that task starts.
