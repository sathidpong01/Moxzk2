"""Desktop translation adapter for the shared translation module."""
from .base import LLMTranslation
from .config import TranslationConfig, TranslationRequest
from .factory import TranslationFactory
from .service import TranslationService


def translation_cancelled(main_page):
    generation = getattr(main_page, "_project_generation", 0)
    paths = tuple(getattr(main_page, "image_files", ()))
    def cancelled():
        worker = getattr(main_page, "current_worker", None)
        return (bool(worker and worker.is_cancelled)
                or generation != getattr(main_page, "_project_generation", 0)
                or paths != tuple(getattr(main_page, "image_files", ())))
    return cancelled


class Translator:
    """Bind desktop settings and engine lifetime to the shared translation rules."""
    def __init__(self, main_page, source_lang="", target_lang=""):
        self.main_page = main_page
        self.settings = main_page.settings_page
        self.source_lang_en = main_page.lang_mapping.get(source_lang, source_lang)
        self.target_lang_en = main_page.lang_mapping.get(target_lang, target_lang)
        self.config = TranslationConfig.from_settings(
            self.settings, source_lang=self.source_lang_en, target_lang=self.target_lang_en)
        self.translator_key = self.config.translator_key
        self.engine = TranslationFactory.create_engine(
            self.settings, self.source_lang_en, self.target_lang_en, self.translator_key)
        self.is_llm_engine = isinstance(self.engine, LLMTranslation)
        self.cancelled = translation_cancelled(main_page)
        if self.is_llm_engine and hasattr(self.engine, "begin_operation"):
            self.engine.begin_operation(self.cancelled)
        cache = getattr(getattr(main_page, "pipeline", None), "cache_manager", None)
        self.service = TranslationService(cache)

    def translate(self, blk_list, image=None, extra_context="", *, force_retranslate=False):
        result = self.service.translate_blocks(
            TranslationRequest(blocks=blk_list, image=image, extra_context=extra_context,
                               force_retranslate=force_retranslate),
            self.config, self.cancelled, engine=self.engine)
        if not result.success:
            raise InterruptedError(result.error)
        return result.blocks
