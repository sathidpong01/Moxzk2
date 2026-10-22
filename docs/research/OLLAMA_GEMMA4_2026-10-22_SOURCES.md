# Ollama Gemma 4 cloud source check

Checked 2026-10-22 against official Ollama documentation, library pages, and source at `v0.40.8`. This is source research only: no inference requests, model changes, application changes, or provider benchmarks were performed.

## Confirmed API and model facts

- **Cloud structured outputs remain unsupported.** The capability guide explicitly excludes Ollama cloud, despite showing local Gemma 4 examples with `format`. Do not infer cloud support from the general chat/generate parameter tables. Prompted JSON needs application-side parsing and validation; schema-constrained cloud decoding cannot be assumed. [Structured outputs](https://docs.ollama.com/capabilities/structured-outputs)
- **Discover thinking controls rather than inventing levels.** `/api/show` returns `thinking.values` and `thinking.default`. `think` accepts booleans, null/default, or the exact model-defined string. Unsupported named levels fall back to the default; numbers are unsupported. Missing metadata is not proof of no thinking. Answers and thinking occupy separate fields. [Thinking](https://docs.ollama.com/capabilities/thinking)
- **The show-model example is not the actual cloud model's metadata.** Its Gemma 4 example lists `[false, true]`, default `true`, but describes an 8B model. Independently, the `v0.40.8` Gemma 4 renderer declares boolean controls with default `false`. This reinforces querying the selected endpoint/model rather than hardcoding either example default. [Show details](https://docs.ollama.com/api-reference/show-model-details), [versioned renderer](https://github.com/ollama/ollama/blob/v0.40.8/model/renderers/gemma4.go)
- **`gemma4:31b-cloud` is a 31B, 256K model with text/image input and text output.** The hosted REST example uses `https://ollama.com/api/chat`, model `gemma4:31b`; the local CLI uses `gemma4:31b-cloud`. Native system messages are supported. [Exact cloud model page](https://ollama.com/library/gemma4:31b-cloud)
- **Cloud context is already maximum by default.** The context guide distinguishes this from local context defaults, which depend on VRAM. Do not apply local-context tuning assumptions to cloud. [Context length](https://docs.ollama.com/context-length)
- **REST image input is base64 data in `images`.** SDK convenience support for paths/URLs is a client feature, not the REST wire format. [Vision guide](https://docs.ollama.com/capabilities/vision)

## Image detail: capability is not an exposed cloud control

The library describes visual-token budgets `70`, `140`, `280`, `560`, and `1120`, with higher budgets for OCR and small text. This describes model capability; it does not document a cloud request field. [Gemma 4 library](https://ollama.com/library/gemma4)

The merged September 2026 MLX change chooses image resolution dynamically and explicitly adds no API parameter. The versioned MLX implementation selects among those budgets. This is evidence about that local runner, not a guarantee about cloud preprocessing. No cloud image-budget parameter or effective cloud pixel ceiling was established in this check. Do not present the older claim that every current Ollama Gemma 4 runner is fixed at 280 as fact. [PR 18603](https://github.com/ollama/ollama/pull/18603), [versioned image preprocessing](https://github.com/ollama/ollama/blob/v0.40.8/mlxrunner/model/gemma4/process_image.go)

## Metrics and cancellation

The chat and generate references now document `prompt_eval_cached_count`, the number of prompt tokens read from cache, and define `prompt_eval_duration` as uncached-prompt evaluation time. The versioned Go API models the cached count as optional, so absence must remain unknown rather than automatically becoming zero. Record it when available; the docs do not guarantee a cache hit for a repeated application request. [Chat](https://docs.ollama.com/api/chat), [Generate](https://docs.ollama.com/api/generate), [versioned API types](https://github.com/ollama/ollama/blob/v0.40.8/api/types.go)

Remote chat/generate calls use the incoming HTTP request context. Ollama's versioned regression test checks upstream cancellation for both endpoints with streaming enabled and disabled. The cloud proxy likewise constructs its upstream request with the incoming context. Closing/cancelling the active HTTP request is therefore the supported transport mechanism visible in source; merely setting an application flag does not establish transport cancellation. This does not prove when hosted GPU work or billing stops, or that Moxzk currently closes its request promptly. [Remote handlers](https://github.com/ollama/ollama/blob/v0.40.8/server/routes.go), [remote cancellation test](https://github.com/ollama/ollama/blob/v0.40.8/server/routes_remote_test.go), [cloud proxy](https://github.com/ollama/ollama/blob/v0.40.8/server/cloud_proxy.go)

## Implications for the Python plan

Keep cloud JSON validation/recovery in the application; discover thinking settings from the selected model; retain final content separately from thinking; preserve image detail until measured tests justify resizing; capture optional cache/timing metadata; verify that UI cancellation actually closes the network request. These are implementation implications, not measured translation-quality or performance results.

Not checked: live cloud behavior, translation quality, cloud image preprocessing, cache effectiveness, or hosted cancellation/billing latency. A local MLX improvement does not establish a cloud-service change.
