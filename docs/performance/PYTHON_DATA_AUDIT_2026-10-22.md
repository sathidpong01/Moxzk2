# Python S1/S7 project-data audit — 22 October 2026

Result: the 33-page Kiwi GUI lane preserves the canonical project, history, patches, and all 32 unedited pages. Only 14 leaf differences occur on the edited final page. The production direct/snapshot paths produce identical databases. Fresh GUI saves omit 59 **unreferenced** original blob rows; this is recorded below rather than described as exact physical preservation.

This audit uses `tools/audit_python_project.py`. It opens compared databases through SQLite `mode=ro`, does not start a GUI/model/provider, and writes only to a new directory below `build/`. The production probe loads a byte copy through the actual `ProjectDecoder`, including Qt types, and uses the actual direct writer and `snapshot_project_state`. It does not instantiate preferences, keyring, or inference configuration.

## Reproduction and evidence

```powershell
.venv/Scripts/python.exe -m pytest tests/test_python_project_audit.py -q
.venv/Scripts/python.exe tools/audit_python_project.py `
  --source 'image tester/Kiwi bubble tea.mxpr' `
  --compare build/python-workflow/optimization-kiwi-05/kiwi-input-copy.mxpr `
  --compare build/python-workflow/optimization-kiwi-05/kiwi-saved.mxpr `
  --compare build/python-workflow/optimization-kiwi-05/kiwi-save-as.mxpr `
  --zip build/python-workflow/optimization-kiwi-05/kiwi-selected.zip `
  --production-probe --baseline build/python-save/kiwi/direct.mxpr `
  --output build/python-workflow/data-audit-2026-10-22-evidence
