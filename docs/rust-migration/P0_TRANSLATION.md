# P0 native translation boundary

16 October editor follow-up: [P2](P2_NATIVE_EDITOR.md) now records actual native
dialog/worker/document integration, deterministic cancel/stale/cache/source/export
proof and independently verified outputs from one real synthetic Ollama
`gemma4:31b-cloud` request. Its auto-start capture caveat is tracked in PROGRESS.
The CLI-only statements below describe the earlier P0 boundary, not the latest editor.

This is a translation feasibility slice under [PLAN §8](PLAN.md), not completed
P4 or a reduction of [USAGE_SCOPE](USAGE_SCOPE.md). The original Python workflow
remains the development reference. No owner project was read for dialogue,
modified, saved, or sent to a service.

Native implementation: [translation spike](../../rust/spikes/translation/README.md).
An immutable snapshot carries existing opaque PageId/block identity, page
revision, source, translation and the last AI draft. The provider produces
validated drafts without touching the document. Application checks cancellation,
page identity/revision and the entire source/provenance snapshot before mutation;
changed text, manual corrections, removal/reordering or another page reject the
whole result. Manual ownership protects changed AI drafts, manually cleared
drafts and nonempty legacy text without AI ownership. Successful application
updates AI provenance and increments the revision once.

The future editor must increment this revision for translation-affecting edits,
language/configuration changes and superseding jobs, retain stable IDs, and hold
the document write lock during application. Qt undo/checkpoint/save semantics
are outside this CLI proof. The conservative snapshot comparison currently
rejects a result even if an unrelated block changed. Explicit owner-requested
replacement of manual text requires an explicit editor action. The service API
requires both `force_retranslate` and `replace_manual` to request replacement;
force alone preserves manual ownership and bypasses cache/existing selected
translations. Parent editor integration is still required.

## Context, chunking and cache checkpoint

`context.rs` ports plain-data policy from Python matching_glossary,
user_translation_context, build_story_continuity_context and story_facts
memory_context. It applies Unicode casefold glossary matching, scoped human
rules/notes after automatic context, previous source/fallible translation hints,
future source-only previews, empty/SFX filtering and complete-line bounds.
Source digests invalidate stale facts; only validated source quotes feed memory,
not generated AI labels. An explicit accepted correction adds a human guideline
without changing translations. Automatic memory is capped at 6,000 characters,
assembled context at 16,000; oversized human rules return a truthful error.

`service.rs` prepares all bounded request chunks before I/O and validates every
chunk before returning/caching one complete result. Default body budget is
16,000 bytes, further constrained conservatively by `num_ctx`; an oversized
individual block/context is rejected. Selected stable IDs, empty/punctuation
source, full-page context for partial selection, explicit force and manual
replacement are covered at the public boundary. Prompt version is
`native-comic-context-4`; no generic provider framework was introduced.

The bounded in-memory cache stores successful complete drafts only. Its identity
covers endpoint/provider/model/model revision, stable IDs/source, context,
languages, prompt/generation/selection policy and hashed credential identity.
It retains no raw key. Page revision is deliberately excluded from content
identity: cache hits bind to the current immutable snapshot and application
still checks revision/full snapshot/manual ownership/cancellation. The parent
must clear cache or advance credential_revision after local sign-in changes,
provide model_revision for same-tag model updates, and own cache lifetime.

`service/local.rs` probes local TCP readiness and discovers installed Ollama via
LOCALAPPDATA/Programs/Ollama or PATH. Only after connection failure it launches
`ollama serve` with Windows CREATE_NO_WINDOW and loopback OLLAMA_HOST, then
polls for at most ten seconds with cancellation checks. Cloud/remote never start
a local process. The existing service PID4776 remained untouched. Discovery
absence/readiness/timeout/cancellation have offline tests; **actual native hidden
autostart was not run with the service already listening**, and startup readiness
does not establish service identity or model availability.

