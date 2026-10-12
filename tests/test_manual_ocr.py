import os
import unittest
from types import SimpleNamespace as NS
from unittest.mock import Mock, patch

import numpy as np

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtCore, QtGui, QtWidgets
from app.controllers.rect_item import RectItemController
from app.ui.canvas.image_viewer import ImageViewer
from modules.utils.textblock import TextBlock
from pipeline.cache_manager import CacheManager
from pipeline.ocr_handler import OCRHandler
from app.controllers.manual_workflow import ManualWorkflowController


class ManualOCRTests(unittest.TestCase):
    def test_added_box_preserves_existing_source_and_translation(self):
        for cached in (False, True):
            with self.subTest(cached=cached):
                old = TextBlock(text_bbox=np.array([0, 0, 20, 20]),
                                text="Manually corrected source", translation="คำแปลเดิม")
                new = TextBlock(text_bbox=np.array([30, 0, 50, 20]))
                original = np.full((60, 60, 3), 255, dtype=np.uint8)
                cleaned = np.zeros_like(original)
                viewer = NS(hasPhoto=lambda: True, rectangles=[object(), object()],
                            get_image_array=lambda include_patches=True: cleaned if include_patches else original)
                main = NS(s_combo=NS(currentText=lambda: "English"), lang_mapping={},
                          settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False),
                          image_viewer=viewer, blk_list=[old, new])
                cache = CacheManager()
                if cached:
                    for image in (original, cleaned):
                        key = cache._get_ocr_cache_key(image, "English", "Default", "cpu")
                        cache.ocr_cache[key] = {cache._get_block_id(old): "Stale source",
                                                cache._get_block_id(new): "Missed dialogue"}
                handler = OCRHandler(main, cache, NS(get_selected_block=lambda: new))
                handler.ocr = Mock()

                def recognize(image, blocks, **kwargs):
                    for block in blocks:
                        block.text = "Missed dialogue" if block is new else ""

                handler.ocr.process.side_effect = recognize
                handler.OCR_image()
                self.assertEqual(old.text, "Manually corrected source")
                self.assertEqual(old.translation, "คำแปลเดิม")
                self.assertEqual(new.text, "Missed dialogue")
                if not cached:
                    args = handler.ocr.process.call_args.args
                    self.assertEqual(args[1], [new])
                    self.assertIs(args[0], original)

    def test_single_box_processes_only_selected_box_without_a_cache(self):
        old = TextBlock(text_bbox=np.array([0, 0, 20, 20]), text="Existing source", translation="Old translation")
        new = TextBlock(text_bbox=np.array([30, 0, 50, 20]))
        other = TextBlock(text_bbox=np.array([0, 30, 20, 50]))
        image = np.zeros((60, 60, 3), dtype=np.uint8)
        main = NS(s_combo=NS(currentText=lambda: "English"), lang_mapping={},
                  settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False),
                  image_viewer=NS(hasPhoto=lambda: True, rectangles=[object()],
                                  get_image_array=lambda **kwargs: image), blk_list=[old, new, other])
        pipeline = NS(get_selected_block=lambda: new)
        handler = OCRHandler(main, CacheManager(), pipeline)
        handler.ocr = Mock()
        handler.ocr.process.side_effect = lambda _image, blocks, **kwargs: setattr(blocks[0], "text", "New source")
        handler.OCR_image(single_block=True)
        self.assertEqual(handler.ocr.process.call_args.args[1], [new])
        self.assertEqual((old.text, old.translation, new.text, other.text),
                         ("Existing source", "Old translation", "New source", ""))
        pipeline.get_selected_block = lambda: old
        handler.ocr.reset_mock()
        handler.OCR_image(single_block=True)
        handler.ocr.process.assert_not_called()

    def test_partial_cache_preserves_entries_and_only_recognizes_missing_boxes(self):
        cached = TextBlock(text_bbox=np.array([0, 0, 20, 20]))
        new = TextBlock(text_bbox=np.array([30, 0, 50, 20]), text="   ")
        image = np.zeros((60, 60, 3), dtype=np.uint8)
        main = NS(settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False))
        cache = CacheManager()
        key = cache._get_ocr_cache_key(image, "English", "Default", "cpu")
        cache.ocr_cache[key] = {cache._get_block_id(cached): "Cached source"}
        handler = OCRHandler(main, cache, NS())
        handler.ocr = Mock()
        handler.ocr.process.side_effect = lambda _image, blocks, **kwargs: setattr(blocks[0], "text", "New source")
        handler.recognize_missing(image, [cached, new], "English")
        self.assertEqual(handler.ocr.process.call_args.args[1], [new])
        self.assertEqual(cached.text, "Cached source")
        self.assertEqual(cache._get_cached_text_for_block(key, cached), "Cached source")
        self.assertEqual(cache._get_cached_text_for_block(key, new), "New source")

    def test_webtoon_preserves_existing_source_and_restores_new_box_coordinates(self):
        for single in (False, True):
            with self.subTest(single=single):
                old = TextBlock(text_bbox=np.array([0, 100, 20, 120]), text="Existing source", translation="Old translation")
                new = TextBlock(text_bbox=np.array([30, 100, 50, 120]))
                original = new.xyxy.copy()
                image = np.zeros((60, 60, 3), dtype=np.uint8)
                mappings = [dict(page_index=1, page_crop_top=0, page_crop_bottom=60, combined_y_start=0)]
                getter = Mock(return_value=(image, mappings))
                manager = NS(image_positions=[0, 100], image_heights=[60, 60],
                             image_data={0: image, 1: image}, webtoon_width=60)
                main = NS(s_combo=NS(currentText=lambda: "English"), lang_mapping={}, webtoon_mode=True,
                          settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False),
                          image_viewer=NS(hasPhoto=lambda: True, get_visible_area_image=getter, webtoon_manager=manager),
                          blk_list=[old, new])
                handler = OCRHandler(main, CacheManager(), NS(get_selected_block=lambda: new))
                handler.ocr = Mock()
                handler.ocr.process.side_effect = lambda _image, blocks, **kwargs: setattr(blocks[0], "text", "New source")
                handler.OCR_webtoon_visible_area(single_block=single)
                getter.assert_called_once_with(include_patches=False)
                self.assertEqual(handler.ocr.process.call_args.args[1], [new])
                self.assertEqual((old.text, old.translation, new.text), ("Existing source", "Old translation", "New source"))
                np.testing.assert_array_equal(new.xyxy, original)
                self.assertFalse(hasattr(new, "_original_xyxy"))

    def test_selected_pages_keep_saved_source_and_translation(self):
        image = np.zeros((60, 60, 3), dtype=np.uint8)
        states = {}
        for path in ("page1", "page2"):
            states[path] = {"source_lang": "English", "blk_list": [
                TextBlock(text_bbox=np.array([0, 0, 20, 20]), text="Existing " + path, translation="Old " + path),
                TextBlock(text_bbox=np.array([30, 0, 50, 20])),
            ]}
        main = NS(image_files=list(states), curr_img_idx=0, image_states=states,
                  image_data={path: image for path in states}, webtoon_mode=False,
                  get_selected_page_paths=lambda: list(states),
                  s_combo=NS(currentText=lambda: "English"), lang_mapping={},
                  settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False),
                  image_ctrl=Mock(), loading=Mock(), disable_hbutton_group=Mock(),
                  mark_project_dirty=Mock(), default_error_handler=Mock())
        main.pipeline = NS(ocr_handler=OCRHandler(main, CacheManager(), NS()))
        main.pipeline.ocr_handler.ocr = Mock()

        def recognize(_image, blocks, **kwargs):
            for block in blocks:
                block.text = "New source"

        main.pipeline.ocr_handler.ocr.process.side_effect = recognize
        main.run_threaded = lambda worker, ready, error, finished: ready(worker())
        flow = ManualWorkflowController(main)
        with patch("app.controllers.manual_workflow.validate_ocr", return_value=True):
            flow.ocr()
        for path, state in states.items():
            self.assertEqual(state["blk_list"][0].text, "Existing " + path)
            self.assertEqual(state["blk_list"][0].translation, "Old " + path)
            self.assertEqual(state["blk_list"][1].text, "New source")
        self.assertEqual(main.blk_list[0].text, "Existing page1")
        main.mark_project_dirty.assert_called_once()

    def test_auto_language_keeps_page_script_context_for_new_box(self):
        old = TextBlock(text_bbox=np.array([0, 0, 20, 20]), text="Existing source",
                        translation="Old translation", script="Japanese", source_lang="ja")
        new = TextBlock(text_bbox=np.array([30, 0, 50, 20]))
        image = np.zeros((60, 60, 3), dtype=np.uint8)
        main = NS(s_combo=NS(currentText=lambda: "Auto"), lang_mapping={},
                  settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False,
                                   ui=NS(tr=lambda text: text)),
                  image_viewer=NS(hasPhoto=lambda: True, rectangles=[object()],
                                  get_image_array=lambda **kwargs: image), blk_list=[old, new])
        engine = Mock()
        engine.process_image.side_effect = lambda _image, blocks: setattr(blocks[0], "text", "New source")
        handler = OCRHandler(main, CacheManager(), NS(get_selected_block=lambda: new))
        with patch("modules.ocr.processor.OCRFactory.create_engine", return_value=engine) as create:
            handler.OCR_image(single_block=True)
        self.assertEqual(create.call_args.args[1], "japanese")
        self.assertEqual(engine.process_image.call_args.args[1], [new])
        self.assertEqual(new.source_lang, "ja")
        self.assertEqual(new.script, "")
        self.assertEqual((old.text, old.translation, old.source_lang), ("Existing source", "Old translation", "ja"))

    def test_qt_reads_original_under_patch_and_displays_old_source_after_ocr(self):
        self.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
        viewer = ImageViewer(None)
        source_edit = QtWidgets.QPlainTextEdit()
        translation_edit = QtWidgets.QPlainTextEdit()
        try:
            image = np.full((60, 60, 3), 255, dtype=np.uint8)
            viewer.display_image_array(image)
            patch_pixmap = QtGui.QPixmap(60, 60)
            patch_pixmap.fill(QtGui.QColor("black"))
            patch_item = viewer._scene.addPixmap(patch_pixmap)
            patch_item.setData(0, "inpaint patch")
            self.assertFalse(viewer.get_image_array().any())
            old = TextBlock(text_bbox=np.array([0, 0, 20, 20]), text="Existing source", translation="Old translation")
            new = TextBlock(text_bbox=np.array([30, 0, 50, 20]))
            viewer.add_rectangle(QtCore.QRectF(30, 0, 20, 20), QtCore.QPointF())
            main = NS(s_combo=NS(currentText=lambda: "English"), lang_mapping={},
                      settings_page=NS(get_tool_selection=lambda _: "Default", is_gpu_enabled=lambda: False),
                      image_viewer=viewer, blk_list=[old, new], s_text_edit=source_edit, t_text_edit=translation_edit)
            handler = OCRHandler(main, CacheManager(), NS())
            handler.ocr = Mock()

            def recognize(original, blocks, **kwargs):
                np.testing.assert_array_equal(original, image)
                self.assertEqual(blocks, [new])
                new.text = "New source"

            handler.ocr.process.side_effect = recognize
            handler.OCR_image()
            RectItemController(main).handle_rectangle_selection(QtCore.QRectF(0, 0, 20, 20))
            self.assertEqual(source_edit.toPlainText(), "Existing source")
            self.assertEqual(translation_edit.toPlainText(), "Old translation")
        finally:
            viewer.close()
            source_edit.close()
            translation_edit.close()


if __name__ == "__main__":
    unittest.main()
