# Icon Attribution & Provenance

All UI icons under `assets/*.svg` are 24×24 stroke-based SVGs styled for Moxzk's dark theme (`stroke="#e5e8ed"`, `stroke-width="2"`, `stroke-linecap="round"`, `stroke-linejoin="round"`).

## 1. Storytold PhotoCraft & Lucide Icons

The following icons are sourced from [Storytold PhotoCraft](https://github.com/storytold/photocraft/tree/1ca26a08e2291610dc44abf6f87eed2ecf8572ee/assets/icons) (commit `1ca26a08e2291610dc44abf6f87eed2ecf8572ee`) and [Lucide Icons](https://lucide.dev/), adapted with dark-theme stroke color `#e5e8ed`:

- **Explicit Storytold PhotoCraft selections** (per `docs/research/STORYTOLD_RUST_REFERENCES.md`):
  - `image-plus.svg` (Import image)
  - `type.svg` (Add text box / Typography)
  - `pipette.svg` (Eyedropper / Color picker)
  - `redo-2.svg` (Redo)
  - `ellipsis.svg` (More tools menu)
  - `x.svg` (Close / Cancel)
  - `message-square.svg` / `inspector-story.svg` (Story context tab)
- **Lucide standard UI icons**:
  - `align-center.svg`, `align-left.svg`, `align-right.svg`, `arrow-right.svg`, `chevron-down.svg`, `clean.svg` (`eraser`), `delete.svg` (`trash-2`), `detect-batch.svg` / `run.svg` (`play`), `detect-region.svg` (`scan`), `eye.svg`, `eye-off.svg`, `fit.svg` (`maximize`), `geometry.svg` (`frame`), `gpu.svg` (`cpu`), `hand.svg`, `help.svg` (`circle-help`), `inspector-layers.svg` (`layers`), `inspector-properties.svg` (`sliders-horizontal`), `install-model.svg` (`download`), `layer-back.svg` (`chevrons-down`), `layer-front.svg` (`chevrons-up`), `minus.svg`, `outline.svg` (`type-outline`), `page-down.svg` (`arrow-down`), `page-remove.svg` (`trash-2`), `page-up.svg` (`arrow-up`), `plus.svg`, `project-export.svg` (`file-output`), `project-new.svg` (`file-plus`), `project-open.svg` (`folder-open`), `project-recovery.svg` / `retry.svg` (`rotate-ccw`), `project-save.svg` (`save`), `project-save-as.svg` (`file-pen`), `refresh.svg` (`refresh-cw`), `report.svg` (`clipboard-list`), `search.svg`, `select.svg` (`mouse-pointer-2`), `settings.svg`, `stop.svg` (`square`), `toast-error.svg` (`octagon-alert`), `toast-history.svg` (`bell`), `toast-info.svg` (`info`), `toast-success.svg` (`circle-check`), `toast-warning.svg` (`triangle-alert`), `translate.svg` (`languages`), `undo.svg` (`undo-2`), `warning.svg` (`circle-alert`).

**License:** ISC License (Lucide Icons and Contributors), with Feather-derived icons under the MIT License (Cole Bemis). Full license text is included in [LICENSE-lucide.txt](LICENSE-lucide.txt).

## 2. Moxzk Avalonia Reference Icons

Moxzk-specific domain icons without a direct Lucide/PhotoCraft equivalent are converted from `src/Moxzk.Desktop/Resources/EditorIcons.axaml` in Moxzk Avalonia `main` (commit `f859188d8c8d3936975ea9ae566a15ce571e5607`, Apache-2.0):

- `add-region.svg`, `add-text.svg`, `api-key.svg`, `color-adjust.svg`, `copy-style.svg`, `edit-source.svg`, `edit-text.svg`, `erase-paint.svg`, `font-size.svg`, `inspector-panel.svg`, `install-reader.svg`, `move.svg`, `move-page.svg`, `outline-color.svg`, `page-insert.svg`, `pages-panel.svg`, `paint-brush.svg`, `remove-page.svg`, `remove-region.svg`, `resize.svg`, `source-region.svg`, `spacing.svg`, `text-color.svg`, `text-fit.svg`, `toast-stop.svg`, `window-maximize.svg`, `window-restore.svg`.
