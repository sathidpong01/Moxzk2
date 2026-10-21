# Native manual editor checkpoint —14 October2026

## 18 October reviewed correction

Remember correction connects applied manual wording to text-only proposals and
an editable native Save/Cancel reviewer. Invalid glossary drafts survive; stale
source/Story/selection/project proposals cannot save. Core83/Document42/App38,
strict Clippy/native build, correction proof02 and memory/manual Story/Search/
images/Settings/owner regressions pass on correction-stage-02. Independent data,
provenance, Python reopen, PNG/ZIP and input hashes pass. No real model calls.
See [CORRECTION_GUIDELINES](CORRECTION_GUIDELINES.md). Incremental memory and
retrospective/OCR review remain unfinished.

## 17 October explicit Story rebuild

Rebuild/Clear are connected to the shared worker and one global facts/manifest
undo. Full source evidence, empty pages, `4+4+1` groups, failure/cancel/stale and
data/export oracles pass in Story-memory proof03. Manual Story/Search/images/
Settings/owner88 regressions01 pass on the same story-memory-stage-01. Core77,
Document36/App27 tests and strict Clippy pass, including an idle-service socket
closure/cache regression with red/green evidence. See [STORY_MEMORY](STORY_MEMORY.md).
Automatic incremental memory and retrospective/OCR review remain open.

## 17 October manual Story and Search

Manual Story rules/glossary/notes now reach document undo, transactional save-copy
and unsaved translation context. Story proof03 on frozen story-stage-02 passes
hydration, invalid input, combined drafts, IME preedit/cancel, save/reopen and
stale processing checks, with independent Python data/PNG/ZIP proof. Search,
image-input, Settings and owner88 regressions02 pass on that stage. Storage12,
Document32/App25 and strict Clippy pass;7 Python session tests cover the restored
metadata load bug. See [STORY_CONTEXT](STORY_CONTEXT.md).

Search also has its own stage04/proof04: current/all pages, source/translation,
literal/regex occurrences, result navigation and one cross-page replacement undo.
All23 native cases and independent source-reader/rich HTML/tagged outlines/PNG/ZIP
checks pass. See [SEARCH_REPLACE](SEARCH_REPLACE.md). Automatic memory, correction
suggestions and OCR review remain open; restored widgets alone are not acceptance.

## 17 October translation image input

Current-page image input is connected from LLMs Settings to the native worker,
selected-model capability checks and image-aware providers/cache. Final image
stage04 passes Translation67/App24/Clippy, independent JPEG/crops/layout checks,
Settings and owner88 regressions, and one actual gemma4:31b-cloud two-image flow
with save/reopen/PNG/ZIP. See [TRANSLATION_IMAGES](TRANSLATION_IMAGES.md) and
PROGRESS for the fenced-JSON fix, preserved failures and exact binary hashes.
Other panels' restored widgets still require their own functional acceptance.

## 16 October model catalog, pull and toolbar

The original workspace header AI Model selector is now synchronized with Settings
LLMs; explicit choices persist only its model key. Refresh/show/capabilities,
numeric streaming pull→refresh and cancellation run in an owned Rust worker.
Edits invalidate old IDs and cancellation waits for join; progress uses a small
status ABI and preserves document/pending input. Metadata digests feed cache
revision. Models02 checks actual UI/HTTP/status/persistence/scroll and the full
translation oracle; Settings/language/owner88-page regressions also pass.
Translation57/App19 tests and strict Clippy/native build pass. One real synthetic
gemma4:31b-cloud request in models-live-01 exits normally and passes source
save/reopen/PNG/ZIP checks. No real pull. See [OLLAMA_MODELS](OLLAMA_MODELS.md)
for exact stages/hashes and remaining acceptance gates; full migration is open.

## 16 October persistent translation settings

