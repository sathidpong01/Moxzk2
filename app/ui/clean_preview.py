"""A disposable mask editor; project changes happen only on Apply."""

import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets


def rgb_image(array):
    array = np.ascontiguousarray(array, dtype=np.uint8)
    return QtGui.QImage(array.data, array.shape[1], array.shape[0], array.strides[0],
                        QtGui.QImage.Format.Format_RGB888).copy()


class MaskStrokeCommand(QtGui.QUndoCommand):
    def __init__(self, view, before, after):
        super().__init__(view.tr("Edit clean mask"))
        self.view, self.before, self.after = view, before, after

    def undo(self):
        self.view.set_mask(self.before)

    def redo(self):
        self.view.set_mask(self.after)


class MaskPreviewView(QtWidgets.QGraphicsView):
    mask_changed = QtCore.Signal()

    def __init__(self, image, parent=None):
        super().__init__(parent)
        self.setScene(QtWidgets.QGraphicsScene(self))
        self.picture = self.scene().addPixmap(QtGui.QPixmap.fromImage(rgb_image(image)))
        self.overlay = self.scene().addPixmap(QtGui.QPixmap())
        self.overlay.setZValue(1)
        self.setSceneRect(self.picture.boundingRect())
        self.setTransformationAnchor(self.ViewportAnchor.AnchorUnderMouse)
        self.setRenderHint(QtGui.QPainter.RenderHint.SmoothPixmapTransform)
        self.undo_stack = QtGui.QUndoStack(self)
        self.undo_stack.setUndoLimit(20)
        self.mode = "pan"
        self.brush_size = 20
        self.mask = QtGui.QImage(image.shape[1], image.shape[0], QtGui.QImage.Format.Format_Grayscale8)
        self.mask.fill(0)
        self._before = None
        self._last = None
        self.set_mode("pan")

    def set_mode(self, mode):
        self.cancel_stroke()
        self.mode = mode
        self.setDragMode(self.DragMode.ScrollHandDrag if mode == "pan" else self.DragMode.NoDrag)
        self.setCursor(QtCore.Qt.CursorShape.OpenHandCursor if mode == "pan" else QtCore.Qt.CursorShape.CrossCursor)

    def set_image(self, image):
        self.picture.setPixmap(QtGui.QPixmap.fromImage(rgb_image(image)))

    def mask_array(self):
        rows = np.frombuffer(self.mask.constBits(), np.uint8).reshape(self.mask.height(), self.mask.bytesPerLine())
        return rows[:, :self.mask.width()].copy()

    def set_mask(self, mask):
        if isinstance(mask, QtGui.QImage):
            if mask.size() != self.mask.size():
                raise ValueError("Clean mask size does not match the image")
            self.mask = mask.convertToFormat(QtGui.QImage.Format.Format_Grayscale8).copy()
        else:
            mask = np.ascontiguousarray(mask, dtype=np.uint8)
            if mask.shape != (self.mask.height(), self.mask.width()):
                raise ValueError("Clean mask size does not match the image")
            self.mask = QtGui.QImage(mask.data, mask.shape[1], mask.shape[0], mask.strides[0],
                                     QtGui.QImage.Format.Format_Grayscale8).copy()
        self._refresh_overlay()
        self.mask_changed.emit()

    def _refresh_overlay(self):
        mask = self.mask_array()
        rgba = np.zeros((*mask.shape, 4), np.uint8)
        rgba[:, :, 0] = 255
        rgba[:, :, 3] = np.where(mask > 0, 110, 0)
        image = QtGui.QImage(rgba.data, mask.shape[1], mask.shape[0], rgba.strides[0],
                            QtGui.QImage.Format.Format_RGBA8888).copy()
        self.overlay.setPixmap(QtGui.QPixmap.fromImage(image))

    def fit_image(self):
        self.fitInView(self.sceneRect(), QtCore.Qt.AspectRatioMode.KeepAspectRatio)

    def wheelEvent(self, event):
        factor = 1.2 if event.angleDelta().y() > 0 else 1 / 1.2
        scale = self.transform().m11() * factor
        if 0.05 <= scale <= 16:
            self.scale(factor, factor)
        event.accept()

    def _paint_to(self, point):
        painter = QtGui.QPainter(self.mask)
        color = QtGui.QColor("white" if self.mode == "add" else "black")
        painter.setPen(QtGui.QPen(color, self.brush_size, QtCore.Qt.PenStyle.SolidLine,
                                  QtCore.Qt.PenCapStyle.RoundCap, QtCore.Qt.PenJoinStyle.RoundJoin))
        if point == self._last:
            painter.drawPoint(point)
        else:
            painter.drawLine(self._last, point)
        painter.end()
        self._last = point
        self._refresh_overlay()
        self.mask_changed.emit()

    def mousePressEvent(self, event):
        if self.mode != "pan" and event.button() == QtCore.Qt.MouseButton.LeftButton:
            self._before = self.mask.copy()
            self._last = self.mapToScene(event.position().toPoint())
            self._paint_to(self._last)
            event.accept()
            return
        super().mousePressEvent(event)

    def mouseMoveEvent(self, event):
        if self._before is not None:
            self._paint_to(self.mapToScene(event.position().toPoint()))
            event.accept()
            return
        super().mouseMoveEvent(event)

    def mouseReleaseEvent(self, event):
        if self._before is not None and event.button() == QtCore.Qt.MouseButton.LeftButton:
            self._paint_to(self.mapToScene(event.position().toPoint()))
            self.undo_stack.push(MaskStrokeCommand(self, self._before, self.mask.copy()))
            self._before = self._last = None
            event.accept()
            return
        super().mouseReleaseEvent(event)

    def cancel_stroke(self):
        if self._before is not None:
            before = self._before
            self._before = self._last = None
            self.set_mask(before)

    def keyPressEvent(self, event):
        if event.key() == QtCore.Qt.Key.Key_Escape and self._before is not None:
            self.cancel_stroke()
            event.accept()
            return
        super().keyPressEvent(event)


