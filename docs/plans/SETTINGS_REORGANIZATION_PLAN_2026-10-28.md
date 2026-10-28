# Settings reorganization plan — 28 October 2026

Status: implemented in source on 28 October 2026. See [implementation results](../research/SETTINGS_REORGANIZATION_RESULTS_2026-10-28.md) for checks and remaining acceptance limits. The proposal below records the approved direction.

## Goal and recommendation

Reorganize the settings navigation and content around the owner's tasks. The first task is configuring translation: choose a provider, choose the connection method, enter credentials, choose a model, and check the connection in one place. Keep the current Python/PySide dialog and existing processing engines.

Separate application preferences from the current story's content. Reuse the existing workspace context panel as the story editor. A navigation rename alone would leave the scattered provider controls and duplicated context editors in place.

## Findings in the current source

| Current location | Contents / problem |
| --- | --- |
| `app/ui/settings/tools_page.py` | Translator selection mixed with detection, OCR, inpainting and GPU |
| `app/ui/settings/llms_page.py` | Global translation preferences, image input, nearby-page behavior, project rules/glossary/notes/memory, plus Ollama connection and generation settings |
| `app/ui/settings/credentials_page.py` | Gemini and Custom credentials plus Save Keys; navigation calls this page Advanced |
| `app/ui/settings/settings_ui.py` | Eight navigation entries; titles/order tied to stack indices; exports aliases to individual controls |
| `app/ui/translation_context_panel.py` | Already provides project rules/glossary/notes/memory and project actions, but synchronizes duplicate settings widgets |
| `app/ui/settings/project_page.py` | Actually configures application save/recovery behavior, rather than the story's translation content |
| `app/ui/main_window/window.py:215` | Settings close saves preferences; some settings also take effect immediately |

Credentials currently have different persistence paths: Ollama uses keyring, Gemini/Custom use existing QSettings credentials when Save Keys is checked. The Save Keys checkbox also controls Ollama persistence despite being on the other page. Do not promise that all existing keys already use keyring.

## Proposed navigation

| Order | English / Thai label | Contents |
| --- | --- | --- |
| 1 | Translation / การแปล | Provider, connection, key, model, test/status, global translation preferences, image input and nearby-page behavior |
| 2 | Image Processing / ประมวลผลภาพ | Text detection, OCR and its runtime installation, image cleaning, local GPU/runtime controls |
| 3 | Text & Fonts / ข้อความและฟอนต์ | Font import, default automatic text-size limits, uppercase, speech-style font settings |
| 4 | Saving & Recovery / การบันทึกและกู้คืน | Auto-Save folder and Auto-Recover interval, clearly distinguished |
| 5 | Appearance & Language / หน้าตาและภาษา | Current personalization controls, including existing language restart behavior |
| 6 | Shortcuts / ปุ่มลัด | Existing shortcut editor |
| 7 | About / เกี่ยวกับ | Existing information |

Remove LLMs and Advanced as top-level destinations after their controls have moved. Advanced options remain a collapsed section inside their relevant task. Open Translation for a first visit; retain the selected category during subsequent openings in the same session. No new search/index system is needed for these seven categories.

## Translation page

Show the connection section first, above long preference editors. Suggested initial cloud view:

```text
Translation
  Provider                 [Ollama                   v]
  Connection               [Ollama Cloud — API key   v]
  No Ollama installation required on this computer.
  API key                  [••••••••••••]  [Show]
  [Create API key]
  [ ] Remember API keys on this computer
  Model                    [selected model           v] [Refresh]
  [Test connection]
  Status: Not tested with this model

  Translation preferences — all stories
    General instructions
    Send page images to AI
    Context from nearby pages

  > Advanced options
    Temperature, request budget, output limit, timeout

  Story-specific rules and glossary: [Open story context]
```

- Provider choices are Ollama, Google Gemini, and Custom API, derived from the currently available catalog. Group Gemini's existing translator model IDs under Google Gemini without changing stored IDs or engine routing. Do not restore dormant providers from legacy mappings.
- Ollama connection choices explain behavior: Cloud (API key, no installation), This computer (requires Ollama), Remote server (host and optional credentials). A cloud model used through This computer still requires a local Ollama installation.
- Gemini places its key, model and existing connection test together. Custom places its endpoint, key and model together. Switching provider retains each provider's entered values.
- Show only the selected provider's fields. Cloud has no editable host or Pull Model control. Local offers model download and relevant installation/service status. Remote exposes the host explicitly.
- Keep a single shared Remember API keys control and preserve its current meaning. Place it beside credentials with wording that it applies to configured providers. Do not silently change persistence policy during menu movement; a broader storage migration needs its own explicit scope and checks.
- Put advanced controls below the basic flow. Expose only controls supported by the selected engine; preserve existing provider defaults. Describe cloud context budget as the app's request budget, not a promise to alter hosted context size.
- Distinguish model discovery from inference: Refresh success means the model list loaded. Test connection means the selected model answered; label that it uses API quota. Mark a result stale after changing key, host, connection or model. Starting a test must be an explicit action, not a consequence of opening Settings.
- Prefer direct Cloud in fresh Ollama configuration, consistent with the owner's desired no-install path. Preserve existing saved local/remote/cloud choices and provider/model selections. Changing the default does not authorize making a network request.
- Add a configure shortcut beside the workspace model selector that opens Translation directly. The toolbar remains a quick model selector backed by the same selection, rather than a second configuration.