Settings Tools now includes the translator selector; LLMs holds global rules,
continuity and Ollama preferences; Credentials holds Save Keys and Gemini/Custom.
The explicit Save uses the original QSettings keys and compatible Windows
Credential Manager semantics. Translate consumes the settings and saved page
languages. Every hidden test chooses isolated settings/credential namespaces
before loading, including tests unrelated to translation.

`native-editor-settings-02` passes actual category navigation/Save/reopen, native
synthetic WinCred checks and independent persisted QSettings types/rules sent to
loopback, then the complete translation cache/cancel/stale/undo/source-save/
export oracle. The first fixture incorrectly expected Custom URL/model to persist
with Save Keys false; it remains as failed01. Corrected02 uses Save Keys with
empty keys and retains the config equality check. No real model call. Language
two-page and owner88-page source/export regressions pass with the frozen
settings-stage-02. App15 release tests/strict Clippy and native build pass.
See SETTINGS_CONTRACT and PROGRESS for scope, hashes and remaining settings/
model/image/story/physical interaction gates; full migration remains incomplete.

## 16 October page languages and canvas layout

The Tools Text & Translation card now restores source→target selectors and Set
for all in the original location. They update page defaults, including all pages,
without rewriting blocks, lettering or text history. Pending edits commit first;
target input direction follows Arabic/Hebrew/Persian RTL, otherwise LTR. The
Translate dialog reads the saved page choices. Unknown saved language labels are
shown without normalization until the owner explicitly changes them.

`native-editor-languages-05` verifies actual selection/navigation/all-pages,
source-only pending commit, no language undo command, preserved redo, invalid
input refusal, worker request using saved French/Thai, and stale output after
switching language. Both saved rows differ only in final page defaults; all
canonical/rendered/unknown/assets/manifest data, source PNG/selected ZIP and Python
session/integrity checks pass. No live model request. Physical IME remains open.

Screenshot inspection found a viewport-layout timing issue. The first fit check
ran before rendering and did not expose it; after forcing layout,03 failed at
"page navigation fitted a stale viewport size". Initialize/show the editor before
the first fit; hidden tests use WA_DontShowOnScreen.04/05 pass the same fit check,
and the final screenshot is inspected. Earlier01's verifier wrongly expected a
string system message instead of Custom text-parts; its correction note is kept.

Final language-stage translation/content/manual/owner regressions pass independent
source/style/session/export checks. Owner88-page saved-copy bytes remain the prior
1711dbf5... checkpoint; original hashes are unchanged. Persistent provider settings
are still pending; [SETTINGS_CONTRACT](SETTINGS_CONTRACT.md) records exact source
keys/defaults/credential behavior. Core Ollama bounds/minimum dialogue admission
now support original UI ranges and pass46 offline tests/strict Clippy, while
Gemini/Custom behavior remains unchanged.

## 16 October translation worker and existing lettering

Translate opens request-scoped provider/language controls and uses the shared
owned worker/runtime/cache. Canonical translation/AI provenance and Qt-prepared
existing HTML/outlines/overflow state commit as one bounded undo step. The native
canvas displays saved overflow warnings without adding them to image exports.
Settings/credential persistence and original language header controls remain open.

`build/native-editor-translation-07` passes deterministic actual-dialog/worker,
manual/legacy protection, cache rebind, provider failure, cancel, stale result
during selected-text IME replacement, exact undo/redo, source codec/session,
save/reopen and exact PNG/selected-ZIP checks. Selected preedit may temporarily
remove the selected plain text in QTextEdit; persisted items/regions must remain
unchanged until commit. Earlier failed guards incorrectly assumed no selection.

`build/native-editor-translation-live-01` contains one actual synthetic Ollama
`gemma4:31b-cloud` request, saved drafts, one undo/redo, PNG and ZIP. Independent
source verification of those outputs passes. The outer capture runner was stopped
after the native app exited because Windows auto-start inherited pipe handles;
`execution-note.json` records that caveat and exact executable/DLL hashes.
No second model call was needed to verify the saved outputs. Track launcher
correction separately in PROGRESS; this is not clean-machine/physical-IME acceptance.

