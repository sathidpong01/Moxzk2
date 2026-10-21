# Native editing, detection, OCR and cleaning slice

18 October Remember correction: applied manual wording can produce one text-only
note/glossary proposal. The queued editable reviewer saves only on explicit Save,
keeps conflicting glossary drafts and rejects stale source/Story/selection/project
contexts. Core83/Document42/App38 tests and strict Clippy pass. Correction proof02
and memory/manual Story/Search/images/Settings/owner regressions pass on frozen
correction-stage-02, including independent data/provenance/reopen/PNG/ZIP checks.
No real model calls. See [reviewed correction](../../docs/rust-migration/CORRECTION_GUIDELINES.md).

17 October explicit Story memory: Rebuild/Clear now use the owned native worker,
source-only evidence validation and one global document undo. Memory and all page
facts publish together only after complete success and current project/revision
checks. A retained single-worker runtime fixes idle HTTP cancellation cleanup
without discarding cache. Translation77/Document36/App27 tests and strict Clippy
pass. Story-memory proof03 and manual Story/Search/images/Settings/owner88
regressions01 pass on story-memory-stage-01 with Python record/memory/reopen and
PNG/ZIP comparisons. See [Story memory](../../docs/rust-migration/STORY_MEMORY.md).

17 October manual Story context: rules/glossary/notes now hydrate from the project,
Apply through bounded undo and persist with page changes. Translation reads the
unsaved context and rejects older inflight results. Story proof03 and Search,
images, Settings and owner88 regressions02 pass on story-stage-02. Storage12,
Document32/App25 tests and strict Clippy pass. The independent reader exposed a
Python session metadata restore bug; it is fixed with actual SQLite tests (7
session tests pass). No real model calls. Automatic memory/review remain open.
See [Story contract](../../docs/rust-migration/STORY_CONTEXT.md).

17 October Search: canonical source/translation occurrence search now reaches
unsaved pages, navigates through results and supports literal/regex replacement.
Replace All is one atomic cross-page undo; rich formatting, UTF-16 emoji spans
and partial outline tags/positions survive save/reopen. Document30/App24/Qt5 tests,
strict Clippy (including the final Document check) and23 native probes pass.
Search proof04 independently verifies two-page data/HTML, source reader, PNG and
selected ZIP, current-page/both-field scope and post-emoji navigation; image,
Settings and owner88 regressions02 also pass on search-stage-04. No real model calls in this
checkpoint. See [search contract](../../docs/rust-migration/SEARCH_REPLACE.md).

17 October image input: Settings → LLMs → **Provide Image as Input to AI** now
passes current-page JPEG and Ollama detail crops through the owned Rust worker.
Selected nonvision models use text fallback; source image/patch geometry and
manual ownership remain intact. Translation67/App24 tests and strict Clippy pass.
Final images-stage-04 passes independent image HTTP/pixel, Settings and owner88
regressions plus one real two-image gemma4:31b-cloud request with source reopen/
PNG/ZIP checks. The live response revealed a JSON Markdown fence; the shared
decoder now accepts one complete fence and retains all strict result checks.
Failure history and remaining gates: [image contract](../../docs/rust-migration/TRANSLATION_IMAGES.md)
and [ledger](../../docs/rust-migration/PROGRESS.md). This is a development build.

16 October model controls: the original workspace header AI Model selector now
syncs with LLMs, including metadata and typed names. Explicit toolbar choices save
only the model preference immediately. Settings LLMs adds Refresh Models, Pull
Model and Cancel; refresh preserves typed choices, pull refreshes the catalog,
and cancellation waits for the owned worker before re-enabling requests. Changing
connection/model during a request rejects its old result. Numeric progress and
status use a small UI update, preserving project state and pending text. Catalog
digests invalidate same-tag translation cache entries. See
[model contract/proofs](../../docs/rust-migration/OLLAMA_MODELS.md).

`--self-test-models READ_ONLY.mxpr NEWDIR` uses the isolated loopback fixture in
verify_native_editor_models.py for catalog/show/pull/progress/cancel/toolbar/IME,
then the complete translation source-save-export oracle. Models02, Settings,
language and owner88-page regressions pass. Translation57/App19 tests and strict
Clippy pass. Current frozen models-stage-02 also passes one real synthetic
gemma4:31b-cloud request with normal native/capture exit and independent source
PNG/ZIP checks. No real pull/download or production QSettings/WinCred access;
local Ollama retains its normal sign-in for the permitted cloud model.

