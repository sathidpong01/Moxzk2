"""Modal shell for the existing settings page."""

from PySide6 import QtCore, QtGui, QtWidgets


class SettingsDialog(QtWidgets.QDialog):
    def __init__(self, settings_page: QtWidgets.QWidget, parent: QtWidgets.QWidget):
        super().__init__(parent)
        self.setObjectName("settingsDialog")
        self.setWindowFlags(QtCore.Qt.WindowType.Dialog | QtCore.Qt.WindowType.FramelessWindowHint)
        self.setWindowModality(QtCore.Qt.WindowModality.WindowModal)
        self.setAttribute(QtCore.Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMinimumSize(700, 480)
        self._drag_offset: QtCore.QPoint | None = None

        outer = QtWidgets.QVBoxLayout(self)
        outer.setContentsMargins(16, 16, 16, 16)

        frame = QtWidgets.QFrame(self)
        frame.setObjectName("settingsDialogFrame")
        frame.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        shadow = QtWidgets.QGraphicsDropShadowEffect(frame)
        shadow.setBlurRadius(28)
        shadow.setOffset(0, 8)
        shadow.setColor(QtGui.QColor(0, 0, 0, 130))
        frame.setGraphicsEffect(shadow)
        outer.addWidget(frame)

        content = QtWidgets.QVBoxLayout(frame)
        content.setContentsMargins(12, 10, 12, 12)
        content.setSpacing(0)

        header = QtWidgets.QWidget(frame)
        header.setObjectName("settingsDialogHeader")
        self._header = header
        header.setFixedHeight(52)
        header_layout = QtWidgets.QHBoxLayout(header)
        header_layout.setContentsMargins(12, 0, 4, 8)
        self.title_label = QtWidgets.QLabel(parent.tr("Settings"), header)
        self.title_label.setObjectName("settingsDialogTitle")
        close_button = QtWidgets.QPushButton("×", header)
        close_button.setObjectName("settingsDialogClose")
        close_button.setToolTip(QtCore.QCoreApplication.translate("Messages", "Close"))
        close_button.setCursor(QtCore.Qt.CursorShape.PointingHandCursor)
        close_button.clicked.connect(self.accept)
        header_layout.addWidget(self.title_label)
        header_layout.addStretch(1)
        header_layout.addWidget(close_button)
        header.installEventFilter(self)
        self.title_label.installEventFilter(self)
        content.addWidget(header)
        content.addWidget(settings_page, 1)

    def eventFilter(self, watched, event):
        if watched in (self.title_label, self._header):
            if event.type() == QtCore.QEvent.Type.MouseButtonPress and event.button() == QtCore.Qt.MouseButton.LeftButton:
                self._drag_offset = event.globalPosition().toPoint() - self.frameGeometry().topLeft()
                return True
            if event.type() == QtCore.QEvent.Type.MouseMove and self._drag_offset is not None:
                self.move(event.globalPosition().toPoint() - self._drag_offset)
                return True
            if event.type() == QtCore.QEvent.Type.MouseButtonRelease:
                self._drag_offset = None
                return True
        return super().eventFilter(watched, event)
