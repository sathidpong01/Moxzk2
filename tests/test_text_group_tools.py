import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtWidgets, QtTest

from controller import Moxzk
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_tools import TextTools
from app.ui.settings.llms_page import LlmsPage
from app.ui.canvas.text_item import TextBlockState


@pytest.fixture
def text_window(monkeypatch):
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda self: None)
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    if app.platformName() == "offscreen" and not QtGui.QFontDatabase.families():
        QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf")
        QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahomabd.ttf")
    window = Moxzk()
    path = "text-group-test.png"
    window.image_files = [path]
    window.curr_img_idx = 0
    image = np.full((800, 800, 3), 255, np.uint8)
    window.image_data[path] = image
    viewer = window.image_viewer
    viewer.display_image_array(image)
    viewer.set_tool(None)
    items = [viewer.add_text_item(TextItemProperties(
        text=text, font_family="Tahoma", text_color=QtGui.QColor("black"),
        position=position, width=140, height=100, object_id=str(index)))
        for index, (text, position) in enumerate([
            ("First text", (120, 100)), ("Second text", (340, 100)), ("Keep me", (540, 420))])]
    for item in items:
        window.text_ctrl.connect_text_item_signals(item, force_reconnect=True)
    stack = QtGui.QUndoStack(window)
    window.undo_stacks[path] = stack
    window.undo_group.addStack(stack)
    window.undo_group.setActiveStack(stack)
    window._center_stack.setCurrentWidget(window.main_content_widget)
    window.central_stack.setCurrentWidget(viewer)
    window.show()
    viewer.resize(800, 800)
    viewer.resetTransform()
    app.processEvents()
    try:
        yield window, items, stack
    finally:
        stack.clear()
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.DeferredDelete)
        app.processEvents()


def select(window, items):
    window.image_viewer.deselect_all()
    for item in items:
        item.setSelected(True)
    window.text_ctrl.on_text_item_selected(items[0])


def test_font_presets_are_available_without_expanding_a_panel(text_window):
    window, _items, _stack = text_window
    tools = TextTools(window.text_ctrl)
    assert not tools.names.isHidden()
    assert not tools.refit_button.isHidden()
    assert not tools.expand_button.isHidden()
    actions = [action for action in tools.presets_toggle.menu().actions() if not action.isSeparator()]
    assert len(actions) == 5
    assert all(action.isEnabled() for action in actions)


def test_group_formatting_undo_reloaded_objects_and_partial_text(text_window, monkeypatch):
    window, items, stack = text_window
    select(window, items[:2])
    for action, read, expected in [
        (lambda: window.text_ctrl.on_line_spacing_change(1.7), lambda i: i.line_spacing, 1.7),
        (window.text_ctrl.left_align, lambda i: i.alignment, QtCore.Qt.AlignLeft),
        (lambda: (window.bold_button.setChecked(True), window.text_ctrl.bold()), lambda i: i.bold, True),
        (lambda: (window.italic_button.setChecked(True), window.text_ctrl.italic()), lambda i: i.italic, True),
        (lambda: (window.underline_button.setChecked(True), window.text_ctrl.underline()), lambda i: i.underline, True),
    ]:
        before = [read(item) for item in items]
        stack.clear()
        action()
        assert [read(item) for item in items] == [expected, expected, before[2]]
        assert stack.count() == 1
        stack.undo()
        assert [read(item) for item in items] == before
        stack.redo()
        assert [read(item) for item in items[:2]] == [expected, expected]
        stack.undo()
    window.outline_checkbox.setChecked(True)
    window.text_ctrl.on_outline_width_change(3)
    assert [item.outline_width for item in items[:2]] == [3, 3]
    assert not items[2].outline
    window.text_ctrl.toggle_outline_settings(0)
    assert not any(item.outline for item in items)
    stack.undo()
    assert all(item.outline for item in items[:2])
    stack.redo()
    assert not any(item.outline for item in items)
    stack.clear()
    monkeypatch.setattr(window, "get_color", lambda *args: QtGui.QColor("#123456"))
    window.text_ctrl.on_font_color_change()
    assert [item.text_color.name() for item in items] == ["#123456", "#123456", "#000000"]
    assert items[0].document().firstBlock().begin().fragment().charFormat().foreground().color().name() == "#123456"
    saved = window.image_viewer.save_state()
    window.image_viewer.clear_text_items()
    window.image_viewer.load_state(saved)
    restored = window.image_viewer.text_items
    stack.undo()
    assert all(item.text_color.name() == "#000000" for item in restored)
    stack.redo()
    assert [item.text_color.name() for item in restored[:2]] == ["#123456", "#123456"]
    select(window, restored[:1])
    cursor = restored[0].textCursor()
    cursor.setPosition(0)
    cursor.setPosition(5, QtGui.QTextCursor.KeepAnchor)
    restored[0].setTextCursor(cursor)
    window.bold_button.setChecked(True)
    window.text_ctrl.bold()
    cursor = QtGui.QTextCursor(restored[0].document())
    cursor.setPosition(1)
    assert cursor.charFormat().fontWeight() == QtGui.QFont.Bold
    cursor.setPosition(8)
    assert cursor.charFormat().fontWeight() != QtGui.QFont.Bold


