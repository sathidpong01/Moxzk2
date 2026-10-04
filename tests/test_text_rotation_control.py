import os
os.environ.setdefault('QT_QPA_PLATFORM', 'offscreen')

import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets
from app.ui.canvas.text.text_item_properties import TextItemProperties
from controller import Moxzk
from modules.utils.textblock import TextBlock


def test_rotation_control_drag_undo_and_restored_objects():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        assert not window.rotation_spinbox.isEnabled()
        path = 'rotation-test.png'
        window.image_files = [path]
        window.curr_img_idx = 0
        window.image_data[path] = np.full((600, 600, 3), 255, dtype=np.uint8)
        window.image_viewer.display_image_array(window.image_data[path])
        block = TextBlock(text_bbox=np.array([50, 50, 250, 200]), translation='Hello', angle=10)
        window.blk_list = [block]
        item = window.image_viewer.add_text_item(TextItemProperties(
            text='Hello', text_color=QtGui.QColor('black'), position=(50, 70), width=200, rotation=10, object_id='rotated-text'))
        window.text_ctrl.connect_text_item_signals(item, force_reconnect=True)
        item.setSelected(True)
        window.text_ctrl.on_text_item_selected(item)
        control = window.rotation_spinbox
        assert control.isEnabled() and control.value() == 10
        window.image_ctrl.save_current_image_state()
        stack = QtGui.QUndoStack(window)
        window.undo_stacks[path] = stack
        window.undo_group.addStack(stack)
        window.undo_group.setActiveStack(stack)
        # Numeric edit rotates the rendered object and its associated TextBlock.
        control.setValue(32.5)
        assert item.rotation() == block.angle == 32.5
        assert item.transformOriginPoint() == item.boundingRect().center()
        assert stack.count() == 1
        stack.undo()
        assert item.rotation() == control.value() == 10
        assert block.angle == 10
        stack.redo()
        assert item.rotation() == control.value() == block.angle == 32.5
        # Existing drag rotation updates the field before mouse release.
        item.init_rotation(item.mapToScene(item.boundingRect().topRight()))
        item.rotate_item(item.mapToScene(item.boundingRect().bottomRight()))
        assert abs(control.value() - item.rotation()) <= 0.051
        assert stack.count() == 1  # Display sync creates no extra commands.
        item.setRotation(725)
        assert control.value() == 5 and stack.count() == 1
        control.setValue(0)
        assert item.rotation() == 0
        # Wheel input uses Qt's numeric stepping.
        wheel = QtGui.QWheelEvent(QtCore.QPointF(10, 10), QtCore.QPointF(10, 10),
                                 QtCore.QPoint(), QtCore.QPoint(0, 120), QtCore.Qt.NoButton,
                                 QtCore.Qt.NoModifier, QtCore.Qt.NoScrollPhase, False)
        QtWidgets.QApplication.sendEvent(control, wheel)
        assert item.rotation() == control.value() == 1
        other = window.image_viewer.add_text_item(TextItemProperties(
            text='Other', text_color=QtGui.QColor('black'), position=(300, 100), width=150, object_id='other-text'))
        other.setSelected(True)
        control.setValue(-20.5)
        assert item.rotation() == other.rotation() == -20.5
        stack.undo()
        assert item.rotation() == 1 and other.rotation() == 0
        stack.redo()
        saved = window.image_viewer.save_state()
        window.image_viewer.clear_text_items()
        window.image_viewer.load_state(saved)
        restored = {entry.object_id: entry for entry in window.image_viewer.text_items}
        assert restored['rotated-text'].rotation() == restored['other-text'].rotation() == -20.5
        window.text_ctrl.on_text_item_selected(restored['rotated-text'])
        stack.undo()  # Commands must find the restored objects by their identities.
        assert restored['rotated-text'].rotation() == control.value() == 1
        assert restored['other-text'].rotation() == 0
        window.text_ctrl.clear_text_edits()
        assert not control.isEnabled()
    finally:
        if window.undo_group.activeStack() is not None:
            window.undo_group.activeStack().clear()
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        QtCore.QCoreApplication.sendPostedEvents(None, QtCore.QEvent.DeferredDelete)
        app.processEvents()
