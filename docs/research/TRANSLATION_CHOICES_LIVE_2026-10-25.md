# One live translation-choice request — 25 October 2026

Successful live test of `TranslationService.suggest_translations` with the installed
Ollama model `gemma4:31b-cloud`, reached through the local Ollama host using its
cloud model connection. This used a temporary copy of the owner's real
`image tester/Kiwi bubble tea.mxpr` (33 pages), page `4.webp`, block index 2.
No mocked provider response was used.

Source OCR:

```text
你爸妈那边
那么
又怎么说?
```

Existing translation: แล้วทางพ่อแม่นายว่าไงบ้างล่ะ?

Returned suggestions:

1. แล้วทางพ่อแม่นายว่ายังไงบ้างล่ะ?
2. แล้วพ่อแม่นายว่าไงบ้าง?
3. แล้วพ่อแม่นายล่ะว่าไง?

All three passed the actual response decoder and distinct/nonempty checks. They
retain the question about the listener's parents. The first is very close to the
existing text; the other two shorten/rephrase it. This demonstrates usable
alternatives, but does not establish that every source produces substantially
different wording or verify translation quality across a chapter.

The request included the full 1280 × 1817 page image and the engine's labelled
detail image, current-page OCR, and 1,717 characters of continuity context. Nearby
page settings were read from the owner's application settings (previous 3,
next 1; only available pages can contribute). Project notes/glossary/memory were
loaded from the copy through ProjectSession. The test explicitly enabled image
input and set Chinese → Thai because the saved page's source language was Auto.
It did not change application settings.

The test called the actual translation service and engine, then rendered the
actual Qt choices dialog using the returned drafts and compiled Thai catalog.
Option 2 was selected for the screenshot and the dialog was rejected afterward.
This was a service-to-popup smoke test; it did not drive the full application's
right-click event or apply a translation to the owner's project.

## Request and timing evidence

- Exactly **1 live translation request**, successful, with no retry. The harness
  limited the engine to one response attempt and counted its real `_chat` call.
- **3.759 seconds** elapsed for the synchronous service call, including draft
  preparation, image encoding, the provider roundtrip and response validation.
  Project loading, engine initialization/model metadata lookup and popup rendering
  were outside the timer. One run only; no average, range or speedup claim.
- Provider usage: 2,671 prompt tokens, 62 output tokens, 0 cached prompt tokens.
  Provider-reported total duration was approximately 1.127 seconds; this differs
  from client wall time and does not account for all client/transport work.
- Actual options: temperature approximately 0.2, context 8192, prediction limit
  5000, timeout 180 seconds. No translation-cache result was substituted.
- Original project SHA-256 before and after:
  `446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285`.
  All loaded block translations also remained unchanged in memory.

Machine-readable output and raw provider content are in
[the JSON record](TRANSLATION_CHOICES_LIVE_2026-10-25.json).

![Thai popup populated with the live model response](TRANSLATION_CHOICES_LIVE_2026-10-25.png)
