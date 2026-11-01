# Xiaomi-OCR-0 source check — 1 November 2026

**Follow-up:** [Official-checkpoint local inference](XIAOMI_OCR_0_LOCAL_RESULTS_2026-11-01.md) now supplies actual results for the owner's image. This source-check note records the earlier research stage.

Scope: source research for a comparison using the owner's one attached manga page. No model was installed or executed, and the image was not sent to any external service. No accuracy, speed, or memory measurement is claimed here.

## Model and published evidence

Xiaomi describes this as a unified 0.8B vision-language model derived from Qwen3.5-0.8B. Its advertised tasks are document parsing to Markdown, key information extraction to JSON, and OCR-oriented visual question answering. Whole-page and region parsing are separate paths. Region mode adds PaddlePaddle, PaddleX, and PP-DocLayoutV3. The README recommends whole-page mode for irregular layouts because incorrect region boundaries can lose context. Python 3.10+ is required. These facts establish possible execution paths, not quality on manga. [Official repository README](https://github.com/xiaomi-research/Xiaomi-OCR-0)

The report describes page-level training targets that include reading order, and region-level targets for recognition of individual crops. The paper's evaluation concerns document parsing, formulas, tables, historical scripts, VQA, and KIE. Its reported 96.83 OmniDocBench v1.6 score is an Overall composite, not a character accuracy percentage. I found no explicit Japanese/Traditional Chinese manga, speech-balloon, or mixed vertical-language evaluation in the inspected report. Absence of an evaluated manga result does not imply lack of recognition capability. [Technical report](https://arxiv.org/html/2609.36136v1)

The published document scores use the two-stage method: a separate layout detector finds regions, the VLM recognizes crops, and the pipeline assembles Markdown. A comparison against one-stage full-page inference must identify that difference. [Evaluation procedure](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/main/evaluation_pipeline/README.md)

The model card labels the license Apache-2.0 and the tensors BF16. Its human-written description calls the model 0.8B, while Hugging Face's tensor summary rounds total parameters to 0.9B; use the published model name rather than treating either as a runtime memory measurement. [Official model card](https://huggingface.co/xiaomi-research/Xiaomi-OCR-0)

## Interfaces relevant to Moxzk

Pinned source revision inspected via the GitHub tree API: `b1a9bb4c07060c453785e9151715ccda6b96f0b1`.

The MCP `ocr_image` page path returns a dictionary containing Markdown and usage, not positioned speech-balloon objects. Region mode gets boxes from the separate layout detector, crops them, and returns assembled Markdown plus region count. Its default document prompt asks for reading order. A text-crop prompt is simply “Extract the text in the image.” Thus a direct Moxzk integration needs its existing block identities/geometry retained; page-level text is not sufficient to replace a detector that supplies editable positions. This is a source-derived integration conclusion. [MCP implementation](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/b1a9bb4c07060c453785e9151715ccda6b96f0b1/skills/xiaomi-ocr/mcp_ocr_server.py)

The shared image preparation caps the longest edge at 2048 with aspect ratio preserved. For a 2037×2880 source, this is approximately 1448×2048. Testing original-size crops separately matters for small stylized characters; this is a proposed check, not evidence that full-page recognition fails. [Image preparation](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/b1a9bb4c07060c453785e9151715ccda6b96f0b1/evaluation_pipeline/cropping.py)

## Windows and memory limits

The project documents an experimental Ollama community BF16 GGUF package of approximately 1.8 GB including its vision projector. This is download size, not peak RAM or VRAM. Its seven-sample Apple Silicon alignment check reproduced five complete responses and differed on two formulas; upstream explicitly says this does not establish accuracy parity. A Linux/RTX 4090 smoke check proves functionality, not performance. [Ollama notes](https://github.com/xiaomi-research/Xiaomi-OCR-0/blob/main/OLLAMA.md)

There is a source/documentation inconsistency at the pinned revision: the Ollama notes describe backend-specific aligned raw generation, but the inspected MCP implementation has no `XIAOMI_OCR_BACKEND` switch and `_chat` posts to an OpenAI-compatible `/chat/completions` endpoint. The latter may still serve Ollama requests, but the claimed raw alignment path cannot be assumed from this file. Check the actual runtime and request before treating the documented integration as verified.

vLLM's official GPU installation instructions say it has no native Windows support and suggest WSL or community forks. [vLLM installation](https://docs.vllm.ai/en/latest/getting_started/installation/gpu/)

Ollama has a native Windows application and localhost API. That makes it a plausible Windows evaluation route; it does not prove this specific checkpoint's correctness or speed on the owner's hardware. [Ollama Windows documentation](https://docs.ollama.com/windows)

No peak-memory, latency, or Windows acceptance evidence was collected. A fair next test uses only this page, identical manually verified crops and transcripts, the same script-preservation policy, and separate recognition/position/order/missing-text scores. Full-page versus crop inference should be reported separately.
