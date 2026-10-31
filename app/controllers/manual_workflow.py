from __future__ import annotations

from typing import TYPE_CHECKING, Any, Sequence
from pathlib import Path
from types import SimpleNamespace
from uuid import uuid4

from PySide6 import QtCore

from app.ui.commands.box import ReplaceDetectedBlocksCommand
from app.ui.commands.translation import RetranslatePageCommand, RestoreTextItemCommand
from app.ui.canvas.text.text_item_properties import TextItemProperties
from modules.utils.workflow_state import needs_translation
from app.ui.translation_choices import TranslationChoicesDialog
from pipeline.engine import PageTask, PipelineConfig, PipelineStage

from modules.rendering.render import pyside_word_wrap, is_vertical_block
from modules.translation.processor import Translator, translation_cancelled
from modules.translation.config import TranslationRequest
from modules.translation.project_context import build_request_context
from modules.translation.story_memory import update_story_memory
from modules.utils.document_state import PROJECT_STATE_LOCK, capture_page_target, page_target_is_current
from modules.utils.common_utils import is_close
from modules.utils.language_utils import get_language_code, is_no_space_lang
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.pipeline_config import validate_ocr, validate_translator, get_config
from modules.utils.textblock import sort_blk_list
from modules.utils.translator_utils import is_there_text, set_upper_case
from modules.utils.translator_utils import is_renderable_translation

if TYPE_CHECKING:
    from app.ui.canvas.text_item import TextBlockItem
    from controller import Moxzk
    from modules.utils.textblock import TextBlock


