from __future__ import annotations

from typing import TYPE_CHECKING, Any, Sequence
from pathlib import Path
from uuid import uuid4

from PySide6 import QtCore

from app.ui.commands.box import ReplaceDetectedBlocksCommand
from app.ui.commands.translation import RetranslateBlocksCommand, RetranslatePageCommand
from pipeline.engine import PageTask, PipelineConfig, PipelineStage

from modules.ocr.processor import OCRProcessor
from modules.rendering.render import pyside_word_wrap, is_vertical_block
from modules.translation.processor import Translator
from modules.translation.project_context import build_request_context
from modules.translation.story_memory import update_story_memory
from modules.utils.common_utils import is_close
from modules.utils.device import resolve_device
from modules.utils.language_utils import get_language_code, is_no_space_lang
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.pipeline_config import validate_ocr, validate_translator
from modules.utils.textblock import sort_blk_list
from modules.utils.translator_utils import is_there_text, set_upper_case
from modules.utils.translator_utils import is_renderable_translation
from pipeline.webtoon_utils import get_visible_text_items, get_first_visible_block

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
            img = self.main.image_ctrl.load_image(file_path)
            if img is not None:
                self.main.image_data[file_path] = img
        return img

    def _prepare_multi_page_context(self, selected_paths: list[str]) -> dict[str, Any]:
        current_file = self._current_file_path()
        current_page_unloaded = False
        if self.main.webtoon_mode:
            manager = getattr(self.main.image_viewer, "webtoon_manager", None)
            scene_mgr = getattr(manager, "scene_item_manager", None) if manager is not None else None
            if scene_mgr is not None:
                scene_mgr.save_all_scene_items_to_states()
                if (
                    current_file in selected_paths
                    and 0 <= self.main.curr_img_idx < len(self.main.image_files)
                    and self.main.curr_img_idx in manager.loaded_pages
                ):
                    scene_mgr.unload_page_scene_items(self.main.curr_img_idx)
                    current_page_unloaded = True
        else:
            self.main.image_ctrl.save_current_image_state()

        return {
            "current_file": current_file,
            "current_page_unloaded": current_page_unloaded,
        }

    def _reload_current_webtoon_page(self) -> None:
        if not self.main.webtoon_mode:
            return
        manager = getattr(self.main.image_viewer, "webtoon_manager", None)
        if manager is None:
            return
        scene_mgr = getattr(manager, "scene_item_manager", None)
        if scene_mgr is None:
            return
        page_idx = self.main.curr_img_idx
        if not (0 <= page_idx < len(self.main.image_files)):
            return
        if page_idx not in manager.loaded_pages:
            return
        scene_mgr.load_page_scene_items(page_idx)
        self.main.text_ctrl.clear_text_edits()

    def _copy_blocks_for_current_webtoon_page(self, blk_list: list[TextBlock]) -> list[TextBlock]:
        blocks = [
            blk.deep_copy() if hasattr(blk, "deep_copy") else blk
            for blk in (blk_list or [])
        ]
        if not blocks or not self.main.webtoon_mode:
            return blocks

        manager = getattr(self.main.image_viewer, "webtoon_manager", None)
        scene_mgr = getattr(manager, "scene_item_manager", None) if manager is not None else None
        text_block_mgr = getattr(scene_mgr, "text_block_manager", None) if scene_mgr is not None else None
        page_idx = self.main.curr_img_idx
        if text_block_mgr is None or page_idx < 0 or page_idx >= len(self.main.image_files):
            return blocks

        for blk in blocks:
            text_block_mgr._convert_textblock_coordinates(blk, page_idx, to_scene=True)
        return blocks

    def _set_current_blocks_from_page_state(
        self,
        blk_list: list[TextBlock],
        *,
        current_page_unloaded: bool = False,
    ) -> None:
        if not self.main.webtoon_mode:
            self.main.blk_list = [blk.deep_copy() if hasattr(blk, "deep_copy") else blk for blk in blk_list]
            return

        if current_page_unloaded:
            self._reload_current_webtoon_page()
            return

        self.main.blk_list = self._copy_blocks_for_current_webtoon_page(blk_list)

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

    def block_detect(self, load_rects: bool = True) -> None:
        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1:
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            context = self._prepare_multi_page_context(selected_paths)
            source_lang_fallback = to_canonical_language_name(
                self.main.s_combo.currentText(),
                self.main.lang_mapping,
            )

            def detect_selected_pages() -> dict[str, list[TextBlock]]:
                tasks = []
                for file_path in selected_paths:
                    image = self._load_page_image(file_path)
                    if image is None:
                        continue
                    state = self.main.image_states.get(file_path, {})
                    source_lang = state.get("source_lang", source_lang_fallback)
                    tasks.append(
                        PageTask(
                            file_path=file_path,
                            image=image,
                            stages=PipelineStage.DETECT,
                            config=PipelineConfig(source_lang=source_lang),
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
                for file_path, blk_list in (results or {}).items():
                    state = self.main.image_states.get(file_path)
                    if state is None:
                        continue
                    state["blk_list"] = blk_list
                    viewer_state = state.setdefault("viewer_state", {})
                    viewer_state["rectangles"] = self._serialize_rectangles_from_blocks(blk_list)
                    if file_path == current_file:
                        current_blocks = blk_list

                if current_blocks is not None:
                    if self.main.webtoon_mode:
                        self._set_current_blocks_from_page_state(
                            current_blocks,
                            current_page_unloaded=context["current_page_unloaded"] and current_file == context["current_file"],
                        )
                    elif load_rects:
                        self.main.blk_list = [blk.deep_copy() if hasattr(blk, "deep_copy") else blk for blk in current_blocks]
                        self.main.pipeline.load_box_coords(self.main.blk_list)

                if results:
                    self.main.mark_project_dirty()

            self.main.run_threaded(
                detect_selected_pages,
                on_detect_ready,
                self.main.default_error_handler,
                self.main.on_manual_finished,
            )
            return

        self.main.loading.setVisible(True)
        self.main.disable_hbutton_group()
        self.main.run_threaded(
            self.main.pipeline.detect_blocks,
            self.on_blk_detect_complete,
            self.main.default_error_handler,
            self.main.on_manual_finished,
            load_rects,
        )

    def on_blk_detect_complete(self, result: tuple) -> None:
        """Handle detection completion, push undo command, and refresh rectangles."""
        blk_list, load_rects, page_mappings_or_current_page = result
        previous_blocks = [blk.deep_copy() for blk in self.main.blk_list]

        # Handle webtoon mode with visible area detection
        if self.main.webtoon_mode and isinstance(page_mappings_or_current_page, list):
            page_mappings = page_mappings_or_current_page
            if page_mappings:
                scene_y_min = min(mapping['scene_y_start'] for mapping in page_mappings)
                scene_y_max = max(mapping['scene_y_end'] for mapping in page_mappings)

                filtered_blocks = []
                for existing_blk in self.main.blk_list:
                    blk_y = existing_blk.xyxy[1]
                    blk_bottom = existing_blk.xyxy[3]
                    if not (blk_y >= scene_y_min and blk_bottom <= scene_y_max):
                        filtered_blocks.append(existing_blk)
                self.main.blk_list = filtered_blocks + blk_list
            else:
                self.main.blk_list = blk_list
        else:
            self.main.blk_list = blk_list

        source_lang = self.main.s_combo.currentText()
        source_lang_english = self.main.lang_mapping.get(source_lang, source_lang)
        rtl = True if source_lang_english == 'Japanese' else False
        self.main.blk_list = sort_blk_list(self.main.blk_list, rtl)

        if load_rects and not self.main.webtoon_mode:
            stack = self.main.undo_group.activeStack()
            if stack is not None:
                command = ReplaceDetectedBlocksCommand(
                    self.main,
                    previous_blocks,
                    self.main.blk_list,
                )
                stack.push(command)
                return

        if not self.main.webtoon_mode:
            self.main.pipeline.block_detection._sync_current_page_blocks()

        if load_rects:
            blocks_to_load = blk_list
            self.main.pipeline.load_box_coords(blocks_to_load)

    def finish_ocr_translate(self, single_block: bool = False) -> None:
        if self.main.blk_list:
            if single_block:
                rect = self.main.image_viewer.selected_rect
            else:
                if self.main.webtoon_mode:
                    first_block = get_first_visible_block(
                        self.main.blk_list, self.main.image_viewer
                    )
                    if first_block is None:
                        first_block = self.main.blk_list[0]
                else:
                    first_block = self.main.blk_list[0]
                rect = self.main.rect_item_ctrl.find_corresponding_rect(first_block, 0.5)
            self.main.image_viewer.select_rectangle(rect)
        self.main.set_tool("box")
        self.main.on_manual_finished()

    def ocr(self, single_block: bool = False) -> None:
        if not validate_ocr(self.main):
            return
        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1 and not single_block:
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            context = self._prepare_multi_page_context(selected_paths)
            source_lang_fallback = to_canonical_language_name(
                self.main.s_combo.currentText(),
                self.main.lang_mapping,
            )

            def ocr_selected_pages() -> dict[str, list[TextBlock]]:
                cache_manager = self.main.pipeline.cache_manager
                ocr = OCRProcessor()
                ocr_model = self.main.settings_page.get_tool_selection("ocr")
                device = resolve_device(self.main.settings_page.is_gpu_enabled())
                results: dict[str, list[TextBlock]] = {}
                for file_path in selected_paths:
                    state = self.main.image_states.get(file_path, {})
                    blk_list = state.get("blk_list", [])
                    if not blk_list:
                        continue
                    image = self._load_page_image(file_path)
                    if image is None:
                        continue
                    source_lang = state.get("source_lang", source_lang_fallback)
                    cache_key = cache_manager._get_ocr_cache_key(image, source_lang, ocr_model, device)
                    if cache_manager._can_serve_all_blocks_from_ocr_cache(cache_key, blk_list):
                        cache_manager._apply_cached_ocr_to_blocks(cache_key, blk_list)
                    else:
                        ocr.initialize(self.main, source_lang)
                        ocr.process(image, blk_list)
                        cache_manager._cache_ocr_results(cache_key, blk_list)
                    results[file_path] = blk_list
                return results

            def on_ocr_ready(results: dict[str, list[TextBlock]]) -> None:
                current_file = self._current_file_path()
                for file_path, blk_list in (results or {}).items():
                    state = self.main.image_states.get(file_path)
                    if state is None:
                        continue
                    state["blk_list"] = blk_list
                    if file_path == current_file:
                        self._set_current_blocks_from_page_state(
                            blk_list,
                            current_page_unloaded=context["current_page_unloaded"] and current_file == context["current_file"],
                        )

                if results:
                    self.main.mark_project_dirty()

            self.main.run_threaded(
                ocr_selected_pages,
                on_ocr_ready,
                self.main.default_error_handler,
                lambda: self.finish_ocr_translate(single_block),
            )
            return

        self.main.loading.setVisible(True)
        self.main.disable_hbutton_group()

        if self.main.webtoon_mode:
            self.main.run_threaded(
                lambda: self.main.pipeline.OCR_webtoon_visible_area(single_block),
                None,
                self.main.default_error_handler,
                lambda: self.finish_ocr_translate(single_block),
            )
        else:
            self.main.run_threaded(
                lambda: self.main.pipeline.OCR_image(single_block),
                None,
                self.main.default_error_handler,
                lambda: self.finish_ocr_translate(single_block),
            )

    def translate_image(
        self,
        single_block: bool = False,
        force_retranslate: bool = False,
        current_page_only: bool = False,
        page_paths: Sequence[str] | None = None,
    ) -> None:
        if self.main.loading.isVisible() or getattr(self.main, "_retranslation_active", False) is True:
            return
        selected_paths = list(page_paths) if page_paths is not None else self._selected_page_paths()
        if current_page_only:
            current_file = self._current_file_path()
            selected_paths = [current_file] if current_file else []
        multi_page = (len(selected_paths) > 1 or page_paths is not None) and not single_block
        translations_before = (
            [(block, getattr(block, "translation", "")) for block in self.main.blk_list]
            if force_retranslate and not multi_page
            else []
        )

        def finish_translation() -> None:
            if translations_before:
                changes = [
                    (block, old_translation, getattr(block, "translation", ""))
                    for block, old_translation in translations_before
                    if old_translation != getattr(block, "translation", "")
                ]
                stack = self.main.undo_group.activeStack()
                if changes and stack is not None:
                    stack.push(RetranslateBlocksCommand(self.main, changes))
            self.update_translated_text_items(single_block)
            selected_rect = self.main.image_viewer.selected_rect
            if selected_rect is not None:
                self.main.rect_item_ctrl.handle_rectangle_selection(
                    selected_rect.mapRectToScene(selected_rect.rect())
                )
        if multi_page:
            context = self._prepare_multi_page_context(selected_paths)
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
            translator_key = settings_page.get_tool_selection("translator")
            upper_case = settings_page.ui.uppercase_checkbox.isChecked()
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
            failed = False
            skipped = len(selected_paths) - len(ordered_paths)
            total = len(ordered_paths)

            def progress(message, **values):
                self.main.page_translation_progress.emit(len(results), total, self.main.tr(message).format(**values))

            progress("Retranslating: {completed}/{total} pages", completed=0, total=total)

            def translate_selected_pages() -> dict[str, list[TextBlock]]:
                cache_manager = self.main.pipeline.cache_manager
                last_translator = None
                last_path = None
                for file_path in ordered_paths:
                    if self.main.current_worker and self.main.current_worker.is_cancelled:
                        break
                    state = self.main.image_states.get(file_path, {})
                    blk_list = state.get("blk_list", [])
                    before = RetranslatePageCommand.snapshot(state) if force_retranslate else None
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
                    translator = Translator(self.main, source_lang, target_lang)
                    request_context = build_request_context(
                        self.main, file_path, blk_list, is_llm=translator.is_llm_engine
                    )
                    model_key = (
                        settings_page.get_ollama_settings().get("model", "")
                        if translator_key == "Ollama"
                        else ""
                    )
                    cache_key = cache_manager._get_translation_cache_key(
                        image,
                        source_lang,
                        target_lang,
                        translator_key,
                        request_context,
                        model_key,
                    )
                    if (
                        not force_retranslate
                        and cache_manager._can_serve_all_blocks_from_translation_cache(
                            cache_key, blk_list
                        )
                    ):
                        cache_manager._apply_cached_translations_to_blocks(cache_key, blk_list)
                    else:
                        try:
                            translator.translate(blk_list, image, request_context)
                        except Exception as error:
                            message = self.main.tr("Translation failed on page {page}/{pages} ({name}): {error}").format(
                                page=self.main.image_files.index(file_path) + 1, pages=len(self.main.image_files),
                                name=Path(file_path).name, error=error)
                            raise RuntimeError(message) from error
                        cache_manager._cache_translation_results(cache_key, blk_list)
                    set_upper_case(blk_list, upper_case)
                    results[file_path] = blk_list
                    self._update_saved_translation_layout(state, blk_list, old_translations, render_settings)
                    if before is not None:
                        page_changes[file_path] = (before, RetranslatePageCommand.snapshot(state))
                    self.main.render_state_ready.emit(file_path)
                    last_translator, last_path = translator, file_path
                    progress("Translated {completed}/{total} pages; checking story memory...", completed=len(results), total=total)
                    update_story_memory(self.main, translator, file_path, blk_list)
                if last_translator and not (self.main.current_worker and self.main.current_worker.is_cancelled):
                    update_story_memory(self.main, last_translator, last_path, results[last_path], flush=True)
                return results

            def on_translation_ready(results: dict[str, list[TextBlock]]) -> None:
                current_file = self._current_file_path()
                for file_path, blk_list in (results or {}).items():
                    state = self.main.image_states.get(file_path)
                    if state is None:
                        continue
                    state["blk_list"] = blk_list
                    if file_path == current_file:
                        self._set_current_blocks_from_page_state(
                            blk_list,
                            current_page_unloaded=context["current_page_unloaded"] and current_file == context["current_file"],
                        )

                if results:
                    self.main.batch_report_ctrl.resolve_translated_pages(list(results))
                    self.main.mark_project_dirty()

            def finish_selected_pages() -> None:
                # Keep completed pages visible and saveable even if a later request fails or is cancelled.
                on_translation_ready(results)
                for path, (before, after) in page_changes.items():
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
                finish_translation()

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
        if not is_there_text(self.main.blk_list) or not validate_translator(
            self.main, target_lang
        ):
            return
        self.main.loading.setVisible(True)
        self.main.retranslate_page_button.setEnabled(False)
        self.main.disable_hbutton_group()

        if self.main.webtoon_mode:
            self.main.run_threaded(
                lambda: self.main.pipeline.translate_webtoon_visible_area(
                    single_block, force_retranslate
                ),
                None,
                self.main.default_error_handler,
                finish_translation,
            )
        else:
            self.main.run_threaded(
                lambda: self.main.pipeline.translate_image(
                    single_block, force_retranslate
                ),
                None,
                self.main.default_error_handler,
                finish_translation,
            )

    def _update_saved_translation_layout(self, state, blocks, old_translations, render_settings=None):
        """Replace the saved text objects too, so navigating to a page shows its new translation."""
        from app.ui.canvas.text.text_item_properties import TextItemProperties
        items = state.setdefault("viewer_state", {}).setdefault("text_items_state", [])
        # An inserted page with OCR has no text objects yet. Give it its first layout.
        new_page = not items and render_settings is not None
        if new_page:
            from PySide6.QtGui import QColor
            from modules.rendering.emotion_fonts import font_for_block
            rs = render_settings
            language = get_language_code(state.get("target_lang", "Thai"))
            for block in blocks:
                if not is_renderable_translation(block.translation) or getattr(block, "xyxy", None) is None:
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
        rendered = [block for block, old in zip(blocks, old_translations) if is_renderable_translation(old)]
        by_id = {getattr(block, "object_id", ""): block for block in blocks if getattr(block, "object_id", "")}
        language = get_language_code(state.get("target_lang", "Thai"))
        for index, item in enumerate(items):
            block = by_id.get(item.get("object_id"))
            if block is None and len(items) == len(rendered):
                block = rendered[index]
            if block is None:
                continue
            props = TextItemProperties.from_dict(item)
            _, _, width, height = block.xywh
            width = props.width or width
            height = max(height, props.height or 0) if new_page else props.height or height
            wrapped, size, rw, rh = pyside_word_wrap(
                block.translation, props.font_family, width, height,
                props.line_spacing, props.outline_width, props.bold, props.italic, props.underline,
                props.alignment, props.direction, props.font_size,
                min(props.font_size, render_settings.min_font_size) if new_page else props.font_size,
                props.vertical, is_no_space_lang(language), language_code=language, return_metrics=True)
            props.text = wrapped
            if new_page:
                props.font_size, props.height = size, rh
            props.layout_overflow = rw + 2 * props.outline_width > width or rh + 2 * props.outline_width > height
            item.update(props.to_dict())

    def _get_visible_text_items(self) -> list[TextBlockItem]:
        if not self.main.webtoon_mode:
            return self.main.image_viewer.text_items
        return get_visible_text_items(
            self.main.image_viewer.text_items, self.main.image_viewer.webtoon_manager
        )

    def update_translated_text_items(self, single_blk: bool, *, restoring: bool = False) -> None:
        def set_new_text(
            text_item: TextBlockItem, 
            wrap_result: tuple,
            width: float,
            height: float,
        ) -> None:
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
            # Vertical layout changes its rotation origin when the document grows.
            text_item.setTransformOriginPoint(origin)
            text_item.set_layout_overflow(
                rendered_width + 2 * text_item.outline_width > width
                or rendered_height + 2 * text_item.outline_width > height
            )

        text_items_to_process = self._get_visible_text_items()
        if not text_items_to_process:
            self.finish_ocr_translate(single_blk)
            return

        rs = self.main.render_settings()
        upper = rs.upper_case
        target_lang_en = self.main.lang_mapping.get(self.main.t_combo.currentText(), None)
        trg_lng_cd = get_language_code(target_lang_en)

        def on_format_finished() -> None:
            self._resolve_current_page_if_translated()
            for text_item in text_items_to_process:
                text_item.handleDeselection()
                blk = self.main.text_ctrl._find_text_block_for_item(text_item)
                if not (blk and blk.translation):
                    continue

                bounds = text_item.boundingRect()
                width, height = bounds.width(), bounds.height()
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
                    set_new_text(text_item, pyside_word_wrap(*wrap_args), width, height)
                else:
                    self.main.run_threaded(
                        pyside_word_wrap,
                        lambda wrap_res, ti=text_item, w=width, h=height: set_new_text(
                            ti, wrap_res, w, h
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
            self.main.run_threaded(
                lambda: set_upper_case(self.main.blk_list, upper),
                None,
                self.main.default_error_handler,
                on_format_finished,
            )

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
        if not self.main.image_viewer.hasPhoto():
            return

        selected_paths = self._selected_page_paths()
        if len(selected_paths) > 1:
            self.main.text_ctrl.clear_text_edits()
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.clean_mask_button.setEnabled(False)
            context = self._prepare_multi_page_context(selected_paths)

            def inpaint_selected_pages() -> dict[str, list[dict]]:
                results: dict[str, list[dict]] = {}
                path_to_index = {p: i for i, p in enumerate(self.main.image_files)}

                for file_path in selected_paths:
                    state = self.main.image_states.get(file_path, {})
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

                    if self.main.webtoon_mode and patches:
                        page_idx = path_to_index.get(file_path)
                        if page_idx is not None:
                            for patch in patches:
                                x, y, _w, _h = patch['bbox']
                                scene_pos = self.main.image_viewer.page_to_scene_coordinates(
                                    page_idx,
                                    QtCore.QPointF(x, y),
                                )
                                if scene_pos is not None:
                                    patch['scene_pos'] = [scene_pos.x(), scene_pos.y()]
                                    patch['page_index'] = page_idx

                    results[file_path] = patches

                return results

            def on_selected_inpaint_ready(results: dict[str, list[dict]]) -> None:
                current_file = context["current_file"]
                processed_any = False

                for file_path, patches in (results or {}).items():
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

                if not self.main.webtoon_mode and current_file in (results or {}):
                    self.main.image_viewer.clear_brush_strokes(page_switch=True)

                if self.main.webtoon_mode and context["current_page_unloaded"]:
                    self._reload_current_webtoon_page()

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
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()
            self.main.clean_mask_button.setEnabled(False)
            self.main.undo_group.activeStack().beginMacro("inpaint")
            self.main.run_threaded(
                self.main.pipeline.inpaint,
            self.main.pipeline.inpaint_complete,
                self.main.default_error_handler,
                self.main.on_manual_finished,
            )

    def blk_detect_segment(
        self, 
        result: tuple[list[TextBlock], bool] | tuple[list[TextBlock], bool, Any]
    ) -> None:
        
        if len(result) == 3:
            blk_list, load_rects, _ = result
        else:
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
        if self.main.image_viewer.hasPhoto():
            self.main.text_ctrl.clear_text_edits()
            self.main.set_tool("brush")
            self.main.disable_hbutton_group()
            self.main.image_viewer.clear_rectangles()

            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()

            selected_paths = self._selected_page_paths()
            if len(selected_paths) > 1:
                self.main.undo_group.activeStack().beginMacro("draw_segmentation_boxes")
                context = self._prepare_multi_page_context(selected_paths)

                def compute_selected_bboxes() -> dict[str, tuple[list[TextBlock], list[dict]]]:
                    results = {}
                    for file_path in selected_paths:
                        state = self.main.image_states.get(file_path, {})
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
                    current_file = context["current_file"]
                    for file_path, (blk_list, strokes) in (results or {}).items():
                        state = self.main.image_states.get(file_path)
                        if state is None:
                            continue
                        state["blk_list"] = blk_list
                        viewer_state = state.setdefault("viewer_state", {})
                        viewer_state["rectangles"] = []
                        state["brush_strokes"] = strokes
                        if file_path == current_file:
                            self._set_current_blocks_from_page_state(
                                blk_list,
                                current_page_unloaded=context["current_page_unloaded"],
                            )

                    if (
                        not self.main.webtoon_mode
                        and current_file is not None
                        and current_file in (results or {})
                    ):
                        for stroke in results[current_file][1]:
                            self.main.image_viewer.draw_segmentation_lines(None, stroke=stroke)

                    if results:
                        self.main.mark_project_dirty()
                    self.main.undo_group.activeStack().endMacro()

                def on_selected_bboxes_error(error_tuple: tuple) -> None:
                    try:
                        self.main.undo_group.activeStack().endMacro()
                    except Exception:
                        pass
                    self.main.default_error_handler(error_tuple)

                self.main.run_threaded(
                    compute_selected_bboxes,
                    on_selected_bboxes_ready,
                    on_selected_bboxes_error,
                    self.main.on_manual_finished,
                )
                return

            if self.main.blk_list:
                self.main.undo_group.activeStack().beginMacro("draw_segmentation_boxes")

                if self.main.webtoon_mode:
                    self.main.run_threaded(
                        lambda: self.main.pipeline.segment_webtoon_visible_area(),
                        self._on_segmentation_bboxes_ready,
                        self.main.default_error_handler,
                        self.main.on_manual_finished,
                    )
                else:
                    pending_blocks = self.main.text_ctrl.unrendered_blocks()
                    blocks_to_segment = pending_blocks or self.main.blk_list

                    def compute_all_strokes() -> list[tuple[TextBlock, Any]]:
                        image = self.main.image_viewer.get_image_array()
                        results = []
                        for blk in blocks_to_segment:
                            stroke = self.main.image_viewer.drawing_manager.make_segmentation_stroke_data(blk, image)
                            results.append((blk, stroke))
                        return results

                    self.main.run_threaded(
                        compute_all_strokes,
                        self._on_segmentation_bboxes_ready,
                        self.main.default_error_handler,
                        self.main.on_manual_finished,
                    )

            else:
                self.main.run_threaded(
                    self.main.pipeline.detect_blocks,
                    self.blk_detect_segment,
                    self.main.default_error_handler,
                    self.main.on_manual_finished,
                )

    def _on_segmentation_bboxes_ready(
        self, 
        results: Sequence[tuple[TextBlock, Any] | TextBlock]
    ) -> None:
        if self.main.webtoon_mode:
            for blk in results:
                if blk.xyxy is not None:
                    stroke = self.main.image_viewer.drawing_manager.make_segmentation_stroke_data(blk)
                    self.main.image_viewer.draw_segmentation_lines(blk.xyxy, stroke=stroke)
        else:
            for blk, stroke in results:
                if stroke is not None:
                    self.main.image_viewer.draw_segmentation_lines(blk.xyxy, stroke=stroke)
        self.main.undo_group.activeStack().endMacro()
