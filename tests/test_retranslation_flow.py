"""Exercise the actual dropdown, Qt worker, progress bar and memory editors without paid API calls."""
import os
import threading
import time
import unittest
from unittest.mock import MagicMock, patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets, QtTest
from app.ui.main_window.window import MoxzkUI
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_item import TextBlockItem
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.controllers.manual_workflow import ManualWorkflowController
from app.controllers.task_runner import TaskRunnerController
from app.controllers.text import TextController
from controller import Moxzk
from modules.translation.llm.base import BaseLLMTranslation
from modules.utils.textblock import TextBlock
from modules.translation.config import TranslationConfig, TranslationResult
from app.controllers.image import ImageStateController


class FlowWindow(MoxzkUI):
    page_translation_progress = QtCore.Signal(int, int, str)
    story_memory_updated = QtCore.Signal(str)
    story_memory_failed = QtCore.Signal(str)
    story_memory_progress = QtCore.Signal(str)
    render_state_ready = QtCore.Signal(str)
    _display_page_translation_progress = Moxzk._display_page_translation_progress
    _display_auto_story_memory = Moxzk._display_auto_story_memory
    refresh_retranslate_page_button = Moxzk.refresh_retranslate_page_button

    def __init__(self):
        from app.ui.settings.llms_page import LlmsPage
        with patch.object(LlmsPage, "refresh_ollama_models", lambda self: None):
            super().__init__()
        self._project_generation = 0
        self._batch_active = False
        self._page_lifetimes = {}
        self._page_undo_revisions = {}
        self.image_history = {}
        self.current_history_index = {}
        self.image_patches = {}
        self.undo_stacks = {}
        self.project_file = None
        self.text_ctrl = MagicMock()
        self.image_ctrl = ImageStateController.__new__(ImageStateController)
        self.image_ctrl.main = self
        self.image_ctrl._nav_request_id = 0
        self.on_manual_finished = lambda: self.loading.setVisible(False)


class FakeEngine(BaseLLMTranslation):
    def __init__(self, mode):
        super().__init__()
        self.mode = mode
        self.visited = []
        self.release = threading.Event()

    def _perform_translation(self, *_args):
        raise AssertionError("No live API requests allowed")

    def translate(self, blocks, *_args):
        page = blocks[0].text
        self.visited.append(page)
        if self.mode == "failure" and page == "page3":
            raise RuntimeError("Translation API failed")
        if page == "page5":
            if not self.release.wait(5):
                raise RuntimeError("Test timed out waiting for the UI")
        blocks[0].translation = "new " + page

    def extract_story_facts(self, pages, _notes=""):
        if self.mode == "memory failure":
            raise ValueError("Invalid memory response")
        return {"facts": [{"page": p["page"], "quote": p["source"], "statement": p["source"]} for p in pages], "scene": "Scene", "uncertain": []}


class RetranslationFlowTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def wait_for(self, predicate):
        deadline = time.monotonic() + 5
        while not predicate() and time.monotonic() < deadline:
            QtTest.QTest.qWait(10)
        self.assertTrue(predicate(), "Qt flow did not reach expected state")

    def test_dropdown_worker_progress_memory_and_saved_text(self):
        for mode in ("success", "failure", "cancel", "memory off", "memory failure", "inserted", "navigated"):
            with self.subTest(mode=mode):
                window = FlowWindow()
                combo = window.settings_page.ui.translator_combo
                combo.setCurrentIndex(combo.findData("Gemini-3.8-Flash"))
                self.assertEqual(window.settings_page.get_tool_selection("translator"), "Gemini-3.8-Flash")
                engine = FakeEngine(mode)
                window.image_files = [f"page{i}" for i in range(1, 6)]
                window.image_states = {}
                for path in window.image_files:
                    block = TextBlock(text_bbox=np.array([0, 0, 200, 60]), text=path, translation="old", object_id=path)
                    item = TextItemProperties(text="old", font_family="Arial", font_size=23.5,
                                              position=(35, 47), rotation=15, scale=1.3,
                                              object_id=path, width=260).to_dict()
                    window.image_states[path] = {"blk_list": [block], "source_lang": "English", "target_lang": "Thai", "viewer_state": {"text_items_state": [item]}}
                if mode == "inserted":
                    window.image_states["page2"]["blk_list"][0].translation = ""
                    window.image_states["page2"]["viewer_state"]["text_items_state"] = []
                window.image_data = {path: np.zeros((20, 20, 3), dtype=np.uint8) for path in window.image_files}
                window.curr_img_idx = 0
                window.blk_list = []
                window.auto_story_memory = "stale memory"
                window.summarized_story_pages = set()
                window._batch_active = window._batch_cancel_requested = window._retranslation_active = False
                window.current_worker = None
                window.undo_group = QtGui.QUndoGroup(window)
                window.undo_stacks = {path: QtGui.QUndoStack(window) for path in window.image_files}
                for stack in window.undo_stacks.values():
                    window.undo_group.addStack(stack)
                window.undo_group.setActiveStack(window.undo_stacks["page1"])
                window.threadpool = QtCore.QThreadPool()
                window.pipeline = MagicMock()
                window.image_ctrl = MagicMock()
                window.rect_item_ctrl = MagicMock()
                window.batch_report_ctrl = MagicMock()
                window.mark_project_dirty = MagicMock()
                window.default_error_handler = MagicMock()
                window.disable_hbutton_group = MagicMock()
                window.render_settings = lambda: TextController(window).render_settings()
                window.task_runner_ctrl = TaskRunnerController(window)
                window.run_threaded = window.task_runner_ctrl.run_threaded
                window.get_selected_page_paths = lambda: ["page5"]
                workflow = ManualWorkflowController(window)
                window.manual_workflow_ctrl = workflow
                workflow.update_translated_text_items = lambda _single: window.loading.setVisible(False)
                window.page_translation_progress.connect(window._display_page_translation_progress)
                window.story_memory_updated.connect(window._display_auto_story_memory)
                for signal in (window.story_memory_failed, window.story_memory_progress):
                    signal.connect(window.context_panel.story_memory_status.setText)
                    signal.connect(window.settings_page.ui.llms_page.story_memory_status.setText)
                window.retranslate_all_pages_action.triggered.connect(lambda: Moxzk.retranslate_all_pages(window))
                window.cancel_button.clicked.connect(window.task_runner_ctrl.cancel_current_task)
                Moxzk.clear_story_memory(window)
                if mode == "inserted":
                    from modules.translation.story_facts import checkpoint, memory_text
                    checkpoint(engine, [p for p in window.image_files if p != "page2"], window.image_states, flush=True)
                    window.auto_story_memory = memory_text(window.image_files, window.image_states)
                    window.story_memory_updated.emit(window.auto_story_memory)
                settings = {"auto_story_memory_enabled": mode != "memory off", "project_glossary": "", "continuity_enabled": False}
                try:
                    with patch.object(window.settings_page, "get_llm_settings", return_value=settings), patch("modules.translation.processor.TranslationFactory.create_engine", return_value=engine), patch("app.controllers.manual_workflow.validate_translator", return_value=True), patch("app.controllers.manual_workflow.pyside_word_wrap", side_effect=lambda text, *_args, **_kwargs: (text, 12, 100, 18)), patch("modules.translation.story_memory.logger.exception"):
                        window.retranslate_all_pages_action.trigger()
                        if mode != "failure":
                            try:
                                self.wait_for(lambda: "page5" in engine.visited or window.default_error_handler.called)
                            except AssertionError:
                                self.fail(f"visited={engine.visited}, progress={window.progress_bar.format()}, error={window.default_error_handler.call_args}")
                            self.assertFalse(window.default_error_handler.called, str(window.default_error_handler.call_args))
                            self.wait_for(lambda: "page5" in window.progress_bar.format())
                            self.assertFalse(window.progress_bar.isHidden())
                            self.assertEqual(window.progress_bar.value(), 80)
                            if mode in ("success", "cancel", "navigated"):
                                self.wait_for(lambda: "page4" in window.context_panel.auto_memory.toPlainText())
                                self.assertNotIn("page5", window.context_panel.auto_memory.toPlainText())
                            elif mode == "inserted":
                                self.assertNotIn("page2", window.context_panel.auto_memory.toPlainText())
                            elif mode == "memory off":
                                self.wait_for(lambda: "is off" in window.context_panel.story_memory_status.text())
                            else:
                                self.wait_for(lambda: "failed" in window.context_panel.story_memory_status.text())
                            if mode == "cancel":
                                window.cancel_button.click()
                            if mode == "navigated":
                                # The owner can browse another page while the batch is running.
                                window.curr_img_idx = 1
                                window.blk_list = [b.deep_copy() for b in window.image_states["page2"]["blk_list"]]
                            engine.release.set()
                        self.wait_for(lambda: not window._retranslation_active and not window.loading.isVisible())
                        self.wait_for(lambda: not window.task_runner_ctrl.is_processing_queue)
                    if mode == "failure":
                        self.assertEqual(window.progress_bar.value(), 40)
                        self.assertIn("error", window.progress_bar.format())
                        self.assertEqual(window.image_states["page3"]["blk_list"][0].translation, "old")
                        self.assertIn("page 3/5 (page3)", str(window.default_error_handler.call_args))
                    elif mode == "navigated":
                        self.assertEqual(window.blk_list[0].text, "page2")
                    else:
                        self.assertEqual(window.progress_bar.value(), 100)
                        self.assertIn("cancelled" if mode == "cancel" else "complete", window.progress_bar.format())
                    for path in window.image_files[:2]:
                        saved = window.image_states[path]["viewer_state"]["text_items_state"][0]
                        self.assertIn("new " + path, saved["text"])
                        if mode != "inserted" or path != "page2":
                            self.assertEqual(saved["font_size"], 23.5)
                            self.assertEqual(saved["position"], (35, 47))
                            self.assertEqual(saved["width"], 260)
                            self.assertEqual(saved["rotation"], 15)
                            self.assertEqual(saved["scale"], 1.3)
                    if mode in ("success", "inserted"):
                        self.assertIn("page5", window.context_panel.auto_memory.toPlainText())
                        self.assertEqual(len(window.summarized_story_pages), 5)
                    if mode == "inserted":
                        self.assertIn("page2", window.context_panel.auto_memory.toPlainText())
                        self.assertEqual(len(window.image_states["page2"]["viewer_state"]["text_items_state"]), 1)
                    self.assertTrue(window.context_panel.clear_memory.isEnabled())
                    self.assertTrue(window.mark_project_dirty.called)
                    for path in window.image_files[:2]:
                        stack = window.undo_stacks[path]
                        self.assertEqual(stack.count(), 1, path)
                        stack.undo()
                        original = "" if mode == "inserted" and path == "page2" else "old"
                        self.assertEqual(window.image_states[path]["blk_list"][0].translation, original)
                        items = window.image_states[path]["viewer_state"]["text_items_state"]
                        self.assertEqual(len(items), 0 if original == "" else 1)
                        if items:
                            self.assertEqual(items[0]["text"], "old")
                        stack.redo()
                        self.assertIn("new " + path, window.image_states[path]["viewer_state"]["text_items_state"][0]["text"])
                finally:
                    engine.release.set()
                    window.threadpool.waitForDone(5000)
                    window.close()
                    self.app.processEvents()

    def test_saved_translation_is_displayed_when_page_text_is_loaded(self):
        window = FlowWindow()
        try:
            block = TextBlock(text_bbox=np.array([0, 0, 240, 80]), text="Source", translation="New dialogue", object_id="bubble")
            properties = TextItemProperties(text="Old dialogue", font_family="Arial", font_size=18,
                                            text_color=QtGui.QColor("white"),
                                            object_id="bubble", position=(20, 30), width=240,
                                            bold=True, font_manual=True).to_dict()
            state = {"target_lang": "English", "viewer_state": {"text_items_state": [properties]}}
            ManualWorkflowController(window)._update_saved_translation_layout(state, [block], ["Old dialogue"])
            item = window.image_viewer.add_text_item(properties)
            self.assertEqual(" ".join(item.toPlainText().split()), "New dialogue")
            self.assertEqual(properties["object_id"], "bubble")
            self.assertEqual(properties["position"], (20, 30))
            self.assertTrue(properties["bold"])
            self.assertTrue(properties["font_manual"])
        finally:
            window.close()
            self.app.processEvents()

    def test_retranslation_preserves_live_and_saved_layout(self):
        for scope in ("single", "page", "vertical", "saved", "saved vertical"):
            saved = scope.startswith("saved")
            for translation in ("Short", "A much longer replacement dialogue " * 8):
                with self.subTest(scope=scope, translation=translation):
                    window = FlowWindow()
                    try:
                        block = TextBlock(text_bbox=np.array([0, 0, 100, 40]), text="Source",
                                          translation=translation, object_id="bubble")
                        properties = TextItemProperties(
                            text="Old dialogue", font_family="Arial", font_size=23.5,
                            text_color=QtGui.QColor("black"), object_id="bubble",
                            position=(120, 150), width=260, height=100, rotation=27,
                            scale=1.2, transform_origin=(80, 30), bold=True,
                            vertical="vertical" in scope,
                        ).to_dict()
                        item = window.image_viewer.add_text_item(properties)
                        if item.vertical:
                            item.layout.set_max_size(260, 100)
                            item.setTransformOriginPoint(QtCore.QPointF(80, 30))
                        before = TextItemProperties.from_text_item(item).to_dict()
                        scene_origin = item.mapToScene(QtCore.QPointF(0, 0))
                        workflow = ManualWorkflowController(window)
                        if saved:
                            state = {"target_lang": "English", "viewer_state": {"text_items_state": [before.copy()]}}
                            workflow._update_saved_translation_layout(state, [block], ["Old dialogue"])
                            after = state["viewer_state"]["text_items_state"][0]
                        else:
                            window.blk_list = [block]
                            window.image_files = ["page"]
                            window.curr_img_idx = 0
                            window.image_states = {"page": {"blk_list": [block]}}
                            window.get_selected_page_paths = lambda: ["page"]
                            window.curr_tblock = block
                            window.text_ctrl = TextController(window)
                            window.render_settings = lambda: TextController(window).render_settings()
                            window.run_threaded = lambda task, ready, error, finished, *args: (
                                ready(task(*args)) if ready else task(*args), finished() if finished else None)
                            window.run_finish_only = MagicMock()
                            window.on_manual_finished = MagicMock()
                            window.default_error_handler = MagicMock()
                            window.disable_hbutton_group = MagicMock()
                            window.rect_item_ctrl = MagicMock()
                            window.mark_project_dirty = MagicMock()
                            window.pipeline = MagicMock()
                            window.pipeline.translation_handler._get_translation_config.return_value = TranslationConfig(source_lang="English", target_lang="English")
                            window.pipeline.get_selected_block.return_value = block
                            def translated(request, *args):
                                request.blocks[0].translation = translation
                                return TranslationResult(request.blocks)
                            window.pipeline.translation_handler.service.translate_blocks.side_effect = translated
                            stack = QtGui.QUndoStack(window)
                            window.undo_group = QtGui.QUndoGroup(window)
                            window.undo_group.addStack(stack)
                            window.undo_group.setActiveStack(stack)
                            window.manual_workflow_ctrl = workflow
                            workflow._resolve_current_page_if_translated = MagicMock()
                            block.translation = "Old dialogue"
                            with patch("app.controllers.manual_workflow.validate_translator", return_value=True):
                                workflow.translate_image(single_block=scope == "single", force_retranslate=True, current_page_only=True)
                            self.assertEqual(stack.count(), 1)
                            stack.undo()
                            item = next(i for i in window.image_viewer.text_items if i.object_id == "bubble")
                            self.assertEqual(" ".join(item.toPlainText().split()), "Old dialogue")
                            self.assertEqual(item.font_size, before["font_size"])
                            self.assertEqual(item.mapToScene(QtCore.QPointF(0, 0)), scene_origin)
                            stack.redo()
                            item = next(i for i in window.image_viewer.text_items if i.object_id == "bubble")
                            after = TextItemProperties.from_text_item(item).to_dict()
                            self.assertEqual(item.mapToScene(QtCore.QPointF(0, 0)), scene_origin)
                        for key in ("font_size", "font_family", "position", "rotation", "scale", "width", "transform_origin", "object_id", "bold"):
                            if key == "width" and item.vertical:
                                continue
                            self.assertEqual(after[key], before[key], key)
                        if saved:
                            item = window.image_viewer.add_text_item(after)
                            restored = TextItemProperties.from_text_item(item).to_dict()
                            for key in ("font_size", "position", "rotation", "scale", "width", "transform_origin"):
                                if key == "width" and item.vertical:
                                    continue
                                self.assertEqual(restored[key], before[key], "restored " + key)
                            self.assertEqual(item.mapToScene(QtCore.QPointF(0, 0)), scene_origin)
                            renderer = ImageSaveRenderer(np.zeros((600, 600, 3), dtype=np.uint8))
                            renderer.add_state_to_image({"text_items_state": [after]})
                            exported = next(ti for ti in renderer.scene.items() if isinstance(ti, TextBlockItem))
                            self.assertEqual(exported.font_size, before["font_size"])
                            self.assertEqual(exported.mapToScene(QtCore.QPointF(0, 0)), scene_origin)
                            self.assertEqual(exported.boundingRect(), item.boundingRect())
                        if translation.startswith("A much longer"):
                            self.assertTrue(after["layout_overflow"])
                        self.assertEqual(" ".join(item.toPlainText().split()), " ".join(translation.split()))
                    finally:
                        window.close()
                        self.app.processEvents()

    def test_legacy_plain_text_without_saved_width_can_still_be_exported(self):
        renderer = ImageSaveRenderer(np.zeros((200, 200, 3), dtype=np.uint8))
        renderer.add_state_to_image({"text_items_state": [{
            "text": "Legacy dialogue", "font_family": "Arial", "font_size": 18,
            "text_color": QtGui.QColor("black"), "position": (10, 20),
        }]})
        item = next(ti for ti in renderer.scene.items() if isinstance(ti, TextBlockItem))
        self.assertEqual(item.toPlainText(), "Legacy dialogue")
        self.assertGreater(item.boundingRect().width(), 0)

    def test_detection_and_ocr_results_follow_the_page_visible_at_completion(self):
        for operation in ("block_detect", "ocr"):
            with self.subTest(operation=operation):
                main = MagicMock()
                main.curr_img_idx = 0
                main._project_generation = 0
                main._page_lifetimes = {}
                main._page_undo_revisions = {}
                main.image_history = {}
                main.current_history_index = {}
                main.image_patches = {}
                main.image_files = ["first", "second"]
                main.image_states = {path: {"blk_list": []} for path in main.image_files}
                main.s_combo.currentText.return_value = "English"
                main.lang_mapping = {"English": "English"}
                main.blk_list = []
                workflow = ManualWorkflowController(main)
                workflow._selected_page_paths = lambda: main.image_files
                workflow._prepare_multi_page_context = lambda _paths: {"current_file": "first", "current_page_unloaded": False}
                with patch("app.controllers.manual_workflow.validate_ocr", return_value=True):
                    getattr(workflow, operation)()
                ready = main.run_threaded.call_args.args[1]
                main.curr_img_idx = 1
                results = {path: [TextBlock(text_bbox=np.array([0, 0, 200, 60]), text=path)] for path in main.image_files}
                ready(results)
                self.assertEqual(main.blk_list[0].text, "second")
                self.assertEqual(main.image_states["first"]["blk_list"][0].text, "first")


if __name__ == "__main__":
    unittest.main()
