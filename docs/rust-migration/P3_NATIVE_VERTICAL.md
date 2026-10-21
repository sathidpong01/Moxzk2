# Native vertical text and formatting —15 October2026

The existing Qt bridge now installs a private QAbstractTextDocumentLayout for
saved vertical text. It retains Moxzk's column/wrapping/spacing, shaped Qt lines,
font fallback, punctuation placement, outlines, dimensions, transforms and
clipping. It uses existing Qt infrastructure; no alternate rendering/runtime
framework or format change is introduced.

`build/native-vertical-page-final-01/comparison.json` passes19/19 independent full
Python-save-renderer comparisons with exact RGB pixels, exact local document
bounds and coverage of every expected UTF-16 text unit. Cases include Thai,
CJK/Latin, emoji/supplementary characters, paragraphs/spaces, rich spans,
outlines, wrapping, rotation/scale/origin, clipping, RTL and automatic sizes.
The previous horizontal owner regression remains88/88 exact at
`build/native-owner-after-vertical-01/comparison.json`; source hash is unchanged.

The public formatter now handles vertical styles too. Vertical line spacing
changes layout metadata rather than horizontal paragraph CSS, matching the
retained setter. `build/native-format-vertical-final-01/comparison.json`
passes57/57 exact canonical HTML/metadata and persisted pixels for both the
separate-process Rust CLI and same-application native ABI. It includes whole/
partial selections and large unknown signed/unsigned integer metadata. Rust
merges only formatted fields back into the original JSON item, preserving
unrelated values that Qt's double-based JSON would round. Invalid final changes
still publish no result. Live selection/direction differences stay separately
reported; persisted parity is not a physical-IME/canvas-caret claim.

The first probe matched14/15 cases; the emoji case differed1116 pixels, then181
after a scalar-index adaptation. That initially exposed a reference defect:
the old Python loop also lost trailing text after supplementary characters.
A real Qt-layout regression failed6 versus7 UTF-16 units. Both implementations
now use Qt's UTF-16 offsets consistently; QPainterPath still handles complete
Unicode scalars. No character is skipped to pass pixel parity. The four added
supplementary-character regressions all pass. The earlier pixel-only15-case
checkpoint is superseded by the stronger19-case coverage check.

Exact bounds checks also caught a1ULP spacing difference: use the source's
`1.15-1.0` operation and round-trip JSON floats, not a decimal approximation.
Warnings-as-errors rejected Qt's deprecated uint UCS4 overload; the native
path uses char32_t. One oracle started before DLL build completion and read old
metadata; its failure is retained, and the corrected run verifies staged hashes.

The first expanded formatter run exposed another reference bug: the hand-built
font cache key omitted underline, so warmed and fresh painter-path geometry
disagreed and one vertical case differed964 pixels. The cache now uses Qt's
QFont.key and the actual ascent; the warm-versus-fresh regression passes. No
native geometry tolerance or old-cache imitation was introduced.

Source fixes are in the existing Python release as well as the native port.
The2 focused Python regressions, native warnings-as-errors compilation/linking,
3 Qt Rust tests, strict Clippy and locked offline release pass. Failed directories
native-vertical-page-01..05 and native-format-vertical-01 remain available.

G1/P3 are partial: direct canvas caret/hit-testing, interactive selection/outline
tools, physical Windows IME/DPI, font installation and complete search/settings
integration still require work. The saved renderer and sidebar formatter do not
prove those interactions.