16 October persistent translation preferences: Settings Tools selects the
translator; LLMs configures global rules, continuity and Ollama connection/model/
generation; Credentials holds Save Keys and Gemini/Custom values. Use Save to
persist them, then Translate uses the settings and saved page languages. Custom
URL/model persist only with Save Keys, matching the original app. Ollama keys
remain in Windows Credential Manager with the original Python keyring lookup,
Unicode encoding and account-safe deletion; Gemini/Custom retain QSettings.
Project continuity fields override globals, including explicit false/zero.

`--self-test-settings READ_ONLY.mxpr NEWDIR` selects an isolated INI/credential
namespace before any settings load, checks WinCred with unique synthetic records,
and exercises Settings Save/reopen plus the normal translation GUI fixture.
`verify_native_editor_settings.py` independently reads persisted types/values,
checks global rules in loopback request bodies and verifies source codec/PNG/ZIP.
`native-editor-settings-02`, settings-language and owner88-page regressions pass.
That settings checkpoint passed App15 release tests/strict Clippy with no live
LLM call. The model follow-up above supersedes its discovery/pull/toolbar gap.
Connection tests, image/story controls and other settings categories remain open;
these proofs do not establish full settings or migration completion.

Translation wiring uses the retained Ollama/Gemini/Custom adapters, with
input-only credentials kept outside normal state/logs. Page source/target languages
now live in the original Tools card and persist with the project. A shared worker owns a reusable runtime/transport/cache, accepts
cancel immediately and retains existing stale/IME guards. Context reads current
and dirty page snapshots plus saved glossary/rules/story metadata. Validated
canonical drafts and existing rendered HTML/outlines/overflow state enter one document undo
command, protecting manual/legacy translations. NewMM uses pinned native nlpo3
with documented compatibility changes and the original CC0 dictionary;319 exact
source token/cluster cases pass. Current App19/document27 tests and strict Clippy pass.
The deterministic GUI translation proof passes source/save/reopen/PNG/selected-ZIP
checks, cache reuse and failed/cancelled/stale result guards. One real synthetic
Ollama `gemma4:31b-cloud` request also produced source-equivalent saved lettering
and exports; the outer capture runner hung on Windows auto-start handle inheritance.
That launch boundary is corrected and passes an offline fake-daemon regression;
the original run's caveat is retained in PROGRESS. All25 fixed-size layout cases now match wrapped
text, metrics, HTML, outlines, overflow and pixels exactly. The vertical48-pixel
failure was a QString/QChar space-width difference; preserve Qt's QString metrics.
Settings, remaining UI/workflow and release gates remain open.

The next checkpoint restores the Text & Translation language row and Set for all.
Choices update page defaults only, preserving block languages, existing lettering
and text undo/redo. Pending text commits first; changing a language invalidates
captured worker results. Unknown saved language labels remain visible. Target
Arabic/Hebrew/Persian sets the editor's input direction without rewriting saved
lettering. The Translate dialog now uses these saved page choices.
`--self-test-languages TWO_PAGE_FIXTURE.mxpr NEWDIR` verifies these actual controls,
navigation, pending edits, no extra undo command, stale translation, save/reopen
and source-exact image/selected ZIP. `native-editor-languages-05` passes. The native
window now completes initial layout before fitting the canvas; hidden tests use
WA_DontShowOnScreen and the same show/layout path. Source/viewport fit checks and
translation/content/manual/owner regressions pass after the correction.

Ollama's retained timeout/context/output ranges are restored in the core, including
the original small-context minimum dialogue allowance under the absolute body cap.
46 translation tests,27 document tests and12 App tests/strict Clippy pass. Actual
persistent provider settings/global options/credentials are still pending; see
[settings contract](../../docs/rust-migration/SETTINGS_CONTRACT.md).

The final `build/native-editor-translation-stage-01` rebuild passes translation
GUI08,57 formatting and19 vertical source cases, normal CLI25 prepared results,
paired source edits, manual creation and the88-page owner-copy regression.
Owner copy bytes equal the prior checkpoint; original hashes and full source
compositor PNG/selected-ZIP comparisons pass. Updated stage provenance records
actual binary/import/license hashes and leaves clean-machine acceptance open.

