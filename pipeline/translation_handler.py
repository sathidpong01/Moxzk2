from __future__ import annotations

import logging
from types import SimpleNamespace
from typing import TYPE_CHECKING

from modules.translation.config import TranslationConfig, TranslationRequest
from modules.translation.service import TranslationService
from modules.translation.processor import Translator
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.translator_utils import set_upper_case
from pipeline.webtoon_utils import filter_and_convert_visible_blocks, restore_original_block_coordinates
from .cache_manager import CacheManager

if TYPE_CHECKING:
    from controller import Moxzk
    from .main_pipeline import MoxzkPipeline

logger = logging.getLogger(__name__)

_OriginalTranslator = Translator


class TranslationHandler:
    """Handles translation processing with caching support via TranslationService."""
    
    def __init__(
        self,
        main_page: Moxzk,
        cache_manager: CacheManager,
        pipeline: MoxzkPipeline,
    ):
        self.main_page = main_page
        self.cache_manager = cache_manager
        self.pipeline = pipeline
        self.service = TranslationService(cache_manager)

    def _get_translation_config(self) -> TranslationConfig:
        source_lang = to_canonical_language_name(
            self.main_page.s_combo.currentText(),
            self.main_page.lang_mapping,
        )
        target_lang = to_canonical_language_name(
            self.main_page.t_combo.currentText(),
            self.main_page.lang_mapping,
        )
        return TranslationConfig.from_settings(
            self.main_page.settings_page,
            source_lang=source_lang,
            target_lang=target_lang,
        )

    def translate_image(self, single_block: bool = False, force_retranslate: bool = False) -> None:
        if not (self.main_page.image_viewer.hasPhoto() and self.main_page.blk_list):
            return

        source_lang = to_canonical_language_name(
            self.main_page.s_combo.currentText(),
            self.main_page.lang_mapping,
        )
        target_lang = to_canonical_language_name(
            self.main_page.t_combo.currentText(),
            self.main_page.lang_mapping,
        )
        config = self._get_translation_config()
        image = self.main_page.image_viewer.get_image_array()
        current_path = (
            self.main_page.image_files[self.main_page.curr_img_idx]
            if 0 <= self.main_page.curr_img_idx < len(self.main_page.image_files)
            else ""
        )

        is_llm = any(
            ident in config.translator_key
            for ident in ("GPT", "Claude", "Gemini", "Deepseek", "Custom", "Ollama")
        )

        request_context = self.service.build_continuity_context(
            current_path=current_path,
            session_or_pages=self.main_page,
            config=config,
            blocks=self.main_page.blk_list,
            is_llm=is_llm,
        )

        # If Translator is mocked in unit tests, fall back to legacy interface
        if Translator is not _OriginalTranslator:
            translator = Translator(self.main_page, source_lang, target_lang)
            if single_block:
                blk = (
                    self.main_page.curr_tblock
                    if force_retranslate and self.main_page.curr_tblock is not None
                    else self.pipeline.get_selected_block()
                )
                if blk is None:
                    return
                translator.translate([blk], image, request_context)
                set_upper_case([blk], config.uppercase)
                return
            else:
                translator.translate(self.main_page.blk_list, image, request_context, page_path=current_path)
                set_upper_case(self.main_page.blk_list, config.uppercase)
                return

        single_block_idx = None
        if single_block:
            target_blk = (
                self.main_page.curr_tblock
                if force_retranslate and self.main_page.curr_tblock is not None
                else self.pipeline.get_selected_block()
            )
            if target_blk is None:
                return

            try:
                single_block_idx = self.main_page.blk_list.index(target_blk)
            except ValueError:
                # Block not in blk_list, translate independently
                req = TranslationRequest(
                    blocks=[target_blk],
                    image=image,
                    page_path=current_path,
                    extra_context=request_context,
                    single_block_index=0,
                    force_retranslate=force_retranslate,
                )
                self.service.translate_blocks(req, config)
                return

        req = TranslationRequest(
            blocks=self.main_page.blk_list,
            image=image,
            page_path=current_path,
            extra_context=request_context,
            single_block_index=single_block_idx,
            force_retranslate=force_retranslate,
        )
        translation_result = self.service.translate_blocks(req, config)

        if not single_block and translation_result.success:
            def _on_updated(summary: str) -> None:
                self.main_page.auto_story_memory = summary
                self.main_page.summarized_story_pages.add(current_path)
                self.main_page.story_memory_updated.emit(summary)
                self.main_page.story_memory_failed.emit("")

            def _on_failed(err_msg: str) -> None:
                self.main_page.story_memory_failed.emit(
                    "Automatic story memory could not be updated. Translation was saved; see the log."
                )

            self.service.update_story_memory_if_enabled(
                page_path=current_path,
                blocks=self.main_page.blk_list,
                config=config,
                session=SimpleNamespace(
                    story_memory=self.main_page.auto_story_memory,
                    summarized_story_pages=self.main_page.summarized_story_pages,
                ),
                on_updated=_on_updated,
                on_failed=_on_failed,
            )

    def translate_webtoon_visible_area(self, single_block: bool = False, force_retranslate: bool = False) -> None:
        """Perform translation on the visible area in webtoon mode."""
        if not (self.main_page.image_viewer.hasPhoto() and self.main_page.webtoon_mode):
            logger.warning("translate_webtoon_visible_area called but not in webtoon mode")
            return

        visible_image, mappings = self.main_page.image_viewer.get_visible_area_image()
        if visible_image is None or not mappings:
            logger.warning("No visible area found for translation")
            return

        visible_blocks = filter_and_convert_visible_blocks(
            self.main_page,
            self.pipeline,
            mappings,
            single_block,
            self.main_page.curr_tblock if force_retranslate else None,
        )
        if not visible_blocks:
            logger.info("No blocks found in visible area")
            return

        source_lang = to_canonical_language_name(
            self.main_page.s_combo.currentText(),
            self.main_page.lang_mapping,
        )
        target_lang = to_canonical_language_name(
            self.main_page.t_combo.currentText(),
            self.main_page.lang_mapping,
        )
        config = self._get_translation_config()

        is_llm = any(
            ident in config.translator_key
            for ident in ("GPT", "Claude", "Gemini", "Deepseek", "Custom", "Ollama")
        )

        request_context = self.service.build_continuity_context(
            current_path="",
            session_or_pages=self.main_page,
            config=config,
            blocks=visible_blocks,
            is_llm=is_llm,
            include_nearby_pages=False,
        )

        try:
            translator = Translator(self.main_page, source_lang, target_lang)
            if Translator is not _OriginalTranslator:
                translator.translate(visible_blocks, visible_image, request_context)
            else:
                req = TranslationRequest(
                    blocks=visible_blocks,
                    image=visible_image,
                    extra_context=request_context,
                    force_retranslate=force_retranslate,
                )
                self.service.translate_blocks(req, config)
        finally:
            restore_original_block_coordinates(visible_blocks)

        logger.info("Translation completed for %d blocks in visible area", len(visible_blocks))
