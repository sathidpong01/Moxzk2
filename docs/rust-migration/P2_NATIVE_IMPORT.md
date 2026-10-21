# Native raster project creation —15 October2026

The existing storage library now exposes `create_project_from_rasters` for
ordered PNG/JPEG/WebP files. The caller supplies explicit languages and the
native decoder callback; storage has no Qt dependency. The Qt CLI's `--import`
and editor's **New from images** action use the existing exact decoder and
create a new FORMAT2 `.mxpr`. Originals stay encoded, content-addressed and lazy.

Each page gets a distinct stored key, including duplicate Unicode basenames.
Creation streams inputs into a same-directory temporary SQLite transaction,
checks/reopens the result, synchronizes and publishes without overwriting an
existing file. Limits are512 pages,128MiB per encoded input,2GiB total input and
bounded decoded dimensions. Qt validation also applies its16384/64MP limits.
No original input is modified. New editor projects currently default to Auto/Thai;
preferences/language controls remain part of settings integration.

`build/native-import-03/report.json` passes four synthetic pages across PNG,
JPEG and WebP: exact original bytes/order, duplicate basenames, lazy Python
reopen, Python save/native reopen, exact native compositor pixels, existing
destination preservation, malformed later input with no publication/temp leak
and unsupported-format rejection. Storage's10 native tests and strict Clippy
pass. The native GUI route builds, but file-dialog interaction is not manually
verified. Imported blank pages still need manual-object/processing integration.

The first oracle incorrectly expected an empty cache; the retained reader uses
None placeholders. The second exposed a real headless ProjectSession bug:
`get_page_image` returned those None entries and did not materialize registered
blob paths. It now uses the existing production materializer and treats None as
not yet loaded. Its persisted SQLite regression preserves original project
bytes and confirms the next read reuses cached pixels; all6 session tests pass.
The first regression cleanup hit a cached SQLite handle on Windows; scoped
connection cleanup fixes it without suppressing errors. Failed oracle outputs
remain under native-import-01/02. This is a corrected reference bug, not a
weakened native import comparison.

No model download/inference/provider API request occurs in this checkpoint.
ZIP/comic/PDF/PSD import is not added. P2/P7 and the complete import→process→edit
workflow remain open.