`moxzk-native-app` starts with Open and New from images. It creates no placeholder page or project file. `moxzk-native-app READ_ONLY.mxpr` opens a regular-page `.mxpr` directly in the same native Rust executable with Qt Widgets through the existing narrow DLL boundary. Save always writes a new copy and refuses an existing destination. Rust owns the project, lazy page snapshots, validated commands and shared undo history. No Python process or Python runtime is used.

The page canvas uses the exact shared Qt compositor used for image/ZIP export: persisted history baseline, raster patches, repair strokes and saved rich text. Transparent selection proxies retain each text object's `object_id`; dragging moves it, and explicit X/Y/width/rotation controls apply one undo command. Select an object to edit its actual rich document in the sidebar, then Apply; B/I/U operate on the selected UTF-16 range or the whole document. Page changes commit pending text. Undo and redo navigate to the command's page. Checked page entries select ZIP output; image export uses the current page. Both export paths include all current edits via an immutable temporary `.mxpr` snapshot and the shared exporter.

Build the bridge with `rust/spikes/qt-text/build-msvc.ps1`, including `native/editor.cpp`, then build this Cargo manifest using the portable toolchain/environment documented by the Qt spike. Stage the same native Qt DLLs/plugins as that spike. Never replace the owner's original project.

The16 October layout relocation places Undo/Redo above the navigation rail and
workspace, with one processing header and page/canvas/right tabs. Tools opens by
default with fixed Add text and scrolling groups; Text layers contains the real
objects list. Settings → Tools holds the existing OCR/cleaner selectors. Hidden
tests open/close that modal dialog without changing document/engine state and
save its rendered screenshot. Both Clean routes, Detect/OCR, manual text and the
owner project pass again after relocation. Language controls,
OCR review, incremental Story memory/correction/review and remaining tools/settings still require
implementation; see NATIVE_LAYOUT_PARITY for acceptance details.

Source and translation are now paired105px editors in Tools. Selecting rendered
text loads its source through the document's read-only ID/legacy matcher. Apply
groups source and rich translation into one undo command. Source-only apply
leaves the complete old lettering and canonical translation exact, even when
those translations differ. Clicking an OCR region without lettering edits plain
canonical text without creating a rendered item; typography/geometry are
disabled for that selection. AI/story baselines and unknown fields remain.
Source composition joins translation composition in pending-edit protection.

`--self-test-content READ_ONLY.mxpr NEWDIR` runs source-only/paired/orphan/IME/
undo/redo/save/export and atomic HTML/plain mismatch refusal. The independent
helper `verify_native_editor_content.py` prepares an ignored synthetic fixture
and replays all successful edits/undo actions through the Python codec and full
compositor. `native-editor-paired-content-03` passes with retained rich prefix
styles and AI baselines; final Detect/OCR/manual/LaMa/AOT/owner regressions pass
as recorded in P2_NATIVE_EDITOR. Physical Windows IME acceptance is still open.

For a hidden deterministic UI test:

```
moxzk-native-app --self-test READ_ONLY.mxpr NEW_OUTPUT_DIRECTORY
```

The test uses real QListWidget selections, spin controls, Apply/Undo/Redo actions, a simulated `QInputMethodEvent` Thai commit, cross-page navigation, save-copy, selected image and one-page ZIP export. It writes a hidden-widget screenshot and verifies saved/reopened compositor pixels and exported PNG bytes against the live document. This simulated event is not physical Windows Thai IME acceptance.

`--self-test-import INPUT_IMAGE NEW_OUTPUT_DIRECTORY` exercises empty startup, rejects document actions before import, imports one raster, then saves/reopens and exports it using the same callbacks. Content Apply sends canonical HTML and plain text together: the linked TextBlock translation and changed geometry share one undo command, preserving the source text and AI baseline. Unlinked legacy text objects remain editable.

Legacy blocks are associated from the retained geometry/translation policy before a move or rotation. That ID change belongs to the same undo command, so subsequent text edits keep updating the correct block. `build/native-editor-content-02` verifies this against the actual Python matching helper on the owner project, exact unrelated data preservation and zero differing RGB pixels after Python reopening. Empty startup/import/save/export passed at `build/native-editor-startup-02`; these were hidden tests, with no visible window or physical IME check.

