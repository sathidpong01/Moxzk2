# Manual mask / Clean preview — 6 November 2026

The owner approved manual Clean as the next bounded checkpoint after selected-region OCR commit `04c58baf`. Scope: select a source region, edit temporary mask, generate/compare local preview, explicitly Apply/Cancel, one-step Undo/Redo, accepted-patch persistence and export. This does not add Detect, automatic masks, whole-page processing or queues.

## Runtime and model probe

Real C# inference with existing Microsoft.ML.OnnxRuntime 1.29.0 and SkiaSharp 3.119.4 works with the manga LaMa ONNX model. The publisher's [model card](https://huggingface.co/ogkalu/lama-manga-onnx-dynamic) declares Apache-2.0 and identifies the AnimeMangaInpainting / Carve-Photos lineage. Model revision: `ee4ed4a8447b6730fc41d34f90876b6c48af925a`; bytes: `206291843`; SHA-256: `de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9`. Model metadata was checked against the publisher's API and the local file hash. Weights remain outside Git/projects, in `%LOCALAPPDATA%/Moxzk/Avalonia/models/lama-manga-dynamic.onnx`.

The initial probe used the existing downloaded weights as read-only reference, copying identical verified bytes into the new app's cache. No Python process/library was used. ONNX metadata: `image` float32 NCHW `[1,3,H,W]`, `mask` float32 `[1,1,H,W]`, `inpainted` float32 `[1,3,H,W]`. Input RGB is scaled to 0–1, mask to binary 0/1, dimensions padded to multiples of 8 with a minimum 64 px, and output scaled/clamped to byte RGB. A session owns its cancellation-aware RunOptions and disposes all native resources after a request.

The first 512 × 512 probe on the owner's WebP removed `ARE YOU AWAKE?`; its output was visually inspected. The app then exercised a 422 × 432 context crop around X=700,Y=230,W=230,H=240 through actual headless pointer painting and native inference. This demonstrates a useful white-balloon sample, not quality over complex textures or a chapter.

## Mask, target and rendering ownership

`LocalClean.PrepareAsync` creates an effective artwork crop from original bytes plus accepted patches, without lettering. It validates input dimensions/crop, expands 96 source pixels per edge and rejects context crops over 1024 × 1024 rather than silently lowering resolution. `CleanMaskCanvas` owns disposable original/overlay images and a temporary raster mask. Pointer paint/right-erase, erase toggle, brush diameter, clear and keyboard arrows/Space/Delete all operate in crop-pixel coordinates. Masks and unaccepted results never enter document history, save or export.

`MainWindow.Clean` coordinates preparation, modal focus, model setup, generation, comparison, cancellation and acceptance. Mask edits cancel in-flight generation and invalidate its preview. Apply requires a matching mask revision and current captured document/page/original artwork/patch list/region geometry. Original-source/lettering changes do not affect pixel input. Project replacement or closing discards temporary work. Model/runtime failures preserve existing artwork, mask and retry. The compact layout keeps both image panels and confirmation controls inside 1100 × 650.

`EditorDocument.TryApplyClean` appends one immutable transparent PNG patch in one history edit. Only mask pixels have opaque generated color. Outside-mask pixels remain exactly as before; original image bytes remain available for OCR. Patches are independent of region/text deletion and render in order above original artwork, below lettering. `PatchDrawing` caches and disposes decoded images for the canvas and export. No inference runs during drawing.

## Project compatibility

The writer now emits `.moxzk` version **3**, with ordered patch metadata and separate bounded PNG entries. Readers retain versions 1/2 with empty patch collections and preserve their artwork/text/regions. New saves use v3; old v1/v2-only builds reject them. Save As can retain an older file. Version/patch validation includes unique identities, bounded counts/bytes/coordinates, actual PNG decoding and dimension agreement, and exact archive entry membership. Failed writes retain the previous file. See `../PROJECT_FORMAT.md`.

## Verification