def mouse(viewer, kind, scene_pos, modifiers=QtCore.Qt.NoModifier):
    position = viewer.mapFromScene(QtCore.QPointF(*scene_pos))
    if kind == QtCore.QEvent.MouseButtonPress:
        QtTest.QTest.mousePress(viewer.viewport(), QtCore.Qt.LeftButton, modifiers, position)
    elif kind == QtCore.QEvent.MouseButtonRelease:
        QtTest.QTest.mouseRelease(viewer.viewport(), QtCore.Qt.LeftButton, modifiers, position)
    else:
        QtTest.QTest.mouseMove(viewer.viewport(), position)


def drag(viewer, start, end, modifiers=QtCore.Qt.NoModifier):
    mouse(viewer, QtCore.QEvent.MouseButtonPress, start, modifiers)
    mouse(viewer, QtCore.QEvent.MouseMove, end, modifiers)
    mouse(viewer, QtCore.QEvent.MouseButtonRelease, end, modifiers)


def test_marquee_additive_group_drag_cancel_and_one_undo(text_window, monkeypatch):
    window, items, stack = text_window
    viewer = window.image_viewer
    mouse(viewer, QtCore.QEvent.MouseButtonPress, (70, 50))
    assert viewer.event_handler.marquee is not None, (viewer.current_tool, viewer.hasPhoto(), viewer.viewport().size(), viewer.isEnabled(), viewer.isVisible())
    mouse(viewer, QtCore.QEvent.MouseMove, (500, 250))
    assert viewer.event_handler.marquee.rect().width() > 400
    mouse(viewer, QtCore.QEvent.MouseButtonRelease, (500, 250))
    assert viewer.get_selected_text_items() == items[:2]
    before = [QtCore.QPointF(item.pos()) for item in items]
    drag(viewer, (180, 140), (210, 170))
    assert items[0].pos() - before[0] == items[1].pos() - before[1] == QtCore.QPointF(30, 30)
    assert items[2].pos() == before[2]
    assert stack.count() == 1
    stack.undo()
    assert [item.pos() for item in items] == before
    stack.redo()
    QtTest.QTest.mouseClick(viewer.viewport(), QtCore.Qt.LeftButton, QtCore.Qt.ControlModifier,
                           viewer.mapFromScene(QtCore.QPointF(400, 170)))
    assert viewer.get_selected_text_items() == items[:1]
    assert stack.count() == 1
    QtTest.QTest.mouseClick(viewer.viewport(), QtCore.Qt.LeftButton, QtCore.Qt.ControlModifier,
                           viewer.mapFromScene(QtCore.QPointF(400, 170)))
    assert viewer.get_selected_text_items() == items[:2]
    assert stack.count() == 1
    drag(viewer, (510, 380), (710, 560), QtCore.Qt.ControlModifier)
    assert viewer.get_selected_text_items() == items
    positions = [QtCore.QPointF(item.pos()) for item in items]
    dirty = []
    monkeypatch.setattr(window, "mark_project_dirty", lambda: dirty.append(True))
    mouse(viewer, QtCore.QEvent.MouseButtonPress, (210, 170))
    mouse(viewer, QtCore.QEvent.MouseMove, (230, 190))
    QtTest.QTest.keyClick(viewer, QtCore.Qt.Key_Escape)
    assert [item.pos() for item in items] == positions
    assert stack.count() == 1
    assert not dirty and all(item.old_state is None for item in items)
    assert viewer.event_handler.dragged_item is viewer.event_handler.last_scene_pos is None
    assert not viewer.event_handler.group_drag
    mouse(viewer, QtCore.QEvent.MouseButtonRelease, (230, 190))
    mouse(viewer, QtCore.QEvent.MouseMove, (240, 200))
    assert [item.pos() for item in items] == positions
    assert stack.count() == 1 and not dirty
    mouse(viewer, QtCore.QEvent.MouseButtonPress, (30, 30))
    assert viewer.event_handler.marquee is not None
    viewer.display_image_array(np.full((800, 800, 3), 255, np.uint8))
    assert viewer.event_handler.marquee is None
    assert viewer.event_handler.group_drag == []


