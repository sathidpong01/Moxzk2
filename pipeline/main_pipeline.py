import logging
import threading
import time
from contextlib import contextmanager

from pipeline.cache_manager import CacheManager
from pipeline.block_detection import BlockDetectionHandler
from pipeline.inpainting import InpaintingHandler
from pipeline.ocr_handler import OCRHandler
from pipeline.translation_handler import TranslationHandler
from pipeline.segmentation_handler import SegmentationHandler
from pipeline.batch_processor import BatchProcessor
from pipeline.webtoon_batch import WebtoonBatchProcessor
from pipeline.engine import PipelineEngine

logger = logging.getLogger(__name__)
MODEL_IDLE_SECONDS = 120


class MoxzkPipeline:
    """Main pipeline orchestrator for comic translation."""
    
    def __init__(self, main_page):
        self.main_page = main_page
        self.engine = PipelineEngine()
        self._model_lock = threading.RLock()
        self._model_active = 0
        self._release_requested = False
        self._models_released = True
        self._models_closed = False
        self._last_model_activity = time.monotonic()
        
        # Initialize all components
        self.cache_manager = CacheManager()
        self.block_detection = BlockDetectionHandler(main_page)
        self.inpainting = InpaintingHandler(main_page)
        self.ocr_handler = OCRHandler(main_page, self.cache_manager, self)
        self.translation_handler = TranslationHandler(main_page, self.cache_manager, self)
        self.segmentation_handler = SegmentationHandler(main_page, self)
        
        # Pass shared handlers to the BatchProcessor to ensure state/cache is shared
        self.batch_processor = BatchProcessor(
            main_page, 
            self.cache_manager, 
            self.block_detection, 
            self.inpainting, 
            self.ocr_handler
        )
        
        # Pass shared handlers to the WebtoonBatchProcessor
        self.webtoon_batch_processor = WebtoonBatchProcessor(
            main_page,
            self.cache_manager,
            self.block_detection,
            self.inpainting,
            self.ocr_handler
        )

    @contextmanager
    def model_operation(self):
        """Keep release/config eviction outside active desktop inference."""
        with self._model_lock:
            if self._models_closed:
                raise InterruptedError("Model work stopped during application shutdown")
            self._model_active += 1
            self._models_released = False
            try:
                yield
            finally:
                self._model_active -= 1
                self._last_model_activity = time.monotonic()
                if self._release_requested and not self._model_active:
                    self.release_model_caches()

    def reset_model_state(self) -> None:
        """Invalidate project-local review state and release after active work."""
        self.batch_processor._reviewed_inputs.clear()
        self.release_model_caches()

    def close_model_state(self) -> None:
        self._models_closed = True
        self.reset_model_state()

    def release_if_idle(self) -> bool:
        if self._models_released or time.monotonic() - self._last_model_activity < MODEL_IDLE_SECONDS:
            return False
        return self.release_model_caches(defer=False)

    def release_model_caches(self, *, defer=True) -> bool:
        """Release now when idle; project/close requests survive active work."""
        if defer:
            self._release_requested = True
        if not self._model_lock.acquire(blocking=False):
            return False
        try:
            if self._model_active:
                return False
            self._release_model_caches()
            self._release_requested = False
            self._models_released = True
            return True
        finally:
            self._model_lock.release()

    def _release_model_caches(self) -> None:
        """Best-effort release of cached model engines/sessions to reduce RSS.

        Call only while holding the model lock with no active operation.
        """
        # Drop handler-level caches
        try:
            self.block_detection.block_detector_cache = None
            self.block_detection.script_detector_cache = None
        except Exception:
            pass
        try:
            self.inpainting.inpainter_cache = None
            self.inpainting.cached_inpainter_key = None
        except Exception:
            pass
        self.engine.release_caches()

    # Block detection methods (delegate to block_detection)
    def load_box_coords(self, blk_list):
        """Load bounding box coordinates."""
        self.block_detection.load_box_coords(blk_list)

    def detect_blocks(self, load_rects=True):
        """Detect text blocks in the image."""
        return self.block_detection.detect_blocks(load_rects)

    def on_blk_detect_complete(self, result):
        """Handle completion of block detection."""
        self.block_detection.on_blk_detect_complete(result)

    # Inpainting methods (delegate to inpainting)
    def manual_inpaint(self):
        """Perform manual inpainting."""
        return self.inpainting.manual_inpaint()

    def inpaint_complete(self, patch_list):
        """Handle completion of inpainting."""
        self.inpainting.inpaint_complete(patch_list)

    def get_inpainted_patches(self, mask, inpainted_image):
        """Get inpainted patches from mask and image."""
        return self.inpainting.get_inpainted_patches(mask, inpainted_image)

    def inpaint(self):
        """Perform inpainting and return patches."""
        return self.inpainting.inpaint()

    def get_selected_block(self):
        """Get the currently selected text block."""
        rect = self.main_page.image_viewer.selected_rect
        if not rect:
            return None
        srect = rect.mapRectToScene(rect.rect())
        srect_coords = srect.getCoords()
        blk = self.main_page.rect_item_ctrl.find_corresponding_text_block(srect_coords)
        return blk

    # OCR methods (delegate to ocr_handler)
    def OCR_image(self, single_block=False):
        """Perform OCR on image or single block."""
        self.ocr_handler.OCR_image(single_block)

    def OCR_webtoon_visible_area(self, single_block=False):
        """Perform OCR on visible area in webtoon mode."""
        self.ocr_handler.OCR_webtoon_visible_area(single_block)

    # Translation methods (delegate to translation_handler)
    def translate_image(self, single_block=False, force_retranslate=False):
        """Translate image or single block."""
        self.translation_handler.translate_image(single_block, force_retranslate)

    def translate_webtoon_visible_area(self, single_block=False, force_retranslate=False):
        """Translate visible area in webtoon mode."""
        self.translation_handler.translate_webtoon_visible_area(
            single_block, force_retranslate
        )
    
    # Batch processing methods
    def batch_process(self, selected_paths=None, use_existing_regions=False):
        """Regular batch processing."""
        return self.batch_processor.batch_process(selected_paths, use_existing_regions)
    
    def webtoon_batch_process(self, selected_paths=None, use_existing_regions=False):
        """Webtoon batch processing with seam-aware virtual-page streaming."""
        return self.webtoon_batch_processor.webtoon_batch_process(selected_paths, use_existing_regions)

    # Segmentation methods (delegate to segmentation_handler)
    def segment_webtoon_visible_area(self):
        """Perform segmentation on visible area in webtoon mode."""
        return self.segmentation_handler.segment_webtoon_visible_area()
