import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.canvas.text.text_item_properties import TextItemProperties
from controller import Moxzk
from modules.utils.textblock import TextBlock


def test_shared_text_delta_preserves_rich_spans_after_non_bmp_and_newline():
    from app.controllers.text import apply_text_delta_to_document

    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    document = QtGui.QTextDocument()
    document.setHtml("<p><b>😀</b> <i>ไทย</i></p><p><u>คงเดิม</u></p>")
    assert apply_text_delta_to_document(document, "😀 ใหม่\r\nคงเดิม")
    assert document.toPlainText() == "😀 ใหม่\nคงเดิม"
    assert not apply_text_delta_to_document(document, "😀 ใหม่\nคงเดิม")
    cursor = QtGui.QTextCursor(document)
    cursor.setPosition(0)
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.selectedText() == "😀" and cursor.charFormat().fontWeight() >= QtGui.QFont.Bold
    cursor.setPosition(len("😀 ".encode("utf-16-le")) // 2)
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.selectedText() == "ใ" and cursor.charFormat().fontItalic()
    cursor.setPosition(len("😀 ใหม่\n".encode("utf-16-le")) // 2)
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.selectedText() == "ค" and cursor.charFormat().fontUnderline()


def test_rich_search_replacement_uses_unicode_positions_and_preserves_other_spans():
    import re
    from app.controllers.search_replace import _apply_replacements_to_html

    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    before, after, html, count = _apply_replacements_to_html(
        "<p><b>😀</b> <i>ไทย</i> / <u>ไทย</u></p>", re.compile("ไทย"), "ใหม่",
        regex_mode=False, nth=0,
    )
    assert before == "😀 ไทย / ไทย" and after == "😀 ใหม่ / ไทย" and count == 1
    document = QtGui.QTextDocument()
    document.setHtml(html)
    cursor = QtGui.QTextCursor(document)
    cursor.setPosition(len("😀 ".encode("utf-16-le")) // 2)
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.selectedText() == "ใ" and cursor.charFormat().fontItalic()
    cursor.setPosition(len("😀 ใหม่ / ".encode("utf-16-le")) // 2)
    cursor.movePosition(QtGui.QTextCursor.NextCharacter, QtGui.QTextCursor.KeepAnchor)
    assert cursor.selectedText() == "ไ" and cursor.charFormat().fontUnderline()


def test_replace_all_updates_offset_rendered_text_and_selected_translation():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        path = "offset-rendered-page.png"
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = np.full((300, 300, 3), 255, dtype=np.uint8)
        window.image_viewer.display_image_array(window.image_data[path])
        block = TextBlock(
            text_bbox=np.array([10, 10, 250, 180]),
            text="僕",
            translation="ตรงข้ามกับผม",
        )
        window.blk_list = [block]
        item = window.image_viewer.add_text_item(TextItemProperties(
            text="ตรงข้ามกับผม",
            position=(10, 60),
            width=240,
            text_color=QtGui.QColor("black"),
        ))
        window.text_ctrl.on_text_item_selected(item)
        window.image_ctrl.save_current_image_state()

        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)

        window.search_panel.find_input.setText("ผม")
        window.search_panel.replace_input.setText("ฉัน")
        window.search_ctrl.search()
        window.search_ctrl.replace_all()

        assert block.translation == "ตรงข้ามกับฉัน"
        assert item.toPlainText() == "ตรงข้ามกับฉัน"
        saved = window.image_states[path]["viewer_state"]["text_items_state"][0]["text"]
        doc = QtGui.QTextDocument()
        doc.setHtml(saved)
        assert doc.toPlainText() == "ตรงข้ามกับฉัน"
        window.text_ctrl.on_text_item_selected(item)
        assert window.t_text_edit.toPlainText() == "ตรงข้ามกับฉัน"
        stack.undo()
        assert block.translation == "ตรงข้ามกับผม"
        assert item.toPlainText() == "ตรงข้ามกับผม"
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.DeferredDelete)
