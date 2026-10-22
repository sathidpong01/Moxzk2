# Ollama structured-output diagnosis — 22 October 2026

S5 offline work adds rejection evidence; **no live retry reduction has been measured**. The earlier workflow sample logged two retries without response shape or reason, so it cannot establish whether JSON, IDs, target language or emotion caused those retries. No provider response containing owner dialogue was saved as a fixture.

## Scope and behavior

The shared Ollama translation path now logs fixed rejection categories and numeric counts: attempt/limit, expected keys, returned keys, missing keys and unexpected keys. Undecodable responses use `None` for unavailable counts, rather than claiming zero keys. Categories distinguish invalid JSON, empty response, missing IDs, unexpected IDs, both ID failures, value types, emotion payload and wrong target language. An unexpected response envelope uses `response_shape`. The final failed attempt is logged too. Acceptance is logged at INFO with attempt and counts, allowing first-attempt acceptance to be counted when INFO logging is enabled. No prompt, source/translated values, returned key names, credentials, host or model response is included in these records.

Source callers were traced through `OllamaTranslation.translate`, inherited `BaseLLMTranslation` review methods and `emotion_response.apply_response`. No caller, preferences, save format or application UI changes were needed. All chunks must still validate before any block translation/emotion is applied. Four total translation attempts remain the limit; provider/network errors still fail immediately through the existing mapping.

One independently reproduced validator gap was corrected: the requested emotion object requires exactly `text` and `emotion`, with a string text and a known lettering role. The previous parser accepted objects with missing emotion, unknown emotion or extra fields. Extracting the baseline parser from Git HEAD into an offline AST harness reproduced acceptance of all three invalid shapes; the new regression fixtures reject them through all four attempts without changing existing block values. Plain string fallback (normal emotion) remains an intentional compatibility shape, as do surrounding prose/Markdown and repeated complete JSON objects. Generic providers' emotion normalization is unchanged.

This is stricter validation, **not a claimed explanation or cure for the historical retries**. Prompt/schema changes beyond the existing contract are deferred until a live rejection provides evidence. Thai validation retains the existing CJK-fragment check; it is not a general language classifier.

## Verification

Synthetic fixtures in `tests/test_ollama_retry_diagnostics.py` cover truncated JSON, missing/extra/replaced IDs, invalid value type, CJK contamination, empty response, malformed emotion objects, supported wrapped/string payloads, diagnostics without content leakage, and failure in a later real mocked chunk preserving all previous translations/emotions. Fixtures contain no owner dialogue. Existing translation, emotion, provider and factory tests also pass.

```powershell
.venv/Scripts/python.exe -m pytest tests/test_ollama_retry_diagnostics.py tests/test_ollama_translation.py tests/test_emotion_fonts.py tests/test_ollama_provider.py tests/test_translation_factory_ollama.py -q
```

Result: **46 passed in 0.94 s**. Offline only; no live model, GPU measurement, owner fixture or preferences writes. The first baseline AST harness invocation failed because Windows selected CP874 for Git's UTF-8 source; explicitly decoding UTF-8 fixed the harness before confirming the three accepted invalid shapes.

## Live acceptance still required

Run the serialized whole-flow lane with the owner's chosen Ollama `gemma4:31b-cloud`, English → Thai, with INFO captured for this module. Report each page/chunk's accepted attempt, first-attempt accepted chunks / all attempted chunks (including exhausted failures), total provider requests and client elapsed time. Keep Story request counts separate from translation acceptance, and include failed/slower runs. Compare repeated runs of the same copied multi-page input; do not infer a speedup from a single favorable run. A rejected attempt's category/counts can guide a synthetic fixture for any subsequent demonstrated prompt or parser correction. Never persist the full owner response merely to diagnose its shape.

Rollback: revert the Ollama parser/diagnostic change together with its focused fixtures. No project data or settings migration is involved.
