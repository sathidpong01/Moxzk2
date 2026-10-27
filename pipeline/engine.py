from __future__ import annotations

import enum
import gc
import logging
from dataclasses import dataclass, field
from types import SimpleNamespace
from typing import Any, Callable, Iterator, Sequence
import numpy as np

from modules.utils.textblock import TextBlock, sort_blk_list
from modules.rendering.render import get_best_render_area
from modules.detection.script_detection import ScriptDetector
from modules.detection.processor import TextBlockDetector
from modules.ocr.processor import OCRProcessor
from app.projects.page import InpaintPatch

logger = logging.getLogger(__name__)


class PipelineStage(enum.IntFlag):
    NONE = 0
    DETECT = 1 << 0
    OCR = 1 << 1
    INPAINT = 1 << 2
    TRANSLATE = 1 << 3
    ALL = DETECT | OCR | INPAINT | TRANSLATE


@dataclass
class PipelineConfig:
    """Immutable configuration parameters for an execution of PipelineEngine."""
    detector_key: str = "Default"
    ocr_key: str = "Default"
    inpainter_key: str = "Default"
    translator_key: str = "Default"
    source_lang: str = "Japanese"
    target_lang: str = "English"
    device: str = "cpu"
    extra_options: dict[str, Any] = field(default_factory=dict)

    def get_tool_selection(self, tool_type):
        return {"detector": self.detector_key, "ocr": self.ocr_key}.get(tool_type)

    def is_gpu_enabled(self):
        return self.device != "cpu"

    def get_credentials(self, service):
        return self.extra_options.get("credentials", {}).get(service, {})


@dataclass
class PageTask:
    """Immutable specification of processing work for a single page."""
    page_id: str = ""
    file_path: str = ""
    image: np.ndarray | None = None
    blk_list: list[TextBlock] = field(default_factory=list)
    stages: PipelineStage = PipelineStage.DETECT | PipelineStage.OCR | PipelineStage.TRANSLATE
    config: PipelineConfig = field(default_factory=PipelineConfig)
    extra_context: str = ""


@dataclass
class PageResult:
    """Immutable outcome of executing pipeline stages on a page."""
    page_id: str = ""
    file_path: str = ""
    blk_list: list[TextBlock] = field(default_factory=list)
    patches: list[InpaintPatch] = field(default_factory=list)
    raw_patches: list[dict[str, Any]] = field(default_factory=list)
    stages_completed: PipelineStage = PipelineStage.NONE
    success: bool = True
    error: str = ""


