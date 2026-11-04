"""View-only image zoom controls, independent of scene/export contents."""
import math

from PySide6 import QtCore, QtWidgets


class ZoomControl(QtWidgets.QFrame):
    def __init__(self, viewer):
        # Viewport scrolling moves its child widgets; keep the HUD on the view itself.
        super().__init__(viewer)
        self.viewer = viewer
        self.setObjectName("canvasZoomControl")
        self.setAttribute(QtCore.Qt.WA_StyledBackground)
        self.setAccessibleName(self.tr("Image zoom"))
        layout = QtWidgets.QHBoxLayout(self)
        layout.setContentsMargins(5, 4, 5, 4)
        layout.setSpacing(4)
        self.minus = QtWidgets.QToolButton()
        self.minus.setText("−")
        self.minus.setToolTip(self.tr("Zoom out"))
        self.plus = QtWidgets.QToolButton()
        self.plus.setText("+")
        self.plus.setToolTip(self.tr("Zoom in"))
        self.value = QtWidgets.QLabel()
        self.value.setAlignment(QtCore.Qt.AlignCenter)
        self.value.setMinimumWidth(64)
        self.value.setAccessibleName(self.tr("Zoom percentage"))
        self.value.setToolTip(self.tr("100% is the original image size."))
        for button in (self.minus, self.plus):
            button.setFixedSize(32, 32)
            button.setFocusPolicy(QtCore.Qt.NoFocus)
            button.setAccessibleName(button.toolTip())
        layout.addWidget(self.minus)
        layout.addWidget(self.value)
        layout.addWidget(self.plus)
        self.minus.clicked.connect(viewer.zoom_out)
        self.plus.clicked.connect(viewer.zoom_in)
        viewer.transform_changed.connect(self.refresh)
        viewer.viewport().installEventFilter(self)
        viewer.installEventFilter(self)
        self.refresh()

    def refresh(self):
        transform = self.viewer.transform()
        percent = math.hypot(transform.m11(), transform.m12()) * 100
        self.value.setText(f"{percent:.2f}".rstrip("0").rstrip(".") + "%")
        self.adjustSize()
        viewport = self.viewer.viewport().geometry()
        self.move(viewport.left() + max(0, (viewport.width() - self.width()) // 2),
                  viewport.top() + max(0, viewport.height() - self.height() - 12))
        self.setVisible(self.viewer.hasPhoto())
        self.raise_()

    def eventFilter(self, watched, event):
        if event.type() in (QtCore.QEvent.Resize, QtCore.QEvent.Show):
            QtCore.QTimer.singleShot(0, self, self.refresh)
        return False
