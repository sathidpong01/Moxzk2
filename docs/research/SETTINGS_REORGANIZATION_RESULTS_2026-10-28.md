# Settings reorganization results — 28 October 2026

Implemented the [settings plan](../plans/SETTINGS_REORGANIZATION_PLAN_2026-10-28.md) in the Python/PySide application.

Translation is the first settings destination. It contains a service selector, Gemini model selection or Ollama connection/model controls, selected-provider credentials, shared remember-key control and per-field show-key controls, and explicit connection testing. Image processing, fonts, saving/recovery, appearance/language, shortcuts and About complete the seven destinations. The existing navigation selection survives reopening the dialog; Configure translation beside the workspace model selector opens Translation directly.

Ollama begins with direct Cloud for fresh UI settings. Saved explicit local/remote/cloud modes and existing provider/model IDs still load. Keys retain their existing storage policy: remember is shared across providers; Ollama uses keyring, Gemini/Custom retain their existing QSettings path. Opening settings and changing fields do not send test inference. The test uses a bounded 30-second timeout and a short output limit; changing connection inputs makes its result stale. Worker completion updates the UI through QObject slots and displays sanitized errors.

The workspace Story context panel reuses the actual project controls instead of maintaining mirrored editable copies. Existing consumers still hold references to these same controls through SettingsPage; no new project state container or serialization format was introduced. Settings offers a shortcut to the workspace tab and explains the need to open a project first. Rules, glossary, notes, memory enablement and generated memory retain their project fields and dirty/save behavior.

Cloud translation and OCR review now put the response schema in instructions and omit the unsupported `format` enforcement parameter. Local requests retain schema enforcement. Cloud OCR also omits server-managed `num_ctx` and observes model thinking metadata. Existing validation, retry and partial-result safeguards remain. Account limit/unavailable-cloud errors have specific messages. Model examples no longer claim free entitlement.

English/Thai UI strings and the compiled Thai catalog were updated, along with README menu paths. No packaging/version changes.

## Checks

- Expanded relevant suite: **129 passed, 12 subtests passed**, 59.65 seconds. Settings navigation/provider selection, shared project controls, project context, Story, startup dirty tracking, toolbar, translation rules, Ollama/vision OCR/recovery, project session, fonts, Thai translations, Qt callback lifetimes, shared translation and reopening edits. Existing QFontDatabase deprecation warning remains.
- After final key-display, layout/default and Thai-string edits: **49 passed, 2 subtests passed**, 4.71 seconds. Includes explicit test/no-test-on-open, stale-result protection, sanitized failure, key visibility, provider/model retention and workspace context navigation.
- `git diff --check` passed for changed application, provider, test, README and translation files.
- Rendered the settings widget offscreen at 1000×720 and checked vertical scrolling at 700×480. Explicitly loaded Windows Segoe UI for the offscreen render because the offscreen platform initially lacked a usable default font. The saved [preview](SETTINGS_REORGANIZATION_2026-10-28.png) is the settings widget without the desktop theme/dialog shell, not native manual acceptance.

Test timings describe verification runs, not an application performance improvement. No authenticated cloud generation, owner project writes, installer build, live Windows interaction at multiple DPI settings, or human translation-quality check was performed. Tests use temporary settings/synthetic data and mocks/loopback requests. The older dirty graph and image-fixture changes were left untouched.

Follow-up: moved Show API keys beside each Ollama/Gemini/Custom key input. Visibility toggles are independent; the global show-key control was removed. Focused settings/local-mode/Thai suite: 17 passed, 2 subtests passed. Offscreen renders checked for Ollama and Gemini; no live API request.
