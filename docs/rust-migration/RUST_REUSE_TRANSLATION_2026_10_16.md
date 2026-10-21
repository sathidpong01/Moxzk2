# Translation integration reuse — 16 October 2026

Later implementation follow-up: Thai wrapping now adopts pinned native
[nlpo3](https://github.com/PyThaiNLP/nlpo3/tree/9bff20474835789e4bbf054c4f17cb7daa54cc3a)
NewMM source with documented PyThaiNLP5.3.7 compatibility patches, Apache2.0
notices and the exact original CC0 dictionary. This is a useful retained port for
word segmentation inside lettering. See [UPSTREAM.md](../../rust/vendor/nlpo3/UPSTREAM.md)
for modifications and [PROGRESS](PROGRESS.md) for319 token/cluster and25 layout
proofs. The research-only statements below describe the earlier three-provider
investigation, before this adoption.

สรุป: **พบ source Rust เพิ่มจริงสามตัว แต่ยังไม่มีตัวที่ลดงานเชื่อม translation
เข้ากับ editor ของ Moxzk ได้คุ้มกว่าการใช้ service ที่มีแล้ว**. Hoshi2Star มี
native CAT pipeline; MarkdownTranslator มี Rust port จริง; Glossa มี Rust HTTP
และ cancellation จริง แต่ policy editor หลายส่วนเป็น TypeScript. ทั้งสามมี
cache/context/ownership ต่างจาก Moxzk จึงไม่ควรนำมาแทนส่วนที่ทำงานอยู่แล้ว.

Research-only, bounded source inspection after reading [USAGE_SCOPE](USAGE_SCOPE.md)
and every preceding `RUST_REUSE*.md` report. The earlier Koharu, XianScan,
frederik-uni port, Efude, OneOCR, mask/layout and credentials investigations are
prior findings, not new discoveries here. This report adds three different
translation sources. No dependency, install, clone, build, model/API call,
credential access, owner image/project access or application change occurred.
Only this report was created; no further agent was spawned.

## Existing work is the baseline

The inspected [native translation library](../../rust/spikes/translation/README.md)
already has retained Ollama/Gemini/Custom providers. Its
[transport](../../rust/spikes/translation/src/transport.rs) owns bounded admission,
async reqwest/Tokio/rustls, deadlines and cancelable I/O. Its
[service](../../rust/spikes/translation/src/service.rs) has strict result validation,
chunking, byte/entry-bounded cache and provider-specific retries. Cache identity
includes context, source/IDs, endpoint/model/revision, generation policy and auth
scope; hits are rebound to the current snapshot rather than gaining write access.
These observations are source inspection, not a new test run.

The [context module](../../rust/spikes/translation/src/context.rs) already implements
Unicode glossary matching, scoped human rules, previous source/translation hints,
future source-only context and story-record source-digest validation. `story_memory`
uses a fact's quote only when it occurs in normalized current source; it does not
promote the fact's interpretation into confirmed evidence. `accept_correction`
requires an explicit caller action. The [application guard](../../rust/spikes/translation/src/lib.rs)
checks cancellation, page ID, revision and the full block/provenance snapshot
before applying all drafts. Legacy/manual text protection already exists.

Therefore generic LLM SDKs or another translation cache remove no missing work.
The useful target is integrating the existing APIs with document revisions,
owner controls, undo and persistence. These external projects do not already
know Moxzk's `.mxpr` or `story_generated_translation` contract.

## New candidates and decisions

| Candidate and source pin | Real implementation | Current decision |
|---|---|---|
| Hoshi2Star `b2089afb9795ac6de0560df800d617848d9cd119` | Rust translation/context/TM with SQLx and Tauri; MIT | Reference only. Direct database writes and source-only TM identity require substantial adaptation |
| MarkdownTranslator `d1d89a93303371340670265c381b6fb20e57ea88` | Native Rust CLI port of its TypeScript document translator; MIT | Skip replacement. Existing Moxzk cache and service already cover the needed behavior more closely |
| Glossa `71285a11e752989aa0021cbf332fb07d445b7025` | Rust provider/stream/job code plus TypeScript editor orchestration; GPL-3.0-or-later manifest | Reference only. Neither a small Rust editorial-policy crate nor a drop-in Moxzk integration |

Pins were resolved through first-party GitHub commit/tree APIs and source was
read at those revisions. Commit timestamps were respectively 2026-10-15,
2026-09-26 and 2026-09-28: recent source activity, not measured reliability.
License evidence is linked below; no transitive license audit was performed.

### Hoshi2Star: useful native CAT source, different ownership and memory

The [MIT license](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/LICENSE)
and [manifest](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/src-tauri/Cargo.toml)
show version 0.4.10, edition 2021, Tauri 2, Tokio full, SQLx 0.8 SQLite,
reqwest 0.12/rustls, Lindera 5.1 with embedded IPADIC and game-format libraries.
This is application source, not a standalone translation-policy crate; its
translation pipeline itself runs in Rust rather than delegating that operation
to Python. It still requires an external LLM service. Its
[release workflow](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/.github/workflows/release.yml)
declares Windows/Linux Tauri builds using Node/pnpm and stable Rust. That is
packaging intent, not an inspected passing run or a local Windows build.

The actual [pipeline API](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/src-tauri/src/llm/pipeline.rs)
accepts `(id, source_text)` segments, generic `LlmProvider`, `TranslationContext`,
`SqlitePool`, optional Tauri handle/cooldown and progress callback. It deduplicates,
checks TM, tokenizes game placeholders, retries/splits failed batches and persists
each batch. `persist_batch_results` updates `segments WHERE id = ?`; that write
does not carry Moxzk's source/revision/provenance predicate. Importing this path
would need to remove database ownership and adapt its output to Moxzk's guarded
document command. Do not infer an upstream vulnerability from the different
contract; this is a mismatch with Moxzk's editor requirements.

Its [TM implementation](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/src-tauri/src/core/tm.rs)
normalizes source by trim/lowercase, hashes it and upserts on
`(source_hash, lang_pair)`. The store is global across projects. Provider/model,
story rules and neighboring dialogue are absent from that lookup key. Reusing
it as Moxzk's automatic result cache could carry one scene's draft into another;
it is a different translation-memory product policy. Its Unicode-character
Levenshtein suggestions are real code, but fuzzy TM is not requested here.

The [MV/MZ context builder](https://github.com/KATBlackCoder/Hoshi2Star/blob/b2089afb9795ac6de0560df800d617848d9cd119/src-tauri/src/llm/context/mv_mz.rs)
uses known game scene IDs, branch paths, speaker metadata and a two-segment radius.
It constructs previous/following source context and separate QA neighbor targets.
That does not provide Moxzk's source-backed story facts, page scope or ownership.
**Inference:** extracting this policy would require more adaptation than calling
the existing Moxzk context/service APIs. No source was copied.

### MarkdownTranslator: a genuine Rust port, no cache shortcut

The [manifest](https://github.com/qxsch/MarkdownTranslator/blob/d1d89a93303371340670265c381b6fb20e57ea88/rust/Cargo.toml)
declares MIT, Rust 1.85 and a binary target; the
[license](https://github.com/qxsch/MarkdownTranslator/blob/d1d89a93303371340670265c381b6fb20e57ea88/LICENSE)
exists. Its native Rust path uses Tokio/reqwest/rustls and Azure clients, with
Markdown/YAML/JavaScript parsing and optional default-enabled tree-sitter C
grammars. It is not a Python-backed Rust GUI. The
[workflow](https://github.com/qxsch/MarkdownTranslator/blob/d1d89a93303371340670265c381b6fb20e57ea88/.github/workflows/rust.yml)
declares Windows MSVC/Linux musl build, tests and pseudo-engine CLI smoke plus
TypeScript parity checks. None was executed or its passing status inspected here.

The [cache API](https://github.com/qxsch/MarkdownTranslator/blob/d1d89a93303371340670265c381b6fb20e57ea88/rust/src/translate/cache.rs)
is compact `new(dir)`, `key(Value)`, `get(key)` and `set(key, value)` over
Mutex/HashMap/VecDeque with optional filesystem JSON. Although its comment says
LRU, inspected hits do not refresh queue order: insertion order drives eviction.
It caps 200,000 entries without a byte budget and suppresses disk-write errors.
This is not a useful replacement for Moxzk's already bounded in-memory cache.

Its [engine](https://github.com/qxsch/MarkdownTranslator/blob/d1d89a93303371340670265c381b6fb20e57ea88/rust/src/translate/engine.rs)
does include prompt version, deployment, language, formality, adjacent masked
segments and glossary-derived identity. That is substantive existing translation
code, not a feature-name match. It still targets structured Markdown, Azure
fallback/review and its own document/cache semantics. It supplies no Moxzk
manual-draft ownership or atomic editor apply. **Skip current integration.**

### Glossa: Rust cancellation exists; editorial orchestration is mixed-language

The [manifest](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src-tauri/Cargo.toml)
declares GPL-3.0-or-later, Rust 1.80, Tauri 2, reqwest 0.12, Tokio, SQLx,
rusqlite/bundled SQLite, sqlite-vec and document/image integrations; the
[GPL license file](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/LICENSE)
exists. These rights differ from the permissive candidates and require deliberate
distribution handling before importing source. The inspected
[CI](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/.github/workflows/ci.yml)
runs backend checks/tests on Ubuntu; this check establishes no Windows execution.

Its [Rust stream registry](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src-tauri/src/llm/stream.rs)
combines AtomicBool with Tokio Notify to interrupt a waiting HTTP stream by ID.
Its [job engine](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src-tauri/src/jobs/engine.rs)
has cooperative pause/cancel checkpoints, resource semaphores and database-backed
state. These are real native mechanisms, but adding this application job model
duplicates Moxzk's transport/job lifecycle. Dropping a client response is not
proof that a remote model stopped processing or billing; no such guarantee was
tested here.

The [editor pipeline](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src/hooks/pipeline/engine.ts)
is TypeScript using Zustand stores for lock/resume/cancel state, phrase-memory
injection, staged calls and checkpoint/provenance persistence. Its
[provenance recorder](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src/services/pipelineProvenance.ts)
and [resume fingerprint](https://github.com/nikazzio/glossa/blob/71285a11e752989aa0021cbf332fb07d445b7025/src/utils/pipelineFingerprint.ts)
also live in TypeScript. This is a native Rust backend with a web editor, not a
complete Rust port of those editorial policies and not a Python backend.
**Reference only; no code or dependency selected.**

## Practical next step and limits

Continue connecting the existing `ContextInput`, `TranslationOptions`,
`TranslationTransport`, `TranslationCache` and guarded `apply_result` to the
current document/worker. Keep its complete source/ID/provenance snapshot; turn
validated drafts into the existing undoable document update only after current
job/configuration/revision checks. Preserve legacy/manual translations and
require the owner's explicit replace-manual choice. Cache lifetime and account
revision invalidation remain caller responsibilities described in the existing
library README; no upstream CAT database should become a second authority.

This search found no newly inspected candidate that removes that integration
contract. That is a practical bounded decision, not proof that no suitable
private, renamed or unindexed implementation exists. Search used Rust comic/CAT
translation, glossary, context, memory and cancellation terms, then inspected
pinned first-party source/manifests/licenses/CI. No generic SDK was proposed to
replace working provider code; no migration gate or measured saving is claimed.

Not checked: compilation, live translation, cancellation latency, transitive
licenses, native Windows packaging or owner workflow/IME. Research candidates
remain untested integrations; replacing current policy would create data/ownership
and context-parity risk without demonstrated work reduction.