New from images creates a new editable PNG/JPEG/WebP project with retained original bytes and no-overwrite publication. The sidebar now uses the proven formatter for font family, selected/whole point size, B/I/U, colour, alignment, spacing and direction; choosing a family marks the font manual. Saved vertical layout and its formatting are supported by the same compositor. Full canvas caret editing, repair/mask/rectangle tools, processing, settings, installer and physical Windows IME/DPI interaction remain future work. The source Python application remains available.

Add text (`Ctrl+Shift+T`) creates an empty text object at the viewport centre,
clamped to the page, and focuses its sidebar editor. It uses the current font,
size, spacing, alignment and direction controls. The same command inserts its
manual TextBlock with a shared UUID and nil AI baseline. Delete text
(`Ctrl+Shift+Delete`) removes the selected object and its linked/legacy matched
block; unrelated OCR blocks remain. Add/delete/content edits all use shared undo.
Action traces are retained only in self-test mode; normal editing does not keep
additional HTML copies outside its bounded undo history.

`build/native-editor-manual-04` passes actual Add/Delete controls, Thai/emoji/
literal-HTML text, stable IDs across undo/redo, duplicate/bounds rejection and
save/reopen/image/ZIP export. Its independent source decoder/property check passes
all nine checks; Python reopening produces zero differing RGB pixels.
`native-editor-owner-delete-03` deletes/restores an old owner object before the
existing edit flow; its saved project is byte-identical to the independently
checked content checkpoint. These hidden tests do not establish physical IME or
pointer interaction acceptance.

Observed verification (14 October 2026): native MSVC bridge/editor compilation and linking, Cargo release build and strict Clippy passed. Hidden owner tests passed against `image tester/Passing love.mxpr` (88 pages), with final output in `build/native-editor-02/result.json`. Invalid rotation is rejected without changing document state; unedited Y keeps the exact saved float, and text-only edits send no geometry fields. The final friendly object labels use numbered text snippets and keep IDs only as internal item data.

Independent `.mxpr`/ZIP validation in `build/native-editor-02/independent-data.json` confirms all 88 pages retained, one page changed only in position/rotation/text/width, every other page field/table/blob preserved exactly, untouched Y exact, and one selected WebP ZIP entry with matching decoded dimensions and a valid CRC. Final edited `.mxpr` and PNG are byte-identical to `native-editor-01`. An independent Python development oracle reopened that copy and rendered the full saved page: `build/native-editor-01/python-reopen-render/comparison.json` reports zero differing RGB pixels for baseline and output (9 text objects, 9 patches). Python is used only for this independent development check. The owner source file was read-only and unchanged. Hidden screenshot layout was inspected; no visible window was launched.

Physical Thai IME, actual pointer drag/pan/zoom interaction, close/Open dialog interaction and clean-machine packaging were not checked. This remains a manual editing slice, not completion of the Rust migration.

The Processing toolbar now has **Detect regions** and **Cancel**. Detection uses
the original page image and the cached CPU detector. New regions are appended in
one undo command, skipping exact existing boxes; existing OCR/manual blocks stay
intact. Yellow dashed regions are transient overlays and never appear in exported
images. Detection creates no rendered text automatically. Editing/navigating or
opening another project while a job runs causes stale results to be discarded.
Cancellation waits for the worker to finish; closing a busy editor requests it
before the normal unsaved-change prompt. Session opening itself is not interruptible.

This development stage needs `onnxruntime.dll` beside the executable and the
retained `detector-v4-s_int8.onnx` under `%LOCALAPPDATA%/Moxzk/models/detection/`.
Missing files produce an error; this slice downloads no models. Stage the ORT
license/notices with its native DLL. Heuristic lines/script detection,
translation and the model/settings UI are still separate integration work.

**Clean translated / ลบต้นฉบับ** uses the same owned worker with LaMa/AOT.
Only regions with source text and a letter/number in the translation enter this
automatic mask flow. The input includes the selected image history, old patches
and repairs, excluding rendered lettering. Fast cleanup precedes lazy model
loading; residual inference uses the retained adaptive full/patch policy.
Results append immutable PNG assets in one undo command. Cancellation and stale
page/revision results add no patches. Manual text/styles, old patches and unknown
project metadata survive save-copy/reopen. The existing16-megapixel bound applies.

