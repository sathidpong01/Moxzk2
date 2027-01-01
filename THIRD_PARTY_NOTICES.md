# Third-party notices

## Desktop theme

[Avalonia ColorPicker](https://github.com/AvaloniaUI/Avalonia/tree/12.1.5/src/Avalonia.Controls.ColorPicker) 12.1.5 uses the MIT license. The publisher's notice accompanies the application in `Assets/Avalonia.LICENSE.txt`.

[Semi.Avalonia](https://github.com/irihitech/Semi.Avalonia) 12.1.0.2 and [Irihi.Avalonia.Shared](https://github.com/irihitech/Irihi.Avalonia.Shared) 0.5.0 are used under the MIT license. The two publisher license files accompany the application in `Assets`.

## Optional GPU runtime

The base application remains CPU-only. The optional per-user support pack downloads unchanged Microsoft ONNX Runtime GPU Windows 1.29.0 (MIT) and NVIDIA CUDA runtime 13.0.96, cuBLAS 13.1.0.3 and cuDNN 9.16.0.29 binaries from publisher redistribution endpoints. NVIDIA components retain their respective publisher license terms; their archive license notices are copied beside the downloaded DLLs. Exact archive sizes and SHA-256 values are pinned in `Processing/Gpu/GpuAddon.cs`. CUDA Toolkit and NVIDIA drivers are not redistributed in the application installer. See [NVIDIA CUDA redistribution](https://developer.download.nvidia.com/compute/cuda/redist/) and [cuDNN redistribution](https://developer.download.nvidia.com/compute/cudnn/redist/).

Editor toolbar geometries are adapted from [Lucide](https://github.com/lucide-icons/lucide/tree/1980e3d59b0fa1a2aeb566d5902b25ee98204001/icons), revision `1980e3d59b0fa1a2aeb566d5902b25ee98204001`. Only the used paths are embedded; there is no icon package dependency. Copyright and ISC/Feather MIT terms are retained in `src/Moxzk.Desktop/Assets/Lucide.LICENSE.txt` and embedded with the application assets.

The spacing and warning geometries are project-authored. SVG subpaths are kept independent when combined into StreamGeometry; they use a shared 24-unit viewport.

## Local OCR

The optional Windows OneOCR reader uses the Snipping Tool runtime already installed on the user's computer. The native interface follows the [oneocr 1.0.12 adapter](https://pypi.org/project/oneocr/1.0.12/) by Cecilia-pj, b1tg and Aurora Wright, published under MIT. The Windows binaries, model and Python package are used or checked separately and do not ship with Moxzk.

Japanese manga OCR uses the unmodified [Manga OCR Mobile](https://huggingface.co/ogkalu/manga-ocr-mobile) weights and vocabulary by ogkalu, published under Apache-2.0. Moxzk uses the same model as its Python release and downloads its four verified files on demand. The model files, pinned revision, sizes and SHA-256 hashes are in the OCR model catalog. The existing Apache-2.0 license and the model source are recorded beside the cached files.

The optional automatic OCR pack uses unmodified PP-OCRv5 recognizers/dictionaries from PaddleOCR/RapidOCR (`v3.10.0` publisher endpoints), plus ogkalu's ONNX conversion of the Tesseract OSD LSTM and labels (publisher commit `82c21077f798b80def944eec379b06569c7d48e7`). Exact sizes/SHA-256 values are embedded in `src/Moxzk.Desktop/Ocr/ModelCatalog.json`. Tesseract/tessdata and PaddleOCR use Apache-2.0. Their Apache license and source attribution are retained beside downloaded models. Classifier preprocessing follows Tesseract's black/white normalization and the project's Python reference; Arabic logical-order conversion adapts PaddleOCR's decoder. The base installer retains its bundled Latin files; additional models remain under the current user's data folder and add no Python runtime or translation provider.

[RapidOcrNet](https://github.com/BobLd/RapidOcrNet), NuGet version 4.2.0, is an Apache-2.0 C# implementation based on [RapidAI/RapidOCR](https://github.com/RapidAI/RapidOCR) and using [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) ONNX models. The upstream Apache-2.0 license is retained in `src/Moxzk.Desktop/Assets/Ocr.LICENSE.txt`, embedded as an application asset and copied with this notice into build output. No upstream source/model files are modified.

The package supplies `ch_PP-OCRv5_mobile_det.onnx`, `ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx`, `latin_PP-OCRv5_rec_mobile_infer.onnx` and `ppocrv5_latin_dict.txt`. These copy unchanged to `models/v5` next to the app. Recognition in this checkpoint is English/Latin; the detector filename does not imply Chinese/Japanese recognition support. The locked dependency graph includes Microsoft.ML.OnnxRuntime 1.29.0 (MIT), Clipper2 2.0.0 (Boost Software License 1.0) and the existing SkiaSharp 3.119.4 (MIT). Their upstream licenses remain applicable independently of RapidOcrNet's license.

## Manual Clean

The unchanged `lama-manga-dynamic.onnx` weights are published by [ogkalu/lama-manga-onnx-dynamic](https://huggingface.co/ogkalu/lama-manga-onnx-dynamic) with Apache-2.0 model-card metadata, based on [dreMaz/AnimeMangaInpainting](https://huggingface.co/dreMaz/AnimeMangaInpainting) and the [Carve-Photos LaMa ONNX work](https://github.com/Carve-Photos/lama/commit/5a67a02ad5047c33326695acf3bff8f9f44f19ac). The Apache-2.0 terms already retained in `Assets/Ocr.LICENSE.txt` also accompany this notice. Runtime download pins publisher revision `ee4ed4a8447b6730fc41d34f90876b6c48af925a`, size 206291843 bytes and SHA-256 `de31ffa5ba26916b8ea35319f6c12151ff9654d4261bccf0583a69bb095315f9`. No model weights enter the Git repository or project archive. Existing ONNX Runtime/SkiaSharp dependencies run inference without an additional library.

The unchanged `comic-text-detector.onnx` weights are published by [mayocream/comic-text-detector-onnx](https://huggingface.co/mayocream/comic-text-detector-onnx) with Apache-2.0 model-card metadata, based on [dmMaze/comic-text-detector](https://github.com/dmMaze/comic-text-detector). Runtime download pins publisher revision `a5d67ec772adef819ef5b0e7aa701fcf4c8bf74a`, size 94669756 bytes and SHA-256 `1a86ace74961413cbd650002e7bb4dcec4980ffa21b2f19b86933372071d718f`. Only the pixel-level `seg` output tensor is consumed for local text masking. No model weights enter the Git repository or project archive.

## Current-page detection

The unchanged `detector-v4-s_int8.onnx` weights are published by [ogkalu/comic-text-and-bubble-detector](https://huggingface.co/ogkalu/comic-text-and-bubble-detector) under Apache-2.0 model-card metadata. Download pins publisher revision `16e8a622f91fabc6b5b65c96d32d1183f8843546`, size 11120765 bytes and SHA-256 `5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79`. The existing Apache-2.0 license accompanies this notice. The app uses text labels 1/2, not balloon label 0, through existing ONNX Runtime/SkiaSharp dependencies. Weights are cached outside source/projects and not modified. Publisher model-card terminology covers several detector versions; the pinned filename/hash identify the actual runtime model.