```

Use a fresh output directory when rerunning. Tests: **2 passed**, including unknown-field removal, history change, referenced-asset loss, privacy of printed values, missing-input rejection, and unchanged input bytes. Full hashed differences and row counts are in ignored local `build/python-workflow/data-audit-2026-10-22-evidence/audit.json`. The command exit status checks source immutability; semantic differences are findings requiring interpretation, not automatically accepted changes.

Owner SHA-256 before/after, identical to the GUI input copy:

`446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285`

GUI Saved and Save As are byte-identical:

`c9d19a21f9b8ae03edcd398c20707ab5ca7ca9d7aa1d3eee1a9856c209fd307f`

Direct and snapshot outputs from this run are byte-identical:

`2b159d3b241e91f7d4743be1f185af7367ffaec2cda3aa1a03c4531b48032e50`

Extraction paths vary between runs, so physical hashes of newly generated probe files also vary. The loaded input copy remains identical to the owner input.

## Canonical comparison

Canonicalization replaces only known page paths with their ordered page index, resolves image reference numbers to stored content hashes, compares image hash/name metadata without extraction ID numbers, and treats `displayed_images` and `summarized_story_pages` as sets. It retains page order, history order, arbitrary manifest/page/block data, text values, viewport values, and unknown fields. Differences report SHA-256 values; owner text is not copied to evidence. Unknown field names are hashed too.

| Comparison | Canonical leaf differences | Changed pages | Referenced blobs missing | Invalid blob content hashes |
|---|---:|---:|---:|---:|
| Owner → GUI input copy | 0 | 0 | 0 | 0 |
| Owner → GUI Saved | 14 | 1 (index 32) | 0 | 0 |
| Owner → GUI Save As | 14 | 1 (index 32) | 0 | 0 |
| Owner → production direct copied-DB save | 0 | 0 | 0 | 0 |
| Production direct → snapshot | 0 | 0 | 0 | 0 |
| 21 October direct baseline → new direct | 0 | 0 | 0 | 0 |

The 14 final-page differences are precisely ten block object IDs, the first block's translation, its rendered text, its rendered height, and one viewport-center coordinate. These correspond to the GUI lane's edit, legacy ID adoption, text geometry update, and viewport movement. There is no extra manual-marker change in these particular saved files. No canonical changes occur in the manifest, history references/order, history index, patches, other page fields, Story facts, or unknown fields. All SQLite integrity checks return `ok`.

## Physical tables and unreferenced storage

| Table | Owner / input copy | GUI Saved / Save As | Direct / snapshot | Prior direct baseline |
|---|---:|---:|---:|---:|
| `meta` | 1 | 1 | 1 | 1 |
| `project_manifest` | 1 | 1 | 1 | 1 |
| `page_state` | 33 | 33 | 33 | 33 |
| `project_state` | 0 | 0 | 0 | 0 |
| `blobs` | 463 | 404 | 463 | 463 |
| `batch_report` | 1 | 1 | 1 | 1 |
| `source_fingerprints` | 1431 | 404 | 1431 | 1431 |

Every original blob row is exactly preserved in the direct and snapshot copied-DB paths, matching the earlier [copy audit](python-save-2026-10-21/kiwi-copy-audit.json). Direct and snapshot have **zero raw table-row differences**, including batch report, fingerprints and all encoded Qt values. Comparing the old direct baseline with the new direct output preserves exact raw rows in `meta`, `blobs`, `batch_report`, `project_state`, and `source_fingerprints`; all 33 page row keys/blobs and the manifest differ because their materialized paths differ. Their canonical data is identical.

The GUI paths start fresh output databases: 404 blob rows are exact original rows, no new blob contents appear, and 59 original rows are absent. Those rows comprise **53 patches + 6 images, 3,106,566 bytes**. None of their hashes is referenced anywhere in the original manifest, page rows, legacy project-state rows, or batch report. All referenced original images/patches/history hashes remain present and every stored blob matches its SHA-256 content address. The machine-readable report retains all 59 removed hashes for inspection. No evidence of active asset/history loss was found; exact preservation of unreferenced physical storage is not claimed for fresh Save As.

The GUI fingerprint table has 1,431 old rows removed and 404 new rows added, reflecting newly materialized input locations and a fresh cache. These are file-path/mtime lookup records. Canonical asset identity is checked independently by the manifest and blob hashes. `batch_report` remains an exact original raw row in every path.

## Selected ZIP and limits

Selected ZIP CRC passes; it has one entry, 660,092 uncompressed bytes. ZIP SHA-256:

`0a1e69c1f6745ed55a9efba4a286a63dc43e0214d8933b948b4626d03d72a833`

Entry content SHA-256:

`e6bd066425f3cd0c053a570e8360779326c8608c4651a7c37361413f93055663`

This checks archive integrity and output identity, not rendered translation correctness. This agent did not repeat the GUI lane, inspect exported pixels, run AI/GPU work, or measure full-chapter/ten-batch resources. Those are separate S7 gates. The audit recognizes current v2 image/patch reference fields; arbitrary future unknown reference conventions require extending that integrity check, while unknown values themselves remain in the semantic diff.

## Final raw chapter outputs

The final raw-chapter comparison initially reported 24 differences solely in the order of `manifest.summarized_story_pages`. Production loads that field into a set and serializes sorted absolute paths; extraction-directory changes can alter that serialized order. The audit now sorts this known set **after** mapping paths to page identities. A red/green regression covers the changed path sort order, actual summarized-page membership loss, and preservation of order-sensitive `loaded_images`. Other lists remain ordered. Focused audit tests after this correction: **3 passed in 0.20 s**, separate from the root agent's full-suite run.

Command: run the same tool with source `build/python-workflow/modern-chapter-02/raw-saved.mxpr`, comparisons `raw-save-as.mxpr` and `project.mxpr` from that directory, `--zip .../edited.zip`, and output `build/python-project-audit/modern-final-02`. Both comparisons have **zero canonical differences**, zero missing referenced blobs, zero invalid content hashes, and all **191 blob rows exactly equal**. The source is unchanged at SHA-256 `4903e0c4c178a3793a84b1440cc0fa983bfcab3a4c07613af547eff7a4b9269b`.

The separate edited ZIP audit passes CRC for all **28 entries**, totaling **5,848,943 uncompressed bytes**. ZIP SHA-256: `2d80a706e72a2d67233833ea1a3f6b56b6b52ddefaad18ccb9a6744dab7bf28a`. This invocation audits the edited archive; the earlier selected ZIP remains a separate check. Complete per-entry hashes are in `build/python-project-audit/modern-final-02/audit.json`. No AI/GPU work or rendered-pixel evaluation was performed for this audit.
