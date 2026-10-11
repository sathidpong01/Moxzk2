import os
from types import SimpleNamespace
from unittest.mock import Mock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import pytest
from PySide6 import QtCore, QtGui, QtWidgets

from app.controllers.search_replace import SearchReplaceController
from app.ui.search_replace_panel import SearchReplacePanel
from modules.utils.textblock import TextBlock


@pytest.fixture
def search_window():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    main = QtWidgets.QWidget()
    main.search_panel = SearchReplacePanel(main)
    main.image_files = ["page1.png"]
    main.curr_img_idx = 0
    main.webtoon_mode = False
    main.blk_list = [TextBlock([0, i * 50, 100, i * 50 + 40], text="ฉัน", translation="ฉัน", object_id=f"b{i}")
                     for i in range(6)]
    main.image_states = {"page1.png": {"blk_list": main.blk_list}}
    main.image_ctrl = SimpleNamespace(save_current_image_state=Mock())
    main.image_viewer = SimpleNamespace(text_items=[])
    main.curr_tblock = None
    main.mark_project_dirty = Mock()
    main.undo_group = QtGui.QUndoGroup(main)
    controller = SearchReplaceController(main)
    # Keep real result selection; page loading and canvas focus are outside this bug.
    controller._set_current_row_for_file = lambda _: True
    controller._jump_to_match_when_ready = Mock()
    main.search_panel.find_input.setText("ฉัน")
    main.search_panel.replace_input.setText("ผม")
    main.search_panel._live_timer.stop()
    controller.search(jump_to_first=False)
    yield main, controller
    main.search_panel._live_timer.stop()
    app.processEvents()
    main.close()
    main.deleteLater()
    QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.DeferredDelete)


@pytest.mark.parametrize("with_undo", [False, True])
@pytest.mark.parametrize("scope", ["all", "current"])
def test_replace_selected_hit_continues_after_skipped_blocks(search_window, with_undo, scope):
    main, controller = search_window
    main.search_panel.scope_combo.setCurrentIndex(main.search_panel.scope_combo.findData(scope))
    controller.search(jump_to_first=False)
    if with_undo:
        stack = QtGui.QUndoStack(main)
        main.undo_group.addStack(stack)
        main.undo_group.setActiveStack(stack)
        stack.indexChanged.connect(controller.on_undo_redo)
    main.search_panel.result_activated.emit(controller._matches[3])
    main.search_panel.replace_btn.click()

    assert main.blk_list[3].translation == "ผม"
    assert [block.translation for block in main.blk_list[:3]] == ["ฉัน"] * 3
    active = controller._matches[controller._active_match_index]
    assert active.key.object_id == "b4"
    assert main.search_panel.results_tree.currentItem().data(0, QtCore.Qt.UserRole) == active
    if with_undo:
        stack.undo()
        assert main.blk_list[3].translation == "ฉัน"
        assert controller._matches[controller._active_match_index].key.object_id == "b4"
        stack.redo()
        assert main.blk_list[3].translation == "ผม"
        assert controller._matches[controller._active_match_index].key.object_id == "b4"
    controller.next_match()
    assert controller._matches[controller._active_match_index].key.object_id == "b5"


@pytest.mark.parametrize("replacement", ["ผม", "กระผม", "ผมฉัน"])
def test_replace_continues_to_original_next_occurrence_in_same_block(search_window, replacement):
    main, controller = search_window
    main.blk_list[3].translation = "ฉัน / ฉัน / ฉัน"
    main.search_panel.replace_input.setText(replacement)
    controller.search(jump_to_first=False)
    main.search_panel.result_activated.emit(controller._matches[4])
    controller.replace_current()
    active = controller._matches[controller._active_match_index]
    assert active.key.object_id == "b3"
    assert active.start == len("ฉัน / " + replacement + " / ")
    assert main.blk_list[3].translation == "ฉัน / " + replacement + " / ฉัน"


def test_replacement_at_end_wraps_only_after_reaching_last_result(search_window):
    main, controller = search_window
    main.search_panel.result_activated.emit(controller._matches[-1])
    controller.replace_current()
    assert controller._matches[controller._active_match_index].key.object_id == "b0"


@pytest.mark.parametrize("webtoon", [False, True])
def test_replacement_continues_on_next_page(search_window, webtoon):
    main, controller = search_window
    second_page = main.blk_list[4:]
    main.blk_list = main.blk_list[:4]
    main.image_files.append("page2.png")
    main.image_states = {"page1.png": {"blk_list": main.blk_list}, "page2.png": {"blk_list": second_page}}
    if webtoon:
        main.webtoon_mode = True
        main.search_panel.scope_combo.setCurrentIndex(main.search_panel.scope_combo.findData("current"))
        main.image_viewer.webtoon_manager = SimpleNamespace(
            layout_manager=SimpleNamespace(get_visible_pages=lambda: {0, 1}))
    controller.search(jump_to_first=False)
    main.search_panel.result_activated.emit(controller._matches[3])
    controller.replace_current()
    active = controller._matches[controller._active_match_index]
    assert active.key.file_path == "page2.png"
    assert active.key.object_id == "b4"


def test_source_replacement_also_continues_after_selected_block(search_window):
    main, controller = search_window
    main.search_panel.field_combo.setCurrentIndex(main.search_panel.field_combo.findData("source"))
    controller.search(jump_to_first=False)
    main.search_panel.result_activated.emit(controller._matches[3])
    controller.replace_current()
    assert main.blk_list[3].text == "ผม"
    assert main.blk_list[3].translation == "ฉัน"
    assert controller._matches[controller._active_match_index].key.object_id == "b4"


def test_rich_text_keeps_formatting_and_advances_past_replaced_span(search_window):
    main, controller = search_window
    main.blk_list[3].translation = "ฉัน / ฉัน / ฉัน"
    document = QtGui.QTextDocument()
    document.setHtml("<p><b>ฉัน</b> / <i>ฉัน</i> / ฉัน</p>")
    item_state = {"object_id": "b3", "text": document.toHtml()}
    main.image_states["page1.png"]["viewer_state"] = {"text_items_state": [item_state]}
    controller.search(jump_to_first=False)
    main.search_panel.result_activated.emit(controller._matches[4])
    controller.replace_current()
    active = controller._matches[controller._active_match_index]
    assert active.key.object_id == "b3" and active.start == len("ฉัน / ผม / ")
    document.setHtml(item_state["text"])
    assert document.toPlainText() == "ฉัน / ผม / ฉัน"
    cursor = QtGui.QTextCursor(document)
    cursor.setPosition(len("ฉัน / "))
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.charFormat().fontItalic()


def test_regex_resume_uses_expanded_replacement_length(search_window):
    main, controller = search_window
    main.blk_list[3].translation = "ฉัน / ฉัน / ฉัน"
    main.search_panel.regex_btn.setChecked(True)
    main.search_panel.find_input.setText("(ฉัน)")
    main.search_panel.replace_input.setText("ผม$1")
    controller.search(jump_to_first=False)
    main.search_panel.result_activated.emit(controller._matches[4])
    controller.replace_current()
    active = controller._matches[controller._active_match_index]
    assert main.blk_list[3].translation == "ฉัน / ผมฉัน / ฉัน"
    assert active.key.object_id == "b3" and active.start == len("ฉัน / ผมฉัน / ")


def test_replacing_only_remaining_hit_clears_selection(search_window):
    main, controller = search_window
    main.blk_list[:] = main.blk_list[:1]
    controller.search(jump_to_first=False)
    controller.replace_current()
    assert controller._matches == []
    assert controller._active_match_index == -1
    assert main.search_panel.results_tree.currentItem() is None