The final corrected-launcher stage passes `native-editor-translation-08`, normal
CLI25, format57 and vertical19 comparisons plus `native-editor-translation-` prefixed
content/manual/owner regressions. The owner copy retains the prior1711dbf5... SHA256
and exact original source compositor PNG/ZIP; originals are unchanged. Current
stage hashes/import notices are refreshed. See PROGRESS for complete hashes,
corrected offline launcher evidence and still-open migration gates.

## 16 October paired source and translation

Tools now has actual105px source/translation editors side by side. Rendered
selection resolves its canonical region through the document's existing ID/
legacy matcher; the compositor supplies actual Qt plain text for that read-only
query. Selection alone assigns no IDs or dirty state. Clicking a canonical
region without a rendered item edits its source/translation without creating
lettering. Rich typography/geometry controls are disabled for that selection,
and its plain editor resets inherited rich formatting to the normal UI font.

Source-only apply preserves the entire rendered item, even absent outlines and
even when its old visible translation differs from canonical translation.
Combined source/translation changes share one bounded undo command. Existing
AI/story baselines, OCR lines, manual flags, unknown values, images and patches
remain intact. Actual Qt HTML/plain disagreement is rejected before document
mutation. Source and translation composition both block background refresh;
actual source preedit/cancel is exercised during Detect/OCR/Clean jobs alongside
the existing committed Thai translation/stale-result sequence.

Document18 tests, app9 tests, strict all-target Clippy/release and bridge
warnings-as-errors builds pass. Final evidence under build:

- `native-editor-paired-content-03/independent-data.json`: three effective
  commands with three exact undo/redo pairs, source-only differing-translation
  preservation, combined content, actual orphan-overlay mouse events and source
  preedit, AI baselines, full raw data replay, retained rich prefix formats,
  Python decoder/session reopen, SQLite integrity, full compositor and PNG/ZIP.
  The native scenario also asserts HTML/plain mismatch refusal is atomic.
- `native-editor-paired-{ocr,detect,manual}-02`:10/9/9 independent source/data/
  export checks. Manual creation/deletion and pending-edit behavior still work.
- `native-editor-paired-clean-{lama,aot}-02`: exact source policy/stats/patch
  pixels/bounds and saved hash formulas, cancel/stale/undo/save/export, including
  actual source preedit while the processing result waits.
- `native-editor-paired-owner-02/regression.json`: original owner/sample hashes
  unchanged; owner project saved copy remains exactly the prior checkpoint bytes.

The source was inspected and the final1280×850 screenshot reviewed. The first
content test output name collided with an older proof and was refused without
overwrite. A verifier batch was accidentally started before the final LaMa GUI
handle became terminal; its early missing-output error is retained in
`native-editor-paired-clean-lama-02/independent-clean-before-gui-terminal/`.
After waiting for the same handle's exit0, the verifier was rerun successfully;
the GUI was not restarted and no pixel assertion was relaxed.

This completes the paired content binding, not all original UI: language
controls, Search/OCR review/Story context and manual drawing/settings/processing
integration still remain, as do GPU/installer and physical Windows acceptance.

## 16 October original-layout relocation

The first restoration now passes the source-mapped structural and actual modal
Settings checks described in [NATIVE_LAYOUT_PARITY](NATIVE_LAYOUT_PARITY.md):
title/Undo area, separate rail, workspace processing header, page/canvas/right
Tools+Text layers, fixed Add text, grouped scrollable controls, and existing
OCR/cleaner selectors in Settings Tools. Typography wraps narrow rows after
visual inspection. Full original panel coverage is still incomplete.

