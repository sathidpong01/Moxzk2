"""Standard confirmation before closing or replacing an unsaved project."""

from PySide6 import QtCore, QtWidgets


class UnsavedChangesDialog(QtWidgets.QDialog):
    SAVE = 1
    DISCARD = 2

    def __init__(self, parent: QtWidgets.QWidget, *, discard_only: bool = False):
        super().__init__(parent)
        self.setWindowTitle(parent.tr("Unsaved Changes"))
        self.setWindowModality(QtCore.Qt.WindowModal)
        content = QtWidgets.QVBoxLayout(self)
        content.setContentsMargins(20, 16, 20, 16)
        content.setSpacing(16)
        message = QtWidgets.QLabel(parent.tr("Discard unsaved changes and continue?") if discard_only
                                  else parent.tr("Save changes to this file?"))
        message.setWordWrap(True)
        content.addWidget(message)
        name = getattr(parent, "windowTitle", lambda: "")().replace("[*]", "").strip()
        if name:
            project = QtWidgets.QLabel(name)
            project.setTextFormat(QtCore.Qt.PlainText)
            project.setWordWrap(True)
            content.addWidget(project)
        buttons = QtWidgets.QDialogButtonBox()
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
        if not discard_only:
            buttons.addButton(self.save_button, QtWidgets.QDialogButtonBox.AcceptRole)
        buttons.addButton(self.discard_button, QtWidgets.QDialogButtonBox.DestructiveRole)
        buttons.addButton(self.cancel_button, QtWidgets.QDialogButtonBox.RejectRole)
        content.addWidget(buttons)