Cached models are `%LOCALAPPDATA%/Moxzk/models/inpainting/lama-manga-dynamic.onnx`
and `aot.onnx`; missing weights fail only if residual pixels require inference.
`--self-test-clean INPUT.mxpr NEWDIR` and `--self-test-clean-aot` drive actual
Qt cancel/stale/Thai IME/apply/undo/redo/save/export. Both pass on the synthetic
fast-plus-noisy-residual fixture with exact source patch pixels/bounds and valid
saved-PNG/cache hashes. Qt PNG containers differ from Pillow; old blobs are
unchanged and new PNGs use Qt's compressed default. See P2_NATIVE_EDITOR for
evidence. These controls remain a behavior prototype until the original layout
is restored per NATIVE_LAYOUT_PARITY; they do not close full UI acceptance.

Settings → Tools provides the explicit OCR model/language selector:
Manga Mobile Japanese and six retained Paddle routes. **OCR page** reads only
regions with empty source text, from the original image; existing/manual source,
translations and rendered text/styles stay intact. A result is one undo batch.
It creates no rendered text automatically. Cancel, stale-result checks and active
IME preedit protection share the Detect worker. No-op OCR adds no history.

Cached OCR artifacts belong under `%LOCALAPPDATA%/Moxzk/models/ocr/`;
Manga uses its `manga-ocr-mobile-onnx/` subdirectory. This stage additionally needs
the staged LLVM `libc++.dll`/`libunwind.dll`; Paddle DB/quad uses the explicitly
pinned `moxzk-openblas.dll`. See
[runtime notices](../../docs/rust-migration/OCR_NATIVE_RUNTIME_NOTICES.md).
Missing artifacts fail explicitly; no Python worker or model downloads are used.
The current admission bound is128 empty-source regions and16 megapixels per page;
OCR's existing line/tensor/DB resize guards still apply. Automatic language/script
routing, OneOCR integration and long-page splitting remain separate work.

`--self-test-ocr INPUT_IMAGE NEW_OUTPUT_DIRECTORY` runs Manga;
`--self-test-ocr-paddle INPUT_IMAGE NEW_OUTPUT_DIRECTORY` selects Paddle English
through the real combo/action. Tests drive Detect, OCR cancellation, stale results
after manual creation/Thai preedit and commit, source-only apply, exact undo/redo,
repeat OCR admission/no-op, save/reopen and image/ZIP export. Manga synthetic and
authorized Midnight fixtures, plus Paddle Midnight, pass ten independent source/
data/export checks each. Outputs are `native-editor-ocr-02`,
`native-editor-ocr-midnight-02`, `native-editor-ocr-paddle-midnight-01` under build.
These prove source parity for explicit routes, not model quality or physical IME.

`--self-test-detect INPUT_IMAGE NEW_OUTPUT_DIRECTORY` drives the actual Qt event
loop through detection, undo/redo, exact-box deduplication, same-turn cancellation,
and stale-result rejection after manual creation. `native-editor-detect-02`
passes five synthetic regions; `native-editor-detect-midnight-02` passes11 regions
on the authorized `image tester/Midnight/Midnight-03.jpg` sample. Both have nine
independent source-codec/geometry/export checks. Manual editing/source defaults
still pass nine checks after using the shared document TextBlock constructor;
the owner edit flow saves the same bytes as its previous verified checkpoint.
The final detection tests also protect active IME preedit from background refresh
and retain committed Thai manual text through stale-result rejection. Their
independent full source compositor uses the actual Windows font backend with
font availability checks; physical IME interaction still needs acceptance.

15 October follow-up: `build/native-editor-format-final-01/result.json` runs actual font, selected-size, spacing and alignment controls along with undo/redo/save-copy/exports. It verifies chosen font ownership and selected formatting preserves whole-item size. The decoder/import proof is [P2_NATIVE_IMPORT](../../docs/rust-migration/P2_NATIVE_IMPORT.md); saved vertical/font evidence is [P3_NATIVE_VERTICAL](../../docs/rust-migration/P3_NATIVE_VERTICAL.md). These do not close processing or physical-interaction gates.