Final bridge/9 app tests/strict Clippy pass. Both Clean source comparisons pass
again at `native-editor-clean-layout-lama-02` and `native-editor-clean-layout-aot-01`.
Detect/OCR pass9/10 independent checks at `native-editor-layout-{detect,ocr}-01`;
manual startup/add/IME/edit/delete/undo/save/export passes nine source checks at
`native-editor-layout-manual-01`. Owner edit/save copy remains byte exact at
`native-editor-layout-owner-01`. Original source hashes are unchanged. The stage
provenance files now contain refreshed actual file hashes and these checkpoints;
clean-machine/GPU/full-layout gates stay open. Paired canonical source/translation
controls and the other retained panels remain next integration work.

## 15 October Clean integration

LaMa/AOT now share the Detect/OCR worker, cancellation and stale-result gate.
Eligible regions need nonempty source and a renderable translation, using Qt
letter/number categories including Thai marks correctly. Clean reads the current
history/patch/repair underlay without rendered text. It runs the retained mask,
fast-fill and adaptive model policy; model weights open only for residuals.
The UI validates encoded patch roundtrips before one atomic document edit.

Current bridge warnings-as-errors, nine release app tests, strict release
all-target Clippy and release build pass. Integrated hidden Qt proofs:

- `build/native-editor-clean-lama-02/independent-data.json`.
- `build/native-editor-clean-aot-01/independent-data.json`.

Each fixture has four old regions (two eligible), one styled Thai text item,
an old patch and unknown page/region/table fields. The source independently
confirms one fast-filled block plus residual native model inference on bounds
339,246–429,337. Actual controls test cancel, stale after Add text + Thai IME,
apply, one clean undo/redo, save-copy/reopen and selected image/ZIP export.
Source comparison proves exact eligibility, stats, ordered patch pixels/bounds,
old manual data and unknown metadata, full compositor and ZIP. Saved PNG assets
and cache hashes are checked against their actual bytes and source hash formula.

The first `native-editor-clean-lama-01` byte comparison failed although all
patch pixels matched. Qt/Pillow PNG containers differ, and Qt's0–100 compression
scale made the old setting6 effectively uncompressed. Removing that setting
uses Qt's compressed default: the focused43×42 patch shrank5550→149 bytes with
unchanged pixels. New reports explicitly record nonidentical PNG containers.
Existing blob/cache bytes are never rewritten; identical pixels across encoders
can have distinct cache IDs. PNG compression/pixel regression runs on the
main-thread hidden GUI flow, preserving Qt lifetime/thread rules. The initially
missing exported Unicode-gate declaration and wrong-thread unit-test teardown
failures were fixed before the final complete runs. See PROGRESS.

After this change, `native-editor-ocr-after-clean-01` and
`native-editor-detect-after-clean-01` pass ten/nine independent checks.
`native-editor-owner-after-clean-01` saves exactly the prior88-page owner copy
bytes (SHA2561711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb).
Original owner project and Midnight sample hashes are unchanged. All native
GUI sequences ran with only Windows system directories on PATH and adjacent
native DLLs. No Python worker or new live LLM call was used.

The1280×850 clean screenshot was inspected for the prototype controls. It does
not match final layout acceptance: retain original layout per
[NATIVE_LAYOUT_PARITY](NATIVE_LAYOUT_PARITY.md). Manual cleaning tools, natural
clean-quality corpus, original layout/panels/settings, translation/story,
automatic OCR/OSD/OneOCR/batch, GPU, physical IME and installed-machine gates
remain. Library neural termination proofs are distinct from same-turn GUI cancel.

## 15 October OCR integration

The editor now shares one bounded processing worker between Detect and OCR.
Explicit Manga Japanese and six Paddle routes use cached native model artifacts.
Manual OCR follows `OCRHandler.recognize_missing`: admit only empty-source
regions, read original pixels, preserve existing/manual source and translations,
and apply all supplied source changes in one undo command. Per-job index IDs
plus stored IDs/geometry and project/page/revision checks protect legacy blocks
and reject changed jobs before mutation. It creates no rendered text automatically.

Native bridge warnings-as-errors build, eight release app tests, strict release
all-target Clippy and release build pass. Thirteen document tests/ten independent
source-codec checks and seventeen OCR tests support the shared boundaries.
Actual hidden Qt action sequences pass for:

