"""Frameless confirmation before closing or replacing an unsaved project."""

from PySide6 import QtCore, QtGui, QtWidgets


class UnsavedChangesDialog(QtWidgets.QDialog):
    SAVE = 1
    DISCARD = 2

    def __init__(self, parent: QtWidgets.QWidget, *, discard_only: bool = False):
        super().__init__(parent)
        self.setObjectName("unsavedChangesDialog")
        self.setWindowFlags(QtCore.Qt.WindowType.Dialog | QtCore.Qt.WindowType.FramelessWindowHint)
        self.setWindowModality(QtCore.Qt.WindowModality.WindowModal)
        self.setAttribute(QtCore.Qt.WidgetAttribute.WA_TranslucentBackground, True)
        self.setMinimumWidth(410)

        outer = QtWidgets.QVBoxLayout(self)
        outer.setContentsMargins(16, 16, 16, 16)
        frame = QtWidgets.QFrame(self)
        frame.setObjectName("unsavedDialogFrame")
        frame.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        shadow = QtWidgets.QGraphicsDropShadowEffect(frame)
        shadow.setBlurRadius(28)
        shadow.setOffset(0, 8)
        shadow.setColor(QtGui.QColor(0, 0, 0, 130))
        frame.setGraphicsEffect(shadow)
        outer.addWidget(frame)

        content = QtWidgets.QVBoxLayout(frame)
        content.setContentsMargins(18, 12, 18, 18)
        content.setSpacing(18)
        header = QtWidgets.QHBoxLayout()
        title = QtWidgets.QLabel(parent.tr("Unsaved Changes"))
        title.setObjectName("unsavedDialogTitle")
        close_button = QtWidgets.QPushButton("×")
        close_button.setObjectName("unsavedDialogClose")
        close_button.setToolTip(parent.tr("Cancel"))
        close_button.clicked.connect(self.reject)
        header.addWidget(title)
        header.addStretch()
        header.addWidget(close_button)
        content.addLayout(header)

        message = QtWidgets.QLabel(parent.tr("Discard unsaved changes and continue?") if discard_only
                                  else parent.tr("Save changes to this file?"))
        message.setWordWrap(True)
        content.addWidget(message)

        buttons = QtWidgets.QHBoxLayout()
        buttons.addStretch()
        self.save_button = QtWidgets.QPushButton(parent.tr("Save"))
        self.save_button.setObjectName("unsavedDialogSave")
        self.save_button.setDefault(not discard_only)
        if discard_only:
            self.save_button.hide()
        self.discard_button = QtWidgets.QPushButton(parent.tr("Discard and continue") if discard_only
                                                   else parent.tr("Don't Save"))
        self.cancel_button = QtWidgets.QPushButton(parent.tr("Cancel"))
        if discard_only:
            self.discard_button.setObjectName("unsavedDialogSave")
            self.discard_button.setAutoDefault(False)
            self.cancel_button.setDefault(True)
        self.save_button.clicked.connect(lambda: self.done(self.SAVE))
        self.discard_button.clicked.connect(lambda: self.done(self.DISCARD))
        self.cancel_button.clicked.connect(self.reject)
        buttons.addWidget(self.save_button)
        buttons.addWidget(self.discard_button)
        buttons.addWidget(self.cancel_button)
        content.addLayout(buttons)