## Story context and scope

The existing workspace context panel becomes the sole visible editor for rules for this story, glossary, story notes, automatic-memory enablement, generated memory and its actions. Retain read-only generated memory and existing reviewed-correction/retranslation safeguards.

The settings page links to this panel instead of showing another editable copy. With no project open, explain that story context becomes available after opening a project. Global preferences and nearby-page defaults stay in Translation. Current per-project memory enablement stays with the story.

Move ownership of the existing project controls with their consumers. Replace the panel's two-way widget mirroring and direct references to `ui.llms_page` in the affected flows; do not retain invisible old editors as a permanent data store. Keep existing plain project fields and serialization semantics. This is a focused ownership change, not a new general settings framework or a `.mxpr` format migration.

## Implementation units and checks

1. **Consolidate translation configuration.** Move provider selection and credentials into Translation; migrate affected signals, SettingsPage getters, catalog mapping and toolbar callers in the same unit. Keep existing persisted field names. Verify Ollama/Gemini/Custom selection roundtrips, inactive-provider values, Save Keys on/off, environment-key fallback and toolbar synchronization. Add a cloud connection test using existing worker/provider patterns.
2. **Separate story content.** Make the context panel own the project editors and update project load/reset, image reset, manual workflow, correction/memory signals, dirty tracking and serialization consumers together. Verify new project, save/reopen, switching projects, memory actions and edits from the panel. No glossary/notes loss or content leakage between stories.
3. **Finish navigation and text.** Reorganize the remaining categories, remove obsolete navigation/pages and aliases after migrating callers, add the model-selector shortcut, and update English/Thai translations plus README paths. Preserve existing close/save and immediate-effect semantics; use Close rather than imply a new Apply/Cancel transaction.
4. **Verify the owner's complete flow.** First setup -> Cloud -> key -> model -> explicit test -> translate; switch to local and Gemini/Custom; return to the previous provider; close/reopen settings and restart; reopen an existing project. Check keyboard navigation, password visibility, scrolling at supported minimum dialog size, Thai labels and Windows display scaling. Record actual checks and limitations before declaring completion.

Each unit ends in a working, reviewable state. Existing files may be renamed/split when ownership changes, but avoid compatibility layers solely to preserve old widget paths.

## Source reach

- `app/ui/settings/{settings_ui,settings_page,llms_page,tools_page,credentials_page,project_page,personalization_page,text_rendering_page,settings_dialog}.py` as affected by final ownership.
- `app/ui/translation_context_panel.py`, `app/ui/main_window/{window.py,builders/workspace.py}`, and `controller.py` for settings opening, context construction and model-toolbar bindings.
- `app/controllers/{projects,image,manual_workflow}.py`, project dirty/serialization and story consumers found by tracing direct widget references. Include audit/profile scripts that construct the old context controls.
- Existing suites: `test_local_first_mode`, `test_ollama_toolbar`, `test_translation_context_panel`, `test_project_context`, `test_story_context`, `test_startup_dirty`, `test_translation_rules`, relevant project/save tests, font settings and provider suites. Rename obsolete local-first expectations to reflect the final behavior rather than retaining a contradictory test name.
- Translation resources and README; update CONTEXT only if ownership/domain semantics change, not merely category labels.

## Related work and boundaries

Cloud request compatibility is a separate correctness task needed before claiming complete cloud-first acceptance. Follow `docs/research/OLLAMA_CLOUD_API_2026-10-28.md`: align translation and OCR request handling with cloud structured-output limitations and validate returned block identities. Changing menus alone does not resolve this.

No new provider, dependency, account system, plugin mechanism, settings search engine, full visual redesign or release-number change is required. No automatic migration of story data or rewriting owner projects.

This plan is based on current source inspection. No new tests or live GUI checks were run for this planning-only change. Prior Ollama contract-test results are evidence for that investigation, not acceptance of this proposed UI.
