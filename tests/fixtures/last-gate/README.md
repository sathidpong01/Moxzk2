# The Last Gate

An original ten-page action manga for Moxzk Avalonia regression testing. Mira challenges Ren at a storm-battered dam, then discovers why he is holding the failing floodgate. Each edition uses the same ten inked pages with separately composed dialogue, captions, and sound effects. Each image contains eight spoken dialogue balloons. Captions and sound effects appear alongside them.

| Edition | Images | Writing directions |
| --- | ---: | --- |
| [English](en/) | 10 | Horizontal |
| [Simplified Chinese](zh-Hans/) | 10 | Horizontal and vertical |
| [Japanese](ja/) | 10 | Horizontal and vertical |

Import the PNGs from one language folder in filename order, from `01-crossing.png` to `10-truce.png`. Matching filenames identify the same scene across editions. Page and panel sequence is shared. Vertical lettering reads top to bottom, with columns ordered right to left.

## Coverage

| Pages | Cases to compare |
| --- | --- |
| 01–02 | Clear dialogue in white ovals, boxed narration, faint rain lettering, a black speech balloon, and an angled impact over a gauntlet. |
| 03–04 | Jagged shout balloons, irregular outlined lettering over the fighters, small low-contrast marks over artwork, and white lettering over a near-black panel. |
| 05–06 | Angled sound over chain and whitewater, white-on-black dialogue, vertical CJK lettering, and faint sound over machinery. |
| 07–08 | Dense effects on gate hardware and across the swing, alternating readable dialogue and shouts, and oversized impact lettering. |
| 09–10 | Inverse lettering directly over steel, an oversized effect over water, a small hand-lettered sound, and a return to clean dialogue. |

[manifest.json](manifest.json) records file hashes, page sizes, the scene sequence, and a transcript for each lettering region. Match the region ID across editions. The kind field identifies dialogue, narration, or an effect. Dialogue regions run in story order within the page. Each `textBounds` value is `[left, top, width, height]` in source pixels from the upper-left corner. Use these approximate, axis-aligned text crops for OCR and visual checks. The frameBounds field records the approximate outer bounds of each lettered frame or balloon, including its tail. `renderedLines` preserves explicit line and column breaks separately from the joined transcript.

## Running a comparison

1. Import the same numbered page or the entire language folder into a new project. Keep the pages in filename order.
2. Run Detect and record missed, merged, split, and extra candidates. Use the scene and region IDs to compare the same cases across languages or app builds.
3. For an OCR-only comparison, use the manifest crops to hold detection constant. Record the selected model and normalize line wrapping consistently when comparing characters. For an end-to-end check, use the detector output as the OCR input.
4. For Clean, compare a white balloon, a black speech balloon, an effect over machinery, and an effect over a character. Check preservation of outlines, hatching, and background texture. The manifest provides text crops. Judge the resulting artwork visually.
5. Use the same PNG hash, app build, settings, and model state when comparing timings or reviewing regressions.

The built-in image generator created the inked pages. The dialogue and effects were typeset separately so the text and matching regions could be recorded at creation. The synthetic set covers targeted rendering cases and supports repeatable inputs for comparison. [Generation prompts](PROMPTS.md)

## Fixture validation

Moxzk's image importer decoded all 30 PNGs and created thumbnails through Avalonia's headless Skia renderer. Each page is 1024 × 1536 pixels. All SHA-256 hashes and 309 text-region bounds were checked against the files, including 240 speech balloons. Each of the 30 images contains exactly eight speech balloons. The set contains 4 Chinese and 12 Japanese vertical regions. The project's Release build and standard smoke suite also passed.