class CleanPreviewDialog(QtWidgets.QDialog):
    generate_requested = QtCore.Signal()
    preview_requested = QtCore.Signal()

    def __init__(self, image, blocks, checked_indices, parent=None):
        super().__init__(parent)
        self.setWindowTitle(self.tr("Preview text clean"))
        self.setWindowModality(QtCore.Qt.WindowModality.WindowModal)
        self.resize(1120, 800)
        self.blocks = blocks
        self.image = np.array(image, dtype=np.uint8, copy=True)
        self.revision = 0
        self.result = None
        self._busy = False
        self._mask_ready = False
        self.view = MaskPreviewView(image, self)
        self.list = QtWidgets.QListWidget()
        self.list.setMaximumWidth(270)
        for index, block in enumerate(blocks):
            label = str(block.text or block.translation or self.tr("Text block")).replace("\n", " ")[:65]
            item = QtWidgets.QListWidgetItem(f"{index + 1}. {label}")
            item.setFlags(item.flags() | QtCore.Qt.ItemFlag.ItemIsUserCheckable)
            item.setCheckState(QtCore.Qt.CheckState.Checked if index in checked_indices else QtCore.Qt.CheckState.Unchecked)
            item.setToolTip(str(tuple(int(v) for v in block.xyxy)))
            self.list.addItem(item)
        self.list.itemChanged.connect(self.invalidate_selection)
        self.method = QtWidgets.QComboBox()
        self.method.addItems([self.tr("Automatic mask"), self.tr("Detailed mask (CTD)")])
        self.method.setToolTip(self.tr("Automatic includes outlines around large free text. CTD downloads about 95 MB on first use. Inspect the mask before cleaning."))
        self.method.currentIndexChanged.connect(self.invalidate_selection)
        self.generate_button = QtWidgets.QPushButton(self.tr("Generate mask"))
        self.generate_button.clicked.connect(self.generate_requested)
        self.preview_button = QtWidgets.QPushButton(self.tr("Preview Clean"))
        self.preview_button.clicked.connect(self.preview_requested)
        self.apply_button = QtWidgets.QPushButton(self.tr("Apply Clean"))
        self.apply_button.clicked.connect(self.accept)
        self.show_result = QtWidgets.QCheckBox(self.tr("Show cleaned image"))
        self.show_result.toggled.connect(self._show_image)
        self.show_mask = QtWidgets.QCheckBox(self.tr("Show mask"))
        self.show_mask.setChecked(True)
        self.show_mask.toggled.connect(self.view.overlay.setVisible)
        self.status = QtWidgets.QLabel(self.tr("Check only the text to remove. Credits and decorative text may need to stay."))
        self.status.setWordWrap(True)
        self.view.mask_changed.connect(self.invalidate_result)
        mode = QtWidgets.QComboBox()
        mode.addItems([self.tr("Pan"), self.tr("Add mask"), self.tr("Erase mask")])
        mode.currentIndexChanged.connect(lambda index: self.view.set_mode(("pan", "add", "erase")[index]))
        size = QtWidgets.QSpinBox()
        size.setLocale(QtCore.QLocale.c())
        size.setRange(1, 200)
        size.setValue(20)
        size.setSuffix(self.tr(" px"))
        size.valueChanged.connect(lambda value: setattr(self.view, "brush_size", value))
        fit = QtWidgets.QPushButton(self.tr("Fit image"))
        fit.clicked.connect(self.view.fit_image)
        undo = self.view.undo_stack.createUndoAction(self, self.tr("Undo mask edit"))
        undo.setShortcut(QtGui.QKeySequence.StandardKey.Undo)
        self.addAction(undo)
        redo = self.view.undo_stack.createRedoAction(self, self.tr("Redo mask edit"))
        redo.setShortcut(QtGui.QKeySequence.StandardKey.Redo)
        self.addAction(redo)
        self.undo_action, self.redo_action = undo, redo
        undo_button = QtWidgets.QToolButton()
        undo_button.setDefaultAction(undo)
        controls = QtWidgets.QHBoxLayout()
        for widget in (mode, size, undo_button, fit, self.show_mask, self.show_result):
            controls.addWidget(widget, 0)
        controls.addStretch()
        all_button = QtWidgets.QPushButton(self.tr("Select all"))
        none_button = QtWidgets.QPushButton(self.tr("Select none"))
        self.all_button, self.none_button = all_button, none_button
        all_button.clicked.connect(lambda: self._check_all(True))
        none_button.clicked.connect(lambda: self._check_all(False))
        selection = QtWidgets.QHBoxLayout()
        selection.addWidget(all_button)
        selection.addWidget(none_button)
        sidebar = QtWidgets.QVBoxLayout()
        sidebar.addLayout(selection)
        sidebar.addWidget(self.list, 1)
        sidebar.addWidget(self.method)
        sidebar.addWidget(self.generate_button)
        center = QtWidgets.QHBoxLayout()
        center.addLayout(sidebar)
        center.addWidget(self.view, 1)
        cancel = QtWidgets.QPushButton(self.tr("Cancel"))
        cancel.clicked.connect(self.reject)
        buttons = QtWidgets.QHBoxLayout()
        buttons.addStretch()
        buttons.addWidget(self.preview_button)
        buttons.addWidget(self.apply_button)
        buttons.addWidget(cancel)
        layout = QtWidgets.QVBoxLayout(self)
        layout.addWidget(self.status)
        layout.addLayout(controls)
        layout.addLayout(center, 1)
        layout.addLayout(buttons)
        self.set_busy(False)
        QtCore.QTimer.singleShot(0, self.view.fit_image)

    def selected_blocks(self):
        return [block for index, block in enumerate(self.blocks)
                if self.list.item(index).checkState() == QtCore.Qt.CheckState.Checked]

    def _check_all(self, checked):
        with QtCore.QSignalBlocker(self.list):
            for index in range(self.list.count()):
                self.list.item(index).setCheckState(QtCore.Qt.CheckState.Checked if checked else QtCore.Qt.CheckState.Unchecked)
        self.invalidate_selection()

    def invalidate_selection(self, *_args):
        self._mask_ready = False
        self.view.undo_stack.clear()
        self.view.set_mask(np.zeros(self.image.shape[:2], np.uint8))
        self.status.setText(self.tr("Selection changed. Generate a new mask before cleaning."))
        self.set_busy(self._busy)

    def invalidate_result(self):
        self.revision += 1
        self.result = None
        self.show_result.setChecked(False)
        self.show_mask.setChecked(True)
        self._show_image(False)
        self.set_busy(self._busy)

    def set_mask(self, mask):
        self.view.undo_stack.clear()
        self.view.set_mask(mask)
        self._mask_ready = True
        self.set_busy(False)
        self.status.setText(self.tr("Red areas will be cleaned. Add or erase the mask, then preview the result."))

    def set_result(self, result):
        if np.shape(result) != self.image.shape:
            raise ValueError("Clean result size does not match the image")
        self.result = np.array(result, dtype=np.uint8, copy=True)
        self.show_result.setChecked(True)
        self.show_mask.setChecked(False)
        self.set_busy(False)
        self.status.setText(self.tr("Inspect edges and leftover letters. Apply keeps this result; Cancel leaves the project unchanged."))

    def _show_image(self, checked):
        self.view.set_image(self.result if checked and self.result is not None else self.image)

    def set_busy(self, busy):
        self._busy = busy
        if busy:
            self.view.cancel_stroke()
        self.list.setEnabled(not busy)
        self.method.setEnabled(not busy)
        self.view.setEnabled(not busy)
        self.all_button.setEnabled(not busy)
        self.none_button.setEnabled(not busy)
        self.undo_action.setEnabled(not busy and self.view.undo_stack.canUndo())
        self.redo_action.setEnabled(not busy and self.view.undo_stack.canRedo())
        self.generate_button.setEnabled(not busy and bool(self.selected_blocks()))
        self.preview_button.setEnabled(not busy and self._mask_ready and bool(np.any(self.view.mask_array())))
        self.apply_button.setEnabled(not busy and self.result is not None)

    def accept(self):
        if not self._busy and self._mask_ready and self.result is not None:
            super().accept()

    def reject(self):
        self.view.cancel_stroke()
        super().reject()
