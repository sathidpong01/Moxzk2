# Reviewed current-page detection

6 November 2026. Implements `DETECTION.md` after owner acceptance of the preceding batch-OCR checkpoint. The owner subsequently reported testing all delivered detection functionality successfully in the actual app and explicitly chose to retain current-page-only detection for now. This records owner-reported native acceptance separately from the assistant-controlled checks below; no individual test transcript was supplied.

## Delivered flow

Current page → explicit first-use model download or local install → local original-artwork detection → numbered crop preview/list → include/exclude and arrange reading order → explicitly append selected source regions in one Undo step → use the existing reviewed OCR queue separately. Existing source, region order, lettering and Clean patches stay intact. Cancel/failed/stale results add no document content. Results are temporary, not a persisted or resumable queue.

The actual model is `detector-v4-s_int8.onnx`, publisher revision `16e8a622f91fabc6b5b65c96d32d1183f8843546`, 11120765 bytes, SHA-256 `5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79`. Primary reference: [publisher model card](https://huggingface.co/ogkalu/comic-text-and-bubble-detector/blob/16e8a622f91fabc6b5b65c96d32d1183f8843546/README.md). Its text labels 1/2 become crop proposals; label 0 balloon boundaries do not. It uses the existing ONNX Runtime 1.29.0 and SkiaSharp 3.119.4; no new package or Python process.

Model installation from the existing local Python model file was checked by size/hash; it writes a separate Avalonia model cache and leaves the original file unchanged. Invalid installation was rejected without replacing the valid model. No owner image/key was sent to a service. First-use network download itself was not acceptance-tested.

## Automated coverage

`DetectionChecks.cs` drives the real detector and window using Avalonia Headless on Windows:

- Invalid/cancelled/oversized/aspect-ratio/mismatched/corrupt artwork paths, bounded output coordinates, empty blank-page result, containment/disjoint filtering and verified local installation retaining the last valid file on failure.
- The supplied 2030 × 2880 owner WebP produced **7** text candidates with the pinned model. This is a single-image observation, not representative quality or a reading-order benchmark. The displayed ellipsis is also proposed and can be excluded. The case with one existing accepted region returns six new candidates without duplicating it.
- Real toolbar/configuration/review controls, select-all/none, individual checkbox exclusion, explicit up/down order, unchanged project before acceptance and one independent Undo/Redo after acceptance. Source corrections and lettering survive the model mutation.
- Pointer-wheel zoom, right-drag pan, keyboard Ctrl+0 restoring actual rendered preview pixels, compact 1100 × 650 control bounds, Escape and pointer capture release when cancelling during pan.
- Navigation, insertion and reordering during inference retain the original page target and current page selection. Stop/cancellation, page removal followed by Undo, geometry mutation followed by Undo and document replacement cannot publish old results.
- Accepted crop identities/order survive `.moxzk` save/open. PNG output is byte-identical with and without accepted source-region overlays. Detected crops then pass into the real existing batch-OCR review; acceptance reads `AWAKE` from the supplied page and retains pre-existing accepted source. A rejecting HTTP handler guards against any translation/cloud call.

Screenshots in ignored `artifacts/smoke/detection`: `detection-config.png`, `detection-review.png`, `detection-compact.png`. Configuration/review/compact images were inspected. The isolated build output avoids overwriting the owner's running application.

```powershell
& C:\Users\ZAYHIII\.dotnet\dotnet.exe build Moxzk.slnx -c Release --artifacts-path artifacts/detection-build --no-restore -warnaserror
$env:MOXZK_TRANSLATION_TEST_IMAGE='C:\Users\ZAYHIII\AppData\Local\Temp\codex-clipboard-6743830b-1841-43f0-9bf2-cbb2c11e88b7.webp'
# Only if not already installed: point at an unchanged supported local model.
$env:MOXZK_DETECTION_TEST_MODEL='C:\Users\ZAYHIII\AppData\Local\Moxzk\models\detection\detector-v4-s_int8.onnx'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/detection-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll --detection artifacts/smoke/detection
$env:MOXZK_CLEAN_TEST_MODEL='1'
& C:\Users\ZAYHIII\.dotnet\dotnet.exe artifacts/detection-build/bin/Moxzk.Smoke/release/Moxzk.Smoke.dll artifacts/smoke/detection/full.png
```

The focused checks passed. The final Release build passed with zero warnings/errors, and the complete smoke executable exited 0 after the last production change. Existing fitting/overflow, translation contracts/queues, selected/batch OCR, manual Clean, project persistence/export, page management/drop and compact editing checks all passed. Translation uses controlled responses; real local OCR/LaMa use installed models. No quota, version, project-format, installer or CI change is part of this checkpoint. `git diff --check` passed, and the separate Python worktree matched the recorded baseline.

## Limits

Detection is current-page only, at most 256 filtered proposals, 32 million source pixels and aspect ratio 3.5:1. Extreme strips are explicitly rejected pending overlapping-slice support, rather than silently losing small text by excessive compression. Spatial initial sorting uses top edge then left edge; the owner must arrange story order. Confidence 0.3 and overlap suppression are initial settings taken from the established reference/defaults, not tuned quality claims.

The owner accepts current-page-only detection as the intended scope for now; batch detection is not an outstanding requirement for this checkpoint. Automatic masks, batch Clean, language-model changes and OCR→translation chaining remain separate work. Broader comics/languages, download recovery on physical networks, Narrator, IME and mixed DPI have not been separately checked or reported. Recognition in the existing OCR stage remains English/Latin.
