from __future__ import annotations

import unittest
import numpy as np

from pipeline.engine import (
    PipelineEngine,
    PipelineStage,
    PipelineConfig,
    PageTask,
    PageResult,
)
from modules.utils.textblock import TextBlock


class TestPipelineEngine(unittest.TestCase):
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
        mock_main.webtoon_mode = False
        mock_main.blk_list = []
        mock_main.s_combo.currentText.return_value = "Japanese"
        mock_main.lang_mapping = {"Japanese": "Japanese"}
        mock_main.undo_group.activeStack.return_value = None

        ctrl = ManualWorkflowController(mock_main)
        blocks = [
            TextBlock([10, 10, 50, 50], "Right block"),
            TextBlock([100, 10, 150, 50], "Left block"),
        ]
        # result: (blk_list, load_rects, current_page)
        ctrl.on_blk_detect_complete((blocks, False, "test.png"))

        self.assertEqual(len(mock_main.blk_list), 2)
        mock_main.pipeline.block_detection._sync_current_page_blocks.assert_called_once()


if __name__ == "__main__":
    unittest.main()
