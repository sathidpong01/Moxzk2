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
from app.ui.canvas.save_renderer import ImageSaveRenderer, render_repair_overlay
from app.controllers.psd_exporter import PsdPageData, _write_page_psd
from app.controllers.psd_support import photoshopapi as psapi
from app.ui.canvas.text_item import TextBlockItem
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager
from pipeline.translation_handler import TranslationHandler
from pipeline.ocr_handler import OCRHandler
from pipeline.batch_processor import BatchProcessor

APP = QApplication.instance() or QApplication([])


class AuditRegressions(unittest.TestCase):
    def webtoon_fixture(self):
        image = np.zeros((100, 100, 3), dtype=np.uint8)
        block = TextBlock(text_bbox=np.array([10, 110, 50, 130]),
                          bubble_bbox=np.array([5, 105, 60, 140]), text="hello")
        manager = NS(image_positions=[0, 100], image_heights=[100, 100],
                     image_data={0: image, 1: image}, webtoon_width=100)
        mappings = [dict(page_index=1, page_crop_top=0, page_crop_bottom=100,
                         combined_y_start=0)]
        main = NS(s_combo=NS(currentText=lambda: "English"),
                  t_combo=NS(currentText=lambda: "Thai"), lang_mapping={},
                  webtoon_mode=True, blk_list=[block],
                  image_viewer=NS(hasPhoto=lambda: True, webtoon_manager=manager,
                                  get_visible_area_image=lambda **kwargs: (image, mappings)),
                  settings_page=NS(get_llm_settings=lambda: {"extra_context": ""},
                                   ui=NS(uppercase_checkbox=NS(isChecked=lambda: False))))
        return main, block

    def test_translation_failure_restores_scene_coordinates(self):
        main, block = self.webtoon_fixture()
        original = block.xyxy.copy()
        with patch("pipeline.translation_handler.Translator") as translator:
            translator.return_value.translate.side_effect = RuntimeError("offline failure")
            with self.assertRaises(RuntimeError):
                TranslationHandler(main, CacheManager(), NS()).translate_webtoon_visible_area()
        np.testing.assert_array_equal(block.xyxy, original)
        np.testing.assert_array_equal(block.bubble_xyxy, [5, 105, 60, 140])
        self.assertFalse(hasattr(block, '_original_xyxy'))

    def test_ocr_failure_restores_scene_coordinates(self):
        main, block = self.webtoon_fixture()
        block.text = ""
        main.settings_page.get_tool_selection = lambda _: "Default"
        main.settings_page.is_gpu_enabled = lambda: False
        original = block.xyxy.copy()
        handler = OCRHandler(main, CacheManager(), NS())
        handler.ocr = Mock()
        handler.ocr.process.side_effect = RuntimeError("offline failure")
        with self.assertRaises(RuntimeError):
            handler.OCR_webtoon_visible_area()
        np.testing.assert_array_equal(block.xyxy, original)
        np.testing.assert_array_equal(block.bubble_xyxy, [5, 105, 60, 140])
        self.assertFalse(hasattr(block, '_original_xyxy'))

    def test_webtoon_initialization_failures_also_restore_coordinates(self):
        for engine in ('ocr', 'translation'):
            with self.subTest(engine=engine):
                main, block = self.webtoon_fixture()
                if engine == 'ocr':
                    block.text = ""
                    main.settings_page.get_tool_selection = lambda _: "Default"
                    main.settings_page.is_gpu_enabled = lambda: False
                    handler = OCRHandler(main, CacheManager(), NS())
                    handler.ocr = Mock()
                    handler.ocr.initialize.side_effect = RuntimeError('init failed')
                    with self.assertRaises(RuntimeError):
                        handler.OCR_webtoon_visible_area()
                else:
                    with patch('pipeline.translation_handler.Translator', side_effect=RuntimeError('init failed')):
                        with self.assertRaises(RuntimeError):
                            TranslationHandler(main, CacheManager(), NS()).translate_webtoon_visible_area()
                np.testing.assert_array_equal(block.xyxy, [10, 110, 50, 130])
                np.testing.assert_array_equal(block.bubble_xyxy, [5, 105, 60, 140])
                self.assertFalse(hasattr(block, '_original_xyxy'))

    def test_successful_webtoon_translation_keeps_result_and_scene_coordinates(self):
        main, block = self.webtoon_fixture()
        def translate(blocks, *_):
            np.testing.assert_array_equal(blocks[0].xyxy, [10, 10, 50, 30])
            blocks[0].translation = 'Translated'
        with patch('pipeline.translation_handler.Translator') as translator:
            translator.return_value.translate.side_effect = translate
            TranslationHandler(main, CacheManager(), NS()).translate_webtoon_visible_area()
        self.assertEqual(block.translation, 'Translated')
        np.testing.assert_array_equal(block.xyxy, [10, 110, 50, 130])

    def test_webtoon_translation_uses_live_story_memory(self):
        main, _block = self.webtoon_fixture()
        main.image_files = ["page.png"]
        main.image_states = {}
        main.auto_story_memory = "Live story memory"
        main.session = NS(story_memory="Stale story memory")

        with patch('pipeline.translation_handler.Translator') as translator:
            TranslationHandler(main, CacheManager(), NS()).translate_webtoon_visible_area()

        context = translator.return_value.translate.call_args.args[2]
        self.assertIn("Live story memory", context)
        self.assertNotIn("Stale story memory", context)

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
        overlay = render_repair_overlay(strokes, 32, 32)
        np.testing.assert_array_equal(overlay[16, 16], [255, 0, 0, 255])
        self.assertEqual(overlay[0, 0, 3], 0)

    def test_loaded_webtoon_repairs_cross_pages_with_local_coordinates(self):
        scene = QGraphicsScene()
        path = QPainterPath()
        path.moveTo(60, 90)
        path.lineTo(60, 120)
        item = scene.addPath(path, QPen(QColor('white'), 10))
        item.setData(1, 'repair')
        images = {0: np.zeros((100, 200, 3), dtype=np.uint8),
                  1: np.zeros((100, 100, 3), dtype=np.uint8)}
        manager = NS(image_positions=[0, 100], image_data=images,
                     loaded_pages={0, 1}, webtoon_width=200)
        controller = ProjectController.__new__(ProjectController)
        controller.main = NS(webtoon_mode=True, image_files=['a', 'b'], image_states={},
                             load_image=lambda _: images[1],
                             image_viewer=NS(webtoon_manager=manager, _scene=scene))
        states = controller._build_all_pages_current_state()
        for name, index, x, y in [('a', 0, 60, 95), ('b', 1, 10, 10)]:
            renderer = ImageSaveRenderer(images[index])
            renderer.add_state_to_image(states[name]['viewer_state'])
            self.assertGreater(int(renderer.render_to_image()[y, x, 0]), 200)

    def test_unloaded_webtoon_repair_snapshot_is_independent(self):
        stroke = self.repair_stroke()
        controller = ProjectController.__new__(ProjectController)
        controller.main = NS(webtoon_mode=True, image_files=['page'],
                             image_viewer=NS(webtoon_manager=NS(loaded_pages=set())),
                             image_states={'page': {'viewer_state': {}, 'brush_strokes': [stroke]}})
        state = controller._build_all_pages_current_state()['page']['viewer_state']
        stroke['path'].translate(100, 100)
        renderer = ImageSaveRenderer(np.zeros((32, 32, 3), dtype=np.uint8))
        renderer.add_state_to_image(state)
        self.assertGreater(int(renderer.render_to_image()[16, 16, 0]), 200)

    @unittest.skipIf(psapi is None, 'PhotoshopAPI is not installed')
    def test_psd_export_retains_transparent_repair_layer(self):
        page = PsdPageData('page.png', np.zeros((32, 32, 3), dtype=np.uint8),
                           {'brush_strokes': [self.repair_stroke()]}, [])
        with tempfile.TemporaryDirectory() as directory:
            output = str(Path(directory) / 'repair.psd')
            _write_page_psd(page, output)
            restored = psapi.LayeredFile.read(output)
            names = [layer.name for layer in restored.flat_layers]
            self.assertIn('Repairs', names)
            self.assertLess(names.index('Repairs'), names.index('Raw Image'))
            repairs = next(layer for layer in restored.flat_layers if layer.name == 'Repairs')
            channels = repairs.get_image_data()
            self.assertEqual(int(channels[-1][0, 0]), 0)
            self.assertEqual(int(channels[-1][16, 16]), 255)
            self.assertEqual(int(channels[0][16, 16]), 255)

    def test_export_preserves_repair_strokes(self):
        path = QPainterPath()
        path.moveTo(5, 16)
        path.lineTo(27, 16)
        stroke = dict(path=path, pen="#ffffffff", brush="#ff000000", width=10, kind="repair")
        main = NS(webtoon_mode=False, image_files=["page"],
                  image_states={"page": {"viewer_state": {"text_items_state": []},
                                         "brush_strokes": [stroke]}})
        controller = ProjectController.__new__(ProjectController)
        controller.main = main
        state = controller._build_all_pages_current_state()["page"]["viewer_state"]
        renderer = ImageSaveRenderer(np.zeros((32, 32, 3), dtype=np.uint8))
        renderer.add_state_to_image(state)
        self.assertGreater(int(renderer.render_to_image()[16, 16, 0]), 200)

    def test_webtoon_export_subtracts_horizontal_centering(self):
        scene = QGraphicsScene()
        item = TextBlockItem(text="hello", font_family="Arial", font_size=12)
        item.setPos(60, 10)  # local x=10 plus (200-100)/2 centering
        scene.addItem(item)
        image = np.zeros((100, 100, 3), dtype=np.uint8)
        manager = NS(image_positions=[0], image_data={0: image}, webtoon_width=200)
        main = NS(image_files=["page"], load_image=lambda _: image,
                  image_viewer=NS(webtoon_manager=manager, _scene=scene))
        controller = ProjectController.__new__(ProjectController)
        controller.main = main
        state = controller._create_text_items_state_from_scene(0)
        self.assertEqual(state["text_items_state"][0]["position"][0], 10)

    def test_spanning_export_does_not_mutate_saved_text_items(self):
        image = np.zeros((100, 100, 3), dtype=np.uint8)
        original_items = []
        exported_state = {"text_items_state": original_items}
        main = NS(image_files=["above", "below"], image_states={
            "above": {"viewer_state": {"text_items_state": [
                {"position": (10, 90), "height": 20, "text": "cross-page"}]}},
            "below": {"viewer_state": exported_state},
        })
        renderer = ImageSaveRenderer(image)
        with patch("app.ui.canvas.save_renderer.ensure_path_materialized"), \
             patch("app.ui.canvas.save_renderer.imk.read_image", return_value=image):
            renderer.add_spanning_text_items(exported_state.copy(), 1, main)
            renderer.add_spanning_text_items(exported_state.copy(), 1, main)
        self.assertEqual(len(original_items), 0)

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
        main = NS(current_worker=cancel, image_files=["page.png"], curr_img_idx=0,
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

    def test_webtoon_batch_uses_edited_regions_without_detecting_again(self):
        from pipeline.webtoon_batch.flow import FlowMixin
        from pipeline.virtual_page import VirtualPage

        edited = TextBlock(text_bbox=np.array([20, 20, 60, 40]))
        vpage = VirtualPage(0, "page.png", 0, 0, 100, 100, 100, 100, "p0_v0")
        record = {"path": "page.png", "selected_index": 0, "vpage": vpage,
                  "image": None, "existing_blocks": [edited]}
        processor = NS(_read_virtual_image=lambda _: np.zeros((100, 100, 3), dtype=np.uint8),
                       _detect_blocks_for_page=Mock(side_effect=AssertionError("redetected")),
                       _emit_progress=Mock())
        FlowMixin._load_virtual_record(processor, record, 1, True)
        self.assertEqual(record["detected_blocks"][0].xyxy.tolist(), [20, 20, 60, 40])
        self.assertIsNot(record["detected_blocks"][0], edited)
        self.assertFalse(FlowMixin._can_pair_for_seam(record, {"vpage": vpage}))

    def test_completed_batch_clears_detection_rectangles(self):
        state = {"viewer_state": {"rectangles": [{"rect": (1, 2, 3, 4)}],
                                  "text_items_state": [{"text": "Thai"}]},
                 "blk_list": [TextBlock(text_bbox=np.array([1, 2, 4, 6]))]}
        viewer = NS(clear_rectangles=Mock(), clear_text_items=Mock(), add_text_item=Mock(),
                    setUpdatesEnabled=Mock(), viewport=lambda: NS(update=Mock()), text_items=[])
        main = NS(webtoon_mode=False, curr_img_idx=0, image_files=["page.png"],
                  image_states={"page.png": state}, image_viewer=viewer,
                  text_ctrl=NS(clear_text_edits=Mock()), undo_stacks={},
                  refresh_retranslate_page_button=Mock())
        ctrl = ImageStateController.__new__(ImageStateController)
        ctrl.main = main
        ctrl._nav_request_id = 0
        ctrl.on_render_state_ready("page.png")
        self.assertEqual(state["viewer_state"]["rectangles"], [])
        viewer.clear_rectangles.assert_called_once_with(page_switch=True)

    def test_completed_webtoon_page_clears_only_its_rectangles(self):
        scene = QGraphicsScene()
        first = QGraphicsRectItem(0, 0, 10, 10)
        second = QGraphicsRectItem(0, 110, 10, 10)
        scene.addItem(first)
        scene.addItem(second)
        manager = NS(loaded_pages={0, 1},
                     layout_manager=NS(get_pages_for_scene_bounds=lambda bounds: {0} if bounds.top() < 100 else {1}))
        viewer = NS(webtoon_manager=manager, rectangles=[first, second], selected_rect=first,
                    _scene=scene, viewport=lambda: NS(update=Mock()))
        states = {path: {"viewer_state": {"rectangles": [{"rect": (0, 0, 10, 10)}]}}
                  for path in ("a.png", "b.png")}
        main = NS(webtoon_mode=True, image_files=["a.png", "b.png"], image_states=states,
                  image_viewer=viewer)
        ctrl = ImageStateController.__new__(ImageStateController)
        ctrl.main = main
        ctrl.on_render_state_ready("a.png")
        self.assertEqual(states["a.png"]["viewer_state"]["rectangles"], [])
        self.assertTrue(states["b.png"]["viewer_state"]["rectangles"])
        self.assertEqual(viewer.rectangles, [second])
        self.assertIsNone(viewer.selected_rect)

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
                  webtoon_mode=False, text_ctrl=NS(clear_text_edits=Mock(),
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
        self.assertEqual([blk for blk, _stroke in segment_worker()], [new_block])


if __name__ == "__main__":
    unittest.main(verbosity=2)