- `build/native-editor-ocr-02`: synthetic image, five detected regions + manual.
- `build/native-editor-ocr-midnight-02`: authorized Midnight-03,11 + manual.
- `build/native-editor-ocr-paddle-midnight-01`: same image, explicit Paddle English.

Each has ten independent source/data/export checks: actual source OCR engine
text/line metadata, original detector geometry, stable int32 IDs, protected Thai
manual rendered text/translation, unchanged unrelated tables/page data/assets,
Python reopen, exact saved compositor, image/one selected Stored ZIP and source
immutability. GUI checks cover cancellation, stale results during actual Qt Thai
preedit/commit, exact whole-region undo/redo and repeat OCR. Captured admission
indices prove nonempty sources are excluded; repeat/no-op adds no undo history.
The Manga natural fixture retries only its one remaining empty-source region.

The staged executable ran with only Windows system directories on PATH, native
Qt plugin paths and its adjacent native DLLs. This establishes this development
flow without Python on PATH; it does not prove clean-machine installation.
Native dependencies/notices are in [OCR_NATIVE_RUNTIME_NOTICES](OCR_NATIVE_RUNTIME_NOTICES.md).
The1280×850 synthetic screenshot keeps both toolbars and controls visible.

After integration, `native-editor-detect-after-ocr-01` passes the previous Detect
sequence and nine independent checks. `native-editor-owner-after-ocr-01` passes
the88-page owner edit flow; saved `.mxpr` bytes equal the previous verified
checkpoint (SHA2561711dbf523c4386131bfa9810b5f9af8f720b0ffe21c8320d227667214b4c6eb).
Original owner project and Midnight image hashes remain unchanged.

These CPU explicit-route fixtures establish parity, not OCR language/quality
acceptance. Automatic OSD/heuristic lines, OneOCR, long-page/batch admission,
clean/translation integration, editable source UI, manual tools/settings, GPU,
physical pointer/IME and installed-machine behavior remain. GUI same-turn cancel
is separate from OCR library actual ORT interruption/recovery proofs.

[rust/app](../../rust/app/README.md) is a native Rust executable with QtWidgets
behind the existing C ABI. Rust owns editable project snapshots and validated
commands; Qt owns controls and events. The canvas and selected image/ZIP export
reuse the same persisted compositor. No Python process/runtime is launched.

The current slice opens `.mxpr`, navigates pages lazily, selects stable text
objects, edits position/width/rotation and rich text, provides B/I/U, undo/redo,
save-copy and current-image/checked-page ZIP output. Object labels show readable
text snippets while IDs stay internal. Only changed geometry fields are applied;
an untouched coordinate preserves its original binary64 value. Failed commits
retain pending edits and prevent navigation/export/close; Open checks unsaved
changes. These dialog and pointer interactions still need manual acceptance.

Native MSVC warnings-as-errors compilation/linking, Cargo release and strict
Clippy passed. Hidden owner tests use real Qt controls/actions and simulated
Thai input-method commits; they do not prove physical Windows IME behavior.
Final artifacts are under ignored `build/native-editor-02`:

- `result.json`: geometry edit, Apply, undo/redo, Thai rich text edit,
  cross-page navigation, save-copy and selected exports pass. Invalid rotation
  is refused without changing the selected item.
- `independent-data.json`:88 pages retained, one page changes only position,
  rotation, text and width; other fields/pages/tables/blobs remain exact.
  Untouched Y remains exact. ZIP has one edited WebP with valid CRC.
- `editor.png`: hidden-widget layout inspected; no visible window was launched.

