# Native translation proof

Small async Rust library with synchronous CLI for Ollama, Gemini and Custom drafts, shared comic
context, bounded chunking/cache and guarded page application. It discovers and
can launch installed local Ollama hidden after a failed localhost probe. No
Python subprocess, Qt, project save or editor implementation is included.
The App supplies native image preparation; the library supports typed ephemeral
image payloads, selected-model capability checks and image-aware cache identity.
See [image input contract](../../../docs/rust-migration/TRANSLATION_IMAGES.md).

16 October adds native Ollama model management in models.rs: bounded tags/show
metadata, model/name compatibility, selected capabilities, numeric streaming pull
progress, strict terminal success, cancellation/socket recovery and local service
startup through the same transport. App integration restores Settings controls
and the original toolbar; see [OLLAMA_MODELS](../../../docs/rust-migration/OLLAMA_MODELS.md).
All57 tests and strict Clippy pass, including11 model checks. Pull limits are
64KiB/line,100000 events,64MiB progress stream and one hour; weights remain owned
by Ollama. The existing standalone CLI exposes translation, not these new GUI
controls, and its previous release binary was not rebuilt in this checkpoint.

16 October Windows launcher correction: use a narrowly audited `CreateProcessW`
boundary with handle inheritance disabled, no console and a private UTF16
environment preserving parent values while forcing the local host. Close both
returned handles. `Stdio::null()` alone let a persistent daemon retain a caller's
capture pipes. An offline fake daemon reproduces the old failure and verifies the
new parent exits promptly, including Python capture, Unicode environment and
sanitized launch errors. Full41 tests and strict Clippy pass; invalid first
fixture recursion and corrected red/green evidence remain recorded in PROGRESS.
The crate denies unsafe code except for this documented Windows function.

Build/check on the existing host with `pwsh -NoProfile -File
rust/spikes/translation/check.ps1`. The script configures the repository-local
Rust GNU/LLVM tools for its process only, then runs fmt, tests, Clippy all targets
and features, and release build. `target/` is ignored.

CLI reads one UTF-8 JSON object from stdin containing `config`, `request`, and
optional `options`;
stdout is the updated `PageState`, stderr is a sanitized error, exit status 1 on
failure. The CLI demonstrates applying to its unchanged snapshot; the future
editor must use the library against the current page while holding its write
lock and increment the revision for edits, changed selection/configuration, and
job supersession. Source and persistent block/page identities are kept.

Config fields: `mode` (`local`, `cloud`, `remote`), `host`, `model`, `api_key`
(optional), `timeout_seconds` (1–3600). Local fixes `http://localhost:11434` and
uses installed Ollama sign-in for cloud tags. Cloud fixes `https://ollama.com`
and requires an explicit key. Remote permits HTTP/HTTPS origins, optionally
ending `/api` or `/v1`; embedded credentials/query/fragment/path are rejected.
Redirects are disabled. Keys are never included in errors or Debug output.

Gemini config uses `provider: "gemini"`, `model`, `api_key`,
`timeout_seconds` (Python default 30). Production fixes Google's HTTPS
`generateContent` endpoint and preserves the five existing model selections;
`loopback_origin` is a numeric-loopback-only development seam. Custom uses
`provider: "custom"`, `model`, `api_key`, `timeout_seconds` (Python default 120),
and `api_url`; `/chat/completions` is appended while preserving the owner's
base path. Empty Custom keys support local endpoints. Both config types lack
Debug/Serialize implementations. Credentials are explicit caller inputs, with
no settings/key discovery. Errors retain HTTP codes without provider bodies.
Gemini retries only 429/503, at most three attempts, respecting seconds/HTTP
date/retryDelay up to 30 seconds. Custom does not retry HTTP failures.

Request fields: `page_id`, `revision`, `source_lang`, `target_lang`, `blocks`.
Each block carries `block_id`, `source`, `translation`, and nullable
`story_generated_translation`. IDs are existing opaque persistent IDs, never
list indices generated during translation. Manual text includes a changed AI
draft (including a manually cleared draft) and nonempty legacy text without
ownership. Such blocks are omitted from requested drafts and preserved. The
service can include their source as whole-page reference context; it excludes
their manual translation. The original simple boundary excludes them entirely. Empty
nonmanual source becomes an empty generated translation without model input.

