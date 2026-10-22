# Modern Ollama integration — 22 October 2026

Implementation follows the [installed-version research](../research/OLLAMA_GEMMA4_2026-10-22.md) and [source notes](../research/OLLAMA_GEMMA4_2026-10-22_SOURCES.md). Runtime stays Ollama 0.40.8 with Python SDK 0.6.2. No installation, model switch, new provider, settings option, or save-format change.

## Provider boundary and request behavior

`show_model()` now preserves the raw `/api/show` response using the SDK's public HTTPX response-hook option. This matters because SDK 0.6.2 discards unknown fields such as `thinking`; it also exposes `model_info` through its `modelinfo` field alias. The adapter returns capabilities, thinking metadata and advertised context length when supplied. Missing context/thinking stays unknown. No extra inference or model listing is needed for discovery.

For the current model, discovered `[false,true]` permits the existing explicit `think=False`. When a model advertises values without boolean false, the request omits the unsupported control and uses that model's default. No named thinking levels are invented and no thinking option is added to the UI.

Cloud behavior applies both to cloud mode and to names ending in `-cloud` through the local gateway. The existing `num_ctx` value (normally 8192) still bounds application chunking and nearby context. Cloud inference omits the local-runner `num_ctx` option, leaving server-managed context in place. Discovering a 262144-token model window does not enlarge the application's request budget.

Cloud structured requests explicitly include their JSON schema in the prompt because cloud constrained decoding is unsupported. Translation, fact extraction and correction suggestions retain their existing `format` argument and strict local validators. Exact IDs, complete translation before mutation, source quotes, emotion payloads and target-language rejection remain in force. No retry count was increased.

## Active cancellation

`OllamaTranslation.begin_operation(cancel_check=None)` binds the current operation and invalidates an older operation. `cancel()` invalidates its generation and cancels the active request. Public model calls preserve their captured generation through retries and check it before returning or applying results; translation still has one final mutation point. `close()` cancels and closes the engine-owned sync metadata client when evicted.

Each real inference uses an isolated official `AsyncClient` inside the existing background worker. Cancelling its asyncio task closes that request's HTTP connection through the async context manager. This avoids closing a shared sync client or reaching into SDK/HTTPX socket internals. Repeated cancellation is idempotent at the request boundary so it cannot repeatedly interrupt async connection cleanup. Injected offline clients retain their ordinary `chat()` path for contract tests.

`OllamaCancelled` is both an `OllamaProviderError` and an `InterruptedError`; existing provider handlers preserve it and the pipeline can count cancellation separately from failure. Controller/factory integration is maintained by the main implementation task, outside these two provider modules.

The actual network boundary is `OllamaRequest.chat()`, including when the real SDK uses its async implementation. Its `usage` and the engine's successful `last_usage` preserve available token/timing fields, including raw `prompt_eval_cached_count`, before SDK response parsing drops unknown fields. An absent counter remains `None`; zero remains zero. These records do not contain prompts, credentials, translations or thinking text.

## Offline verification

Command:

```powershell
.venv/Scripts/python.exe -m pytest tests/test_ollama_modern.py tests/test_ollama_provider.py tests/test_ollama_translation.py tests/test_ollama_retry_diagnostics.py tests/test_emotion_fonts.py tests/test_translation_factory_ollama.py tests/test_ollama_ocr_review.py tests/test_ocr_review_recovery.py -q
```

Result: **99 passed**, 19.94 seconds; one existing `QFontDatabase()` deprecation warning from `app/ui/main_window/tools.py`.

The new synthetic loopback HTTP server uses the installed SDK rather than a fake transport. It confirms that:

- actual `/api/show` thinking/context/capability metadata survives SDK parsing;
- cancellation returns the worker within a two-second join bound and the server observes EOF on the inference connection;
- a separate caller can still use the shared sync client after cancellation;
- the engine can begin another successful operation;
- optional raw cache counters distinguish missing, zero and a nonzero value.

Other tests cover conservative cloud budgets, explicit prompt schemas, unsupported thinking controls, missing metadata, cancellation before dispatch, no retries or text mutation after cancellation, rejection of an old result even after a new operation begins, and engine eviction cleanup. Existing structured-output, source-fact, emotion and OCR-review regressions remain green.

These offline tests did not call a live model or touch owner images/preferences. They prove client-side transport disconnect and result guards, not the exact time hosted GPU work or billing stops. Subsequent serialized [live acceptance](PYTHON_OPTIMIZATION_RESULTS_2026-10-22.md) covers the whole chapter, ten repeated batches, cached-token counters and active cancel/retry; translation quality still needs human judgment.

## Follow-up: reproducible cloud JSON syntax rejection

The main task's live page-4 diagnostic reproduced complete-looking output with a malformed property delimiter: the closing key quote/colon was missing before translated text. Repeating the existing generic JSON instruction did not recover it. This is an `invalid_json` syntax failure, separate from the previously diagnosed target-language failures. Private response bodies remain in ignored build evidence and are not included here or in tests.

The request now explicitly requires unchanged double-quoted property names, a closing quote followed by a colon, quoted string values with escaped quotes/line breaks, and commas between properties. It says not to merge block keys with translated text. Cloud structured requests receive this instruction on their first attempt; an `invalid_json` retry also identifies the syntax rejection and repeats the concrete punctuation requirement. No empty translation template is supplied.

The parser is unchanged: it never invents a missing quote/colon or salvages partial translations. A synthetic two-ID malformed fixture is rejected on all four attempts and preserves both existing manual translations. A second fixture verifies the targeted retry instruction and recovery when the provider returns valid JSON. Focused follow-up verification: **52 passed**, 3.45 seconds (`test_ollama_modern.py`, `test_ollama_translation.py`, `test_ollama_retry_diagnostics.py`). The subsequent complete live run accepted 94/95 translation/review chunks on the first attempt and one on the second, with no exhausted retries. This is a request-side fix and a measured sample, not proof that cloud output is constrained.