The final `.mxpr` and PNG hashes equal the first hidden proof's outputs.
Parent independent checks at `build/native-editor-01/independent-preservation.json`
compare exact addressed-item values and unchanged tables/assets/page rows,
PNG pixels against the full Python renderer and ZIP pixels against its retained
encoder policy. They pass. Its `python-reopen-render/comparison.json` independently
opens the saved copy and renders9 text objects/9 patches with zero RGB differences
and independently decoded baseline equality. Python is development oracle only.
The first independent naming check used the wrong staticmethod signature; source
inspection corrected the harness call, and the error remains recorded alongside
the passing report. No publication/preservation assertion was weakened.

Owner source SHA256 remains
`88d2119a3460c691d57438dcc21cfb873f5956c362eb2c7dfb3609796e95f7d5`.
No inference/translation API requests or model downloads occur in these proofs.

15 October font-control proof at `build/native-editor-format-final-01` passes
actual family/selected-size/spacing/alignment controls, manual font ownership,
undo/redo, save/reopen and exports. Independent data check preserves all unrelated
tables/blobs/page rows/items and untouched Y, verifies tagged alignment and whole
size metadata, and the independent Python full-page render has zero RGB differences.
The first checker assumed a tagged original coordinate; the actual old array
representation is now read correctly with exact comparison, and its error remains
recorded. [Raster creation](P2_NATIVE_IMPORT.md) and [vertical formatting](P3_NATIVE_VERTICAL.md)
have separate executed evidence.

15 October startup/content follow-up: `native-editor-startup-02` passes empty
startup→import→save/reopen→image/ZIP export through actual native callbacks. No
placeholder document/page is persisted; project actions are disabled until open
or import. `native-editor-content-02` checks legacy association before moving/
rotating, then updates the linked TextBlock translation with rich text in the
same undo command. The independent checker uses the actual Python association
helper and verifies88 pages, unrelated data/assets/tables, source text/AI baseline
and the one addressed block. Its Python reopened full raster has zero differing
RGB pixels. The initial checker exposed missing legacy association rather than
being weakened to accept an unlinked edit; that first output remains retained.
Document library add/remove/content has separate eight-check synthetic proof
and a legacy geometry/content/removal exact undo regression.
The final malformed-identity guard is covered by that native regression;
`native-editor-content-03` passes on the final executable and its `.mxpr`/PNG
hashes equal the independently checked `content-02` outputs. Stage provenance
records the final executable/DLL hashes.

Manual text controls now pass at `build/native-editor-manual-04`: Add creates an
empty object plus a complete default TextBlock with a shared UUID, then focuses
the sidebar. Delete removes the selected linked/legacy matched block/object;
undo/redo preserves exact records and stable identity. Hidden tests exercise Thai,
emoji and literal `<tag>&`, duplicate identity/out-of-page refusal, save/reopen,
image/ZIP exports. The independent source decoder/property/session check passes
nine flags, all unrelated tables/assets stay exact, ZIP has one edited PNG, and
the Python reopened raster has zero differing RGB pixels. The final screenshot
was inspected; Add/Delete and font/geometry controls remain visible at1280×850.

`native-editor-owner-delete-03` also deletes/restores the old owner object before
the established content/font workflow. Its final `.mxpr` is byte-identical to
the independently checked content checkpoint; the owner source hash stays exact.
Normal UI actions no longer accumulate an extra unbounded HTML action log;
that evidence trace exists only in self-test mode.

Observed corrections: the first owner test assumed Undo automatically selected
the restored object, while the editor retained the other current selection. The
test now selects the restored identity and still requires exact original state.
The first independent check compared raw MsgPack tuple/enum representations;
the source writer admits bare and tagged forms. Actual source decoder/domain
properties are now compared, with unrelated raw rows still exact. Offscreen and
Windows default-font metrics differ; creation resolves an explicit installed
family with QFontInfo, persists the native origin, checks the retained constructor
sequence in the same native QApplication, and proves source reopening pixels.
Earlier failed01/02/03 outputs remain, without relaxing pixel/data assertions.