Supplying `options` uses `service::translate_page`; omission retains the simple
single-request Ollama boundary used by the original smoke. Gemini/Custom always
use the shared service. Online CLI calls without options use Python's retained
temperature 1.0; explicit service options retain the existing Ollama-oriented
default 0.2, so callers must supply the owner's generation policy.
Ollama service options accept `num_ctx` 512–1,048,576, `num_predict`
1–1,048,576 and temperature 0–2; defaults remain 8192, 5000 and 0.2.
The low API timeout/output limits remain available for existing callers, while
the settings UI retains its 10-second timeout and 128-token output minimums.
`selected_ids` selects
existing IDs; an existing selected translation is skipped unless
`force_retranslate=true`. Force bypasses the cache while preserving manual
ownership. Replacing manual text additionally requires `replace_manual=true`,
which the parent editor must expose only as an explicit owner action. Partial
selection includes the whole page source as context. Punctuation-only source
is omitted from the model request.

`context::build_context` accepts plain glossary/rules/story notes and page/fact
snapshots. Unicode casefold matching, scoped human precedence, previous source
and fallible translation hints, future source-only previews, source digest
invalidation and source-backed quote memory follow the Python policy. Automatic
AI labels do not become evidence. Accepted correction guidelines update human
notes only when the caller explicitly accepts them; they never rewrite text.
Automatic memory is bounded at 6,000 characters and assembled context at 16,000.

The response is `{"translations":[{"block_id":"...","text":"..."},...]}`
inside a completed Ollama chat, Gemini STOP candidate, or Custom stop choice.
Gemini thought parts are ignored; multiple candidates/choices, blocked/refused,
tool/function, token-limited or missing completion responses fail. Order and IDs must match eligible
input exactly; malformed/missing/duplicate/unknown/reordered/blank results,
extra draft fields, truncation, and CJK fragments in Thai are rejected. The
provider cannot overwrite a page. `apply_result` verifies the page ID, revision,
full block snapshot, and cancellation token before atomic application.

Bounds: max 256 snapshot blocks and 1 MiB response. The simple boundary permits
one 16,000-byte chat; the service prepares every chunk before I/O with a default
16,000-byte body limit and conservative `num_ctx` budget. An individual block or
context that cannot fit returns an error. All chunks must validate before a
result or cache entry exists. No invalid-output retry loop is included.
Ollama retains the original minimum 1024-byte dialogue allowance plus measured
fixed request/context overhead for small contexts, still capped by the body
limit. This allowance does not guarantee the prompt fits a model's token window.

`TranslationCache` retains complete successful drafts only, with explicit
entry/byte limits. Identity covers endpoint/model/model revision, source/IDs,
context/languages/prompt version, generation/selection policy and hashed auth
scope. Revision is checked at application: hits are rebound to the current
snapshot and remain subject to manual/stale/cancel guards. Callers must clear
the cache or advance `credential_revision` after local sign-in/account changes.
The CLI cache is ephemeral; the parent library caller owns its lifetime.

Local service startup defaults on for the service API and can be disabled by
`start_local_service=false`. It probes 127.0.0.1:11434, discovers installed
`ollama.exe` in LOCALAPPDATA/Programs/Ollama or PATH, then launches `serve`
without a console and waits at most ten seconds. Cloud/remote never launch it.
The real hidden-autostart branch has not been exercised: the existing running
service was left untouched. Offline tests cover discovery absence and bounded
listener timeout/cancellation. The caller-owned async `TranslationTransport`
shares one reqwest client and immediately rejects admission beyond its configured
1–4 active jobs. HTTP/1, disabled redirects/retries/idle pooling and `Connection:
close` let cancellation drop active socket I/O. An AtomicBool race observes
cancellation every 10 ms; one job deadline covers startup, retries and all chunks.
Connect time is capped at ten seconds, request bodies at 64 KiB and responses at
1 MiB. The GUI worker must keep driving its owned Tokio runtime through teardown.
Synchronous CLI compatibility creates one current-thread runtime per whole job;
it never wraps blocking HTTP in a dropped `spawn_blocking` future.

Offline CLI oracle:

```powershell
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_translation.py --binary rust/spikes/translation/target/release/moxzk-translation-spike.exe
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_translation_context.py --binary rust/spikes/translation/target/release/moxzk-translation-spike.exe
.venv/Scripts/python.exe docs/rust-migration/tools/verify_native_translation_online.py --binary rust/spikes/translation/target/release/moxzk-translation-spike.exe
```

`--live` sends exactly one built-in synthetic text-only request using
`gemma4:31b-cloud` via local Ollama. Do not use owner text in that smoke test.
Python is a development oracle only; the native executable has no Python
runtime dependency. Historical context/transport checkpoint: **38 native tests** (all prior 33 plus
five transport lifecycle/bounds tests), five exact
Python/native context cases, six exact retained-provider request body cases,
51 existing Python reference tests, fmt/Clippy/release passed. Online oracle
uses mocked Python HTTP and six native localhost requests, with zero live API
calls. No additional live call was made for the context/cache/online slices.
Full evidence, binary/lock identity and
remaining gates: [P0_TRANSLATION.md](../../../docs/rust-migration/P0_TRANSLATION.md).
