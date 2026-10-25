# BallonsTranslator image cleanup investigation

Investigated on 2026-10-23 against upstream commit `eeaddaace660a4cfff4210c40c81e11fa9299f60`. This note explains the implementation and candidate improvements for Moxzk. Findings come from source inspection. No model weights were downloaded and no inference or performance comparison was run.

## Cleanup combines masks, simple fills, and model inference

BallonsTranslator first defines which pixels to remove. It can fill a uniform speech balloon with its estimated background color, or run an inpainter when the background needs reconstruction. The selected inpainter is only one part of cleanup quality. [Shared cleanup flow](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/base.py#L113-L203).

The source registers these inpainters. Registration establishes the available implementations, not a claim that every installation has their dependencies or weights.

| Registered option | Implementation and model assets |
| --- | --- |
| `opencv-tela` | Calls OpenCV `cv2.inpaint` with radius 3 and `INPAINT_NS`. The label does not describe the actual algorithm flag. |
| `patchmatch` | Calls native PatchMatch through `ctypes`. Windows downloads include `patchmatch_inpaint.dll` and `opencv_world455.dll`. |
| `aot` | Local PyTorch AOT with `dreMaz/mit_models/aot_inpainter.ckpt`. |
| `lama_mpe` | Local PyTorch LaMa with masked positional encoding and `dreMaz/mit_models/lama_mpe.ckpt`. |
| `lama_large_512px` | Local larger LaMa architecture with `dreMaz/AnimeMangaInpainting/lama_large_512px.ckpt`. The loader sets `use_mpe=False` and `large_arch=True`. The default input limit is 1536, despite the option name. |
| `flux2-klein` | Local FLUX.2-klein-4B transformer in GGUF `Q4_K_M`, a FLUX VAE, and precomputed prompt embeddings. Uses PyTorch, bfloat16, and Diffusers. |
| `LLMInpaint` | Requests image cleanup through the selected image-capable LLM profile. This uses a transport path rather than the local LaMa model. |

The first six registrations, dependency lists, asset URLs, and preprocessing are in [inpaint_default.py](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/inpaint_default.py). AOT and LaMa loaders explicitly import PyTorch in [aot.py](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/aot.py#L254-L260) and [lama.py](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/lama.py#L423-L431). LLM cleanup and masked compositing are in [inpaint_llm.py](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/inpaint_llm.py). Its transport supports separate provider request paths in [llm_image.py](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/llm_image.py#L716-L787).

## Mask refinement is a candidate worth testing

CTD produces a predicted text mask. Refinement compares color-range and Otsu threshold candidates against that prediction, selects connected components that improve agreement, expands the mask, and fills suitable holes. This is learned segmentation followed by classical image processing. [CTD refinement](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/textdetector/ctd/textmask.py#L15-L169), [CTD inference calls](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/textdetector/ctd/inference.py#L351-L354).

The `ysg_ctd` detector retains YSG detection blocks and uses CTD's refined glyph mask inside each YSG line polygon. A line falls back to its polygon if CTD does not adequately cover it or yields no mask pixels. CTD inference failure falls back to YSG polygons. The result receives configurable elliptical dilation. CPU CTD uses its fixed 1024 ONNX model, while YSG still requires its PyTorch and Ultralytics stack. [Combined detector](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/textdetector/detector_ysg_ctd.py#L19-L246).

Manual rectangle cleanup offers Canny with flood processing, connected Canny with flood processing, or an existing mask. Disabling the mask makes the whole rectangle editable. The rectangle tool can expand the mask before cleanup. [Method selection](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/ui/funcmaps.py), [mask methods](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/utils/textblock_mask.py#L100-L368), [rectangle request](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/ui/drawingpanel.py#L1545-L1607).

## Flat fills and compositing protect image detail

The shared block flow expands each text rectangle by a ratio of 1.7. When the detected balloon's non-text pixels have low color variation, it fills the balloon with their median color. Otherwise it runs inference on that crop. The flat-fill path can affect the balloon interior beyond the original glyph mask. [Block processing](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/base.py#L165-L203).

LaMa pads to a square aligned to 64 pixels after applying its size limit. A source comment identifies preserving screentones and mask edges as the reason for padding. AOT, LaMa, and FLUX explicitly composite model pixels through the original mask, retaining original pixels outside that mask. LLM cleanup does the same when `use_mask=True`. The rectangle flat-fill path also rejects a result if its source crop has changed. These are implementation safeguards, not measured quality guarantees. [LaMa preprocessing and compositing](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/inpaint_default.py#L226-L300), [FLUX compositing](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/modules/inpaint/inpaint_default.py#L485-L515), [source-crop check](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/ballontranslator/ui/drawingpanel.py#L1565-L1583).

## Moxzk already has several of these protections

Moxzk exposes LaMa, AOT, and MI-GAN through [pipeline_config.py](../../modules/utils/pipeline_config.py#L15). Its backend defaults to ONNX unless the class overrides `preferred_backend`. The downloaded LaMa asset is `ogkalu/lama-manga-onnx-dynamic/lama-manga-dynamic.onnx` in [download.py](../../modules/utils/download.py#L392). Matching the LaMa family name does not establish matching weights or output with BallonsTranslator.

Moxzk already fills uniform balloons before neural inference, protects balloon boundaries, and chooses between merged padded crops and a full image in [pipeline/inpainting.py](../../pipeline/inpainting.py#L815). Its shared mask generation uses classical grayscale analysis, connected components, closing, dilation, and balloon clipping in [image_utils.py](../../modules/utils/image_utils.py#L438), backed by [content.py](../../modules/detection/utils/content.py). Outside-mask pixels are restored in [modules/inpainting/base.py](../../modules/inpainting/base.py#L312). Flat fills, crop inference, and masked compositing therefore do not need to be introduced as new capabilities.

The clearest experiment is a learned glyph-mask candidate while retaining Moxzk's existing balloon-boundary protections. Compare the current mask and the candidate mask with the same inpainter. A separate model experiment should hold the mask fixed while comparing the current LaMa weights with the upstream manga checkpoint. These comparisons isolate mask quality from reconstruction quality. This is a proposed experiment, not evidence that either candidate is better.

Test flat balloons, text over screentones, and text over colored artwork separately. Keep original images immutable. Inspect remaining glyph edges, damaged bubble outlines, lost texture, and seams beside the mask. Verify unchanged pixels outside the intended edit region. Evaluate latency only after outputs pass those checks. If a candidate is adopted, exercise the shared behavior through Manual, batch, Webtoon, Undo, and project reopening.

Investigate CTD as a mask-only candidate before replacing Moxzk's existing detector with the complete YSG stack. The upstream CPU ONNX path establishes that an ONNX model exists. It does not establish that importing the upstream wrapper is Torch-free, that its input/output contract already fits Moxzk, or that its model redistribution terms have been checked.

## Limits of this investigation

No real-page visual comparison, CPU timing, VRAM measurement, Windows packaging check, or model conversion was performed. Quality and resource claims require those tests. The upstream repository carries [GPLv3](https://github.com/dmMaze/BallonsTranslator/blob/eeaddaace660a4cfff4210c40c81e11fa9299f60/LICENSE). This note does not establish compatible redistribution terms for copying code or bundling each model or native library. Those artifacts need separate license checks before adoption.