Python paths traced: `TranslationConfig/Request/Result`, `TranslationService`
single-block/cache/full-page dispatch, `Translator` empty-source filtering,
`BaseLLMTranslation`, `OllamaTranslation` all-batch validation/sole mutation point,
`ollama_provider` host/auth/error policy, `story_facts` generated ownership and
retrospective review eligibility, `manual_workflow` selected-page application and
undo snapshots, `text.selected_correction`, story context/memory assembly. The
Rust spike extracts the provider/application boundary; it does not port those
complete flows. Its strict array schema intentionally exposes stable IDs and
rejects reordered output instead of using positional Python `block_N` keys.
Python's permissive chatty-output extraction and four invalid-response retries
are not ported yet; native errors keep all existing text. Ollama Cloud currently
[does not enforce structured outputs](https://docs.ollama.com/capabilities/structured-outputs),
so the response shape is stated explicitly in the prompt as well as the local
API's `format` schema. Responses still require strict validation.

The original synchronous proof used ureq **3.4.2**. The cancellation slice uses
reqwest **0.13.5**, MIT OR Apache-2.0, MSRV 1.85, with Tokio and rustls/ring;
serde/serde_json, thiserror and url remain unchanged. Actual installed source
confirms HTTP/1-only, idle-pool disabling, explicit transport retry disabling,
connect timeout and bounded response chunk reads.
The context/cache slice adds pinned icu_casemap **2.3.0** and sha2 **0.10.9**
for Python-compatible Unicode casefold and source/cache digests.
`Cargo.lock` pins the build. Caller-owned async transport uses its worker's Tokio
runtime; synchronous CLI compatibility uses one current-thread runtime per job.
TLS uses rustls-platform-verifier and Windows platform trust; deployment proxy/
enterprise trust policy remains packaging work. Remote/cloud routing is tested
offline; only the authorized local Ollama → cloud gemma4 path is used live.
API references checked: [Ollama chat](https://docs.ollama.com/api/chat),
[authentication](https://docs.ollama.com/api/authentication),
[reqwest API](https://docs.rs/reqwest/0.13.5/reqwest/).

## Evidence

The retained online slice adds borrowed `Provider::Gemini`/`Provider::Custom`
to the same prepare/chunk/cache/apply path. Gemini retains Python's REST
generateContent model mapping, safety policy, 2.x temperature / newer thinking
settings and bounded 429/503 retry policy. Custom retains the existing
OpenAI-compatible chat body and owner's base path. Neither credentials config
implements Debug or Serialize; keys remain outside request bodies/cache and
provider failure bodies never enter errors. Strict completed envelopes reject
ambiguous multiple answers, tool calls, refusals, truncation and wrong IDs.
This is text-only; image input/emotion and other retained adapters remain scope.

API/source checks: actual Python `gemini.py`, `custom.py`, `gpt.py`, `base.py`
and `TranslationConfig`, installed ureq 3.4.2 source,
[Gemini generateContent](https://ai.google.dev/api/generate-content),
[Gemini thinking](https://ai.google.dev/gemini-api/docs/thinking),
[chat completions](https://developers.openai.com/api/reference/resources/chat),
and [httpdate 1.0.3 parser](https://docs.rs/httpdate/1.0.3/httpdate/fn.parse_http_date.html).
No current advertised model was substituted for a saved Moxzk model.

- Rust protocol/ownership/apply tests: 10 passed. Covers changed/cleared/legacy
  manual text, empty source, stable IDs, missing/duplicate/unknown/reordered IDs,
  wrong value types/blank values/duplicate JSON fields, truncation, source edits,
  stale revision/page, block reorder, cancellation, repeated application and
  rejection of the actual cloud response's wrong source/translation shape.
- Native loopback HTTP tests: 3 passed. Captures schema, IDs, bearer auth,
  text-only/nonstreaming/nonthinking request, successful apply, sanitized
  401/403/404/500/302 errors, timeout and in-flight cancellation discard.
- Native context tests: 5 passed; Unicode duplicate glossary/casefold, human
  precedence, accepted correction behavior, stale/unverified source evidence and
  oversized rules. [Python/native context oracle](tools/verify_native_translation_context.py)
  matches five synthetic cases exactly (961/1252/865/792/6891 context characters).
  [Fixture](fixtures/native-translation-context.json) and
  [recorded parity](fixtures/native-translation-context-parity.json) contain no
  owner dialogue; the current release was checked again without writing fixtures.
- Native service public-boundary tests: 5 passed. Real loopback transport checks
  chunk atomicity, late chunk error/cancel without partial cache, selection/force/
  explicit manual replacement, hit revision rebinding and stale rejection,
  model/source/context/language/generation/auth invalidation, prepare-before-I/O
  and bounded cache eviction. Local service helper tests: 2 passed.
- Retained online public-boundary tests: 7 passed, plus retry-delay unit test.
  Both adapters cover real native localhost requests, exact ID/schema validation,
  manual ownership/stale guards, credential-epoch cache invalidation, base paths,
  disabled redirects, sanitized 302/400/401/403/404/429/500/503, timeout and later
  chunk atomic failure. Gemini covers maximum three attempts and cancellation
  during retry wait. **Total 33 native tests**, preserving the original 25.
- [Online development oracle](tools/verify_native_translation_online.py): six
  exact request body comparisons against actual Python adapters (five retained
  Gemini models and Custom); Python HTTP mocked, native HTTP localhost only.
  Manual/empty/source/IDs/revision checked through the release CLI.
  [Recorded evidence](fixtures/native-translation-online-parity.json).
  This proves adapter/body policy with the shared native prompts, not complete
  Python prompt/quality or online account/TLS/model availability parity.
- Python existing Gemini/Ollama/provider/story-facts reference tests: **51 passed**.
- [CLI oracle](tools/verify_native_translation.py) replayed the existing
  [Python gemma4 reference fixture](fixtures/ollama-gemma4-reference.json), using
  the real native HTTP boundary, and checked exact fixture translations,
  identity/source/revision/empty/manual preservation. Recorded
  [offline evidence](fixtures/native-translation-offline.json).
- Locked release build, fmt check and Clippy all targets/features with
  `-D warnings`: passed, Rust 1.99 GNU/LLVM-mingw 20261006 on this host.
- [Corrected direct native live smoke](fixtures/native-translation-gemma4.json):
  one synthetic text-only chat using installed `gemma4:31b-cloud` through local
  Ollama sign-in, 3.860 s including process invocation/application. Thai translations,
  unchanged source/page/block IDs, empty region and manual correction all passed.
  No image/owner text was sent. This is not a performance benchmark.
- Total attempted sequence: **one connection attempt with no running service,
  three actual gemma4 chat requests** (invalid initial, invalid diagnostic,
  corrected valid direct native). No provider retry loop or `/api/show` call.
  Diagnostic used a development-only loopback proxy to capture only the synthetic
  response under ignored `build/`; final smoke called Ollama directly from Rust.
- Historical live-smoke executable SHA256
  `18495a28fccc0aa1b695fb6be9828cf2fab0212e61b75f691e4bd93349052a6b`.
  That evidence predates context/cache/local discovery and is not a live test of
  the current binary. No additional real API calls were made in this slice.
- Current release executable: **7,053,312 bytes**, SHA256
  `c0679bcc548c59f323e72b15602e5344d1114f8f896dbf23586f847cae48f7ec`.
  Current Cargo.lock SHA256
  `bed3a485128b0efe3f5d33d8029fb68f6c5350a51c4d28daa5eef3e330cb9e99`.
  Locked added dependency is httpdate 1.0.3 for the retained Retry-After policy.
  Final release replayed the original offline gemma4 fixture and five exact
  context cases. Zero Gemini/Custom/Ollama Cloud live requests in this slice;
  historical gemma4 request totals and evidence remain unchanged.
  Rechecked PE imports: Windows system DLLs only, no Python imports. This host
  has Python installed; imports inspection is not the clean-machine G7 gate.

## Error ledger

| Observed failure | Correction | Evidence |
|---|---|---|
| First loopback 302 case returned InvalidResponse instead of provider error | ureq only treats 4xx/5xx as status errors; explicitly require HTTP 200 and disable redirects | Final 302 test passed; no redirect/retry |
| First live attempt could not connect | Installed local Ollama service was stopped; started existing `ollama serve` hidden for the smoke | Subsequent synthetic calls reached the installed service; native discovery/autostart implemented later, actual autostart still untested |
| Initial actual gemma4 response failed strict validation; diagnostic reproduced it | Cloud ignores `format` enforcement; model copied input as fenced `[{block_id,source,translation}]`. Prompt now states exact `{translations:[{block_id,text}]}` shape and fields, instead of referring only to hidden schema | Offline wrong-shape regression rejects it; final direct native smoke passed without permissive extraction or weakening ID/order checks |
| First context oracle differed on oversized automatic memory | The oracle omitted the stored-memory strip performed by both actual Python request callers; traced those callers and corrected the development oracle | Five current Python/native context cases now exact; no production Python behavior changed |
| New service loopback failed while writing accepted sockets | Windows accepted sockets retained nonblocking behavior from the listener; test fixture now explicitly makes the accepted stream blocking | Five public service tests pass; provider implementation unchanged |
| Initial online Clippy failed manual_clamp | Replaced equivalent finite numeric min/max with clamp | Final all-target/all-feature Clippy passed |
| Initial Python command named nonexistent test_translation_provider | Corrected command to actual test_ollama_provider | 51 actual reference tests passed |
| Initial online oracle expected manual source absent from all outgoing context | Existing shared service supplies whole-page source reference for skipped blocks; corrected assertion to manual translation absent and exact requested IDs | Six exact Python/native adapter bodies passed; source-context behavior unchanged |
| Custom oracle's fake settings omitted image_input_enabled, so Python default attempted to encode missing image | Set explicit text-only flag in development settings | Custom exact text-only body and application passed; no production Python changes |

## Remaining P4/G8 requirements

Retained AI/local/online provider matrix and offline errors for every retained
adapter beyond the current Ollama/Gemini/Custom core; real Gemini/Custom remote
TLS/account/model availability remains unverified (not authorized live here).
Complete prompt/quality parity and
parent context/fact/checkpoint extraction integration, review/correction UX and
explicit retranslation actions; image context/emotion metadata where retained;
invalid-output retry policy and further context/cache corpus; job queue/editor lifecycle,
prompt cancellation interruption, shutdown/save acknowledgement and per-page
checkpoints/recovery; application undo/redo and persistence using storage
contracts; remote/cloud TLS/sign-in/host settings and actual native local
autostart verification; required Windows packaging and clean-machine no-Python verification.

The shared async transport now interrupts active HTTP I/O on cancellation;
the offline cancellation checkpoint below gives actual socket lifecycle evidence.
Parent coordinator/job lifecycle integration remains G8 work. The CLI uses
ephemeral state/cache and has no
parent editor persistence/undo integration; neither P4 nor G8 is complete.

One live synthetic request proves native Ollama transport/schema/application on
this host; it does not establish comic translation quality, all-language parity,
performance gains, remote-cloud authentication, installer correctness, or full
P4 completion. No other model/provider API is authorized for live tests.

## In-flight cancellation checkpoint (2026-10-14)

The shared `TranslationTransport` is caller-owned and uses reqwest 0.13.5,
Tokio 1.53.2 and rustls platform certificate verification. Immediate semaphore
admission permits 1–4 whole jobs; excess callers receive Busy without queueing.
Redirects and reqwest retries are disabled; provider retry policy remains solely
in providers.rs. HTTP/1, no idle pool and Connection: close permit active request
future disposal to close the socket. The AtomicBool cancellation race polls every
10 ms and shares one absolute deadline across local startup, Gemini retry waits
and every page chunk. Connect timeout is ten seconds (or the earlier job deadline),
encoded requests are at most 64 KiB and response reads are at most 1 MiB.
Synchronous CLI wrappers own one current-thread runtime per whole job; GUI workers
must own/reuse the async transport and runtime and keep driving runtime teardown.
No blocking HTTP request is hidden behind a dropped spawn_blocking future.

The complete native suite now has **38 passing tests**, retaining all 33 previous
tests. Five cancellation/transport tests add nine actual localhost socket EOF/reset
assertions (Ollama/Gemini/Custom × before headers/during body/during second chunk),
with close observed within 500 ms of cancellation while transport/runtime remain
alive. Additional cases cancel before first-chunk release and during retry wait,
assert no following request or partial cache publication, bound whole retry wait,
reject excess admission, reject both declared and streamed oversized responses,
and reject an untrusted synthetic TLS certificate without exposing endpoint/key.
Existing application tests retain source/manual/revision and atomic-write guards.
`check.ps1` passed fmt/check, tests, all-target/all-feature Clippy -D warnings and
locked release build. Offline oracle reruns passed the gemma4 fixture/application,
five exact Python/native context cases and six exact Python/native online adapter
bodies. No live API call was made; all former fixtures and live reports are retained.
New development reports: build/native-translation-cancel-offline.json,
build/native-translation-cancel-context.json and build/native-translation-cancel-online.json.
Release SHA-256: 1424c54ee9abe5f1491e72808aba05388a7a34e8330aa1724580bb342648b4e3.
Cargo.lock SHA-256: 1b4dcd100cfddbab5186f0f5fb8ab5efe38414922c13e3d6bb233167f25ee990.

Initial bare cargo invocation failed because this host stores Cargo outside PATH;
using the repository check.ps1 environment resolved it. This does not complete
G8: native editor coordinator/shutdown/persistence integration and remote provider
account/model availability remain unverified. No new live test or owner data was used.
