import os
os.environ.setdefault('QT_QPA_PLATFORM', 'offscreen')
from unittest.mock import Mock
from PySide6.QtCore import QPoint, QPointF, Qt
from PySide6.QtGui import QWheelEvent
from PySide6.QtWidgets import QApplication
from app.controllers.text import TextController
from app.ui.canvas.text_item import TextBlockItem
from app.ui.main_window.window import MoxzkUI


def test_live_font_size_and_mouse_wheel():
    app = QApplication.instance() or QApplication([])
    window = MoxzkUI()
    item = TextBlockItem('Hello', font_size=20)
    item.set_font_size(20)
    item.setTextWidth(200)
    window.curr_tblock_item = item
    ctrl = TextController.__new__(TextController)
    ctrl.main = window
    ctrl._suspend_text_command = False
    ctrl._is_updating_from_edit = False
    ctrl._find_text_block_for_item = lambda _: None
    ctrl._schedule_text_change_command = Mock()
    ctrl._selected_text_items = lambda: [item]
    ctrl._apply_format_to_selected = Mock(side_effect=lambda _, apply: apply(item))
    item.text_changed.connect(lambda text: ctrl.update_text_block_from_item(item, text))
    control = window.font_size_dropdown
    control.valueChanged.connect(ctrl.on_font_size_change)
    try:
        item.resize_handle = 'bottom_right'
        start = QPointF(200, item.boundingRect().height())
        item.init_resize(start)
        for delta in (10, 20, 15):
            item.resize_item(start + QPointF(delta, delta))
            assert item.resizing  # No release or reselection.
            shown = control.value()
            assert abs(shown - item.font_size) < 0.051
        assert item.font_size > 20
        ctrl._apply_format_to_selected.assert_not_called()  # Display updates must not reformat text.
        before = item.font_size
        for direction in (1, -1):
            event = QWheelEvent(QPointF(10, 10), QPointF(10, 10), QPoint(), QPoint(0, direction * 120),
                                Qt.NoButton, Qt.NoModifier, Qt.NoScrollPhase, False)
            QApplication.sendEvent(control, event)
            shown = control.value()
            expected = round(before, 1) + (1 if direction == 1 else 0)
            assert abs(shown - expected) < 0.051
            assert abs(item.font_size - shown) < 0.001
            assert abs(item.document().defaultFont().pointSizeF() - shown) < 0.001
        control.setValue(12.5)
        assert item.font_size == 12.5
        item.set_font('Tahoma', 12.5)
        assert item.document().defaultFont().pointSizeF() == 12.5
        window.curr_tblock_item = None
        item.set_font_size(30)
        assert control.value() == 12.5
    finally:
        window.close()
        app.processEvents()
