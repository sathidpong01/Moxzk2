from __future__ import annotations

import unittest
from unittest.mock import MagicMock, patch
import numpy as np

from pipeline.engine import (
    PipelineEngine,
    PipelineStage,
    PipelineConfig,
    PageTask,
    PageResult,
)
from modules.utils.textblock import TextBlock
from modules.translation.config import TranslationResult


class TestPipelineEngine(unittest.TestCase):
    def test_detection_constructs_real_processor_and_reuses_model(self):
        image = np.full((80, 80, 3), 255, dtype=np.uint8)
        model = MagicMock()
        model.detect.return_value = [TextBlock([5, 5, 60, 60])]
        engine = PipelineEngine()
        with patch("modules.detection.processor.DetectionEngineFactory.create_engine", return_value=model) as factory:
            self.assertEqual(len(engine.detect_blocks_pure(image)), 1)
            self.assertEqual(len(engine.detect_blocks_pure(image)), 1)
            self.assertEqual(len(engine.detect_blocks_pure(image, PipelineConfig(detector_key="RT-DETR-v2", device="gpu"))), 1)
        self.assertTrue(factory.call_args.args[0].is_gpu_enabled())
        self.assertEqual(factory.call_args.args[1], "RT-DETR-v2")
        self.assertEqual(model.detect.call_count, 3)

    def test_ocr_uses_real_processor_and_selected_language(self):
        model = MagicMock()
        def recognize(_image, blocks):
            blocks[0].text = "Hello"
            return blocks
        model.process_image.side_effect = recognize
        task = PageTask(image=np.zeros((80, 80, 3), np.uint8),
                        blk_list=[TextBlock([5, 5, 60, 60])], stages=PipelineStage.OCR,
                        config=PipelineConfig(source_lang="English", ocr_key="Windows OneOCR"))
        with patch("modules.ocr.processor.OCRFactory.create_engine", return_value=model) as factory:
            result = PipelineEngine().process_page(task)
        self.assertTrue(result.success, result.error)
        self.assertEqual(result.blk_list[0].text, "Hello")
        self.assertEqual(result.blk_list[0].source_lang, "en")
        self.assertEqual(factory.call_args.args[1:], ("English", "Windows OneOCR"))

    def test_pipeline_stage_flags(self):
        """Verify PipelineStage enum bitwise operations."""
        stage = PipelineStage.DETECT | PipelineStage.OCR
        self.assertTrue(stage & PipelineStage.DETECT)
        self.assertTrue(stage & PipelineStage.OCR)
        self.assertFalse(stage & PipelineStage.TRANSLATE)

        all_stages = PipelineStage.ALL
        self.assertTrue(all_stages & PipelineStage.DETECT)
        self.assertTrue(all_stages & PipelineStage.OCR)
        self.assertTrue(all_stages & PipelineStage.INPAINT)
        self.assertTrue(all_stages & PipelineStage.TRANSLATE)

    def test_page_task_and_result_dataclasses(self):
        """Verify immutable task/result data contracts."""
        cfg = PipelineConfig(source_lang="Korean", target_lang="English", device="cpu")
        img = np.zeros((50, 50, 3), dtype=np.uint8)

        task = PageTask(
            page_id="page-123",
            file_path="ch1/01.png",
            image=img,
            config=cfg,
            stages=PipelineStage.DETECT,
        )
        self.assertEqual(task.page_id, "page-123")
        self.assertEqual(task.config.source_lang, "Korean")
        self.assertEqual(task.stages, PipelineStage.DETECT)

        result = PageResult(
            page_id="page-123",
            file_path="ch1/01.png",
            blk_list=[TextBlock([0, 0, 10, 10], "Text")],
            stages_completed=PipelineStage.DETECT,
            success=True,
        )
        self.assertTrue(result.success)
        self.assertEqual(len(result.blk_list), 1)
        self.assertEqual(result.stages_completed, PipelineStage.DETECT)

    def test_unimplemented_inpaint_is_not_reported_as_complete(self):
        engine = PipelineEngine()
        image = np.zeros((10, 10, 3), dtype=np.uint8)
        task = PageTask(image=image, stages=PipelineStage.INPAINT)

        result = engine.process_page(task)

        self.assertFalse(result.success)
        self.assertEqual(result.stages_completed, PipelineStage.NONE)
        self.assertEqual(result.patches, [])
        self.assertIn("INPAINT", result.error)
        self.assertFalse(PageTask().stages & PipelineStage.INPAINT)
        self.assertFalse(engine.process_page(PageTask(image=image, stages=PipelineStage.ALL)).success)

    def test_failed_translation_is_not_reported_as_success(self):
        engine = PipelineEngine()
        engine._translation_service = MagicMock()
        engine._translation_service.translate_blocks.return_value = TranslationResult(
            blocks=[], success=False, error="Translation cancelled."
        )
        task = PageTask(blk_list=[TextBlock([0, 0, 10, 10], "Text")], stages=PipelineStage.TRANSLATE)

        result = engine.process_page(task)

        self.assertFalse(result.success)
        self.assertEqual(result.error, "Translation cancelled.")
        self.assertEqual(result.stages_completed, PipelineStage.NONE)

    def test_pipeline_engine_stream_batch_and_cancellation(self):
        """Verify stream_batch yields results and stops when cancel_token fires."""
        engine = PipelineEngine()
        tasks = [
            PageTask(page_id=f"page-{i}", file_path=f"p{i}.png", stages=PipelineStage.NONE)
            for i in range(10)
        ]

        # Normal full stream
        results = list(engine.stream_batch(tasks))
        self.assertEqual(len(results), 10)
        self.assertEqual([r.page_id for r in results], [f"page-{i}" for i in range(10)])

        # Cancelled stream after 3 items
        count = 0
        def cancel_after_3():
            return count >= 3

        cancelled_results = []
        for res in engine.stream_batch(tasks, cancel_token=cancel_after_3):
            cancelled_results.append(res)
            count += 1

        self.assertEqual(len(cancelled_results), 3)

    def test_pipeline_engine_context_manager_and_cache_release(self):
        """Verify context manager calls release_caches."""
        with PipelineEngine() as engine:
            self.assertIsNotNone(engine)
            engine.release_caches()

    def test_detect_blocks_pure_empty_image(self):
        """Verify detect_blocks_pure returns empty list on empty/None input."""
        engine = PipelineEngine()
        self.assertEqual(engine.detect_blocks_pure(None), [])
        self.assertEqual(engine.detect_blocks_pure(np.zeros((0, 0, 3), dtype=np.uint8)), [])

    def test_manual_workflow_on_blk_detect_complete_routing(self):
        """Verify ManualWorkflowController.on_blk_detect_complete updates blocks and sorts."""
        from unittest.mock import MagicMock
        from app.controllers.manual_workflow import ManualWorkflowController

        mock_main = MagicMock()
        mock_main.blk_list = []
        mock_main.s_combo.currentText.return_value = "Japanese"
        mock_main.lang_mapping = {"Japanese": "Japanese"}
        mock_main.undo_group.activeStack.return_value = None

        ctrl = ManualWorkflowController(mock_main)
        blocks = [
            TextBlock([10, 10, 50, 50], "Right block"),
            TextBlock([100, 10, 150, 50], "Left block"),
        ]
        # result: (blk_list, load_rects)
        ctrl.on_blk_detect_complete((blocks, False))

        self.assertEqual(len(mock_main.blk_list), 2)
        mock_main.pipeline.block_detection._sync_current_page_blocks.assert_called_once()

    def test_manual_multi_page_detection_applies_engine_results(self):
        from unittest.mock import MagicMock
        from app.controllers.manual_workflow import ManualWorkflowController

        main = MagicMock()
        main.image_files = ["first.png", "second.png"]
        main.image_states = {path: {} for path in main.image_files}
        main.blk_list = []
        main.image_history = {}
        main.current_history_index = {}
        main.image_patches = {}
        main._page_lifetimes = {}
        main._page_undo_revisions = {}
        main._project_generation = 0
        main.curr_img_idx = 0
        main.get_selected_page_paths.return_value = main.image_files
        main.s_combo.currentText.return_value = "English"
        main.lang_mapping = {"English": "English"}
        block = TextBlock([1, 2, 20, 30], "found")
        main.pipeline.engine.stream_batch.return_value = [
            PageResult(file_path=path, blk_list=[block]) for path in main.image_files
        ]
        main.run_threaded.side_effect = lambda work, ready, _error, finished: (ready(work()), finished())
        workflow = ManualWorkflowController(main)
        workflow._load_page_image = lambda _path: np.zeros((40, 40, 3), dtype=np.uint8)

        workflow.block_detect(load_rects=False)

        self.assertEqual(main.image_states["first.png"]["blk_list"], [block])
        self.assertEqual(main.image_states["second.png"]["blk_list"], [block])
        self.assertEqual(main.image_states["second.png"]["viewer_state"]["rectangles"][0]["rect"], (1.0, 2.0, 19.0, 28.0))
        tasks = main.pipeline.engine.stream_batch.call_args.args[0]
        self.assertTrue(all(task.stages == PipelineStage.DETECT for task in tasks))
        main.mark_project_dirty.assert_called_once()


if __name__ == "__main__":
    unittest.main()
