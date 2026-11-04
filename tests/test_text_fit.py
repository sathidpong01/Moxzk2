import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from types import SimpleNamespace

import pytest
from PySide6 import QtGui, QtWidgets

from app.controllers.text import TextController
from app.ui.canvas.text_item import TextBlockItem
from app.ui.canvas.text.text_item_properties import TextItemProperties


@pytest.fixture
def text_fit():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf")
    scene = QtWidgets.QGraphicsScene()
    items = []
    for text, width, height in [("ข้อความที่แก้มือไว้ ต้องไม่เสียสระและวรรณยุกต์", 150, 100),
                                ("ข้อความยาวมาก " * 30, 70, 25)]:
        item = TextBlockItem(font_family="Tahoma", font_size=30, outline_color=None)
        item.set_text(text, width)
        item.object_id = str(len(items))
        item.layout_target_size = (width, height)
        scene.addItem(item)
        item.refresh_layout_overflow()
        items.append(item)
    viewer = SimpleNamespace(text_items=items, get_selected_text_items=lambda: items)
    stack = QtGui.QUndoStack()
    controller = TextController.__new__(TextController)
    controller.main = SimpleNamespace(
        image_viewer=viewer, curr_tblock_item=None,
        image_files=["fit-test.png"], curr_img_idx=0, undo_stacks={"fit-test.png": stack},
        undo_group=SimpleNamespace(activeStack=lambda: stack),
        settings_page=SimpleNamespace(get_min_font_size=lambda: 10, get_max_font_size=lambda: 36))
    controller._suspend_text_command = False
    controller._commit_pending_text_command = lambda: None
    yield controller, items, stack
    stack.clear()
    scene.clear()
    app.processEvents()


def test_refit_preserves_manual_thai_and_groups_undo(text_fit):
    controller, items, stack = text_fit
    texts = [item.toPlainText() for item in items]
    assert controller.refit_selected() == 1
    assert [item.toPlainText() for item in items] == texts
    assert not items[0].layout_overflow
    assert items[1].layout_overflow and items[1].font_size == 10
    assert items[1]._overflow_badge.isVisible()
    assert stack.count() == 1
    sizes = [item.font_size for item in items]
    stack.undo()
    assert [item.font_size for item in items] == [30, 30]
    stack.redo()
    assert [item.font_size for item in items] == sizes
    assert [item.toPlainText() for item in items] == texts


def test_overflow_tracks_manual_edits_format_and_width(text_fit):
    _controller, items, _stack = text_fit
    item = items[0]
    item.set_plain_text("สั้น")
    item.set_font_size(10)
    assert not item.layout_overflow
    item.enter_editing_mode()
    item.setPlainText("ข้อความที่แก้มือยาวมาก " * 20)
    assert item.layout_overflow
    item.setPlainText("สั้น")
    assert not item.layout_overflow
    item.set_line_spacing(20)
    assert item.layout_overflow
    item.set_line_spacing(1)
    assert not item.layout_overflow
    item.set_outline(QtGui.QColor("white"), 60)
    assert item.layout_overflow
    item.set_outline(None, None)
    assert not item.layout_overflow
    item.layout_target_size = (12, 100)
    item.setTextWidth(12)
    assert item.layout_overflow
    item.setTextWidth(150)
    item.layout_target_size = (150, 100)
    item.refresh_layout_overflow()
    assert not item.layout_overflow


def test_fit_nests_inside_preset_undo(text_fit):
    controller, items, stack = text_fit
    stack.beginMacro("Apply and fit")
    controller._apply_format_to_selected("Bold", lambda item: item.set_bold(True))
    controller.refit_selected()
    stack.endMacro()
    assert stack.count() == 1
    assert all(item.bold for item in items)
    stack.undo()
    assert not any(item.bold for item in items)
    assert all(item.font_size == 30 for item in items)


def test_expand_keeps_text_font_and_is_undoable(text_fit):
    controller, items, stack = text_fit
    before = [item.layout_target_size for item in items]
    texts = [item.toPlainText() for item in items]
    controller.expand_selected_text_area()
    assert not any(item.layout_overflow for item in items)
    assert [item.toPlainText() for item in items] == texts
    assert all(item.font_size == 30 for item in items)
    stack.undo()
    assert [item.layout_target_size for item in items] == before
    assert items[1].layout_overflow
    stack.redo()
    assert not any(item.layout_overflow for item in items)
    for item in items:
        props = TextItemProperties.from_dict(TextItemProperties.from_text_item(item).to_dict())
        assert props.layout_target_size == item.layout_target_size


def test_thai_fit_expand_project_reopen_and_export(monkeypatch, tmp_path):
    import numpy as np
    import imkit as imk
    from PySide6 import QtCore, QtTest
    from controller import Moxzk
    from app.ui.settings.llms_page import LlmsPage
    from app.ui.canvas.save_renderer import ImageSaveRenderer
    from app.projects.project_state import close_state_store
    from modules.utils.textblock import TextBlock

    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf")
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    window = Moxzk()
    saved = str(tmp_path / "thai-fit.mxpr")
    def run_sync(work, done=None, failed=None, finished=None, *args):
        result = work(*args)
        if done:
            done(result)
        if finished:
            finished()
    monkeypatch.setattr(window, "run_threaded", run_sync)
    try:
        path = str(tmp_path / "page.png")
        image = np.full((600, 500, 3), 255, np.uint8)
        imk.write_image(path, image)
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = image
        viewer = window.image_viewer
        viewer.display_image_array(image)
        texts = ["ฉันแก้คำแปลเองแล้วนะ", "พรุ่งนี้อย่าลืมเอากุญแจมาด้วย! " * 4,
                 "ผู้ใหญ่ให้ผ้าใหม่ ใช้ให้ดี มีน้ำใจ เผื่อแผ่กันด้วย " * 8]
        for index, text in enumerate(texts):
            y = 30 + index * 100
            block = TextBlock(text_bbox=np.array([30, y, 180, y + 70]), text="Source", translation=text)
            block.object_id = str(index)
            window.blk_list.append(block)
            item = viewer.add_text_item(TextItemProperties(
                text=text, font_family="Tahoma", font_size=30, text_color=QtGui.QColor("black"),
                position=(30, y), width=150, height=70, object_id=str(index)))
            item.setSelected(True)
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)
        window.text_ctrl.refit_selected()
        assert [item.toPlainText() for item in viewer.text_items] == texts
        assert any(item.layout_overflow for item in viewer.text_items)
        window.text_ctrl.expand_selected_text_area()
        assert not any(item.layout_overflow for item in viewer.text_items)
        expected = [item.layout_target_size for item in viewer.text_items]
        state = viewer.save_state()
        renderer = ImageSaveRenderer(image)
        renderer.add_state_to_image(state)
        normal_export = renderer.render_to_image()
        for entry in state["text_items_state"]:
            entry["layout_overflow"] = True
        renderer = ImageSaveRenderer(image)
        renderer.add_state_to_image(state)
        assert np.array_equal(normal_export, renderer.render_to_image())
        window.image_ctrl.save_current_image_state()
        window.project_ctrl.save_project(saved)
        window.project_file = saved
        window.set_project_clean()
        window.project_ctrl.thread_load_project(saved)
        QtTest.QTest.qWait(450)
        assert [item.toPlainText() for item in viewer.text_items] == texts
        assert [item.layout_target_size for item in viewer.text_items] == expected
        assert not any(item.layout_overflow for item in viewer.text_items)
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.DeferredDelete)
        app.processEvents()
        close_state_store(saved)
