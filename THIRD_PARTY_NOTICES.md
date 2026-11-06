# Third-party notices

Editor toolbar geometries are adapted from [Lucide](https://github.com/lucide-icons/lucide/tree/1980e3d59b0fa1a2aeb566d5902b25ee98204001/icons), revision `1980e3d59b0fa1a2aeb566d5902b25ee98204001`. Only the used paths are embedded; there is no icon package dependency. Copyright and ISC/Feather MIT terms are retained in `src/Moxzk.Desktop/Assets/Lucide.LICENSE.txt` and embedded with the application assets.

The spacing and warning geometries are project-authored. SVG subpaths are kept independent when combined into StreamGeometry; they use a shared 24-unit viewport.

## Local OCR

[RapidOcrNet](https://github.com/BobLd/RapidOcrNet), NuGet version 4.2.0, is an Apache-2.0 C# implementation based on [RapidAI/RapidOCR](https://github.com/RapidAI/RapidOCR) and using [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) ONNX models. The upstream Apache-2.0 license is retained in `src/Moxzk.Desktop/Assets/Ocr.LICENSE.txt`, embedded as an application asset and copied with this notice into build output. No upstream source/model files are modified.

The package supplies `ch_PP-OCRv5_mobile_det.onnx`, `ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx`, `latin_PP-OCRv5_rec_mobile_infer.onnx` and `ppocrv5_latin_dict.txt`. These copy unchanged to `models/v5` next to the app. Recognition in this checkpoint is English/Latin; the detector filename does not imply Chinese/Japanese recognition support. The locked dependency graph includes Microsoft.ML.OnnxRuntime 1.29.0 (MIT), Clipper2 2.0.0 (Boost Software License 1.0) and the existing SkiaSharp 3.119.4 (MIT). Their upstream licenses remain applicable independently of RapidOcrNet's license.