P2/P3/P6 and G1 remain partial. Full canvas caret
editing/zoom/mask/repair tools, search, processing/content apply,
settings, physical IME/DPI/dialog/pointer checks and clean-machine installer
remain. Source Python app is still available; this checkpoint does not retire it.

## Background detection integration,15 October

The native editor now owns one std-thread detection job. It reads original RGB
page pixels, reuses the cached detector/VisionSession/pipeline libraries and sends
only owned plain results back. A32-byte Qt UUID supplies each new region identity.
Main-thread apply compares project epoch, stored page key and document revision;
existing manual/OCR/unknown records survive append and exact boxes deduplicate.
One document undo reverses the entire successful append. A30ms Qt timer polls
without redrawing while no result exists or sidebar edits are pending. Cancellation
waits for actual worker completion; native session opening cannot be interrupted.

| Current proof | Observed evidence |
|---|---|
| App/native checks | Five Rust tests, rustfmt, strict release all-target Clippy and release pass; native C++ warnings-as-errors/link/import-library pass |
| Synthetic hidden GUI | `build/native-editor-detect-02/result.json`: five regions; apply→undo/redo→dedup count0→same-turn cancel→manual edit/stale discard; save/reopen/export pass |
| Authorized natural page | `build/native-editor-detect-midnight-02/result.json`:11 regions from Midnight-03.jpg; the same GUI sequence passes |
| Independent source/data | Both directories' `independent-data.json`: nine checks each; exact source-detector geometry/colour, source ProjectDecoder/session, int32 geometry/stable IDs, preserved manual item/unrelated tables/assets, no overlays in export and exact source encoding policy in one Stored ZIP member |
| Manual regression | `native-editor-manual-after-detect-02` passes existing hidden manual controls and nine source checks after sharing canonical TextBlock construction |
| Owner regression | `native-editor-owner-after-detect-02` saved bytes equal `native-editor-owner-delete-03`; original owner SHA256 unchanged |

The first natural-page independent ZIP check at `native-editor-detect-midnight-01` incorrectly expected PNG bytes in
a JPEG-origin ZIP member. Source naming/export policy retains JPEG; the verifier
now reuses the existing source encoder comparison, requiring exact decoded pixels,
JPEG quantization/subsampling, naming and Stored selection. Both PNG/JPEG cases
pass; no application encoder or tolerance was changed. Original failed output
and its corrected verification remain at the same natural-page checkpoint.

The inspected1280×850 hidden screenshot keeps project actions and the separate
Processing toolbar visible, with yellow dashed regions outside the text-object
list. No visible window was launched. This proves detector-region apply only:
heuristic lines/render-area/script routing, OCR/clean/translation integration,
mid-inference UI/late-Ready shutdown stress, GPU profiles, physical pointer/IME
and installed clean-machine behavior remain. Same-turn cancel does not prove
that the UI interrupted a running ORT kernel; existing Vision tests cover that
narrower native CPU termination boundary.

The final02 fixtures also send actual Qt preedit/commit events. Active composition
now counts as pending: polling can collect completion but cannot refresh the
sidebar. Actions request Qt's composition commit and refuse to save transient
preedit if it remains active. Committing `ทดสอบ IME` before stale detection leaves
both the text object and linked manual translation intact. This is a synthetic
event proof, not physical Windows keyboard/IME acceptance.

Adding real Thai text exposed a reference-environment error: Python Qt offscreen
reported zero font families and drew tofu instead of the saved Segoe UI text.
It differed448 pixels while a fresh native CLI exactly matched the editor PNG.
The verifier now uses native Windows Qt without showing windows and requires
available fonts/the saved family before rendering; it records167 font families.
Full Python compositor pixels now match exactly for both final02 fixtures,
including committed Thai. No native layout/font algorithm or tolerance changed.
The failed offscreen `python-first.png` and fresh-native comparison remain in
the synthetic02 output. A diagnostic CLI initially inherited offscreen from the
Python command despite having no offscreen SDK plugin; that owned misconfigured
test child was stopped and rerun with its actual Windows plugin.
