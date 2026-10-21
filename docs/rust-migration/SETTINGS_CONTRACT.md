# Retained translation settings —16 October2026

Native translation preferences are connected through the existing Qt boundary.
The source trace and isolated tests read no owner registry/credential values and
make no live model calls. Page languages remain document data. The later
[model-control checkpoint](OLLAMA_MODELS.md) restores discovery/pull/toolbar and
separately records one synthetic live gemma4 run. The later
[image-input checkpoint](TRANSLATION_IMAGES.md) restores the image checkbox and
current-page image translation. Story workflows,
connection tests and the other retained settings categories remain open.

`rust/spikes/qt-text/native/settings.cpp` loads QSettings before creating the
provider configuration. Tools selects the translator; LLMs contains global rules,
continuity and Ollama settings; Credentials contains Save Keys and Gemini/Custom.
Save explicitly persists preferences; explicit toolbar model choices immediately
persist only llm/ollama/model, matching controller.py. Refresh never writes them.
Translate uses these values and saved page
languages, with only selection/retranslate choices in its confirmation dialog.
Missing project continuity fields inherit global settings; explicit false/zero
project values retain precedence. Legacy story notes are never promoted to global
rules. Ollama generation preferences do not change Gemini/Custom's retained
temperature1.0/output5000 policy (their timeout defaults remain30/120 seconds).

`native-editor-settings-02` passes actual Settings navigation/Save/reopen and
independent Python QSettings type/value checks, plus existing translation cache,
failure/cancel/stale/manual protection, source codec/PNG/ZIP comparisons. Its
loopback requests contain the saved synthetic global rule. Native assertions
exercise unique isolated WinCred records, Unicode/UTF8 compatibility, priority,
account collisions, safe deletion, preference limits/aliases and unknown keys.
No production setting or credential is loaded in any hidden native editor test:
the INI and its hashed credential namespace are selected before construction.
App15 release tests and strict Clippy pass; language two-page and owner88-page
source data/export regressions pass. These are development proofs, not the full
settings, physical interaction or clean-machine acceptance gate.

## Existing storage and UI

`app/ui/settings/settings_page.py` uses `QSettings("Moxzk", "Moxzk")` with the
native Windows backend. Keep Qt's actual encoding through the existing bridge;
do not introduce an unrelated settings file or handwritten registry decoder.
Settings Tools selects `tools/translator` (default Ollama); current catalog
entries are Ollama, Custom, Gemini-3.8-Flash, Gemini-3.5-Flash-Lite and
Gemini-3.1-Flash-Lite. Preserve saved Gemini2.5 aliases supported by providers.rs.
LLMs controls belong in the original Settings dialog/category, not the workspace
page-language row. Ollama model lists are fetched/editable, with only the selected
model persisted; preserve typed selection when refreshing.

| QSettings key | Type / original default |
|---|---|
| `tools/translator` | string / Ollama |
| `llm/general_translation_rules` | string / empty |
| `llm/image_input_enabled` | bool / false |
| `llm/continuity_enabled` | bool / true |
| `llm/previous_context_pages` | int /3 |
| `llm/next_preview_pages` | int /1 |
| `llm/skip_empty_context_pages` | bool / true |
| `llm/skip_sfx_only_context_pages` | bool / true |
| `llm/ollama/mode` | string / local |
| `llm/ollama/host` | string / http://localhost:11434 |
| `llm/ollama/model` | string / empty |
| `llm/ollama/temperature` | float /0.2, UI0..2 |
| `llm/ollama/num_ctx` | int /8192, UI512..1048576 |
| `llm/ollama/num_predict` | int /5000, UI128..1048576 |
| `llm/ollama/timeout` | int /300, UI10..3600 seconds |
| `llm/ollama/keep_alive` | string /5m; getter fixes this value |
| `credentials/save_keys` | bool / false |
| `credentials/Google Gemini_api_key` | string / empty |
| `credentials/Custom_api_key` | string / empty |
| `credentials/Custom_api_url` | string / empty |
| `credentials/Custom_model` | string / empty |

Verify load/save in settings_page.py:305,380,441,518,590 and actual controls/getters
in llms_page.py:207,277,302,316 before editing. `llm/extra_context` is a legacy story
draft, not general rules. Project glossary/memory/automatic story memory belong to
project data and are excluded from global writes. The global continuity defaults
above differ from the current App snapshot fallback (false/previous2); trace the
original global/project override precedence when connecting settings, preserving
explicit saved project policy. Do not silently promote legacy story notes.

## Credentials

Only Ollama currently uses keyring: service `Moxzk.Ollama`, username `api_key`.
Gemini/Custom use QSettings credentials guarded by Save Keys. Entered Ollama key
has priority, then keyring, then `OLLAMA_API_KEY`; keyring errors fall back to the
environment. UI loading reads keyring but does not prefill environment secrets.
Local mode ignores keys and fixes localhost; Cloud fixes ollama.com and requires
a key; Remote uses the owner's normalized host and optional key.

Source save recursively updates preferences without clearing unknown groups, then
replaces the credentials group. Save Keys false clears saved Gemini/Custom fields
and matching Ollama records. Save Keys true plus empty Ollama input retains the
existing key. Merely loading settings must not remove or rewrite anything.

Installed `.venv/Lib/site-packages/keyring/backends/Windows.py` defines compatibility:
generic credential service target first, username match required, then
`api_key@Moxzk.Ollama`; decode UTF16 with UTF8 fallback. Writing moves a conflicting
service record to its original `username@service` backup before replacement.
Deletion checks username on both candidates and does not delete another account's
record. Persistence defaults to enterprise. Existing research
`RUST_REUSE_REMAINING_2026_10_15.md` found windows-native-keyring-store1.1.0, but
its default target `api_key.Moxzk.Ollama` differs; a generic crate switch alone
would lose access to existing credentials. Existing Windows bindings may be the
smaller complete compatibility implementation.

## Native integration and checks still required

Keep preference data typed and separate from secrets. Secrets must stay out of
normal frame/state, status, Debug/Serialize, action traces and disk caches. Keep
QSettings reads/writes at the Qt boundary and provider construction/validation in
Rust. Tests must select an isolated INI-backed QSettings store before loading any
preferences; use synthetic credential records/unique test targets, preserving
owner settings and credentials.

`TranslationOptions` feeds temperature/context/output into the
body at service.rs; it was the dialog/defaults and narrower validation that were
incomplete. This checkpoint restores retained bounds (timeout through3600,
context512..1048576, output through1048576) and Python's minimum dialogue allowance
for small Ollama contexts while retaining the absolute body cap.46 offline tests
and strict Clippy pass. Gemini/Custom30/120-second defaults and online bounds stay
unchanged. Persistent translation settings, loaded generation/global rules and
compatible Windows credentials are now integrated as described above. Original
connection test controls, image/story workflows and
the remaining settings categories still need implementation and runtime
verification. No model context-fit guarantee follows from the original
small-context allowance.