class ManualWorkflowController:
    def __init__(self, main: Moxzk) -> None:
        self.main = main

    def _current_file_path(self) -> str | None:
        if 0 <= self.main.curr_img_idx < len(self.main.image_files):
            return self.main.image_files[self.main.curr_img_idx]
        return None

    def _selected_page_paths(self) -> list[str]:
        return self.main.get_selected_page_paths()

    def _load_page_image(self, file_path: str):
        img = self.main.image_data.get(file_path)
        if img is None:
            target = capture_page_target(self.main, file_path, content=True)
            img = self.main.image_ctrl.load_image(file_path)
            with PROJECT_STATE_LOCK:
                if img is not None and page_target_is_current(self.main, target):
                    self.main.image_data[file_path] = img
        return img


    def _capture_page_inputs(self, paths):
        targets, states = {}, {}
        with PROJECT_STATE_LOCK:
            for path in paths:
                target = capture_page_target(self.main, path, content=True)
                if target is None:
                    continue
                targets[path] = target
                state = dict(self.main.image_states.get(path, {}))
                state['blk_list'] = [block.deep_copy() for block in state.get('blk_list', [])]
                viewer = dict(state.get('viewer_state', {}))
                viewer['text_items_state'] = [dict(item) for item in viewer.get('text_items_state', [])]
                state['viewer_state'] = viewer
                states[path] = state
        return targets, states

    def _set_current_blocks_from_page_state(self, blk_list: list[TextBlock]) -> None:
        self.main.blk_list = [blk.deep_copy() if hasattr(blk, "deep_copy") else blk for blk in blk_list]

    def _serialize_rectangles_from_blocks(self, blk_list: list[TextBlock]) -> list[dict]:
        rects: list[dict] = []
        for blk in blk_list:
            x1, y1, x2, y2 = blk.xyxy
            rects.append(
                {
                    "rect": (float(x1), float(y1), float(x2 - x1), float(y2 - y1)),
                    "rotation": float(getattr(blk, "angle", 0)),
                    "transform_origin": tuple(blk.tr_origin_point) if getattr(blk, "tr_origin_point", None) else (0.0, 0.0),
                }
            )
        return rects

    def _serialize_segmentation_strokes(self, blk_list: list[TextBlock], image=None) -> list[dict]:
        strokes: list[dict] = []
        build_stroke = self.main.image_viewer.drawing_manager.make_segmentation_stroke_data
        for blk in blk_list:
            if blk.xyxy is None or len(blk.xyxy) < 4:
                continue
            stroke = build_stroke(blk, image)
            if stroke is not None:
                strokes.append(stroke)
        return strokes

    def render_missing_text(self):
        self.main.text_ctrl._commit_pending_text_command()
        if not self.main.loading.isHidden():
            return
        paths = self._selected_page_paths() or [self._current_file_path()]
        self.main.image_ctrl.save_current_image_state()
        for path in paths:
            state = self.main.image_states.get(path)
            if state is None:
                continue
            before = RetranslatePageCommand.snapshot(state)
            if path == self._current_file_path():
                self.restore_missing_text(self.main.blk_list)
                self.main.image_ctrl.save_current_image_state()
            else:
                blocks = state.get("blk_list", [])
                self._update_saved_translation_layout(state, blocks,
                    [block.translation for block in blocks], self.main.render_settings())
                stack = self.main.undo_stacks.get(path)
                if stack is not None:
                    stack.push(RetranslatePageCommand(self.main, path, before, RetranslatePageCommand.snapshot(state)))
                self.main.mark_project_dirty()
        self.main.refresh_workflow_actions()

    def block_detect(self, load_rects: bool = True) -> None:
        self.main.text_ctrl._commit_pending_text_command()
        settings = self.main.settings_page
        detection_config = PipelineConfig(
            detector_key=settings.get_tool_selection("detector") or "RT-DETR-v2",
            device="gpu" if settings.is_gpu_enabled() else "cpu",
        )
        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1:
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.image_ctrl.save_current_image_state()
            source_lang_fallback = to_canonical_language_name(
                self.main.s_combo.currentText(),
                self.main.lang_mapping,
            )

            targets, states = self._capture_page_inputs(selected_paths)

            def detect_selected_pages() -> dict[str, list[TextBlock]]:
                tasks = []
                for file_path in states:
                    if not page_target_is_current(self.main, targets[file_path]):
                        continue
                    image = self._load_page_image(file_path)
                    if image is None:
                        continue
                    state = states[file_path]
                    source_lang = state.get("source_lang", source_lang_fallback)
                    tasks.append(
                        PageTask(
                            file_path=file_path,
                            image=image,
                            stages=PipelineStage.DETECT,
                            config=PipelineConfig(detector_key=detection_config.detector_key,
                                                  device=detection_config.device, source_lang=source_lang),
                        )
                    )
                results: dict[str, list[TextBlock]] = {}
                for res in self.main.pipeline.engine.stream_batch(tasks):
                    if res.success:
                        results[res.file_path] = res.blk_list
                return results

            def on_detect_ready(results: dict[str, list[TextBlock]]) -> None:
                current_file = self._current_file_path()
                current_blocks: list[TextBlock] | None = None
                accepted = False
                for file_path, blk_list in (results or {}).items():
                    with PROJECT_STATE_LOCK:
                        if not page_target_is_current(self.main, targets.get(file_path)):
                            continue
                        state = self.main.image_states[file_path]
                        accepted = True
                        state["blk_list"] = blk_list
                        viewer_state = state.setdefault("viewer_state", {})
                        viewer_state["rectangles"] = self._serialize_rectangles_from_blocks(blk_list)
                        if file_path == current_file:
                            current_blocks = blk_list

                if current_blocks is not None:
                    if load_rects:
                        self.main.blk_list = [blk.deep_copy() if hasattr(blk, "deep_copy") else blk for blk in current_blocks]
                        self.main.pipeline.load_box_coords(self.main.blk_list)

                if accepted:
                    self.main.mark_project_dirty()

            self.main.run_threaded(
                detect_selected_pages,
                on_detect_ready,
                self.main.default_error_handler,
                self.main.on_manual_finished,
            )
            return

        if not self.main.image_viewer.hasPhoto():
            return
        self.main.image_ctrl.save_current_image_state()
        path = self._current_file_path()
        target = capture_page_target(self.main, path, content=True)
        image = self.main.image_viewer.get_image_array()
        source_lang = to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping)
        self.main.loading.setVisible(True)
        self.main.disable_hbutton_group()

        def detect_page():
            with self.main.pipeline.model_operation():
                return self.main.pipeline.engine.detect_blocks_pure(
                    image, config=detection_config, source_lang=source_lang)

        def publish_detection(blocks):
            with PROJECT_STATE_LOCK:
                if not page_target_is_current(self.main, target):
                    return
                if self._current_file_path() == path:
                    self.on_blk_detect_complete((blocks, load_rects))
                else:
                    state = self.main.image_states[path]
                    state['blk_list'] = blocks
                    if load_rects:
                        state.setdefault('viewer_state', {})['rectangles'] = self._serialize_rectangles_from_blocks(blocks)
                    self.main.mark_project_dirty()

        self.main.run_threaded(detect_page, publish_detection,
                               self.main.default_error_handler, self.main.on_manual_finished)

    def on_blk_detect_complete(self, result: tuple) -> None:
        """Handle detection completion, push undo command, and refresh rectangles."""
        blk_list, load_rects = result
        previous_blocks = [blk.deep_copy() for blk in self.main.blk_list]

        self.main.blk_list = blk_list

        source_lang = self.main.s_combo.currentText()
        source_lang_english = self.main.lang_mapping.get(source_lang, source_lang)
        rtl = True if source_lang_english == 'Japanese' else False
        self.main.blk_list = sort_blk_list(self.main.blk_list, rtl)

        if load_rects:
            stack = self.main.undo_group.activeStack()
            if stack is not None:
                command = ReplaceDetectedBlocksCommand(
                    self.main,
                    previous_blocks,
                    self.main.blk_list,
                )
                stack.push(command)
                return

        self.main.pipeline.block_detection._sync_current_page_blocks()

        if load_rects:
            blocks_to_load = blk_list
            self.main.pipeline.load_box_coords(blocks_to_load)

    def finish_ocr_translate(self, single_block: bool = False) -> None:
        if self.main.blk_list:
            if single_block:
                rect = self.main.image_viewer.selected_rect
            else:
                first_block = self.main.blk_list[0]
                rect = self.main.rect_item_ctrl.find_corresponding_rect(first_block, 0.5)
            self.main.image_viewer.select_rectangle(rect)
        self.main.set_tool("box")
        self.main.on_manual_finished()

    def ocr(self, single_block: bool = False) -> None:
        self.main.text_ctrl._commit_pending_text_command()
        if not validate_ocr(self.main):
            return
        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1 and not single_block:
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.image_ctrl.save_current_image_state()
            source_lang_fallback = to_canonical_language_name(
                self.main.s_combo.currentText(),
                self.main.lang_mapping,
            )

            targets, states = self._capture_page_inputs(selected_paths)

            def ocr_selected_pages() -> dict[str, list[TextBlock]]:
                ocr_handler = self.main.pipeline.ocr_handler
                results: dict[str, list[TextBlock]] = {}
                for file_path, state in states.items():
                    if not page_target_is_current(self.main, targets[file_path]):
                        continue
                    blk_list = state.get("blk_list", [])
                    if not blk_list:
                        continue
                    image = self._load_page_image(file_path)
                    if image is None:
                        continue
                    source_lang = state.get("source_lang", source_lang_fallback)
                    ocr_handler.recognize_missing(image, blk_list, source_lang)
                    results[file_path] = blk_list
                return results

            def on_ocr_ready(results: dict[str, list[TextBlock]]) -> None:
                current_file = self._current_file_path()
                accepted = False
                for file_path, blk_list in (results or {}).items():
                    with PROJECT_STATE_LOCK:
                        if not page_target_is_current(self.main, targets.get(file_path)):
                            continue
                        state = self.main.image_states[file_path]
                        accepted = True
                        state["blk_list"] = blk_list
                        if file_path == current_file:
                            self._set_current_blocks_from_page_state(blk_list)

                if accepted:
                    self.main.mark_project_dirty()

            self.main.run_threaded(
                ocr_selected_pages,
                on_ocr_ready,
                self.main.default_error_handler,
                lambda: self.finish_ocr_translate(single_block),
            )
            return

        viewer = self.main.image_viewer
        if not (viewer.hasPhoto() and viewer.rectangles):
            return
        self.main.image_ctrl.save_current_image_state()
        path = self._current_file_path()
        targets, states = self._capture_page_inputs([path])
        if path not in states:
            return
        origin = capture_page_target(self.main, path)
        blocks = states[path]['blk_list']
        pending = blocks
        if single_block:
            selected = self.main.pipeline.get_selected_block()
            if selected is None or selected not in self.main.blk_list:
                return
            pending = [blocks[self.main.blk_list.index(selected)]]
        image = viewer.get_image_array(include_patches=False)
        source_lang = to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping)
        self.main.loading.setVisible(True)
        self.main.disable_hbutton_group()

        def recognize_page():
            with self.main.pipeline.model_operation():
                self.main.pipeline.ocr_handler.recognize_missing(image, pending, source_lang, context_blocks=blocks)
            return blocks

        def publish_ocr(result):
            with PROJECT_STATE_LOCK:
                if not page_target_is_current(self.main, targets[path]):
                    return
                self.main.image_states[path]['blk_list'] = result
                if self._current_file_path() == path:
                    self._set_current_blocks_from_page_state(result)
                self.main.mark_project_dirty()

        def finished():
            if self._current_file_path() == path and page_target_is_current(self.main, origin):
                self.finish_ocr_translate(single_block)
            else:
                self.main.on_manual_finished()

        self.main.run_threaded(recognize_page, publish_ocr, self.main.default_error_handler, finished)

    def translate_image(
        self,
        single_block: bool = False,
        force_retranslate: bool = False,
        current_page_only: bool = False,
        page_paths: Sequence[str] | None = None,
        *, suggest_alternatives: bool = False,
    ) -> None:
        if not self.main.loading.isHidden() or getattr(self.main, "_retranslation_active", False) is True:
            return
        self.main.text_ctrl._commit_pending_text_command()
        selected_paths = list(page_paths) if page_paths is not None else self._selected_page_paths()
        if current_page_only:
            current_file = self._current_file_path()
            selected_paths = [current_file] if current_file else []
        multi_page = (len(selected_paths) > 1 or page_paths is not None) and not single_block
        before_current = None

        def finish_translation() -> None:
            indices = [selected_index] if single_block else list(range(len(self.main.blk_list)))
            changed = [self.main.blk_list[index] for index in indices
                       if (index >= len(before_current[0])
                           or self.main.blk_list[index].translation != before_current[0][index].translation
                           or self.main.blk_list[index] in self.main.text_ctrl.unrendered_blocks())]
            self.restore_missing_text(changed, undoable=False)
            self.update_translated_text_items(single_block, restoring=True, changed_blocks=changed)
            self.main.image_ctrl.save_current_image_state()
            if before_current is not None:
                stack = self.main.undo_group.activeStack()
                if stack is not None:
                    stack.push(RetranslatePageCommand(self.main, path, before_current,
                        RetranslatePageCommand.snapshot(self.main.image_states[path])))
            selected_rect = self.main.image_viewer.selected_rect
            if selected_rect is not None:
                self.main.rect_item_ctrl.handle_rectangle_selection(
                    selected_rect.mapRectToScene(selected_rect.rect())
                )
            self.main.on_manual_finished()
        if multi_page:
            self.main.image_ctrl.save_current_image_state()
            has_any_text = False
            for file_path in selected_paths:
                blk_list = self.main.image_states.get(file_path, {}).get("blk_list", [])
                if is_there_text(blk_list):
                    has_any_text = True
                    break
            if not has_any_text:
                return
            for file_path in selected_paths:
                target_lang = self.main.image_states.get(file_path, {}).get(
                    "target_lang",
                    to_canonical_language_name(
                        self.main.t_combo.currentText(),
                        self.main.lang_mapping,
                    ),
                )
                if not validate_translator(self.main, target_lang):
                    return

            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main._retranslation_active = True
            self.main.translate_button.setEnabled(False)
            self.main.cancel_button.setEnabled(True)
            self.main.progress_bar.setValue(0)
            self.main.progress_bar.setVisible(True)
            self.main.context_panel.clear_memory.setEnabled(False)
            self.main.context_panel.rebuild_memory.setEnabled(False)
            self.main.settings_page.ui.llms_page.clear_auto_story_memory.setEnabled(False)
            source_lang_fallback = to_canonical_language_name(
                self.main.s_combo.currentText(),
                self.main.lang_mapping,
            )
            target_lang_fallback = to_canonical_language_name(
                self.main.t_combo.currentText(),
                self.main.lang_mapping,
            )
            settings_page = self.main.settings_page
            render_settings = self.main.render_settings()
            self.main.retranslate_page_button.setEnabled(False)
            memory_message = (
                "Story memory will update after each group of four source pages."
                if settings_page.get_llm_settings().get("auto_story_memory_enabled", False)
                else "Automatic story memory is off. Translations will not rebuild memory."
            )
            self.main.story_memory_progress.emit(self.main.tr(memory_message))

            results: dict[str, list[TextBlock]] = {}
            page_changes = {}
            ordered_paths = [path for path in self.main.image_files if path in selected_paths
                             and is_there_text(self.main.image_states.get(path, {}).get("blk_list", []))]
            targets, states = self._capture_page_inputs(ordered_paths)
            origins = {path: capture_page_target(self.main, path) for path in states}
            failed = False
            skipped = len(selected_paths) - len(ordered_paths)
            total = len(ordered_paths)

            def progress(message, **values):
                self.main.page_translation_progress.emit(len(results), total, self.main.tr(message).format(**values))

            progress("Retranslating: {completed}/{total} pages", completed=0, total=total)

            def translate_selected_pages() -> dict[str, list[TextBlock]]:
                last_translator = None
                last_path = None
                for file_path in ordered_paths:
                    if self.main.current_worker and self.main.current_worker.is_cancelled:
                        break
                    if not page_target_is_current(self.main, targets.get(file_path)):
                        continue
                    state = states[file_path]
                    blk_list = state.get("blk_list", [])
                    before = RetranslatePageCommand.snapshot(state)
                    old_translations = [getattr(block, "translation", "") for block in blk_list]
                    if not blk_list:
                        continue
                    progress("Translating page {page}/{pages}: {name} ({completed}/{total} completed)",
                             page=self.main.image_files.index(file_path) + 1, pages=len(self.main.image_files),
                             name=Path(file_path).name, completed=len(results), total=total)
                    image = self._load_page_image(file_path)
                    if image is None:
                        raise RuntimeError(f"Could not load page image: {Path(file_path).name}")
                    source_lang = state.get("source_lang", source_lang_fallback)
                    target_lang = state.get("target_lang", target_lang_fallback)
                    pending = blk_list if force_retranslate else [
                        block for block in blk_list if needs_translation(block, target_lang)]
                    try:
                        translator = None
                        if pending:
                            translator = Translator(self.main, source_lang, target_lang)
                            request_context = build_request_context(
                                self.main, file_path, blk_list, is_llm=translator.is_llm_engine)
                            translator.translate(pending, image, request_context, force_retranslate=force_retranslate)
                    except Exception as error:
                        message = self.main.tr("Translation failed on page {page}/{pages} ({name}): {error}").format(
                            page=self.main.image_files.index(file_path) + 1, pages=len(self.main.image_files),
                            name=Path(file_path).name, error=error)
                        raise RuntimeError(message) from error
                    self._update_saved_translation_layout(state, blk_list, old_translations, render_settings)
                    with PROJECT_STATE_LOCK:
                        if not page_target_is_current(self.main, targets[file_path]):
                            continue
                        saved = self.main.image_states[file_path]
                        saved["blk_list"] = blk_list
                        saved["viewer_state"] = state["viewer_state"]
                        if self._current_file_path() == file_path:
                            self._set_current_blocks_from_page_state(blk_list)
                        results[file_path] = blk_list
                        if before is not None:
                            page_changes[file_path] = (before, RetranslatePageCommand.snapshot(saved))
                    self.main.render_state_ready.emit(file_path)
                    if translator is not None:
                        last_translator, last_path = translator, file_path
                    progress("Translated {completed}/{total} pages; checking story memory...", completed=len(results), total=total)
                    if translator is not None:
                        update_story_memory(self.main, translator, file_path, blk_list)
                if last_translator and not (self.main.current_worker and self.main.current_worker.is_cancelled):
                    update_story_memory(self.main, last_translator, last_path, results[last_path], flush=True)
                return results

            def on_translation_ready(results: dict[str, list[TextBlock]]) -> None:
                valid = [path for path in results if page_target_is_current(self.main, origins.get(path))]
                if valid:
                    self.main.batch_report_ctrl.resolve_translated_pages(valid)
                    self.main.mark_project_dirty()

            def finish_selected_pages() -> None:
                # Keep completed pages visible and saveable even if a later request fails or is cancelled.
                on_translation_ready(results)
                for path, (before, after) in page_changes.items():
                    if not page_target_is_current(self.main, origins[path]):
                        continue
                    stack = self.main.undo_stacks.get(path)
                    if stack is not None:
                        stack.push(RetranslatePageCommand(self.main, path, before, after))
                cancelled = bool(self.main.current_worker and self.main.current_worker.is_cancelled)
                self.main._retranslation_active = False
                self.main._batch_cancel_requested = False
                self.main.translate_button.setEnabled(self.main.automatic_radio.isChecked())
                self.main.cancel_button.setEnabled(self.main.automatic_radio.isChecked())
                self.main.context_panel.clear_memory.setEnabled(True)
                self.main.context_panel.rebuild_memory.setEnabled(True)
                self.main.settings_page.ui.llms_page.clear_auto_story_memory.setEnabled(True)
                if cancelled:
                    progress("Retranslation cancelled: {completed}/{total} pages completed", completed=len(results), total=total)
                elif failed:
                    progress("Retranslation stopped after an error: {completed}/{total} pages completed", completed=len(results), total=total)
                else:
                    progress("Retranslation complete: {completed}/{total} pages ({skipped} without source text skipped)", completed=len(results), total=total, skipped=skipped)
                self.main.on_manual_finished()

            def translation_failed(error):
                nonlocal failed
                failed = True
                self.main.default_error_handler(error)

            self.main.run_threaded(
                translate_selected_pages,
                None,
                translation_failed,
                finish_selected_pages,
            )
            return

        target_lang = to_canonical_language_name(
            self.main.t_combo.currentText(), self.main.lang_mapping
        )
        selected = None
        if single_block:
            selected = self.main.curr_tblock or self.main.pipeline.get_selected_block()
            if selected is None or selected not in self.main.blk_list:
                return
        requested = [selected] if single_block else self.main.blk_list
        if not force_retranslate and not any(needs_translation(block, target_lang) for block in requested):
            self.main.image_ctrl.save_current_image_state()
            self.restore_missing_text(requested)
            self.main.image_ctrl.save_current_image_state()
            self.main.on_manual_finished()
            return
        if not is_there_text(requested) or not validate_translator(self.main, target_lang):
            return
        self.main.text_ctrl._commit_pending_text_command()
        self.main.image_ctrl.save_current_image_state()
        path = self._current_file_path()
        before_current = RetranslatePageCommand.snapshot(self.main.image_states.get(path, {}))
        targets, states = self._capture_page_inputs([path])
        if path not in states:
            return
        origin = capture_page_target(self.main, path)
        blocks = states[path]['blk_list']
        handler = self.main.pipeline.translation_handler
        config = handler._get_translation_config()
        image = self.main.image_viewer.get_image_array()
        is_llm = any(name in config.translator_key for name in ('GPT', 'Claude', 'Gemini', 'Deepseek', 'Custom', 'Ollama'))
        context = handler.service.build_continuity_context(
            current_path=path, session_or_pages=self.main, config=config, blocks=blocks, is_llm=is_llm)
        selected_index = None
        if single_block:
            selected_index = self.main.blk_list.index(selected)
        request = TranslationRequest(blocks=blocks, image=image, page_path=path,
            extra_context=context, single_block_index=selected_index, force_retranslate=force_retranslate,
            only_pending=not force_retranslate)
        cancelled = translation_cancelled(self.main)
        published = False
        story_target = None
        self.main.loading.setVisible(True)
        self.main.retranslate_page_button.setEnabled(False)
        self.main.disable_hbutton_group()

        def translate_page():
            with self.main.pipeline.model_operation():
                if suggest_alternatives:
                    return handler.service.suggest_translations(request, config, cancelled)
                result = handler.service.translate_blocks(request, config, cancelled)
                if not result.success:
                    raise InterruptedError(result.error)
                return result.blocks

        choices = []

        def publish_translation(result):
            if suggest_alternatives:
                choices.extend(result)
                return
            apply_translation(result)

        def apply_translation(result):
            nonlocal published
            with PROJECT_STATE_LOCK:
                if not page_target_is_current(self.main, targets[path]):
                    return
                self.main.image_states[path]['blk_list'] = result
                if self._current_file_path() == path:
                    self._set_current_blocks_from_page_state(result)
                else:
                    old = [block.translation for block in states[path]['blk_list']]
                    self._update_saved_translation_layout(self.main.image_states[path], result, old, render_settings)
                    stack = self.main.undo_stacks.get(path)
                    if stack is not None:
                        stack.push(RetranslatePageCommand(self.main, path, before_current,
                            RetranslatePageCommand.snapshot(self.main.image_states[path])))
                published = True
                self.main.mark_project_dirty()

        def story_checkpoint():
            if not page_target_is_current(self.main, story_target) or cancelled():
                return
            from modules.translation.factory import TranslationFactory
            engine = TranslationFactory.create_engine(config, config.source_lang, config.target_lang, config.translator_key)
            update_story_memory(self.main, SimpleNamespace(is_llm_engine=is_llm, engine=engine),
                                path, blocks, config=config)

        def finish_visible():
            if self._current_file_path() == path and page_target_is_current(self.main, origin):
                finish_translation()
            else:
                self.main.on_manual_finished()

        def finished():
            nonlocal story_target
            if suggest_alternatives and choices and not cancelled():
                if self._current_file_path() == path and page_target_is_current(self.main, targets[path]):
                    def regenerate(previous, retry_cancelled):
                        with self.main.pipeline.model_operation():
                            return handler.service.suggest_translations(request, config,
                                lambda: cancelled() or retry_cancelled(), previous_translations=previous)

                    dialog = TranslationChoicesDialog(blocks[selected_index].text,
                        blocks[selected_index].translation, choices, self.main, regenerate=regenerate)
                    if dialog.exec() == dialog.DialogCode.Accepted and not cancelled():
                        draft = dialog.drafts[dialog.choices.checkedId()]
                        blocks[selected_index] = draft
                        apply_translation(blocks)
            if not published:
                self.main.on_manual_finished()
            else:
                finish_visible()
                if not single_block and is_llm and config.auto_story_memory_enabled:
                    story_target = capture_page_target(self.main, path, content=True)
                    self.main.loading.setVisible(True)
                    self.main.disable_hbutton_group()
                    self.main.run_threaded(story_checkpoint, None, self.main.default_error_handler, self.main.on_manual_finished)

        render_settings = self.main.render_settings()
        self.main.run_threaded(translate_page, publish_translation, self.main.default_error_handler, finished)

    def restore_missing_text(self, blocks, *, undoable=True):
        """Create only absent text objects, retaining the page's existing layout."""
        path = self._current_file_path()
        if path is None:
            return
        missing = self.main.text_ctrl.unrendered_blocks()
        target = to_canonical_language_name(self.main.t_combo.currentText(), self.main.lang_mapping)
        for block in blocks:
            if block not in missing or not is_renderable_translation(block.translation):
                continue
            block.object_id = block.object_id or uuid4().hex
            layout = {"target_lang": target}
            self._update_saved_translation_layout(layout, [block], [block.translation], self.main.render_settings())
            for data in layout["viewer_state"]["text_items_state"]:
                props = TextItemProperties.from_dict(data)
                if undoable:
                    stack = self.main.undo_stacks.get(path)
                    command = RestoreTextItemCommand(self.main, path, props)
                    if stack is not None:
                        stack.push(command)
                    else:
                        command.redo()
                else:
                    self.main.image_viewer.add_text_item(props)

    def _update_saved_translation_layout(self, state, blocks, old_translations, render_settings=None):
        """Replace the saved text objects too, so navigating to a page shows its new translation."""
        from app.ui.canvas.text.text_item_properties import TextItemProperties
        from modules.utils.textblock_matching import find_text_block_for_rendered_item
        from PySide6 import QtGui
        items = state.setdefault("viewer_state", {}).setdefault("text_items_state", [])
        matched = {}
        old_blocks = [block.deep_copy() for block in blocks]
        for block, old in zip(old_blocks, old_translations):
            block.translation = old
        for item in items:
            block = next((block for block in blocks if item.get("object_id")
                          and block.object_id == item["object_id"]), None)
            if block is None:
                doc = QtGui.QTextDocument()
                doc.setHtml(item.get("text", ""))
                old = find_text_block_for_rendered_item(old_blocks, *item.get("position", (0, 0)),
                    item.get("rotation", 0), doc.toPlainText(), unique=True)
                if old is not None:
                    block = blocks[old_blocks.index(old)]
            if block is not None:
                block.object_id = item.get("object_id") or block.object_id or uuid4().hex
                item["object_id"] = block.object_id
                matched[block.object_id] = block
        created = set()
        if render_settings is not None:
            from PySide6.QtGui import QColor
            from modules.rendering.emotion_fonts import font_for_block
            rs = render_settings
            language = get_language_code(state.get("target_lang", "Thai"))
            for block in blocks:
                if (block.object_id in matched or not is_renderable_translation(block.translation)
                        or getattr(block, "xyxy", None) is None):
                    continue
                x, y, width, height = block.xywh
                block.object_id = getattr(block, "object_id", "") or uuid4().hex
                props = TextItemProperties(
                    text=block.translation, font_family=font_for_block(block, rs.font_family),
                    emotion=getattr(block, "emotion", "normal"),
                    font_size=rs.max_font_size, text_color=QColor(rs.color),
                    alignment=self.main.button_to_alignment[rs.alignment_id], line_spacing=float(rs.line_spacing),
                    outline=rs.outline, outline_color=QColor(rs.outline_color) if rs.outline else None,
                    outline_width=float(rs.outline_width), bold=rs.bold, italic=rs.italic, underline=rs.underline,
                    direction=rs.direction, position=(x, y), rotation=block.angle, object_id=block.object_id,
                    width=width, height=height, vertical=is_vertical_block(block, language),
                )
                items.append(props.to_dict())
                created.add(block.object_id)
        rendered = [block for block, old in zip(blocks, old_translations) if is_renderable_translation(old)]
        by_id = {getattr(block, "object_id", ""): block for block in blocks if getattr(block, "object_id", "")}
        language = get_language_code(state.get("target_lang", "Thai"))
        for index, item in enumerate(items):
            block = by_id.get(item.get("object_id"))
            if block is None and len(items) == len(rendered):
                block = rendered[index]
            if block is None:
                continue
            new_item = block.object_id in created
            block_index = blocks.index(block)
            if not new_item and block_index < len(old_translations) and block.translation == old_translations[block_index]:
                continue
            props = TextItemProperties.from_dict(item)
            _, _, width, height = block.xywh
            width = props.width or width
            height = max(height, props.height or 0) if new_item else props.height or height
            if props.layout_target_size is not None:
                width, height = props.layout_target_size
            props.layout_target_size = (width, height)
            wrapped, size, rw, rh = pyside_word_wrap(
                block.translation, props.font_family, width, height,
                props.line_spacing, props.outline_width, props.bold, props.italic, props.underline,
                props.alignment, props.direction, props.font_size,
                min(props.font_size, render_settings.min_font_size) if new_item else props.font_size,
                props.vertical, is_no_space_lang(language), language_code=language, return_metrics=True)
            props.text = wrapped
            if new_item:
                props.font_size, props.height = size, rh
            props.layout_overflow = rw + 2 * props.outline_width > width or rh + 2 * props.outline_width > height
            item.update(props.to_dict())

    def _get_visible_text_items(self) -> list[TextBlockItem]:
        return self.main.image_viewer.text_items

    def update_translated_text_items(self, single_blk: bool, *, restoring: bool = False, changed_blocks=None) -> None:
        path = self._current_file_path()
        page_origin = capture_page_target(self.main, path)

        def set_new_text(
            text_item: TextBlockItem, 
            wrap_result: tuple,
            width: float,
            height: float,
            expected_text: str,
        ) -> None:
            if self._current_file_path() != path or not page_target_is_current(self.main, page_origin):
                return
            if text_item not in self.main.image_viewer.text_items:
                return
            block = self.main.text_ctrl._find_text_block_for_item(text_item)
            if block is None or block.translation != expected_text:
                return
            wrapped, _, rendered_width, rendered_height = wrap_result
            origin = text_item.transformOriginPoint()
            controller = self.main.text_ctrl
            suspended = controller._suspend_text_command
            controller._suspend_text_command = True
            try:
                text_item.set_plain_text(wrapped)
            finally:
                controller._suspend_text_command = suspended
            controller._last_item_text[text_item] = text_item.toPlainText()
            controller._last_item_html[text_item] = text_item.toHtml()
            controller._refresh_correction_action()
            text_item.setTextWidth(width)
            text_item.layout_target_size = (width, height)
            # Vertical layout changes its rotation origin when the document grows.
            text_item.setTransformOriginPoint(origin)
            text_item.set_layout_overflow(
                rendered_width + 2 * text_item.outline_width > width
                or rendered_height + 2 * text_item.outline_width > height
            )
            text_item.refresh_layout_overflow()

        text_items_to_process = self._get_visible_text_items()
        if changed_blocks is not None:
            text_items_to_process = [item for item in text_items_to_process
                                    if self.main.text_ctrl._find_text_block_for_item(item) in changed_blocks]
        if not text_items_to_process:
            self.finish_ocr_translate(single_blk)
            return

        rs = self.main.render_settings()
        upper = rs.upper_case
        target_lang_en = self.main.lang_mapping.get(self.main.t_combo.currentText(), None)
        trg_lng_cd = get_language_code(target_lang_en)

        def on_format_finished() -> None:
            if self._current_file_path() != path or not page_target_is_current(self.main, page_origin):
                self.main.on_manual_finished()
                return
            self._resolve_current_page_if_translated()
            for text_item in text_items_to_process:
                text_item.handleDeselection()
                blk = self.main.text_ctrl._find_text_block_for_item(text_item)
                if not (blk and blk.translation):
                    continue

                bounds = text_item.boundingRect()
                width, height = bounds.width(), bounds.height()
                if text_item.layout_target_size is not None:
                    width, height = text_item.layout_target_size
                wrap_args = (
                    blk.translation,
                    text_item.font_family,
                    width,
                    height,
                    float(text_item.line_spacing),
                    float(text_item.outline_width),
                    text_item.bold,
                    text_item.italic,
                    text_item.underline,
                    text_item.alignment,
                    text_item.direction,
                    text_item.font_size,
                    text_item.font_size,
                    text_item.vertical,
                    is_no_space_lang(trg_lng_cd),
                    trg_lng_cd,
                    True,
                )

                if restoring:
                    set_new_text(text_item, pyside_word_wrap(*wrap_args), width, height, blk.translation)
                else:
                    self.main.run_threaded(
                        pyside_word_wrap,
                        lambda wrap_res, ti=text_item, w=width, h=height, expected=blk.translation: set_new_text(
                            ti, wrap_res, w, h, expected
                        ),
                        self.main.default_error_handler,
                        None,
                        *wrap_args,
                    )

            if not restoring:
                self.main.run_finish_only(finished_callback=self.main.on_manual_finished)

        if restoring:
            on_format_finished()
        else:
            set_upper_case(self.main.blk_list, upper)
            on_format_finished()

    def _resolve_current_page_if_translated(self) -> None:
        """Remove a fully translated manual page from the batch report."""
        file_path = self._current_file_path()
        if not file_path:
            return
        blocks = self.main.image_states.get(file_path, {}).get("blk_list", self.main.blk_list)
        text_blocks = [blk for blk in blocks if getattr(blk, "text", "")]
        if text_blocks and all(getattr(blk, "translation", "") for blk in text_blocks):
            self.main.batch_report_ctrl.resolve_translated_pages([file_path])

    def inpaint_and_set(self) -> None:
        self.main.text_ctrl._commit_pending_text_command()
        if not self.main.image_viewer.hasPhoto():
            return

        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1:
            self.main.text_ctrl.clear_text_edits()
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.clean_mask_button.setEnabled(False)
            self.main.image_ctrl.save_current_image_state()
            captured_file = self._current_file_path()
            targets, states = self._capture_page_inputs(selected_paths)

            def inpaint_selected_pages() -> dict[str, list[dict]]:
                results: dict[str, list[dict]] = {}

                for file_path, state in states.items():
                    if not page_target_is_current(self.main, targets[file_path]):
                        continue
                    strokes = state.get("brush_strokes", [])
                    if not strokes:
                        continue
                    blk_list = state.get("blk_list", [])
                    image = self._load_page_image(file_path)
                    if image is None:
                        continue

                    patches = self.main.pipeline.inpainting.inpaint_page_from_saved_strokes(
                        image,
                        strokes,
                        blk_list=blk_list,
                    )


                    results[file_path] = patches

                return results

            def on_selected_inpaint_ready(results: dict[str, list[dict]]) -> None:
                current_file = self._current_file_path()
                processed_any = False
                admitted = set()

                for file_path, patches in (results or {}).items():
                    if not page_target_is_current(self.main, targets.get(file_path)):
                        continue
                    admitted.add(file_path)
                    stack = self.main.undo_stacks.get(file_path)
                    if stack is not None:
                        stack.beginMacro("inpaint")
                    try:
                        if patches:
                            self.main.image_ctrl.on_inpaint_patches_processed(patches, file_path)
                    finally:
                        if stack is not None:
                            stack.endMacro()

                    state = self.main.image_states.get(file_path)
                    if state is not None:
                        state['brush_strokes'] = []
                    processed_any = True

                if current_file in admitted:
                    self.main.image_viewer.clear_brush_strokes(page_switch=True)


                if processed_any:
                    self.main.mark_project_dirty()

            self.main.run_threaded(
                inpaint_selected_pages,
                on_selected_inpaint_ready,
                self.main.default_error_handler,
                self.main.on_manual_finished,
            )
            return

        if self.main.image_viewer.has_drawn_elements():
            self.main.text_ctrl.clear_text_edits()
            self.main.image_ctrl.save_current_image_state()
            path = self._current_file_path()
            target = capture_page_target(self.main, path, content=True)
            image = self.main.image_viewer.get_image_array()
            mask = self.main.image_viewer.get_mask_for_inpainting()
            blocks = [block.deep_copy() for block in self.main.blk_list]
            config = get_config(self.main.settings_page)
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.clean_mask_button.setEnabled(False)

            def clean_page():
                with self.main.pipeline.model_operation():
                    cleaned = self.main.pipeline.inpainting.inpaint_image(image, mask, config, blk_list=blocks)
                    return self.main.pipeline.get_inpainted_patches(mask, cleaned)

            def publish_clean(patches):
                if not page_target_is_current(self.main, target):
                    return
                stack = self.main.undo_stacks.get(path)
                if stack is not None:
                    stack.beginMacro("inpaint")
                try:
                    self.main.image_ctrl.on_inpaint_patches_processed(patches, path)
                    self.main.image_states[path]['brush_strokes'] = []
                    if self._current_file_path() == path:
                        self.main.image_viewer.clear_brush_strokes()
                finally:
                    if stack is not None:
                        stack.endMacro()

            self.main.run_threaded(clean_page, publish_clean,
                                   self.main.default_error_handler, self.main.on_manual_finished)

    def blk_detect_segment(
        self, 
        result: tuple[list[TextBlock], bool]
    ) -> None:
        
        blk_list, load_rects = result
        self.main.blk_list = blk_list
        self.main.undo_group.activeStack().beginMacro("draw_segmentation_boxes")
        image = self.main.image_viewer.get_image_array()
        for blk in self.main.blk_list:
            if blk.xyxy is not None:
                stroke = self.main.image_viewer.drawing_manager.make_segmentation_stroke_data(blk, image)
                self.main.image_viewer.draw_segmentation_lines(blk.xyxy, stroke=stroke)
        self.main.undo_group.activeStack().endMacro()

    def load_segmentation_points(self) -> None:
        self.main.text_ctrl._commit_pending_text_command()
        if self.main.image_viewer.hasPhoto():
            self.main.text_ctrl.clear_text_edits()
            self.main.set_tool("brush")
            self.main.disable_hbutton_group()
            self.main.image_viewer.clear_rectangles()

            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()

            selected_paths = self._selected_page_paths()
            if len(selected_paths) > 1:
                self.main.image_ctrl.save_current_image_state()
                captured_file = self._current_file_path()
                targets, states = self._capture_page_inputs(selected_paths)

                def compute_selected_bboxes() -> dict[str, tuple[list[TextBlock], list[dict]]]:
                    results = {}
                    for file_path, state in states.items():
                        if not page_target_is_current(self.main, targets[file_path]):
                            continue
                        blk_list = state.get("blk_list", [])
                        if not blk_list:
                            continue
                        image = self._load_page_image(file_path)
                        if image is None:
                            continue
                        strokes = self._serialize_segmentation_strokes(blk_list, image)
                        results[file_path] = (blk_list, strokes)
                    return results

                def on_selected_bboxes_ready(results: dict[str, tuple[list[TextBlock], list[dict]]]) -> None:
                    current_file = self._current_file_path()
                    admitted = set()
                    for file_path, (blk_list, strokes) in (results or {}).items():
                        if not page_target_is_current(self.main, targets.get(file_path)):
                            continue
                        admitted.add(file_path)
                        state = self.main.image_states.get(file_path)
                        if state is None:
                            continue
                        state["blk_list"] = blk_list
                        viewer_state = state.setdefault("viewer_state", {})
                        viewer_state["rectangles"] = []
                        state["brush_strokes"] = strokes
                        if file_path == current_file:
                            self._set_current_blocks_from_page_state(blk_list)

                    if current_file in admitted:
                        stack = self.main.undo_stacks[current_file]
                        stack.beginMacro("draw_segmentation_boxes")
                        try:
                            for stroke in results[current_file][1]:
                                self.main.image_viewer.draw_segmentation_lines(None, stroke=stroke)
                        finally:
                            stack.endMacro()

                    if admitted:
                        self.main.mark_project_dirty()

                def on_selected_bboxes_error(error_tuple: tuple) -> None:
                    self.main.default_error_handler(error_tuple)

                self.main.run_threaded(
                    compute_selected_bboxes,
                    on_selected_bboxes_ready,
                    on_selected_bboxes_error,
                    self.main.on_manual_finished,
                )
                return

            self.main.image_ctrl.save_current_image_state()
            path = self._current_file_path()
            target = capture_page_target(self.main, path, content=True)
            image = self.main.image_viewer.get_image_array()
            stack = self.main.undo_stacks.get(path)

            def publish_segmentation(results):
                if self._current_file_path() != path or not page_target_is_current(self.main, target):
                    return
                if stack is not None:
                    stack.beginMacro("draw_segmentation_boxes")
                try:
                    for block, stroke in results:
                        if stroke is not None:
                            self.main.image_viewer.draw_segmentation_lines(block.xyxy, stroke=stroke)
                finally:
                    if stack is not None:
                        stack.endMacro()

            if self.main.blk_list:
                pending = self.main.text_ctrl.unrendered_blocks() or self.main.blk_list
                blocks = [block.deep_copy() for block in pending]

                def compute_strokes():
                    return [(block, self.main.image_viewer.drawing_manager.make_segmentation_stroke_data(block, image)) for block in blocks]
            else:
                source_lang = to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping)

                def compute_strokes():
                    with self.main.pipeline.model_operation():
                        blocks = self.main.pipeline.engine.detect_blocks_pure(image, source_lang=source_lang)
                    return [(block, self.main.image_viewer.drawing_manager.make_segmentation_stroke_data(block, image)) for block in blocks]

            self.main.run_threaded(compute_strokes, publish_segmentation,
                                   self.main.default_error_handler, self.main.on_manual_finished)

    def _on_segmentation_bboxes_ready(
        self, 
        results: Sequence[tuple[TextBlock, Any] | TextBlock]
    ) -> None:
        for blk, stroke in results:
            if stroke is not None:
                self.main.image_viewer.draw_segmentation_lines(blk.xyxy, stroke=stroke)
        self.main.undo_group.activeStack().endMacro()
