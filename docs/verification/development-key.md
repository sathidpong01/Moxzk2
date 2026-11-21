# Local development key verification

Date: 21 November 2026. SDK 10.0.403, Avalonia 12.1.5, Windows x64.

## Delivered behavior

The owner requested a local env-like key file for testing. `.env.example` provides a blank `GOOGLE_API_KEY` entry; a local `.env` was prepared without a key. `.env` and `.env.*` are ignored, with the example explicitly allowed.

`scripts/dev.ps1` reads the file as bounded literal data, validates it, builds before exporting the key, and starts the app through the local .NET host. Only that run uses `MOXZK_DEV_GOOGLE_API_KEY`; the script restores its previous process environment after exit. It neither imports the key into Windows Credential Manager nor supplies it as a command-line argument. No automatic Google request or model selection is added.

The default settings store accepts this explicit process override. Stores with an injected directory ignore it, retaining isolated automated credentials. The existing settings dialog identifies **Local test key**, keeps the key field empty and disables key editing/deletion for this source. Model/language/thinking preferences retain their existing behavior. Ordinary startup does not read `.env`.

## Executed checks

| Check | Result |
|---|---|
| Release solution build, warnings as errors | Passed, 0 warnings/errors |
| Focused `--development-key` smoke | Passed, exit 0 |
| Full standard smoke | Passed, exit 0 |
| Literal dotenv parser | Passed: quoted value, unexpanded `$()` text, empty/duplicate/unknown assignments, invalid whitespace and unmatched quotes |
| Git protection | `.env`/`.env.local` ignored; `.env.example` allowed; real `.env` not tracked |
| Headless settings at 1100 × 650 | Passed controls/source checks; PNG visually inspected, text fits and no key shown |
| Native launcher with a dummy env file | Passed app startup, normal close and launcher exit 0 |
| Graphify refresh / diff whitespace | Completed / passed |

Evidence stays local under `artifacts/development-key-checks/`, including `full-smoke.log`, `launcher-result.json` and `ui/development-key-settings.png`. Graphify reported existing shared C# namespace-ID warnings and skips AXAML; source inspection and executed checks establish behavior.

## Limits

The initial automated key-path checks above used dummy values, without live Google calls or inference quota. The subsequent authorized live check is recorded separately below. The standard smoke retained its usual optional detector/guided/LaMa skips without their opt-in environment switches. This change does not alter processing algorithms; the earlier environment setup separately exercised actual detector/OCR/LaMa.

Native startup/normal close is separate from full hardware, Thai IME, mixed-DPI and accessibility acceptance. No installer/package build or release was performed.

## Authorized live follow-up, 21 November 2026

After the owner filled `.env` and explicitly requested a real test, an ignored temporary console harness used the application's actual `TranslationSettingsStore` development-key path and `GoogleApiClient`. The key was read locally, sent only in the client's Google authentication header, and omitted from command arguments, output and reports. No preferences or stored Windows credentials were changed.

| Request | Result |
|---|---|
| Model discovery | HTTP 200, 12 supported model names, about 0.33 seconds |
| `gemini-4-hydrogen`, three school-festival dialogue frames, Thai/context/glossary | HTTP 503 after about 1.38 seconds; Google reported high demand |
| Same sample with `gemini-3.8-flash`, Low thinking | HTTP 200; all three original frame IDs returned with Thai translations, memory summary and `Ken → เคน`; no warning |

The successful translation took **173.02 seconds**, close to the client's existing 180-second deadline. This is one observed request, not a latency benchmark or a guarantee about either model. There were two explicit inference attempts on different models; no automatic retries, app fallback, billing changes or timeouts were added. Model discovery is not a claim that every listed model can complete inference.

Example: `Almost! Please help me hang this sign, Ken.` → `เกือบเสร็จแล้วล่ะ! ช่วยฉันแขวนป้ายนี้หน่อยสิ เคน`

Sanitized reports: `artifacts/live-google-check/list-report.json`, `hydrogen-report.json`, `flash-report.json`. These checks establish real API authentication, production-client structured-response parsing and the small sample translation/context flow. They do not establish full native editor/save/export interaction, quality across all four fixture pages or sustained free-tier capacity. The app's model preference remains unselected until the owner chooses it.
