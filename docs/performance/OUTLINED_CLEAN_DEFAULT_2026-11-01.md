# LaMa k49 adopted for large free text — 1 November 2026

The owner visually preferred the k49 candidate and requested using it as the primary approach. The default automatic mask now uses CTD glyphs expanded by a 49×49 kernel for large free text. LaMa reconstructs that region in a local context crop instead of reducing the full page first. Ordinary balloons and smaller text keep their existing mask/flat-fill behavior.

`k49` identifies a mask expansion, not a different LaMa checkpoint. Existing RT-DETR weights and Windows OneOCR are unchanged. LaMa is also now the fallback for new/empty inpainter settings; saved inpainter selections remain authoritative. Existing saved projects, masks and patches are not regenerated or migrated.

## Scope and policy

- Shared mask generation: `modules/detection/clean_mask.py`, called by clean preview, automatic translation cleanup and generated canvas segmentation strokes. Batch still requires nonempty OCR and renderable translation before supplying blocks; preview still allows explicit region selection.
- Large free text means `text_free` with height greater than 30% of page height or width greater than 50% of page width. This deliberately avoids expanding small text/balloons by 24 pixels per side. It is a size heuristic, not a learned outline classifier, and can still route a false detector region.
- CTD's refined mask is restricted to supplied detector boxes before k49 dilation, matching the reviewed experiment. No silent fallback to a broad standard mask is used if CTD fails on these regions. CTD can download its existing approximately 95 MB asset on first use.
- LaMa alone gets the local reconstruction route. Context matches the reviewed crop: 64 pixels left/top, 160 right/bottom. Native detail is retained up to a 1536-pixel longer side to bound inference size on larger scans. Only existing approved mask pixels in the detector envelope plus the 24-pixel radius are processed in this route. Remaining mask pixels use the existing pipeline.
- The editable preview mask remains authoritative: local inference does not widen it. Hand-painted and previously saved masks are not automatically expanded. They can use the local LaMa route when associated with a large free-text block.
- Other explicitly selected inpainters remain selectable. k49/native local inference is calibrated on the owner's 2880-pixel sample; smaller scans, different outlines and complex hidden artwork still need visual inspection.
- Full-image inference output is normalized to uint8 so the actual ONNX compositing output satisfies Clean preview's existing image contract; float output previously failed that contract.
- UI default is now **Automatic mask**, including Thai translation. The narrower **Detailed mask (CTD)** remains available. README explains usage and the resolution exception.

## Verification

Command:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_outlined_clean.py tests/test_clean_masks.py tests/test_clean_preview.py tests/test_clean_preview_controller.py tests/test_inpainting_device.py tests/test_thai_qt_translation.py tests/test_batch_progress_timing.py -q
```

Result: **36 passed, 2 subtests passed**, 16.07 seconds. Twelve existing QFontDatabase deprecation warnings. Coverage includes synthetic outline/selection isolation, native local route and edited-mask preservation, uint8 publication, existing balloon residual protection, preview Apply/Undo/save/reopen/export with stubbed inference, stale result rejection, device behavior and Qt translation. This is focused coverage, not the complete application suite.

Actual installed LaMa and CTD models were then run on both original pages using the previous fixed RT-DETR/OneOCR blocks. No network OCR or translation was requested. [Verification script](outlined-clean-default-2026-11-01/verify.py) and [checks](outlined-clean-default-2026-11-01/checks.json) are retained alongside masks, outputs and inference logs.

- Page 1: 455,132 mask pixels; same regular-mask extent as before. The previous all-block selection still contains detector false positives; this change does not solve their rejection.
- Page 2: 405,370 mask pixels. The resulting `[94,38,950,1138]` crop is **pixel-identical to the reviewed `lama-k49-original.png`** (maximum channel difference 0). The comparison used saved PNGs from the actual new shared pipeline, not a pasted experimental crop.
- Both final PNGs match input dimensions and uint8 format, contain finite values and preserve every pixel outside the published mask exactly. Source hashes were verified unchanged. [Actual page 2 output](outlined-clean-default-2026-11-01/page-2-clean.png) was visually inspected.
- Saved settings still read LaMa / Windows OneOCR / GPU true / ordinary Resize 960 after tests. Both translation bundles were rebuilt and the Thai automatic-mask label was checked using QTranslator. `git diff --check` passed for edited source/docs/translations.

Not checked: a large comic corpus, full GUI run with real inference followed by Apply/save/reopen, speed/VRAM benchmark, automatically estimated outline widths or equivalence of generated stroke rasterization to the CTD mask at every contour. No version bump, package build, publication or commit was performed.
