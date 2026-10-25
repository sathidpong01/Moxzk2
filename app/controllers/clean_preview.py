"""Page-bound, undoable text cleaning with a disposable mask preview."""

from copy import deepcopy
import traceback

import numpy as np
from PySide6 import QtCore

from app.ui.clean_preview import CleanPreviewDialog
from app.ui.commands.inpaint import PatchInsertCommand
from modules.utils.device import resolve_device
from modules.utils.image_utils import collect_block_mask_data
from modules.utils.pipeline_config import get_config, get_inpainter_backend, inpaint_map
from pipeline.inpainting import InpaintingHandler


def standard_mask(image, blocks):
    mask = np.zeros(image.shape[:2], np.uint8)
    for entry in collect_block_mask_data(image, blocks, require_text_or_translation=False, clip_to_bubble=True):
        x1, y1, x2, y2 = entry["bounds"]
        mask[y1:y2, x1:x2] |= entry["mask"]
    return mask


class CleanPreviewController(QtCore.QObject):
    def __init__(self, main):
        super().__init__(main)
        self.main = main
        self.dialog = None
        self._generation = 0

    def _snapshot(self):
        main, viewer = self.main, self.main.image_viewer
        index = main.curr_img_idx
        if not viewer.hasPhoto() or not 0 <= index < len(main.image_files):
            return None
        selected = [main.text_ctrl._find_text_block_for_item(item) for item in viewer.get_selected_text_items()]
        selected_indices = {index for index, block in enumerate(main.blk_list) if block in selected}
        blocks = [block.deep_copy() for block in main.blk_list]
        image = viewer.get_image_array(include_patches=True)
        source = viewer.get_image_array(include_patches=False)
        if image is None or source is None:
            return None
        if image.shape != source.shape:
            raise ValueError("Clean preview source and displayed image sizes differ")
        checked = selected_indices if selected_indices else set(range(len(blocks)))
        return image.copy(), source.copy(), blocks, checked, main.image_files[index]

    def open(self):
        if self.dialog is not None and self.dialog.isVisible():
            self.dialog.raise_()
            return
        if self.main.task_runner_ctrl.is_processing_queue:
            return
        self.main.text_ctrl._commit_pending_text_command()
        try:
            snapshot = self._snapshot()
        except Exception as error:
            self.main.default_error_handler((type(error), error, traceback.format_exc()))
            return
        if snapshot is None:
            return
        image, source, blocks, checked, path = snapshot
        dialog = CleanPreviewDialog(image, blocks, checked, self.main)
        self.dialog = dialog
        revision = self.main._dirty_revision
        paths = tuple(self.main.image_files)
        stack = self.main.undo_stacks.get(path)
        stack_index = stack.index() if stack is not None else None
        current_index = self.main.curr_img_idx

        def bound():
            return (self.dialog is dialog
                    and self.main._dirty_revision == revision and tuple(self.main.image_files) == paths
                    and self.main.curr_img_idx == current_index
                    and stack is not None and self.main.undo_stacks.get(path) is stack
                    and stack.index() == stack_index)

        def run(work, ready, status):
            self._generation += 1
            dialog.set_busy(True)
            generation, mask_revision = self._generation, dialog.revision
            dialog.status.setText(status)

            def current():
                return (bound() and dialog.isVisible() and self._generation == generation
                        and dialog.revision == mask_revision)

            def done(value):
                if current():
                    try:
                        ready(value)
                    except Exception as error:
                        failed((type(error), error, traceback.format_exc()))

            def failed(error):
                if current():
                    message = str(error[1] if isinstance(error, tuple) and len(error) > 1 else error)
                    dialog.status.setText(message)
                    self.main.default_error_handler(error)

            def finished():
                if self.dialog is dialog and dialog.isVisible() and self._generation == generation:
                    if not bound():
                        dialog.result = None
                        dialog.status.setText(self.tr("The project changed. Close this preview and open it again."))
                    dialog.set_busy(False)

            self.main.run_threaded(work, done, failed, finished)

        def generate():
            dialog.invalidate_result()
            blocks_to_clean = deepcopy(dialog.selected_blocks())
            detailed = dialog.method.currentIndex() == 1

            def work():
                if detailed:
                    from modules.detection.ctd_mask import CTDMaskGenerator
                    return CTDMaskGenerator().generate_mask(source, blocks_to_clean)
                return standard_mask(source, blocks_to_clean)

            run(work, dialog.set_mask, self.tr("Generating mask… CTD may download its model on first use.")
                if detailed else self.tr("Generating mask…"))

        def preview():
            dialog.invalidate_result()
            mask = dialog.view.mask_array()
            blocks_to_clean = deepcopy(dialog.selected_blocks())
            config = get_config(self.main.settings_page)
            key = self.main.settings_page.get_tool_selection("inpainter")
            backend = get_inpainter_backend(key)
            device = resolve_device(self.main.settings_page.is_gpu_enabled(), backend)
            cache_key = (key, backend, device)
            cache = self.main.pipeline.inpainting
            cached = cache.inpainter_cache if cache.cached_inpainter_key == cache_key else None

            def work():
                model = cached if cached is not None else inpaint_map[key](device, backend=backend)
                handler = InpaintingHandler(None)
                handler.inpainter_cache = model
                cleaned = handler.inpaint_image(image, mask, config, blocks_to_clean)
                if not isinstance(cleaned, np.ndarray) or cleaned.shape != image.shape or cleaned.dtype != np.uint8:
                    raise RuntimeError("Clean returned an invalid image")
                # The editable red mask is the user's explicit permission to change pixels.
                cleaned = np.where(mask[:, :, None] > 0, cleaned, image)
                return cleaned, model

            def ready(value):
                cleaned, model = value
                cache.inpainter_cache, cache.cached_inpainter_key = model, cache_key
                if not np.any(cleaned != image):
                    dialog.status.setText(self.tr("No image pixels changed. Adjust the mask if letters remain."))
                    return
                dialog.set_result(cleaned)

            run(work, ready, self.tr("Cleaning the preview…"))

        def apply():
            if not bound() or dialog.result is None:
                return
            changed = np.where(np.any(dialog.result != image, axis=2), 255, 0).astype(np.uint8)
            patches = InpaintingHandler(None)._get_regular_patches(changed, dialog.result)
            if patches:
                stack.push(PatchInsertCommand(self.main, patches, path, display=True))
                self.main.mark_project_dirty()

        def closed(_result):
            self._generation += 1

        dialog.generate_requested.connect(generate)
        dialog.preview_requested.connect(preview)
        dialog.accepted.connect(apply)
        dialog.finished.connect(closed)
        dialog.open()
        if blocks:
            generate()
