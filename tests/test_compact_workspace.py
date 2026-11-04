"""Native Qt regressions for shared compact controls and popup ownership."""
import os

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtCore, QtGui, QtTest, QtWidgets

from test_text_group_tools import text_window as text_window, select
from app.ui.compact_controls import ExpandedTextDialog, properties_popup


def test_tools_stay_in_dock_and_only_open_panel_has_a_name(text_window):
    window, _items, _stack = text_window
    for button in (window.box_button, window.pan_button, window.add_text_button,
                   window.brush_button, window.eraser_button, window.repair_button):
        assert window.editor_tool_row.isAncestorOf(button)
    for index in range(window.inspector_stack.count()):
        window.inspector_stack.setCurrentIndex(index)
        assert sum(bool(window.inspector_tabs.tabText(i)) for i in range(window.inspector_tabs.count())) == 1
        assert window.inspector_tabs.tabText(index)
        assert all(window.inspector_tabs.accessibleTabName(i) for i in range(window.inspector_tabs.count()))
        assert window.editor_tool_row.isVisible()
    assert window._inspector_frame.minimumWidth() < 420


def test_format_popups_are_icon_buttons_on_the_alignment_row(text_window):
    window, _items, _stack = text_window
    reference = window.bold_button.mapTo(window._tools_content, window.bold_button.rect().center())
    for button in (window.outline_popup_button, window.spacing_popup_button):
        point = button.mapTo(window._tools_content, button.rect().center())
        assert abs(point.y() - reference.y()) <= 1
        assert not button.icon().isNull() and not button.text()
        assert button.toolTip() and button.accessibleName()
        assert window._tools_content.rect().contains(point)
    for control in (window.font_size_dropdown, window.floating_text_toolbar.size,
                    window.outline_width_dropdown, window.line_spacing_spinbox, window.rotation_spinbox):
        assert control.hasFrame()
    buttons = (window.block_font_color_button, window.outline_popup_button,
               *window.alignment_tool_group.get_button_group().buttons(),
               window.bold_button, window.italic_button, window.underline_button,
               window.spacing_popup_button)
    assert len({button.height() for button in buttons}) == 1
    positions = [button.mapTo(window._tools_content, QtCore.QPoint()).x() for button in buttons]
    assert positions == sorted(positions)
    assert window.spacing_popup_button.geometry().right() >= window.font_size_dropdown.geometry().right() - 1


