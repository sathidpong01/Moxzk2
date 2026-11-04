# Moxzk versioning

Moxzk uses its own [Semantic Versioning](https://semver.org/) release sequence,
starting at rename commit `5d503136` with `1.0.0+build.0001`.
The old Comic Translate `2.8.x` numbers remain historical Git evidence; this
change does not rewrite commits or published installers.

The application contract is the documented editor workflow and supported project
formats. Compatible features increment minor, compatible fixes increment patch,
and removal of a supported workflow or incompatible format increments major.
Build metadata does not affect SemVer release ordering.

This reconstruction groups existing commits by delivered changes. These are
retrospective Moxzk identities, not previously published release names.

| Commit | Moxzk release | Change |
| --- | --- | --- |
| `5d503136` | 1.0.0 | Windows/Thai Moxzk rename; upstream 2.8.9 |
| `9f1ea854` | 1.1.0 | Local workflows and Windows installer |
| `96383c7d` | 1.2.0 | Project context and story memory |
| `e56f51e4` | 1.3.0 | OCR review and editing tools |
| `8d251861` | 1.4.0 | Translation/editor improvements; old 2.8.11 |
| `05bd3bb7` | 1.5.0 | Color picker and brush improvements; 2.8.12 |
| `becb9866` | 1.6.0 | Gemini and whole-story translation; 2.8.13 |
| `c1701f1f` | 1.7.0 | Layout preservation and search; 2.8.14 |
| `78198d97` | 1.8.0 | Restored Python workflows, cancellation and model reuse |
| `ac0e3cc1` | 2.0.0 | Page-only editor, removing supported Webtoon workflow |
| `45d99120` | 2.1.0 | Translation choices and retry; old 2.8.15 |
| Manual/OCR fix | 2.1.1 | Repair manual detection/OCR and collapse font presets |
| Provider/UI release | 2.2.0 | Consolidated provider settings, cloud request compatibility and desktop UI |
| Save/OCR release | 2.2.1 | Recover empty OCR readings, synchronize review state and protect Save/close |
| Manual workflow release | 2.2.2 | Resume manual translation, restore missing text objects and persist project workflow |
| Cache retry release | 2.2.3 | Retry unusable translation cache entries and report unusable provider output |
| Busy-state fix | 2.2.4 | Match translation busy guards to toolbar readiness for explicitly hidden loading widgets |
| Xiaomi OCR release | 2.3.0 | Optional Xiaomi-OCR-0 with verified first-use installation and isolated local inference |
| LaMa k49 release | 2.4.0 | Automatic k49 masks and local LaMa reconstruction for large free text |
| This release | 2.5.0 | Compact right inspector, shared floating text formatting and scoped OCR/context popups |

Build number counts first-parent commits from `5d503136`, inclusive:

```powershell
git rev-list --first-parent --count 5d503136^..HEAD
```

The rename is build 0001, `45d99120` is build 0038, and the next commit is build
0039. First-parent counting gives one revision per mainline commit without
double-counting merged branch history. Pushes and repeat builds do not create
new source revisions, so they keep the same number. This is a reproducible
revision counter; unavailable historical build/push events are not invented.
Future release changes update `VERSION` in `app/version.py` deliberately.

Source checkouts read Git. Source archives without Git show build 0000 (unknown).
PyInstaller embeds the build identity, so installed About pages need no Git.
The installer uses that same complete version. Installer AppId, settings,
`.mxpr` v2 format, and existing project data are unchanged.

## Enforcement

`AGENTS.md` directs agents here before changing versions, packaging or CI.
`python -m tools.check_version` (also run by `packaging/build.ps1`) validates the stable release syntax, a known
revision count, and Windows version-resource capacity. Set `VERSION_BASE` or
pass `--base <commit>` to also reject a release number lower than the previous
push or PR base. Keeping the same release is valid for documentation, tests,
and CI changes; choose a SemVer increment deliberately when delivering app changes.

The **Windows checks and installer** GitHub Actions workflow runs this check and
the test suite for pushes to `main`, pull requests, and manual dispatches. It
fetches complete history so build numbering remains reproducible. After tests
pass, pushes and manual runs build/smoke-test the Windows installer and upload it
as an Actions artifact. PRs run checks/tests only. The workflow reads the release
from code and does not commit automatic version bumps or publish GitHub Releases.

For a release: choose `VERSION`, commit it with its changes, wait for successful
CI, and use that commit's installer artifact. A source build with missing history
fails the CI/package check rather than using the desktop's unknown-build fallback.
