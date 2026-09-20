# Moxzk

Moxzk is a private, Windows-focused derivative of Comic Translate. This branch targets English and Thai UI use and is not intended as a cross-platform public distribution.

<img src="https://i.imgur.com/QUVK6mK.png">

## Intro
Many Automatic Manga Translators exist. Very few properly support comics of other kinds in other languages. 
This project was created to utilize the ability of State of the Art (SOTA) Large Language Models (LLMs) like GPT and translate comics from all over the world. 

Currently, it supports translating comics from the following languages: English, Korean, Japanese, French, Simplified Chinese, Traditional Chinese, Russian, German, Dutch, Spanish and Italian. It can translate to the above mentioned and more. 

- [The State of Machine Translation](#the-state-of-machine-translation)
- [Preview](#comic-samples)
- [Getting Started](#installation)
    - [Installation](#installation)
        - [From Source](#from-source)
    - [Usage](#usage)
        - [Tips](#tips)

- [How it works](#how-it-works)
    - [Text Detection](#text-detection)
    - [OCR](#OCR)
    - [Inpainting](#inpainting)
    - [Translation](#translation)
    - [Text Rendering](#text-rendering)

- [Acknowledgements](#acknowledgements)

## The State of Machine Translation
For a couple dozen languages, the best Machine Translator is not Google Translate, Papago or even DeepL, but a SOTA LLM like GPT-4, and by far. 
This is very apparent for distant language pairs (Korean<->English, Japanese<->English etc) where other translators still often devolve into gibberish.
Excerpt from "The Walking Practice"(보행 연습) by Dolki Min(돌기민)
![Model](https://i.imgur.com/72jvLBa.png)

## Comic Samples
GPT-4 as Translator.
Note: Some of these also have Official English Translations

[The Wretched of the High Seas](https://www.drakoo.fr/bd/drakoo/les_damnes_du_grand_large/les_damnes_du_grand_large_-_histoire_complete/9782382330128)

<img src="https://i.imgur.com/75HwK4r.jpg" width="49%"> <img src="https://i.imgur.com/3oRt5fX.jpg" width="49%">

[Journey to the West](https://ac.qq.com/Comic/comicInfo/id/541812)

<img src="https://i.imgur.com/zk7yiKe.jpg" width="49%"> <img src="https://i.imgur.com/4ycSi8j.jpg" width="49%">

[The Wormworld Saga](https://wormworldsaga.com/index.php)

<img src="https://i.imgur.com/cVVGVXp.jpg" width="49%"> <img src="https://i.imgur.com/SSl81sb.jpg" width="49%">

[Frieren: Beyond Journey's End](https://renta.papy.co.jp/renta/sc/frm/item/220775/title/742932/)

<img src="https://i.imgur.com/ANGHVhG.png" width="49%"> <img src="https://i.imgur.com/9zSh1DW.png" width="49%">

[Days of Sand](https://9ekunst.nl/2021/05/20/nieuw-album-van-aimee-de-jongh-is-benauwend-als-een-zandstorm/)

<img src="https://i.imgur.com/m7PDiXN.jpg" width="49%"> <img src="https://i.imgur.com/eUwTGnn.jpg" width="49%">

[Player (OH Hyeon-Jun)](https://comic.naver.com/webtoon/list?titleId=745876&page=1&sort=ASC&tab=fri)

<img src="https://i.imgur.com/KGwiHJh.jpg" width="49%"> <img src="https://i.imgur.com/B8RMbRQ.jpg" width="49%">

[Carbon & Silicon](https://www.amazon.com/Carbone-Silicium-French-Mathieu-Bablet-ebook/dp/B0C1LTGZ85/)

<img src="https://i.imgur.com/h51XJx4.jpg" width="49%"> <img src="https://i.imgur.com/sLitjUY.jpg" width="49%">

## Installation
### Windows installer

Run `release/Moxzk-Setup-2.0.1.exe` to install Moxzk for the current Windows user.
The installer includes Python, Qt, application assets, and ONNX Runtime. NVIDIA
CUDA and cuDNN libraries are downloaded only when you enable GPU in Settings >
Tools on a compatible NVIDIA system (about 1.1 GB). They are verified and stored
in the current user's app data for later launches. Ollama remains a separate
installation for local model translation. OCR and inpainting models may be
downloaded on first use; Windows OneOCR can be installed from Settings > Tools
when Snipping Tool provides it.

To rebuild the installer from this checkout, install PyInstaller in `.venv` and
Inno Setup 6, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\packaging\build.ps1
```

The installer is created in `release/`. Build from the NVIDIA ONNX Runtime
profile; the NVIDIA native libraries are excluded from the installer and fetched
only when GPU use is enabled.

### From Source
Moxzk is run directly from source on Windows.

Install Python 3.12. Tick "Add python.exe to PATH" during the setup.
```bash
https://www.python.org/downloads/
```
Install git
```bash
https://git-scm.com/
```
Install uv
```
https://docs.astral.sh/uv/getting-started/installation/
```

Then, in the command line
```powershell
git clone https://github.com/sathidpong01/Moxzk2 Moxzk
cd Moxzk
uv venv --python 3.12
```
Install one runtime profile. On an NVIDIA GPU with a driver that supports CUDA 13, use:
```powershell
uv pip uninstall onnxruntime onnxruntime-gpu onnxruntime-directml
uv pip install -r requirements-gpu.txt
```
For AMD graphics on Windows, use the DirectML profile:
```powershell
uv pip uninstall onnxruntime onnxruntime-gpu onnxruntime-directml
uv pip install -r requirements-amd.txt
```
On a CPU-only machine, use:
```powershell
uv pip uninstall onnxruntime onnxruntime-gpu onnxruntime-directml
uv pip install -r requirements.txt
```
The NVIDIA profile installs ONNX Runtime with matching CUDA and cuDNN libraries;
the AMD profile uses DirectML and requires a compatible DirectX 12 graphics card.
The app chooses a usable GPU by default and retries ONNX model initialization on
CPU if the selected GPU provider fails. You can disable GPU use in Settings.
Run the commands for your chosen profile again after `git pull`. Copy the source
to a new machine and create a new `.venv` there; Python environments and GPU
drivers are machine-specific.

The original Comic Translate repository is configured as the `upstream` remote. Review upstream fixes before applying them because Moxzk intentionally differs from the original project:

```bash
git fetch upstream
git log --oneline HEAD..upstream/main
git cherry-pick <commit-hash>
```

## Usage
In the moxzk directory, run
```powershell
.venv\Scripts\python.exe moxzk.py
```
This will launch the GUI

### Tips
* CBR/RAR extraction requires WinRAR or 7-Zip. Add its installation folder (for example, `C:\Program Files\WinRAR`) to `PATH`. If no supported extraction tool is available, you may get the error:
```bash
raise RarCannotExec("Cannot find working tool")
```
In that case, follow the [Windows PATH instructions](https://www.windowsdigitals.com/add-folder-to-path-environment-variable-in-windows-11-10/).

* Make sure the selected Font supports characters of the target language
* v2.0 introduces a Manual Mode. When you run into issues with Automatic Mode (No text detected, Incorrect OCR, Insufficient Cleaning etc), you are now able to make corrections. Simply Undo the Image and toggle Manual Mode.
* In Automatic Mode, Once an Image has been processed, it is loaded in the Viewer or stored to be loaded on switch so you can keep reading in the app as the other Images are being translated.
* Ctrl + Mouse Wheel to Zoom otherwise Vertical Scrolling
* The Usual Trackpad Gestures work for viewing the Image
* Right, Left Keys to Navigate Between Images

## How it works
### Speech Bubble Detection and Text Segmentation
[bubble-and-text-detector](https://huggingface.co/ogkalu/comic-text-and-bubble-detector). RT-DETR-v2 model trained on 11k images of comics (Manga, Webtoons, Western).
Algorithmic segmentation based on the boxes provided from the detection model.

<img src="https://i.imgur.com/TlzVH3j.jpg" width="49%"> <img src="https://i.imgur.com/h18XrYT.jpg" width="49%"> 

### OCR
By Default:
* [manga-ocr](https://github.com/kha-white/manga-ocr) for Japanese
* [Pororo](https://github.com/yunwoong7/korean_ocr_using_pororo) for Korean 
* [PPOCRv5](https://www.paddleocr.ai/main/en/version3.x/algorithm/PP-OCRv5/PP-OCRv5.html) for Everything Else

Optional:

These can be used for any of the supported languages.

* Gemini 2.0 Flash
* Microsoft Azure Vision

### Inpainting
To remove the segmented text
* A [Manga/Anime finetuned](https://huggingface.co/dreMaz/AnimeMangaInpainting) [lama](https://github.com/advimman/lama) checkpoint. Implementation courtsey of [lama-cleaner](https://github.com/Sanster/lama-cleaner)
* [AOT-GAN](https://arxiv.org/abs/2104.01431) based model by [zyddnys](https://github.com/zyddnys)

<img src="https://i.imgur.com/cVVGVXp.jpg" width="49%"> <img src="https://i.imgur.com/bLkPyqG.jpg" width="49%">

### Translation
Currently, this supports using GPT-4.1, Claude-4.5, 
Gemini-2.5.

All LLMs are fed the entire page text to aid translations. 
There is also the Option to provide the Image itself for further context. 

### Project terminology and story memory

In Settings > LLMs, **Project translation context** keeps terminology and story notes
inside the `.mxpr` project. Add one glossary entry per line, for example
`Sakura -> ซากุระ # character name`. Only terms found in the current page's source
text are sent to the LLM. Duplicate or incomplete entries are flagged before
translation. The nearby-page context also applies to manual translation and
webtoon processing.

**Summarize translated pages automatically** is optional. It makes one additional
text-only LLM request per translated page and maintains an editable story memory
for later pages. It is off by default. Clear automatic memory to rebuild it when
retranslating earlier pages. Non-LLM translators ignore story memory and glossary.

### Text Rendering
Wrapped text in bounding boxes obtained from bubbles and text.

When automatic text fitting reaches the minimum font size and still cannot fit
the text inside the detected area, the editor shows an orange exclamation mark
on that text item. This review marker is excluded from saved images.

The line spacing control beside the font size has arrow buttons, accepts typed values
below 1.0, and responds to the mouse wheel. A value of 1.0 is the standard spacing.

In Settings > Text Rendering, enable **เลือกฟอนต์ตามรูปแบบคำพูดอัตโนมัติ** to let an LLM
return a lettering role with each translation in the same request. The four presets
are normal dialogue, soft voice, thought/narration, and shout. Shouting is selected
only for clearly loud speech, regardless of whether the character is angry or excited.
The adjacent button edits each role's font. A manually selected font on a text box takes
priority and is saved with the project; **ใช้ฟอนต์อัตโนมัติ** restores the preset for
that box. Non-LLM translators and uncertain delivery use the normal preset, which
starts with the existing default font. A preset font without Thai glyphs falls back
to the selected base font.

Direct Ollama Cloud offers the six model names shown in the account's Free usage
credits list as suggestions. The list is still refreshed from the connected account.
When using Ollama on this computer, Moxzk starts the local Ollama service automatically
if it is stopped, then retries the model request. Cloud and remote connections are
never started as local processes.

## Acknowledgements

* [https://github.com/Sanster/lama-cleaner](https://github.com/Sanster/lama-cleaner)
* [https://huggingface.co/dreMaz](https://huggingface.co/dreMaz)
* [https://github.com/yunwoong7/korean_ocr_using_pororo](https://github.com/yunwoong7/korean_ocr_using_pororo)
* [https://github.com/kha-white/manga-ocr](https://github.com/kha-white/manga-ocr)
* [https://github.com/JaidedAI/EasyOCR](https://github.com/JaidedAI/EasyOCR)
* [https://github.com/PaddlePaddle/PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)
* [https://github.com/RapidAI/RapidOCR](https://github.com/RapidAI/RapidOCR)
* [https://github.com/phenom-films/dayu_widgets](https://github.com/phenom-films/dayu_widgets)
