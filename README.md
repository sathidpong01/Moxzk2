# Moxzk

Moxzk is a personal Windows application for translating and editing comics, manga, and webtoons. It is based on [Comic Translate](https://github.com/ogkalu2/comic-translate), but its features and interface follow the owner's own workflow. The interface targets English and Thai. This repository is not a cross-platform public distribution of the upstream project.

## Direction

There is no fixed feature roadmap. Features can be added, changed, or removed when the owner's workflow calls for it. [AGENTS.md](AGENTS.md) records the principles for making those changes; [CONTEXT.md](CONTEXT.md) records the core domain terminology used in the code.

## What it does

- Import images, PDFs, EPUBs, and comic book archives.
- Detect text, run OCR, remove original lettering, translate, and render translated text on the page.
- Use automatic processing or make corrections manually in the editor.
- Save editable projects as `.mxpr` files and export finished pages or chapters.
- Use local translation with Ollama or configured online services. Some OCR and translation options require separate models, credentials, or downloads.

## Install on Windows

### Installer

Run an appropriate `release/Moxzk-Setup-<version>.exe` from this checkout. The installer includes the application and its Python runtime. OCR and inpainting models may download on first use. Ollama is installed separately if you choose local model translation. NVIDIA CUDA and cuDNN libraries are downloaded when you enable GPU in Settings > Tools on a compatible system.

To build an installer, install PyInstaller in `.venv` and Inno Setup 6, then run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\packaging\build.ps1 -Version 2.8.12
```

The build script runs a bundle smoke check and places the installer in `release/`. Set `-Version` to the version being packaged.

### From source

Install Python 3.12, Git, and [uv](https://docs.astral.sh/uv/getting-started/installation/). Then:

```powershell
git clone https://github.com/sathidpong01/Moxzk2 Moxzk
cd Moxzk
uv venv --python 3.12
```

Install one runtime profile:

```powershell
# NVIDIA GPU
uv pip install -r requirements-gpu.txt

# AMD GPU / DirectML
uv pip install -r requirements-amd.txt

# CPU only
uv pip install -r requirements.txt
```

Run only the command for your chosen profile. If you switch profiles later, remove the other `onnxruntime` packages first. Run the selected install command again after updating the checkout.

Launch the app with:

```powershell
.venv\Scripts\python.exe moxzk.py
```

## Everyday use

Import pages or an existing `.mxpr` project, select the processing options, and use Automatic mode to process pages. Use Manual mode to correct detection, OCR, cleaning, translation, or lettering. After correcting text regions, switch to Automatic and select **Use existing text regions** before **Translate All** to continue from those regions; pages without regions are detected automatically. Save the project to keep editable work; export images or chapters when ready.

Drag supported page files from Windows Explorer into the page list to insert them between existing pages. A blue line shows the insertion point while dragging; drop above or below a page to choose its order. Dragging pages already in the list changes their order. Select pages in the list and press Delete to remove them from the project. When Windows OneOCR is selected, the recognized lines within a text region follow their positions on the image.

To add missed text to an already translated page, draw its region in Manual mode, then use Recognize, Translate, Segment, Clean, and Render. Segment keeps existing text objects and prepares the newly added regions for cleaning.

Use the right-side **Search** tab (or Ctrl+F) to find translated text across all images and replace one or all matches. The **Text layers** tab lists text objects under each image. Drag objects within an image to change their front-to-back order; click one to jump to it. Use **Add text** at the top of the **Tools** tab to place text manually near the center of the visible area of the current image. The new text can be moved and edited like other text objects. Layer order and manual text are saved in `.mxpr` projects. Layer dragging and manual text creation are available in regular page mode.

CBR/RAR extraction may require WinRAR or 7-Zip on `PATH`. For translated text, choose a font that includes the target language's glyphs. Use Ctrl + mouse wheel to zoom and the left and right arrow keys to move between pages. Hold Space while dragging the canvas to pan temporarily; releasing it returns to the previous tool. Space still inserts a space while editing a text object.

Click the existing text or outline color swatch to open a compact picker beside it. Mix a color, enter HEX/RGB, or choose a basic or recently applied color, then click **Apply**. **Pick color from page** hides the picker temporarily: click artwork or a cleaned image patch to sample its color and return to the picker. Sampling excludes text, selection borders, and mask overlays. Press Esc during sampling to return without picking; press Esc in the picker, click outside it, or choose **Cancel** to leave the text unchanged. Colors are applied only after confirmation, and sampling preserves the active tool and selection.

Brush, Repair, and Eraser sizes are diameters in image pixels. Their cursor circles follow the actual canvas zoom, including fit-to-page and restored views. A 14 px brush therefore covers 14 image pixels and shows a 7 px circle at 50% zoom. Changing the brush size affects new strokes; existing strokes retain their widths when used for cleaning.

## Project terminology and story memory

In Settings > LLMs, **Project translation context** keeps terminology and story notes
inside the `.mxpr` project. Add one glossary entry per line, for example
`Sakura -> ซากุระ # character name`. Only terms found in the current page's source
text are sent to the LLM. Duplicate or incomplete entries are flagged before
translation. The nearby-page context also applies to manual translation and
webtoon processing.

**Provide Image as Input to AI** in Settings > LLMs adds the page image to a supported AI translation request after Moxzk has detected and recognized the text. It gives the translator visual context, but does not rerun OCR or automatically correct recognized text. The setting is off by default, and a model without image support receives text only.

When translating with an Ollama vision model, this option also supplies the text
box positions and a labelled image of enlarged text crops in the same translation
request. The model can use the visible lettering to resolve OCR typos and the
full page to distinguish dialogue from thoughts and narration. This does not
change the saved OCR. Thai translation instructions preserve speaker perspective,
avoid unsupported gender or relationship assumptions, and favor natural phrasing
over literal idioms. Single-box translation also uses the other source dialogue
on that page as context without changing the other translations. These aids do
not guarantee that the model reads or interprets every line correctly.

For pages where OCR looks wrong, open the **OCR review** tab and choose **Read this page with Ollama**. Moxzk sends the original page and its current text boxes to the configured Ollama vision model. **Check selected text** sends a closer crop of one selected box. Compare the suggested readings with the current OCR, then accept individual corrections or all differences; accepting changes the source text and supports Undo. Use **Translate corrected text** to update only the accepted blocks. Possible missing text appears in the list; select an entry and choose **Add missing text** to create a movable text object, then translate it. OCR review is available in page view and runs only when requested, independently of **Provide Image as Input to AI**.

**Keep source-backed memory and review batch translations automatically** is
enabled for new projects. Existing projects retain their saved choice. Memory
is extracted from source text, without sending images or treating a translated
particle as evidence of gender. It records short observations with source quotes
and page references after every four pages with text, and flushes the remaining
pages at the end of a batch. Each checkpoint preserves earlier observations;
new scene summaries do not replace character or relationship history. Complete
evidence stays in the project; requests select relevant original source quotes when needed
to fit the context budget. Non-LLM translators ignore this feature.

At the end of a batch, an additional text-only review uses the available evidence
to correct earlier AI translations, including gender particles, pronouns and
speaker roles, and updates their text layout. It keeps manually edited text and
formatting. Text with custom inline formatting is left for manual review. This
adds translation requests and takes extra time. The previous
AI translation is retained on the block. A failed review keeps completed work
and can be retried with **Review earlier translations** in **Story context**.

Use **Story notes** for confirmed corrections and voice preferences; generated
memory is shown read-only. **Rebuild memory** extracts evidence again from saved
source text in groups of four pages without changing translations; failed or
cancelled rebuilds leave previous memory intact. Editing OCR invalidates the
observations based on that source. For old projects without AI draft ownership
records, use **Retranslate selected pages** explicitly before retrospective
review; unknown or manually edited text is not overwritten automatically.

## Text rendering

Translated text is rendered inside the detected text areas.

When automatic text fitting reaches the minimum font size and still cannot fit
the text inside the detected area, the editor shows an orange exclamation mark
on that text item. This review marker is excluded from saved images.

The font size field updates while dragging a horizontal text frame to resize it.
Type a size or use its arrows or mouse wheel to change it by 1 point.

Select text and use **Rotation** in Typography to type an angle in degrees,
or use its arrows or mouse wheel to change it by 1 degree. Positive angles rotate
clockwise; set 0 to straighten the text. With several text objects selected, the
angle applies to all of them. The field also follows dragging the rotation handle
and Undo/Redo. Rotation is preserved when saving and reopening a project.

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

## Ollama connections

Direct Ollama Cloud offers the six model names shown in the account's Free usage
credits list as suggestions. The list is still refreshed from the connected account.
When using Ollama on this computer, Moxzk starts the local Ollama service automatically
if it is stopped, then retries the model request. Cloud and remote connections are
never started as local processes.

## Origin and credits

Moxzk is derived from [Comic Translate](https://github.com/ogkalu2/comic-translate). The `upstream` Git remote points to that project; review upstream changes before applying them because Moxzk's behavior and priorities differ.

The application also uses work from [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR), [RapidOCR](https://github.com/RapidAI/RapidOCR), [manga-ocr](https://github.com/kha-white/manga-ocr), [Pororo OCR](https://github.com/yunwoong7/korean_ocr_using_pororo), [lama-cleaner](https://github.com/Sanster/lama-cleaner), and [dayu_widgets](https://github.com/phenom-films/dayu_widgets), among other dependencies. See [LICENSE](LICENSE) and dependency files for repository and package details.
