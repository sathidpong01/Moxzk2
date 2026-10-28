"""Editor for the four automatically selected font roles."""

from PySide6 import QtWidgets
from PySide6.QtGui import QFont

from app.ui.dayu_widgets import dayu_theme
from modules.rendering.emotion_fonts import EMOTIONS, load_presets, save_presets


class EmotionFontDialog(QtWidgets.QDialog):
    def __init__(self, base_font: str, parent=None):
        super().__init__(parent)
        self.base_font = base_font
        self.setObjectName("emotionFontDialog")
        self.setWindowTitle(self.tr("ฟอนต์ตามรูปแบบคำพูด"))
        self.resize(640, 360)
        self.setMinimumSize(520, 320)
        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(20, 20, 20, 20)
        layout.setSpacing(12)
        explanation = QtWidgets.QLabel(self.tr("กำหนดฟอนต์สำหรับบทพูดปกติ เสียงเบา ความคิด/คำบรรยาย และตะโกน ฟอนต์คำแปลภาษาไทยต้องรองรับอักษรไทย"))
        explanation.setWordWrap(True)
        layout.addWidget(explanation)

        scroll = QtWidgets.QScrollArea()
        scroll.setWidgetResizable(True)
        body = QtWidgets.QWidget()
        form = QtWidgets.QFormLayout(body)
        form.setContentsMargins(12, 12, 12, 12)
        form.setSpacing(12)
        form.setRowWrapPolicy(QtWidgets.QFormLayout.WrapLongRows)
        presets = load_presets(base_font)
        self.choices = {}
        for key, label in EMOTIONS.items():
            combo = QtWidgets.QFontComboBox()
            combo.setSizeAdjustPolicy(QtWidgets.QComboBox.AdjustToMinimumContentsLengthWithIcon)
            combo.setMinimumContentsLength(16)
            combo.setCurrentFont(QFont(presets[key]))
            combo.setToolTip(label)
            form.addRow(label, combo)
            self.choices[key] = combo
        scroll.setWidget(body)
        layout.addWidget(scroll)

        buttons = QtWidgets.QDialogButtonBox(
            QtWidgets.QDialogButtonBox.StandardButton.Save
            | QtWidgets.QDialogButtonBox.StandardButton.Cancel
        )
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        layout.addWidget(buttons)
        dayu_theme.apply(self)

    def accept(self):
        save_presets({key: combo.currentFont().family() for key, combo in self.choices.items()}, self.base_font)
        super().accept()
