from __future__ import annotations

from typing import TYPE_CHECKING
from types import SimpleNamespace
from modules.translation.processor import translation_cancelled

from modules.translation.config import TranslationConfig, TranslationRequest
from modules.translation.service import TranslationService
from modules.utils.language_utils import to_canonical_language_name
from .cache_manager import CacheManager

if TYPE_CHECKING:
    from controller import Moxzk
    from .main_pipeline import MoxzkPipeline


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

        if current_path in self.main_page.image_states:
            self.main_page.image_states[current_path]["blk_list"] = self.main_page.blk_list
        request_context = self.service.build_continuity_context(
            current_path=current_path,
            session_or_pages=self.main_page,
            config=config,
            blocks=self.main_page.blk_list,
            is_llm=is_llm,
        )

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
                self.service.translate_blocks(req, config, translation_cancelled(self.main_page))
                return

        req = TranslationRequest(
            blocks=self.main_page.blk_list,
            image=image,
            page_path=current_path,
            extra_context=request_context,
            single_block_index=single_block_idx,
            force_retranslate=force_retranslate,
        )
        translation_result = self.service.translate_blocks(req, config, translation_cancelled(self.main_page))

        if not single_block and translation_result.success:
            from modules.translation.story_facts import mark_generated
            mark_generated(self.main_page.blk_list)
            if current_path:
                self.main_page.image_states.setdefault(current_path, {})["blk_list"] = self.main_page.blk_list
            from modules.translation.factory import TranslationFactory
            from modules.translation.story_memory import update_story_memory
            engine = TranslationFactory.create_engine(config, config.source_lang, config.target_lang, config.translator_key)
            update_story_memory(self.main_page, SimpleNamespace(is_llm_engine=is_llm, engine=engine),
                                current_path, self.main_page.blk_list, config=config)
            return
