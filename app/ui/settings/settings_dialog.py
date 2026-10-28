"""Standard resizable settings window; preferences retain their existing save semantics."""
from PySide6 import QtCore, QtWidgets


class SettingsDialog(QtWidgets.QDialog):
    def __init__(self, settings_page, parent):
        super().__init__(parent)
        self.setWindowTitle(parent.tr("Settings"))
        self.setWindowModality(QtCore.Qt.WindowModal)
        self.setMinimumSize(700, 480)
        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(12, 12, 12, 12)
        layout.addWidget(settings_page)
        buttons = QtWidgets.QDialogButtonBox(QtWidgets.QDialogButtonBox.Close)
        buttons.rejected.connect(self.accept)
        layout.addWidget(buttons)
