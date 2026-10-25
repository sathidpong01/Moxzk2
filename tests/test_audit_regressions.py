"""Offline regressions for the September 2026 bug audit."""
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

import unittest
import tempfile
from types import SimpleNamespace as NS
from unittest.mock import Mock, patch
import numpy as np
from PySide6.QtWidgets import QApplication, QGraphicsRectItem, QGraphicsScene
from PySide6.QtGui import QPainterPath, QPen, QColor
from app.controllers.projects import ProjectController
from app.controllers.image import ImageStateController
from app.controllers.manual_workflow import ManualWorkflowController
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text_item import TextBlockItem
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager
from pipeline.translation_handler import TranslationHandler
from pipeline.ocr_handler import OCRHandler
from pipeline.batch_processor import BatchProcessor

APP = QApplication.instance() or QApplication([])


class AuditRegressions(unittest.TestCase):






    @staticmethod
    def repair_stroke(color='#ffffffff', kind='repair'):
        path = QPainterPath()
        path.moveTo(5, 16)
        path.lineTo(27, 16)
        return dict(path=path, pen=color, width=10, kind=kind)

    def test_repair_export_preserves_stacking_and_excludes_masks(self):
        renderer = ImageSaveRenderer(np.zeros((32, 32, 3), dtype=np.uint8))
        renderer.apply_patches([{'bbox': (0, 0, 32, 32),
                                'image': np.full((32, 32, 3), 60, dtype=np.uint8)}])
        strokes = [self.repair_stroke('#ff00ff00', 'mask'),
                   self.repair_stroke('#ffff0000'), self.repair_stroke()]
        renderer.add_state_to_image({'brush_strokes': strokes})
        np.testing.assert_array_equal(renderer.render_to_image()[16, 16], [255, 0, 0])





    def test_export_preserves_repair_strokes(self):
        path = QPainterPath()
        path.moveTo(5, 16)
        path.lineTo(27, 16)
        stroke = dict(path=path, pen="#ffffffff", brush="#ff000000", width=10, kind="repair")
        main = NS(image_files=["page"],
                  image_states={"page": {"viewer_state": {"text_items_state": []},
                                         "brush_strokes": [stroke]}})
        controller = ProjectController.__new__(ProjectController)
        controller.main = main
        state = controller._build_all_pages_current_state()["page"]["viewer_state"]
        renderer = ImageSaveRenderer(np.zeros((32, 32, 3), dtype=np.uint8))
        renderer.add_state_to_image(state)
        self.assertGreater(int(renderer.render_to_image()[16, 16, 0]), 200)



    def test_batch_ocr_caches_processed_page_not_displayed_page(self):
        image = np.zeros((100, 100, 3), dtype=np.uint8)
        displayed = TextBlock(text_bbox=np.array([10, 10, 50, 30]), text="PAGE A")
        processed = TextBlock(text_bbox=np.array([10, 10, 50, 30]), text="PAGE B")
        cancel = NS(is_cancelled=False)
        def progress(_index, _total, step, *_args):
            if step == 3:
                cancel.is_cancelled = True
        settings = NS(get_tool_selection=lambda _: "test-ocr", is_gpu_enabled=lambda: False)
        main = NS(current_worker=cancel, image_files=["a.png", "b.png"], curr_img_idx=0,
                  blk_list=[displayed], settings_page=settings,
                  image_states={"b.png": {"source_lang": "English", "target_lang": "Thai"}},
                  file_handler=NS(should_pre_materialize=lambda _: False, archive_info=[]),
                  progress_update=NS(emit=progress))
        cache = CacheManager()
        detector = NS(block_detector_cache=NS(detect=lambda _: [processed]),
                      annotate_language_if_auto=lambda *_: None)
        processor = BatchProcessor(main, cache, detector, NS(), NS(ocr=Mock()))
        with patch("pipeline.batch_processor.ensure_path_materialized"), \
             patch("pipeline.batch_processor.imk.read_image", return_value=image), \
             patch("pipeline.batch_processor.resolve_device", return_value="cpu"):
            processor.batch_process(["b.png"])
        key = cache._get_ocr_cache_key(image, "English", "test-ocr", "cpu")
        self.assertEqual(cache._get_cached_text_for_block(key, processed), "PAGE B")

    def test_batch_uses_edited_regions_without_detecting_again(self):
        image = np.zeros((100, 100, 3), dtype=np.uint8)
        edited = TextBlock(text_bbox=np.array([20, 20, 60, 40]), text="")
        cancel = NS(is_cancelled=False)
        def progress(_index, _total, step, *_args):
            if step == 3:
                cancel.is_cancelled = True
        settings = NS(get_tool_selection=lambda _: "test-ocr", is_gpu_enabled=lambda: False)
        main = NS(current_worker=cancel, image_files=["page.png"], curr_img_idx=0, blk_list=[edited],
                  settings_page=settings,
                  image_states={"page.png": {"source_lang": "English", "target_lang": "Thai", "blk_list": [edited]}},
                  file_handler=NS(should_pre_materialize=lambda _: False, archive_info=[]),
                  progress_update=NS(emit=progress))
        detector = NS(block_detector_cache=NS(detect=Mock(side_effect=AssertionError("redetected"))),
                      annotate_language_if_auto=Mock())
        ocr = NS(ocr=Mock())
        processor = BatchProcessor(main, CacheManager(), detector, NS(), ocr)
        with patch("pipeline.batch_processor.ensure_path_materialized"), \
             patch("pipeline.batch_processor.imk.read_image", return_value=image), \
             patch("pipeline.batch_processor.resolve_device", return_value="cpu"):
            processor.batch_process(["page.png"], use_existing_regions=True)
        processed = ocr.ocr.process.call_args.args[1][0]
        self.assertEqual(processed.xyxy.tolist(), [20, 20, 60, 40])
        self.assertIsNot(processed, edited)
        detector.annotate_language_if_auto.assert_not_called()


    def test_completed_batch_clears_detection_rectangles(self):
        state = {"viewer_state": {"rectangles": [{"rect": (1, 2, 3, 4)}],
                                  "text_items_state": [{"text": "Thai"}]},
                 "blk_list": [TextBlock(text_bbox=np.array([1, 2, 4, 6]))]}
        viewer = NS(clear_rectangles=Mock(), clear_text_items=Mock(), add_text_item=Mock(),
                    setUpdatesEnabled=Mock(), viewport=lambda: NS(update=Mock()), text_items=[])
        main = NS(curr_img_idx=0, image_files=["page.png"],
                  image_states={"page.png": state}, image_viewer=viewer,
                  text_ctrl=NS(clear_text_edits=Mock()), undo_stacks={},
                  refresh_retranslate_page_button=Mock())
        ctrl = ImageStateController.__new__(ImageStateController)
        ctrl.main = main
        ctrl._nav_request_id = 0
        ctrl.on_render_state_ready("page.png")
        self.assertEqual(state["viewer_state"]["rectangles"], [])
        viewer.clear_rectangles.assert_called_once_with(page_switch=True)


    def test_segment_keeps_existing_translated_text_objects(self):
        old_text = object()
        old_block = TextBlock(text_bbox=np.array([1, 2, 4, 6]))
        new_block = TextBlock(text_bbox=np.array([10, 20, 40, 60]))
        viewer = NS(hasPhoto=lambda: True, text_items=[old_text],
                    clear_rectangles=Mock(), clear_text_items=Mock(),
                    get_image_array=lambda: np.zeros((100, 100, 3), dtype=np.uint8),
                    drawing_manager=NS(make_segmentation_stroke_data=lambda blk, _image: blk))
        stack = NS(beginMacro=Mock())
        main = NS(image_viewer=viewer, blk_list=[old_block, new_block],
                  image_files=["page.png"], curr_img_idx=0, image_states={"page.png": {"blk_list": [old_block, new_block]}},
                  image_ctrl=NS(save_current_image_state=Mock()), undo_stacks={"page.png": stack},
                  text_ctrl=NS(clear_text_edits=Mock(), _commit_pending_text_command=Mock(),
                                                   unrendered_blocks=lambda: [new_block]),
                  set_tool=Mock(), disable_hbutton_group=Mock(), loading=NS(setVisible=Mock()),
                  undo_group=NS(activeStack=lambda: stack),
                  get_selected_page_paths=lambda: ["page.png"], run_threaded=Mock(),
                  pipeline=NS(detect_blocks=Mock()), default_error_handler=Mock(),
                  on_manual_finished=Mock())
        ManualWorkflowController(main).load_segmentation_points()
        viewer.clear_text_items.assert_not_called()
        self.assertEqual(viewer.text_items, [old_text])
        segment_worker = main.run_threaded.call_args.args[0]
        processed = [blk for blk, _stroke in segment_worker()]
        self.assertEqual([blk.xyxy.tolist() for blk in processed], [new_block.xyxy.tolist()])
        self.assertIsNot(processed[0], new_block)


if __name__ == "__main__":
    unittest.main(verbosity=2)
