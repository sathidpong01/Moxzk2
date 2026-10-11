from types import SimpleNamespace

import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtWidgets

from app.controllers.search_replace import SearchReplaceController, _make_preview
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.webtoons.scene_items.text_item_manager import TextItemManager
from tests.test_search_replace_navigation import search_window


@pytest.fixture
def highlighted_window(search_window):
    main, controller = search_window
    QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf")
    main.image_viewer = ImageViewer(main)
    main.image_viewer.connect_text_item.connect(controller._connect_search_highlights)
    main.image_viewer.display_image_array(np.full((400, 400, 3), 255, dtype=np.uint8), fit=False)
    main.s_text_edit = QtWidgets.QPlainTextEdit(main)
    main.t_text_edit = QtWidgets.QPlainTextEdit(main)
    def apply_text(item, text, html=None, blk=None):
        if html is not None:
            item.setHtml(html)
        else:
            item.set_plain_text(text)
    main.text_ctrl = SimpleNamespace(apply_text_from_command=apply_text)
    main.blk_list[0].translation = "😀 ฉัน / ฉัน"
    for index, block in enumerate(main.blk_list):
        item = main.image_viewer.add_text_item(TextItemProperties(
            text=block.translation, font_family="Tahoma", font_size=18,
            text_color=QtGui.QColor("black"), width=250, position=(10, index * 50),
            alignment=QtCore.Qt.AlignLeft, object_id=block.object_id))
        def selected(item):
            block = next(block for block in main.blk_list if block.object_id == item.object_id)
            main.curr_tblock = block
            main.s_text_edit.setPlainText(block.text)
            main.t_text_edit.setPlainText(block.translation)
        item.item_selected.connect(selected)
    controller._jump_to_match_when_ready = SearchReplaceController._jump_to_match_when_ready.__get__(controller)
    controller.search()
    yield main, controller


def test_preview_highlights_exact_occurrence_even_with_newlines_and_html_characters():
    text = "<tag>\nฉัน / ฉัน"
    start = text.rindex("ฉัน")
    preview, first, last = _make_preview(text, start, start + 3)
    assert preview[first:last] == "ฉัน"
    assert preview[:first] == "<tag>\\nฉัน / "


def test_selection_keeps_all_matching_words_highlighted_and_clear_removes_them(highlighted_window):
    main, controller = highlighted_window
    first, second = controller._matches[:2]
    main.search_panel.result_activated.emit(second)
    item = main.image_viewer.text_items[0]
    assert item._search_highlights == [(first.start, first.end), (second.start, second.end)]
    assert main.t_text_edit.extraSelections()[0].cursor.selectedText() == "ฉัน"
    assert second.preview[second.preview_start:second.preview_end] == "ฉัน"
    assert "2" in main.search_panel.status_label.text()
    main.search_panel.result_activated.emit(controller._matches[2])
    assert item._search_highlights == [(first.start, first.end), (second.start, second.end)]
    assert main.image_viewer.text_items[1]._search_highlights == [(0, 3)]
    main.search_panel._clear_find()
    assert all(item._search_highlights == [] for item in main.image_viewer.text_items)
    assert main.t_text_edit.extraSelections() == []


def test_result_list_paints_only_the_matched_occurrence(highlighted_window):
    main, controller = highlighted_window
    panel = main.search_panel
    panel.resize(380, 500)
    panel.show()
    QtWidgets.QApplication.processEvents()
    tree = panel.results_tree
    row = tree.topLevelItem(0).child(1)
    rect = tree.visualItemRect(row)
    image = tree.viewport().grab(rect).toImage().convertToFormat(QtGui.QImage.Format_RGBA8888)
    pixels = np.frombuffer(image.bits(), np.uint8).reshape(image.height(), image.width(), 4)
    yellow = np.all(pixels[:, :, :3] == [255, 209, 102], axis=2)
    assert np.count_nonzero(yellow) > 0
    assert np.count_nonzero(yellow) < rect.width() * rect.height() / 4
    # The earlier occurrence in this preview remains plain text.
    columns = np.flatnonzero(np.any(yellow, axis=0))
    assert columns[-1] - columns[0] < 60


def test_clearing_query_cancels_pending_page_selection(highlighted_window):
    main, controller = highlighted_window
    nonce = controller._jump_nonce
    main.search_panel._clear_find()
    controller._jump_to_match_when_ready(0, False, nonce=nonce)
    assert all(item._search_highlights == [] for item in main.image_viewer.text_items)
    assert main.t_text_edit.extraSelections() == []


def test_replace_moves_word_highlight_to_next_hit(highlighted_window):
    main, controller = highlighted_window
    main.search_panel.result_activated.emit(controller._matches[1])
    controller.replace_current()
    assert main.image_viewer.text_items[0]._search_highlights == [(2, 5)]
    assert main.image_viewer.text_items[1]._search_highlights == [(0, 3)]
    assert main.t_text_edit.extraSelections()[0].cursor.selectedText() == "ฉัน"