class PipelineEngine:
    """
    Headless vision and translation engine.

    Coordinates text detection, OCR, and language translation
    with zero PySide6 GUI dependencies, zero undo commands, and pure data flow.
    """

    def __init__(self) -> None:
        self._script_detector_cache: ScriptDetector | None = None
        self._detector_cache: dict[tuple[str, str], TextBlockDetector] = {}
        self._ocr_cache: dict[tuple[str, str, str], OCRProcessor] = {}
        self._translation_service = None

    def __enter__(self) -> PipelineEngine:
        return self

    def __exit__(self, exc_type, exc_val, exc_tb) -> None:
        self.release_caches()

    def release_caches(self) -> None:
        """Best-effort release of model sessions and caches to reduce RAM/VRAM."""
        self._script_detector_cache = None
        self._detector_cache.clear()
        self._ocr_cache.clear()
        self._translation_service = None

        try:
            from modules.detection.factory import DetectionEngineFactory
            DetectionEngineFactory.clear_cache()
        except Exception:
            pass

        try:
            from modules.ocr.factory import OCRFactory
            OCRFactory.clear_cache()
        except Exception:
            pass

        try:
            from modules.translation.factory import TranslationFactory
            TranslationFactory.clear_cache()
        except Exception:
            pass

        try:
            gc.collect()
        except Exception:
            pass

    def get_translation_service(self):
        if self._translation_service is None:
            from modules.translation.service import TranslationService
            self._translation_service = TranslationService()
        return self._translation_service

    def get_script_detector(self) -> ScriptDetector:
        if self._script_detector_cache is None:
            self._script_detector_cache = ScriptDetector()
        return self._script_detector_cache

    def detect_blocks_pure(
        self,
        image: np.ndarray,
        config: PipelineConfig | None = None,
        source_lang: str = "Japanese",
    ) -> list[TextBlock]:
        """Pure detection method without GUI side effects or command pushing."""
        if image is None or image.size == 0:
            return []

        # Use detector cache key
        cfg = config or PipelineConfig()
        detector_key = (cfg.detector_key, cfg.device)

        detector = self._detector_cache.get(detector_key)
        if detector is None:
            detector = TextBlockDetector(cfg)
            self._detector_cache.clear()
            self._detector_cache[detector_key] = detector

        blk_list = detector.detect(image)
        if blk_list:
            get_best_render_area(blk_list, image)
            if source_lang == "Auto":
                self.get_script_detector().annotate_blocks(image, blk_list)

        rtl = (source_lang.lower() == "japanese")
        return sort_blk_list(blk_list, rtl)

    def process_page(
        self,
        task: PageTask,
        stages: PipelineStage | None = None,
    ) -> PageResult:
        """Process requested stages for a single page task."""
        active_stages = stages if stages is not None else task.stages
        completed_stages = PipelineStage.NONE
        current_blocks = [blk.deep_copy() for blk in task.blk_list]

        if active_stages & PipelineStage.INPAINT:
            return PageResult(
                page_id=task.page_id,
                file_path=task.file_path,
                blk_list=current_blocks,
                success=False,
                error="INPAINT is not implemented by PipelineEngine",
            )

        try:
            # 1. Detection Stage
            if (active_stages & PipelineStage.DETECT) and task.image is not None:
                current_blocks = self.detect_blocks_pure(
                    task.image,
                    config=task.config,
                    source_lang=task.config.source_lang,
                )
                completed_stages |= PipelineStage.DETECT

            # 2. OCR Stage
            if (active_stages & PipelineStage.OCR) and task.image is not None and current_blocks:
                # OCRProcessor requires settings or uses factory
                ocr_key = (task.config.ocr_key, task.config.source_lang, task.config.device)
                ocr = self._ocr_cache.get(ocr_key)
                if ocr is None:
                    ocr = OCRProcessor()
                    self._ocr_cache.clear()
                    self._ocr_cache[ocr_key] = ocr
                ocr.initialize(SimpleNamespace(settings_page=task.config, lang_mapping={}), task.config.source_lang)
                current_blocks = ocr.process(task.image, current_blocks)
                completed_stages |= PipelineStage.OCR

            # 3. Translation Stage
            if (active_stages & PipelineStage.TRANSLATE) and current_blocks:
                from modules.translation.config import TranslationConfig, TranslationRequest
                trans_service = self.get_translation_service()
                trans_cfg = TranslationConfig(
                    translator_key=task.config.translator_key,
                    source_lang=task.config.source_lang,
                    target_lang=task.config.target_lang,
                    extra_context=task.extra_context,
                )
                req = TranslationRequest(
                    blocks=current_blocks,
                    image=task.image,
                    page_path=task.file_path,
                    extra_context=task.extra_context,
                )
                trans_res = trans_service.translate_blocks(req, trans_cfg)
                if trans_res.success:
                    current_blocks = trans_res.blocks
                    completed_stages |= PipelineStage.TRANSLATE
                else:
                    return PageResult(
                        page_id=task.page_id,
                        file_path=task.file_path,
                        blk_list=current_blocks,
                        stages_completed=completed_stages,
                        success=False,
                        error=trans_res.error or "Translation stage failed",
                    )

            return PageResult(
                page_id=task.page_id,
                file_path=task.file_path,
                blk_list=current_blocks,
                stages_completed=completed_stages,
                success=True,
            )

        except Exception as e:
            logger.exception("Error during PipelineEngine.process_page for %s", task.file_path)
            return PageResult(
                page_id=task.page_id,
                file_path=task.file_path,
                blk_list=current_blocks,
                stages_completed=completed_stages,
                success=False,
                error=str(e),
            )

    def stream_batch(
        self,
        tasks: Sequence[PageTask],
        cancel_token: Callable[[], bool] | None = None,
    ) -> Iterator[PageResult]:
        """
        Stream page results as they complete.
        Yields PageResult incrementally, checking cancel_token after each page.
        """
        for task in tasks:
            if cancel_token and cancel_token():
                logger.info("PipelineEngine stream_batch cancelled.")
                break

            result = self.process_page(task)
            yield result

    def process_batch(
        self,
        tasks: Sequence[PageTask],
        on_progress: Callable[[int, int, PageResult], None] | None = None,
        cancel_token: Callable[[], bool] | None = None,
    ) -> list[PageResult]:
        """Collect all batch results into a list with optional progress reporting."""
        results: list[PageResult] = []
        total = len(tasks)

        for idx, result in enumerate(self.stream_batch(tasks, cancel_token=cancel_token), 1):
            results.append(result)
            if on_progress:
                try:
                    on_progress(idx, total, result)
                except Exception:
                    logger.exception("Error in batch progress callback")

        return results