def test_floating_bold_keeps_character_range_and_one_undo(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    item = items[0]
    item.enter_editing_mode()
    cursor = item.textCursor()
    cursor.setPosition(0)
    cursor.setPosition(5, QtGui.QTextCursor.KeepAnchor)
    item.setTextCursor(cursor)
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    bar = window.floating_text_toolbar
    bar.sync()
    assert bar.isVisible()
    QtTest.QTest.mouseClick(bar.bold, QtCore.Qt.LeftButton)
    assert stack.count() == 1
    assert window.bold_button.isChecked()
    cursor = QtGui.QTextCursor(item.document())
    cursor.setPosition(1)
    assert cursor.charFormat().fontWeight() == QtGui.QFont.Bold
    cursor.setPosition(8)
    assert cursor.charFormat().fontWeight() != QtGui.QFont.Bold
    assert item.textCursor().selectedText() == "First"
    stack.undo()
    bar.sync()
    assert not bar.bold.isChecked()
    assert not window.bold_button.isChecked()
    assert item.textCursor().selectedText() == "First"
    stack.redo()
    bar.sync()
    assert bar.bold.isChecked()
    assert window.bold_button.isChecked()
    QtTest.QTest.keyClicks(window.image_viewer.viewport(), "New")
    assert item.toPlainText() == "New text"


def test_colour_popup_preserves_selected_characters_and_undo(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    item = items[0]
    item.enter_editing_mode()
    cursor = item.textCursor()
    cursor.setPosition(0)
    cursor.setPosition(5, QtGui.QTextCursor.KeepAnchor)
    item.setTextCursor(cursor)
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    bar = window.floating_text_toolbar
    bar.sync()

    def choose():
        popup = QtWidgets.QApplication.activePopupWidget()
        popup.set_color(QtGui.QColor("red"))
        popup._accept()

    QtCore.QTimer.singleShot(0, choose)
    bar._choose_colour()
    assert item.textCursor().selectedText() == "First"
    cursor = QtGui.QTextCursor(item.document())
    cursor.setPosition(1)
    assert cursor.charFormat().foreground().color() == QtGui.QColor("red")
    cursor.setPosition(8)
    assert cursor.charFormat().foreground().color() == QtGui.QColor("black")
    assert stack.count() == 1
    stack.undo()
    assert item.textCursor().selectedText() == "First"


def test_font_popup_changes_only_highlighted_characters(text_window):
    window, items, stack = text_window
    QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/arial.ttf")
    select(window, items[:1])
    item = items[0]
    item.enter_editing_mode()
    cursor = item.textCursor()
    cursor.setPosition(0)
    cursor.setPosition(5, QtGui.QTextCursor.KeepAnchor)
    item.setTextCursor(cursor)
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    bar = window.floating_text_toolbar
    bar.sync()
    option = QtWidgets.QStyleOptionComboBox()
    bar.font.initStyleOption(option)
    arrow = bar.font.style().subControlRect(QtWidgets.QStyle.CC_ComboBox, option,
                                           QtWidgets.QStyle.SC_ComboBoxArrow, bar.font)
    QtTest.QTest.mouseClick(bar.font, QtCore.Qt.LeftButton, pos=arrow.center())
    view = bar.font.view()
    assert view.isVisible()
    index = view.model().index(bar.font.findText("Arial"), 0)
    view.scrollTo(index)
    QtWidgets.QApplication.processEvents()
    assert view.isVisible()
    QtTest.QTest.qWait(QtWidgets.QApplication.doubleClickInterval() + 20)
    QtTest.QTest.mouseClick(view.viewport(), QtCore.Qt.LeftButton, pos=view.visualRect(index).center())
    cursor = QtGui.QTextCursor(item.document())
    cursor.setPosition(1)
    assert cursor.charFormat().font().family() == "Arial"
    cursor.setPosition(8)
    assert cursor.charFormat().font().family() != "Arial"
    assert item.textCursor().selectedText() == "First"
    assert window.font_dropdown.currentText() == "Arial"
    assert stack.count() == 1


def test_outline_popover_owns_its_colour_picker(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    kept_open = []

    def drive():
        menu = QtWidgets.QApplication.activePopupWidget()
        menu.findChild(QtWidgets.QCheckBox).setChecked(True)
        colour = next(button for button in menu.findChildren(QtWidgets.QPushButton)
                      if button.property("selected_color"))

        def choose():
            picker = QtWidgets.QApplication.activePopupWidget()
            picker.set_color(QtGui.QColor("green"))
            picker._accept()

        QtCore.QTimer.singleShot(0, choose)
        colour.click()
        kept_open.append(menu.isVisible())
        menu.findChild(QtWidgets.QDoubleSpinBox).setValue(12.5)
        menu.close()

    QtCore.QTimer.singleShot(0, drive)
    window.outline_popup_button.click()
    assert kept_open == [True]
    assert items[0].outline_color == QtGui.QColor("green")
    assert items[0].outline_width == 12.5
    assert stack.count() == 3
    stack.undo()
    stack.undo()
    stack.undo()
    assert not items[0].outline


def test_context_sections_collapse_without_changing_data_or_busy_actions(text_window):
    window, _items, _stack = text_window
    panel = window.context_panel
    spy = QtTest.QSignalSpy(panel.story_notes.textChanged)
    window.set_project_clean()
    panel.manual_toggle.setChecked(False)
    assert panel.manual_fields.isHidden() and not panel.memory_body.isHidden()
    panel.memory_toggle.setChecked(False)
    panel.manual_toggle.setChecked(True)
    assert not panel.manual_fields.isHidden() and panel.memory_body.isHidden()
    assert spy.count() == 0 and not window.has_unsaved_changes()
    panel.clear_memory.setEnabled(False)
    assert not panel.clear_memory_action.isEnabled()
    panel.clear_memory.setEnabled(True)
    assert panel.clear_memory_action.isEnabled()


def test_outline_defaults_while_off_do_not_create_an_empty_undo(text_window):
    window, items, stack = text_window
    items[0].set_outline(None, None)
    select(window, items[:1])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()

    def drive():
        menu = QtWidgets.QApplication.activePopupWidget()
        menu.findChild(QtWidgets.QDoubleSpinBox).setValue(2)
        menu.close()

    QtCore.QTimer.singleShot(0, drive)
    properties_popup(window.outline_popup_button, window, "Outline", [
        ("Width", window.outline_width_dropdown)])
    assert not items[0].outline
    assert stack.count() == 0


def test_floating_bar_stays_in_viewport_and_hides_for_pan_and_drag(text_window):
    window, items, _stack = text_window
    select(window, items[:1])
    bar = window.floating_text_toolbar
    viewer = window.image_viewer
    assert bar.parentWidget() is viewer.viewport()
    assert all(item is not bar for item in viewer.scene().items())
    for zoom in (0.25, 1, 4):
        viewer.resetTransform()
        viewer.scale(zoom, zoom)
        viewer.centerOn(items[0])
        bar.sync()
        assert bar.isVisible()
        assert viewer.viewport().rect().contains(bar.geometry())
    viewer.begin_temporary_pan()
    bar.sync()
    assert not bar.isVisible()
    viewer.end_temporary_pan()
    bar.sync()
    assert bar.isVisible()
    bar.canvas_pressed = True
    bar.sync()
    assert not bar.isVisible()
    bar.canvas_pressed = False
    viewer.deselect_all()
    bar.sync()
    assert not bar.isVisible()
    assert not window.s_text_edit.isReadOnly()


def test_unchanged_popup_does_not_flatten_mixed_values(text_window):
    window, items, stack = text_window
    items[0].set_outline(QtGui.QColor("red"), 1)
    items[1].set_outline(QtGui.QColor("blue"), 2)
    select(window, items[:2])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    QtCore.QTimer.singleShot(0, lambda: QtWidgets.QApplication.activePopupWidget().close())
    properties_popup(window.outline_popup_button, window, "Outline", [
        ("Color", window.outline_font_color_button), ("Width", window.outline_width_dropdown)])
    assert [item.outline_color.name() for item in items[:2]] == ["#ff0000", "#0000ff"]
    assert [item.outline_width for item in items[:2]] == [1, 2]
    assert stack.count() == 0

    def width_only():
        menu = QtWidgets.QApplication.activePopupWidget()
        menu.findChild(QtWidgets.QDoubleSpinBox).setValue(3)
        menu.close()

    QtCore.QTimer.singleShot(0, width_only)
    properties_popup(window.outline_popup_button, window, "Outline", [
        ("Color", window.outline_font_color_button), ("Width", window.outline_width_dropdown)])
    assert [item.outline_width for item in items[:2]] == [3, 3]
    assert [item.outline_color.name() for item in items[:2]] == ["#ff0000", "#0000ff"]
    assert stack.count() == 1
    stack.undo()
    assert [item.outline_width for item in items[:2]] == [1, 2]


def test_mixed_display_preserves_real_defaults_and_group_undo(text_window):
    window, items, stack = text_window
    items[0].set_font_size(18)
    items[1].set_font_size(28)
    select(window, items[:2])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    before = window.font_size_dropdown.value()
    defaults = window.text_ctrl.render_settings()
    window.floating_text_toolbar.sync()
    assert window.font_size_dropdown.property("mixed")
    assert window.font_size_dropdown.value() == before
    assert window.text_ctrl.render_settings() == defaults
    assert window.s_text_edit.isReadOnly() and window.t_text_edit.isReadOnly()
    window.floating_text_toolbar.apply(window.text_ctrl.on_font_size_change, 31)
    assert [item.font_size for item in items[:2]] == [31, 31]
    assert stack.count() == 1
    stack.undo()
    window.floating_text_toolbar.sync()
    assert [item.font_size for item in items[:2]] == [18, 28]
    assert window.font_size_dropdown.property("mixed")


def test_stale_toolbar_cannot_format_new_page(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    bar = window.floating_text_toolbar
    bar.sync()
    window.image_files.append("another-page.png")
    window.curr_img_idx = 1
    bar.apply(window.text_ctrl.on_font_size_change, 77)
    assert items[0].font_size != 77
    assert stack.count() == 0
    assert not bar.isVisible()


def test_popup_edits_apply_immediately_and_escape_keeps_them(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()
    before = items[0].line_spacing
    seen = []

    def drive():
        menu = QtWidgets.QApplication.activePopupWidget()
        fields = menu.findChildren(QtWidgets.QDoubleSpinBox)
        seen.append(fields[0].text())
        fields[0].setValue(50)
        seen.append(items[0].line_spacing)
        fields[1].setValue(30)
        seen.append(items[0].rotation())
        seen.append(menu.findChild(QtWidgets.QDialogButtonBox) is None)
        QtTest.QTest.keyClick(menu, QtCore.Qt.Key_Escape)

    QtCore.QTimer.singleShot(0, drive)
    properties_popup(window.spacing_popup_button, window, "Spacing", [
        ("Spacing", window.line_spacing_spinbox), ("Rotation", window.rotation_spinbox)])
    assert seen == ["100%", 0.5, 30, True]
    assert items[0].line_spacing == 0.5 and items[0].rotation() == 30
    assert stack.count() == 2
    stack.undo()
    assert items[0].rotation() == 0 and items[0].line_spacing == 0.5
    stack.undo()
    assert items[0].line_spacing == before


def test_live_popup_rejects_a_page_change_after_its_own_edit(text_window):
    window, items, stack = text_window
    select(window, items[:1])
    window.text_ctrl._commit_pending_text_command()
    stack.clear()

    def drive():
        menu = QtWidgets.QApplication.activePopupWidget()
        field = menu.findChild(QtWidgets.QDoubleSpinBox)
        field.setValue(150)
        window.image_files.append("other.png")
        window.curr_img_idx = 1
        field.setValue(250)

    QtCore.QTimer.singleShot(0, drive)
    properties_popup(window.spacing_popup_button, window, "Spacing", [
        ("Spacing", window.line_spacing_spinbox)])
    assert items[0].line_spacing == 1.5
    assert stack.count() == 1


def test_expanded_context_cancel_conflict_and_undo(text_window):
    window, _items, _stack = text_window
    source = window.context_panel.story_notes
    source.setPlainText("Original")
    dialog = ExpandedTextDialog(source, "Story notes", window)
    dialog.editor.setPlainText("Draft")
    dialog.reject()
    assert source.toPlainText() == "Original"
    dialog = ExpandedTextDialog(source, "Story notes", window)
    dialog.editor.setPlainText("Draft")
    source.setPlainText("Changed elsewhere")
    dialog.accept()
    assert source.toPlainText() == "Changed elsewhere"
    assert dialog.status.text()
    dialog = ExpandedTextDialog(source, "Story notes", window)
    dialog.editor.setPlainText("Accepted")
    dialog.accept()
    assert source.toPlainText() == "Accepted"
    source.undo()
    assert source.toPlainText() == "Changed elsewhere"


def test_ocr_details_follow_rows_without_accepting(text_window):
    window, _items, _stack = text_window
    panel = window.ocr_review_panel
    spy = QtTest.QSignalSpy(panel.accept_selected_requested)
    panel.show_review([(0, "old", "new"), (1, "another", "suggestion")], [])
    panel.results.setCurrentItem(panel.results.topLevelItem(1))
    assert panel.current_detail.toPlainText() == "another"
    assert panel.candidate_detail.toPlainText() == "suggestion"
    assert spy.count() == 0
    panel.update_current_texts({1: ("edited", "another", "suggestion")})
    assert panel.current_detail.toPlainText() == "edited"
    assert panel.current_detail.isReadOnly() and panel.candidate_detail.isReadOnly()


def test_clear_ai_memory_needs_confirmation_and_keeps_manual_context(text_window, monkeypatch):
    window, _items, _stack = text_window
    panel = window.context_panel
    panel.story_notes.setPlainText("Owner notes")
    panel.set_auto_memory("Generated")
    window.auto_story_memory = "Generated"
    monkeypatch.setattr(QtWidgets.QMessageBox, "question", lambda *args: QtWidgets.QMessageBox.Cancel)
    panel._confirm_clear_memory()
    assert panel.auto_memory.toPlainText() == "Generated"
    monkeypatch.setattr(QtWidgets.QMessageBox, "question", lambda *args: QtWidgets.QMessageBox.Yes)
    panel._confirm_clear_memory()
    assert panel.auto_memory.toPlainText() == ""
    assert panel.story_notes.toPlainText() == "Owner notes"
    assert not panel.auto_memory.isVisible()


def test_help_uses_custom_shortcut_and_disabled_tooltip(text_window):
    window, _items, _stack = text_window
    settings = QtCore.QSettings("Moxzk", "Moxzk")
    settings.setValue("shortcuts/undo", "Alt+Z")
    window.shortcut_ctrl.apply_shortcuts()
    undo = window.undo_tool_group.get_button_group().buttons()[0]
    assert "Alt+Z" in undo.toolTip()
    undo.setEnabled(False)
    event = QtGui.QHelpEvent(QtCore.QEvent.ToolTip, QtCore.QPoint(1, 1), undo.mapToGlobal(QtCore.QPoint(1, 1)))
    QtWidgets.QApplication.sendEvent(undo, event)
    assert QtWidgets.QToolTip.text() == undo.toolTip()
    QtWidgets.QToolTip.hideText()
