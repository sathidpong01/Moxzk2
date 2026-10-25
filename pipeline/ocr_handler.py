from modules.ocr.processor import OCRProcessor
from modules.utils.device import resolve_device
from modules.utils.language_utils import to_canonical_language_name



class OCRHandler:
    """Handles manual OCR without replacing existing source text."""

    def __init__(self, main_page, cache_manager, pipeline):
        self.main_page = main_page
        self.cache_manager = cache_manager
        self.pipeline = pipeline
        self.ocr = OCRProcessor()

    def recognize_missing(self, image, blocks, source_lang, *, context_blocks=None):
        """Fill empty source text, preserving existing OCR and manual corrections."""
        pending = [blk for blk in blocks if not (blk.text or "").strip()]
        if not pending:
            return
        settings = self.main_page.settings_page
        cache_key = self.cache_manager._get_ocr_cache_key(
            image, source_lang, settings.get_tool_selection("ocr"),
            resolve_device(settings.is_gpu_enabled()),
        )
        uncached = []
        for blk in pending:
            cached_text = self.cache_manager._get_cached_text_for_block(cache_key, blk)
            if cached_text is None:
                uncached.append(blk)
            else:
                blk.text = cached_text
        if uncached:
            self.ocr.initialize(self.main_page, source_lang)
            self.ocr.process(
                image, uncached, context_blocks=blocks if context_blocks is None else context_blocks,
            )
            for blk in uncached:
                self.cache_manager.update_ocr_cache_for_block(cache_key, blk)

    def OCR_image(self, single_block: bool = False):
        source_lang = to_canonical_language_name(
            self.main_page.s_combo.currentText(), self.main_page.lang_mapping,
        )
        viewer = self.main_page.image_viewer
        if not (viewer.hasPhoto() and viewer.rectangles):
            return
        if single_block:
            blk = self.pipeline.get_selected_block()
            if blk is None:
                return
            blocks = [blk]
        else:
            blocks = self.main_page.blk_list
        self.recognize_missing(
            viewer.get_image_array(include_patches=False), blocks, source_lang,
            context_blocks=self.main_page.blk_list,
        )