def test_undo_refresh_keeps_highlight_on_the_same_word(highlighted_window):
    main, controller = highlighted_window
    match = controller._matches[1]
    main.search_panel.result_activated.emit(match)
    controller.on_undo_redo()
    assert main.image_viewer.text_items[0]._search_highlights == [(2, 5), (8, 11)]
    assert main.t_text_edit.extraSelections()[0].cursor.selectedText() == "ฉัน"


def render_scene(viewer):
    image = QtGui.QImage(400, 400, QtGui.QImage.Format_RGB32)
    image.fill(QtCore.Qt.white)
    painter = QtGui.QPainter(image)
    viewer.scene().render(painter, QtCore.QRectF(0, 0, 400, 400), QtCore.QRectF(0, 0, 400, 400))
    painter.end()
    return np.frombuffer(image.bits(), np.uint8).reshape(400, 400, 4).copy()


def test_search_paints_matches_in_unselected_boxes(highlighted_window):
    main, controller = highlighted_window
    shown = render_scene(main.image_viewer)
    yellow = np.all(shown[:, :, :3] == [102, 209, 255], axis=2)
    assert np.any(yellow[:50])
    assert np.any(yellow[50:100]), "The second, unselected text box must also highlight its match"
    assert np.any(yellow[250:300])


@pytest.mark.parametrize("webtoon", [False, True])
def test_newly_loaded_text_gets_all_highlights_and_edits_refresh_them(highlighted_window, webtoon):
    main, controller = highlighted_window
    main.webtoon_mode = webtoon
    main.search_panel.find_input.setText("เค้า")
    controller.search(jump_to_first=False)
    state = {"rectangles": [], "text_items_state": [TextItemProperties(
        text="เค้า / เค้า", font_family="Tahoma", font_size=18, width=250,
        text_color=QtGui.QColor("black"), position=(10, 300)).to_dict()]}
    if webtoon:
        converter = SimpleNamespace(page_local_to_scene_position=lambda pos, page: pos)
        manager = TextItemManager(main.image_viewer, None, converter, None)
        manager.load_text_items({"viewer_state": state}, 0)
    else:
        main.image_viewer.load_state(state)
    item = main.image_viewer.text_items[-1]
    assert item._search_highlights == [(0, 4), (7, 11)]
    item.set_plain_text("ผม / เค้า")
    assert item._search_highlights == [(5, 9)]
    restored = main.image_viewer.add_text_item(TextItemProperties(
        text="เค้า", font_family="Tahoma", font_size=18, width=250,
        text_color=QtGui.QColor("black"), position=(10, 350)))
    assert restored._search_highlights == [(0, 4)]
    restored.setSelected(True)
    restored.setSelected(False)
    assert restored._search_highlights == [(0, 4)]


@pytest.mark.parametrize("vertical", [False, True])
def test_canvas_highlight_is_visible_but_never_saved_or_exported(highlighted_window, vertical):
    main, controller = highlighted_window
    item = main.image_viewer.text_items[0]
    item.set_vertical(vertical)
    html = item.toHtml()
    spans = [(m.start, m.end) for m in controller._matches[:2]]
    item.set_search_highlights(spans)
    shown = render_scene(main.image_viewer)
    # QImage RGB32 stores BGRA bytes on Windows.
    yellow = np.all(shown[:, :, :3] == [102, 209, 255], axis=2)
    assert np.count_nonzero(yellow) > 0
    assert np.count_nonzero(yellow) < item.boundingRect().width() * item.boundingRect().height()
    state = main.image_viewer.save_state()
    assert item.toHtml() == html
    assert "search_highlights" not in state["text_items_state"][0]
    with main.image_viewer.hide_editor_overlays():
        assert item._search_highlights == []
        clean = render_scene(main.image_viewer)
        assert not np.any(np.all(clean[:, :, :3] == [102, 209, 255], axis=2))
    assert item._search_highlights == spans
    renderer = ImageSaveRenderer(np.full((400, 400, 3), 255, dtype=np.uint8))
    renderer.add_state_to_image(state)
    exported = renderer.render_to_image()
    assert not np.any(np.all(exported == [255, 209, 102], axis=2))


def test_source_search_does_not_highlight_unrelated_translated_words(highlighted_window):
    main, controller = highlighted_window
    main.search_panel.field_combo.setCurrentIndex(main.search_panel.field_combo.findData("source"))
    controller.search()
    assert all(item._search_highlights == [] for item in main.image_viewer.text_items)
    assert main.s_text_edit.extraSelections()[0].cursor.selectedText() == "ฉัน"


def test_invalid_regex_clears_every_canvas_highlight(highlighted_window):
    main, controller = highlighted_window
    main.search_panel.regex_btn.setChecked(True)
    main.search_panel.find_input.setText("[")
    controller.search()
    assert all(item._search_highlights == [] for item in main.image_viewer.text_items)
    main.image_viewer.text_items[1].set_plain_text("ฉัน / ฉัน")
    assert main.image_viewer.text_items[1]._search_highlights == []
