import os
import unittest
from types import SimpleNamespace
from unittest.mock import Mock
from copy import deepcopy

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets, QtTest

from app.controllers.rect_item import RectItemController
from app.controllers.text import TextController
from app.controllers.image import ImageStateController
from app.controllers.manual_workflow import ManualWorkflowController
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_item import TextBlockState
from app.ui.commands.text_edit import TextEditCommand
from app.ui.commands.translation import RetranslateBlocksCommand, RetranslatePageCommand
from modules.utils.textblock import TextBlock


class UndoRegressionTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def setUp(self):
        self.viewer = ImageViewer(None)
        self.item = self.viewer.add_text_item(TextItemProperties(
            text="Old dialogue", font_family="Arial", font_size=12,
            text_color=QtGui.QColor("black"), position=(50.25, 70.5),
            width=200, object_id="bubble", rotation=10,
        ))
        self.block = TextBlock(text_bbox=np.array([50, 50, 250, 180]),
                               translation="Old dialogue", object_id="bubble", angle=10)
        self.stack = QtGui.QUndoStack()
        group = QtGui.QUndoGroup()
        group.addStack(self.stack)
        group.setActiveStack(self.stack)
        self.main = SimpleNamespace(
            image_viewer=self.viewer, blk_list=[self.block], undo_group=group,
            image_files=["page"], curr_img_idx=0, curr_tblock_item=None,
            image_states={"page": {"blk_list": [self.block], "viewer_state": {
                "text_items_state": [TextItemProperties.from_text_item(self.item).to_dict()]}}},
            mark_project_dirty=Mock(),
        )
        self.main.text_ctrl = TextController.__new__(TextController)
        self.main.text_ctrl.main = self.main
        self.main.text_ctrl._suspend_text_command = False
        self.main.text_ctrl._last_item_text = {}
        self.main.text_ctrl._last_item_html = {}

    def tearDown(self):
        self.stack.clear()
        self.viewer.close()

    def reload_scene(self):
        saved = self.viewer.save_state()
        self.viewer.clear_text_items()
        self.viewer.load_state(saved)
        self.main.blk_list = [self.block.deep_copy()]
        return self.viewer.text_items[0]

    def make_window(self):
        window = self.main
        window.tr = lambda text: text
        window.image_data = {}
        window.undo_stacks = {}
        window.webtoon_mode = False
        window.refresh_retranslate_page_button = Mock()
        window.batch_report_ctrl = Mock()
        window.rect_item_ctrl = RectItemController(window)
        window.text_ctrl.clear_text_edits = Mock()
        window.text_ctrl._pending_text_command = None
        window.text_ctrl._text_change_timer = QtCore.QTimer(self.viewer)
        window.text_ctrl._text_change_timer.setSingleShot(True)
        window.text_ctrl._text_change_timer.setInterval(400)
        window.text_ctrl._text_change_timer.timeout.connect(window.text_ctrl._commit_pending_text_command)
        window.image_ctrl = ImageStateController.__new__(ImageStateController)
        window.image_ctrl.main = window
        window.image_ctrl._nav_request_id = 0
        window.manual_workflow_ctrl = ManualWorkflowController(window)
        window.lang_mapping = {"English": "English"}
        window.t_combo = SimpleNamespace(currentText=lambda: "English")
        window.render_settings = lambda: SimpleNamespace(upper_case=True, min_font_size=8)
        def connect_item(item):
            item.text_changed.connect(lambda text: window.text_ctrl._schedule_text_change_command(
                item, text, window.text_ctrl._find_text_block_for_item(item)))
        window.image_viewer.connect_text_item.connect(connect_item)
        return window

    def save_text_state(self, window, path):
        window.image_states[path] = {
            "blk_list": deepcopy(window.blk_list),
            "viewer_state": window.image_viewer.save_state(), "target_lang": "English",
        }

    def test_drag_resize_undo_redo_restores_text_geometry_after_reload(self):
        before = TextBlockState.from_item(self.item)
        source_bbox = self.block.xyxy.copy()
        self.item.setPos(80.75, 110.5)
        self.item.setTextWidth(300)
        self.item.set_font_size(24)
        self.item.setRotation(27.5)
        self.item.setTransformOriginPoint(QtCore.QPointF(40, 20))
        after = TextBlockState.from_item(self.item)
        RectItemController(self.main).rect_change_undo(before, after)
        self.item = self.reload_scene()
        self.stack.undo()
        self.assertEqual(self.item.font_size, 12)
        self.assertEqual(self.item.textWidth(), 200)
        self.assertEqual(self.item.pos(), QtCore.QPointF(50.25, 70.5))
        self.assertEqual(self.item.rotation(), 10)
        self.assertEqual(self.item.transformOriginPoint(), before.transform_origin)
        np.testing.assert_array_equal(self.main.blk_list[0].xyxy, source_bbox)
        self.stack.redo()
        self.assertEqual(self.item.font_size, 24)
        self.assertEqual(self.item.textWidth(), 300)
        self.assertEqual(self.item.pos(), QtCore.QPointF(80.75, 110.5))
        self.assertEqual(self.item.rotation(), 27.5)

    def test_text_edit_undo_redo_resolves_restored_item_and_block(self):
        old_html = self.item.toHtml()
        self.item.set_plain_text("New dialogue")
        self.block.translation = "New dialogue"
        self.stack.push(TextEditCommand(self.main, self.item, "Old dialogue", "New dialogue",
                                       old_html=old_html, new_html=self.item.toHtml(), blk=self.block))
        restored = self.reload_scene()
        self.stack.undo()
        self.assertEqual(restored.toPlainText(), "Old dialogue")
        self.assertEqual(self.main.blk_list[0].translation, "Old dialogue")
        self.assertEqual(self.main.image_states["page"]["blk_list"][0].translation, "Old dialogue")
        self.stack.redo()
        self.assertEqual(restored.toPlainText(), "New dialogue")
        self.assertEqual(self.main.blk_list[0].translation, "New dialogue")

    def test_vertical_resize_restores_layout_and_font(self):
        self.viewer.clear_text_items()
        self.item = self.viewer.add_text_item(TextItemProperties(
            text="Old dialogue", font_family="Arial", font_size=12,
            text_color=QtGui.QColor("black"), position=(50.25, 70.5),
            width=200, height=180, object_id="bubble", vertical=True,
        ))
        before = TextBlockState.from_item(self.item)
        self.item.set_font_size(24)
        self.item.layout.set_max_size(300, 320)
        after = TextBlockState.from_item(self.item)
        RectItemController(self.main).rect_change_undo(before, after)
        self.item = self.reload_scene()
        self.stack.undo()
        self.assertEqual(TextBlockState.from_item(self.item).rect, before.rect)
        self.assertEqual(self.item.font_size, 12)
        self.stack.redo()
        self.assertEqual(TextBlockState.from_item(self.item).rect, after.rect)
        self.assertEqual(self.item.font_size, 24)

    def test_page_retranslation_restores_visible_text_without_touching_artwork(self):
        properties = TextItemProperties.from_text_item(self.item)
        for webtoon in (False, True):
            with self.subTest(webtoon=webtoon):
                window = self.make_window()
                try:
                    path = "undo-page.png"
                    window.image_files = [path]
                    window.curr_img_idx = 0
                    window.image_data[path] = np.full((600, 600, 3), 255, dtype=np.uint8)
                    window.image_viewer.display_image_array(window.image_data[path])
                    window.blk_list = [self.block.deep_copy()]
                    item = window.image_viewer.add_text_item(properties)
                    self.save_text_state(window, path)
                    state = window.image_states[path]
                    before = RetranslatePageCommand.snapshot(state)
                    window.text_ctrl._suspend_text_command = True
                    item.set_plain_text("New dialogue")
                    window.text_ctrl._suspend_text_command = False
                    window.blk_list[0].translation = "New dialogue"
                    self.save_text_state(window, path)
                    state = window.image_states[path]
                    after = RetranslatePageCommand.snapshot(state)
                    artwork = window.image_viewer._scene.addRect(5, 5, 10, 10)
                    if webtoon:
                        window.webtoon_mode = True
                        manager = window.image_viewer.webtoon_manager
                        manager.loaded_pages.add(0)
                        manager.layout_manager.image_positions = [1000]
                        manager.layout_manager.image_heights = [600]
                        manager.layout_manager.webtoon_width = 600
                        manager.image_loader.image_file_paths = [path]
                        manager.image_loader.image_data = {0: window.image_data[path]}
                        manager.scene_item_manager.set_main_controller(window)
                        window.blk_list = deepcopy(after[0])
                        for block in window.blk_list:
                            manager.scene_item_manager.text_block_manager._convert_textblock_coordinates(block, 0)
                        item.setY(item.y() + 1000)
                    stack = QtGui.QUndoStack(window.image_viewer)
                    window.undo_stacks[path] = stack
                    window.undo_group.addStack(stack)
                    window.undo_group.setActiveStack(stack)
                    stack.push(RetranslatePageCommand(window, path, before, after))
                    for undo, expected in ((True, "Old dialogue"), (False, "New dialogue"), (True, "Old dialogue")):
                        stack.undo() if undo else stack.redo()
                        restored = window.image_viewer.text_items[0]
                        self.assertEqual(restored.toPlainText(), expected)
                        self.assertEqual(restored.pos(), QtCore.QPointF(50.25, 1070.5 if webtoon else 70.5))
                        self.assertEqual(restored.font_size, 12)
                        self.assertEqual(state["blk_list"][0].translation, expected)
                        np.testing.assert_array_equal(state["blk_list"][0].xyxy, self.block.xyxy)
                        self.assertIn(artwork, window.image_viewer._scene.items())
                    QtTest.QTest.qWait(450)
                    self.assertEqual(stack.count(), 1)
                    self.assertTrue(stack.canRedo())
                finally:
                    if window.undo_group.activeStack() is not None:
                        window.undo_group.activeStack().clear()
                    window.undo_group.setActiveStack(None)

    def test_single_retranslation_undo_after_reload_keeps_redo(self):
        properties = TextItemProperties.from_text_item(self.item)
        window = self.make_window()
        try:
            path = "undo-single.png"
            window.image_files = [path]
            window.curr_img_idx = 0
            window.image_data[path] = np.full((600, 600, 3), 255, dtype=np.uint8)
            window.image_viewer.display_image_array(window.image_data[path])
            block = self.block.deep_copy()
            block.translation = "New dialogue"
            window.blk_list = [block]
            item = window.image_viewer.add_text_item(properties)
            window.text_ctrl._suspend_text_command = True
            item.set_plain_text("New dialogue")
            window.text_ctrl._suspend_text_command = False
            self.save_text_state(window, path)
            stack = QtGui.QUndoStack(window.image_viewer)
            window.undo_group.addStack(stack)
            window.undo_group.setActiveStack(stack)
            stack.push(RetranslateBlocksCommand(window, [(block, "Old dialogue", "New dialogue")]))
            window.image_ctrl.on_render_state_ready(path)
            window.blk_list = [block.deep_copy()]
            stack.undo()
            self.assertEqual(" ".join(window.image_viewer.text_items[0].toPlainText().split()), "Old dialogue")
            self.assertEqual(window.blk_list[0].translation, "Old dialogue")
            QtTest.QTest.qWait(450)
            self.assertEqual(stack.count(), 1)
            self.assertTrue(stack.canRedo())
            stack.redo()
            self.assertEqual(" ".join(window.image_viewer.text_items[0].toPlainText().split()), "New dialogue")
        finally:
            if window.undo_group.activeStack() is not None:
                window.undo_group.activeStack().clear()
            window.undo_group.setActiveStack(None)
