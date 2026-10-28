# Ollama Cloud API investigation — 28 October 2026

## Answer

Moxzk defaults to local Ollama, but already implements direct Ollama Cloud with an API key. The requested workflow is supported by Ollama itself: direct hosted inference needs neither the Ollama application nor a local server. Making this the main onboarding path is a focused settings/UX change plus cloud contract checks, rather than a new translation provider.

This investigation changes documentation only. Existing user settings and projects remain untouched.

## Verified official API behavior

- Direct native requests go to `https://ollama.com/api/chat`; the Python SDK should receive host `https://ollama.com` because it supplies endpoint paths. Authentication is `Authorization: Bearer <key>`. Keys can be created/revoked in account settings. No local installation or local sign-in is needed for this path. [Authentication](https://docs.ollama.com/api/authentication), [official Python client](https://github.com/ollama/ollama-python).
- Cloud models can be discovered with `GET https://ollama.com/api/tags`. Use its exact returned identifiers, for example `gemma4:31b`, rather than assuming CLI cloud suffixes. No model download is required. [Cloud guide](https://docs.ollama.com/cloud).
- The cloud currently does **not support structured outputs**, according to the dedicated capability guide. The generic chat reference accepting `format="json"` or a schema is not proof of cloud enforcement. JSON instructions plus response validation/retry are still needed; cloud requests should not rely on schema-constrained generation. [Structured Outputs](https://docs.ollama.com/capabilities/structured-outputs), [Chat](https://docs.ollama.com/api/chat).
- Thinking settings are model dependent. `/api/show` exposes `thinking.values` and `thinking.default`; string levels must match metadata, and `false` is valid only when supported. The answer belongs to `message.content`, separate from `message.thinking`. [Thinking](https://docs.ollama.com/capabilities/thinking).
- Vision requires a vision-capable model. REST messages carry base64 images; the Python SDK supports raw bytes. Enabling image input sends page image content to the hosted model. [Vision](https://docs.ollama.com/capabilities/vision).
- Cloud context is set to each model's maximum by default. A local context-size control should not promise to configure cloud hardware; an application chunk budget may remain separate. [Context length](https://docs.ollama.com/context-length).
- The current pricing page advertises token-based cloud usage credits, with PAYG and subscription tiers. Its zero subscription price is not free inference. Avoid describing a fixed model allowlist as free. Exact model availability, prices, and account access can change. [Pricing](https://ollama.com/pricing).
- Documented failures include HTTP 429 for rate limits and 502 for unreachable cloud models. These merit useful UI messages in a cloud-first flow. [Errors](https://docs.ollama.com/api/errors).
- Usage responses provide input/output token counts, cached prompt tokens, and generation timings in nanoseconds. These can support future measured acceptance; this investigation does not establish translation speed or cost per chapter. [Usage](https://docs.ollama.com/api/usage).

## Read-only endpoint check

On 28 October 2026, Python standard-library HTTPS requests without credentials returned:

| Request | Result |
| --- | --- |
| `GET https://ollama.com/api/tags` | HTTP 200; 23 model identifiers, including `gemma4:31b`, `gpt-oss:120b`, and `gpt-oss:20b` |
| `POST https://ollama.com/api/show` with `{"model":"gemma4:31b"}` | HTTP 200; capabilities `completion`, `thinking`, `tools`, `vision`; thinking values `[false,true]`, default `false` |

These are observations of public discovery/metadata endpoints, not an inference/authentication test or a guarantee that discovery will always be anonymous. No API key was read or sent; no generation request was made.

## Current Moxzk implementation

Source inspected in this checkout:

| Area | Existing behavior | Implication |
| --- | --- | --- |
| `modules/translation/llm/ollama_provider.py` | `OllamaConfig` defaults to `local`; `cloud` fixes host to `https://ollama.com`; stored key or `OLLAMA_API_KEY` supplies Bearer auth in sync and async clients | Direct API infrastructure already exists |
| Same provider | Only `local` connection failures can start `ollama serve` | Direct cloud does not require the executable |
| `app/ui/settings/llms_page.py` | Connection choices include This computer, Direct Ollama Cloud, Remote Ollama; password field accepts API key | Current UI can configure the requested workflow, but leads with local |
| Same settings UI | Model discovery requires both list and selected-model metadata; contains `FREE_CLOUD_MODELS` | A metadata failure can fail refresh; free naming should be checked against current commercial terms |
| `app/ui/settings/settings_page.py` | API key uses OS keyring; `get_llm_settings` excludes `api_key` | Preserve credential handling while changing onboarding |
| `modules/translation/llm/ollama.py` | Cloud `_chat` removes `num_ctx` and appends schema instructions, but still passes `format=schema`; uses model thinking metadata | Already has some cloud adaptation; must not claim constrained cloud JSON |
| `modules/ocr/ollama_review.py` | Uses direct `client.chat` with schema, `num_ctx`, and `think=False` | OCR review does not share translation's cloud adaptations |
| `README.md` | Documents connections briefly | Needs clearer no-install setup if cloud becomes primary |

## Smallest coherent implementation direction

1. Lead new-user setup with Direct Ollama Cloud, API key entry, model refresh/selection, then translation. Keep local and remote modes available; preserve existing saved choices instead of silently switching users.
2. Make the API key requirement and no-install behavior explicit. Reuse OS keyring and the existing provider; no new dependency or provider abstraction is justified.
3. Align translation and OCR review with verified cloud capability behavior: explicit JSON prompt, validate returned identities/types, retain partial-result protections, and use supported thinking controls. Investigate whether the hosted service rejects or ignores `format`; do not infer enforcement from a successful request.
4. Improve account/rate-limit/service-error messages; remove unsupported free-model claims. Prefer discovered models over a hard-coded commercial entitlement list.
5. Validate with a mock/loopback cloud-host contract first, then one authenticated text translation and one vision OCR-review request on a machine without Ollama. Record end-to-end time and usage before claiming performance.

## Existing contract tests

The parent investigation ran `.venv/Scripts/python.exe -m pytest tests/test_ollama_provider.py tests/test_ollama_modern.py tests/test_ollama_translation.py tests/test_translation_factory_ollama.py -q`: **42 passed in 5.99 seconds**. This is existing automated coverage, not authenticated cloud or real GUI acceptance.

## Remaining uncertainty

No authenticated inference, actual account entitlement, paid usage, packaged clean-machine run, or human Thai translation-quality check was performed here. In particular, the docs establish that cloud structured outputs are unsupported but do not establish whether `format` is rejected or silently ignored for every hosted model. No universal cloud image-size/output-token/concurrency limit should be inferred from generic local examples or the separate System One endpoint.
