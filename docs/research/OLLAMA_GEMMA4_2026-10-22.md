# Ollama / Gemma 4 31B Cloud — applicability to Moxzk

Checked 22 October 2026, before resuming the Python optimization acceptance run.
Research only: no Ollama installation, dependency upgrade or model switch.

## Verified installation and release status

- Local CLI and `GET http://127.0.0.1:11434/api/version`: **0.40.8**.
- Official GitHub releases API confirms stable **v0.40.8**, published 21 October 2026 16:20:30 UTC; newer **v0.40.9-rc1** is explicitly a prerelease, published 22 October 01:33:10 UTC. Search snippets initially showed stale release labels; use the exact tagged release and API metadata.
- Installed Python `ollama` client: **0.6.2**. The separate PyPI JSON lookup timed out during TLS handshake; no latest-SDK version is asserted and nothing was installed.
- [v0.40.8](https://github.com/ollama/ollama/releases/tag/v0.40.8) primarily adds Flint, initially macOS. [v0.40.9-rc1](https://github.com/ollama/ollama/releases/tag/v0.40.9-rc1) lists a llama.cpp update. Neither release note establishes faster Gemma cloud inference for this Windows app. Stay on the installed stable release for the current acceptance baseline.

## Model metadata checked through the actual local gateway

`POST /api/show` for **gemma4:31b-cloud** reports capabilities `completion`, `thinking`, `tools`, `vision`; `thinking.values=[false,true]`, `thinking.default=false`; BF16 Gemma 4. `/api/tags` reports `context_length=262144`. No owner prompts or credentials were captured.

The [Ollama model page](https://ollama.com/library/gemma4:31b-cloud) lists 256K context. The [Google model card](https://ai.google.dev/gemma/docs/core/model_card_4) specifies text/image input for the 31B model, multilingual/document/OCR capabilities, native system roles and function calling. Audio belongs to other family variants, not 31B. These are capability descriptions, not proof of accurate Thai comic translation, speech attribution or OCR on the owner's pages.

## Findings that affect our implementation

| Finding | Current Moxzk behavior | Appropriate action |
|---|---|---|
| [Cloud structured outputs are currently unsupported](https://docs.ollama.com/capabilities/structured-outputs). A schema in `format` is not a cloud-side guarantee. | Translation and source-fact extraction send schemas, then validate exact IDs, fields, language and evidence locally. Translation already tolerates surrounding prose while requiring a complete valid object. | Keep strict local validation and atomic application. Explicitly include the output contract/examples in prompts where needed; measure rejection categories before modifying parsers. A valid sample is not proof of constrained decoding. |
| [Thinking controls are discoverable through `/api/show`](https://docs.ollama.com/capabilities/thinking). | All existing Ollama calls explicitly use `think=False`. The selected cloud model reports false as default. | Retain fast non-thinking translation. Consider an A/B quality/latency test with `think=True` only for ambiguous Story review; no blanket switch or invented low/medium/high levels for this model. |
| [Cloud models use their maximum context by default](https://docs.ollama.com/context-length). | `OllamaConfig.num_ctx` defaults to 8192 and is also used locally for character-budget chunking and nearby-context limits. | Separate an application's request budget from the model's advertised context. The current application can split conservatively despite the larger cloud window. Measure moderately larger budgets before sending a chapter wholesale; more input can cost time/tokens and does not guarantee better attribution. |
| [Vision API accepts an images array](https://docs.ollama.com/capabilities/vision). | Ollama translation already detects image support and can supply page/detail images; the app has an OCR review path. | Prefer image-assisted review for ambiguous balloons/speaker cues or small text, using bounded labelled crops. Keep OneOCR as the measured fast primary OCR until a real quality/time comparison justifies a change. |
| [v0.40.7 cancels remote inference when its client disconnects](https://github.com/ollama/ollama/releases/tag/v0.40.7). | The app's cancel flag stops subsequent requests/application, but a synchronous in-flight HTTP call can remain open. Cancelling OneOCR is separate. | A future focused cancel improvement must close/cancel the active request, not merely set a flag. Verify server cancellation, safe retry and unchanged project data; the installed daemon alone cannot make the current synchronous client instant-cancellable. |
| [API usage includes `prompt_eval_cached_count`](https://docs.ollama.com/api/usage). | Workflow profiling captures input/output counts but not this cache counter. | Record the counter when supplied and distinguish request reuse from provider prompt-cache reuse; null is unavailable, not a cache hit or zero. Keep stable prompt prefixes where practical. Do not assume control of cloud cache retention through local `keep_alive`. |

The two observed retries in `build/python-workflow/optimization-desktop-02/pipeline.log` were complete-ID responses rejected for **wrong target language**, not demonstrated schema-shape failures. Cloud schema limitations must not be presented as the proven cause of those two retries. The existing first-request Thai source-script instruction now addresses that diagnosed symptom; post-change whole-chapter acceptance remains pending.

## Small actual API check

Two serialized synthetic requests used only **gemma4:31b-cloud**, translating one fixed English word into the same JSON shape. No owner image, project or preferences were used/written. Both responses passed the requested JSON contract:

| Requested thinking | Thinking output length | Server total duration | Output tokens |
|---|---:|---:|---:|
| false | 0 characters | 0.290 s | 6 |
| true | 263 characters | 1.026 s | 85 |

Both included `prompt_eval_cached_count=0`; `load_duration` and `eval_duration` were absent. Raw redacted metrics, without reasoning or response text, are in ignored `build/ollama-research-2026-10-22/synthetic-probes.json`. Two tiny requests demonstrate availability only; they do not benchmark comic quality, schema enforcement, long context or thinking's usefulness.

## Recommendation before continuing the existing plan

Keep **Ollama 0.40.8 + gemma4:31b-cloud**, OneOCR and the current strict validators. Finish the existing correctness/whole-chapter acceptance before adding options. Record cloud-specific schema assumptions, model metadata and available cache metrics in that evidence. Treat larger context, selective thinking and active HTTP cancellation as separate measured changes, not presumed speedups. Do not pull other models or upgrade to an RC for this task.

No whole-chapter AI run, image-quality A/B, long-context stress or transport-disconnect cancellation test was performed as part of this research.