- Builds with warnings treated as errors, and the full existing project, translation, source-region, OCR and editor smoke suite.
- Clean input checks: invalid crop/metadata, empty mask and cancelled token. Basic patch/history/format/export tests run without downloading models.
- Document: original bytes retained, unrelated source/lettering preserved, off-page application keeps selection, changed crop/patch state or replaced document rejects results, invalid geometry rejected, accepted Clean is one Undo/Redo step and saved-content dirtiness follows actual content.
- Persistence: accepted patch/original bytes roundtrip; genuine v2 archive opens without invented patches; existing v1 tests still run; missing/corrupt PNG, duplicate patches, outside-page bounds and mismatched dimensions reject. Invalid-save attempt preserves previous bytes.
- Pixel/export: unmasked pixels are identical; opaque masked pixels change; PNG and ZIP renders match. Original OCR still returns `ARE YOU AWAKE ?` on the owner's image after Clean.
- Actual window with native inference: pointer/keyboard painting and erasing, empty mask readiness, Stop retains mask, original comparison, editing mask after/during generation rejects old preview, explicit acceptance, Undo/Redo, save/reopen, Escape, project replacement, stale crop and preview-close behavior.
- Rendered/inspected: `clean-preview.png`, `clean-preview-compact.png`, `clean-applied.png`, owner UI `clean-owner-preview.png`, owner effective crop `clean-owner-crop.png`, full exported page `clean-owner.png`, project `clean-owner.moxzk`. These stay under ignored `artifacts/smoke`.

Model setup was also tested against the real disk cache with the previous verified file retained/restored: valid file install, SHA-256 check, failed/cancelled import preserving the previous model, no leftover atomic temporary files. Actual first-use HTTP download was attempted; the publisher's redirect host `us.aws.cdn.hf.co:443` timed out from this environment before bytes arrived. Failure cleaned the temporary file and the retained cache was restored. The UI therefore supports verified file installation as a recovery path. Successful end-to-end HTTP model download remains unverified. No image/mask is uploaded by either setup path.

Reproduce with the pinned model provisioned and the optional owner WebP available:

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe restore Moxzk.slnx --artifacts-path artifacts/clean-build --locked-mode
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/clean-build --no-restore -warnaserror
$env:MOXZK_CLEAN_TEST_MODEL = '1'
$env:MOXZK_TRANSLATION_TEST_IMAGE = 'C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/clean-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/clean.png
```

Normal smoke without the model flag still checks patch ownership, v2/v3 archives, strict validation and export; native inference/UI checks print a skip instead of fetching 206 MB. The same model pin is used by file installation and download. No dependency, release version, installer or CI change is needed for this checkpoint.

## Owner-reported manual Clean and export

On 6 November 2026 the owner reported testing Clean and exporting successfully, supplying a close-up and the full `06-translated.png` export. In the tested white balloon, the original `ARE YOU AWAKE?` is removed and Thai lettering is visible. The supplied export shows no editor frame or temporary mask. Other unprocessed dialogue remains visible on the page. This confirms the owner's basic manual Clean-to-export path for that sample.

The owner subsequently confirmed that Undo/Redo worked throughout their tested session, including undoing back through the image import. Import is deliberately a document history step: undo removes the imported pages from project state without deleting source files, and redo restores that step. Opening/replacing a project starts a fresh history. This is reported native acceptance for the tested history path.

These reports do not separately establish native Cancel, project save/reopen, complex-texture quality or full-page processing. Those automated checks and remaining acceptance limits stay distinct. No additional feature or commit is requested by these reports.

## Remaining acceptance

The owner has confirmed manual Clean/export and Undo/Redo back through import in the tested session. Native Cancel and project reopen were not separately reported. IME/Narrator/mixed-DPI behavior and input feel, interaction with the Windows model picker, representative textured-background quality, memory/latency at maximum crop sizes, GPU providers, installer/publish and successful publisher-CDN download remain unverified. File installation was checked through its actual service, not the native picker. CPU inference initializes a session per request; cancellation is observed around initialization and inside ONNX runs, so initialization may complete before cancellation is noticed. Limits are 1024 × 1024 including context and 128 accepted patches per page. These are bounds, not performance promises. No next feature is selected by this checkpoint.