def test_named_styles_persist_and_apply_as_one_undo(text_window, monkeypatch):
    window, items, stack = text_window
    select(window, items[:1])
    tools = TextTools(window.text_ctrl)
    items[0].set_font_size(27)
    items[0].set_bold(True)
    items[0].setRotation(13)
    assert tools.save_style("บทพูด")
    another = TextTools(window.text_ctrl)
    assert "บทพูด" in another.presets
    select(window, items[1:])
    stack.clear()
    text = [item.toPlainText() for item in items]
    another.apply_named(False)
    assert [item.font_size for item in items] == [27, 27, 27]
    assert [item.rotation() for item in items] == [13, 13, 13]
    assert stack.count() == 1
    stack.undo()
    assert [item.font_size for item in items] == [27, 20, 20]
    assert [item.rotation() for item in items] == [13, 0, 0]
    assert [item.toPlainText() for item in items] == text
    calls = []
    monkeypatch.setattr(window.text_ctrl, "refit_selected", lambda: calls.append(True), raising=False)
    another.apply_named(True)
    assert calls == [True]


@pytest.mark.parametrize("interaction", ["resize", "rotate"])
@pytest.mark.parametrize("cancel", ["escape", "focus", "tool", "page"])
def test_cancel_restores_geometry_and_stops_hover_editing(text_window, monkeypatch, interaction, cancel):
    window, items, stack = text_window
    viewer, item = window.image_viewer, items[0]
    select(window, [item])
    item.layout_target_size = (140, 100)
    before = TextBlockState.from_item(item)
    dirty = []
    monkeypatch.setattr(window, "mark_project_dirty", lambda: dirty.append(True))
    bounds = item.boundingRect()
    margin = 5 if interaction == "resize" else 30
    start = item.mapToScene(QtCore.QPointF(bounds.right() + margin, bounds.center().y()))
    end = start + QtCore.QPointF(30, 35)
    mouse(viewer, QtCore.QEvent.MouseButtonPress, start.toTuple())
    assert item.resizing if interaction == "resize" else item.rotating
    mouse(viewer, QtCore.QEvent.MouseMove, end.toTuple())
    assert TextBlockState.from_item(item) != before
    if cancel == "escape":
        QtTest.QTest.keyClick(viewer, QtCore.Qt.Key_Escape)
    elif cancel == "focus":
        QtWidgets.QApplication.sendEvent(viewer, QtGui.QFocusEvent(QtCore.QEvent.FocusOut))
    elif cancel == "tool":
        viewer.set_tool("brush")
    else:
        cancel_interaction = viewer.event_handler.cancel_interaction
        restored = []
        def capture_before_page_clear():
            cancel_interaction()
            if not restored:
                restored.append(TextBlockState.from_item(item))
                assert item.resize_start is item.center_scene_pos is item.old_state is None
                assert not item.resizing and not item.rotating
        monkeypatch.setattr(viewer.event_handler, "cancel_interaction", capture_before_page_clear)
        viewer.display_image_array(np.full((800, 800, 3), 255, np.uint8))
        assert restored == [before]
        assert viewer.event_handler.dragged_item is viewer.event_handler.last_scene_pos is None
        assert not viewer.event_handler.group_drag
        assert stack.index() == 0 and not dirty
        return
    assert TextBlockState.from_item(item) == before
    assert not item.resizing and not item.rotating
    assert item.resize_start is item.center_scene_pos is item.old_state is None
    assert item.resize_handle is item.rot_handle is None
    assert stack.index() == 0 and not dirty
    mouse(viewer, QtCore.QEvent.MouseButtonRelease, end.toTuple())
    mouse(viewer, QtCore.QEvent.MouseMove, (end + QtCore.QPointF(10, 10)).toTuple())
    assert TextBlockState.from_item(item) == before
    assert stack.index() == 0 and not dirty
