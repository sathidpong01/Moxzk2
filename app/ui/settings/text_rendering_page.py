from PySide6 import QtWidgets
from ..dayu_widgets.label import MLabel
from ..dayu_widgets.spin_box import MSpinBox
from ..dayu_widgets.browser import MClickBrowserFileToolButton
from ..dayu_widgets.check_box import MCheckBox
from app.ui.emotion_font_dialog import EmotionFontDialog
from modules.rendering.emotion_fonts import automatic_fonts_enabled, set_automatic_fonts_enabled
from PySide6.QtCore import QSettings

class TextRenderingPage(QtWidgets.QWidget):
    def __init__(self, parent=None):
        super().__init__(parent)

        layout = QtWidgets.QVBoxLayout(self)

        # Font section
        font_layout = QtWidgets.QVBoxLayout()
        min_font_layout = QtWidgets.QHBoxLayout()
        max_font_layout = QtWidgets.QHBoxLayout()
        min_font_label = MLabel(self.tr("Minimum Font Size:"))
        max_font_label = MLabel(self.tr("Maximum Font Size:"))

        self.min_font_spinbox = MSpinBox().small()
        self.min_font_spinbox.setFixedWidth(60)
        self.min_font_spinbox.setMaximum(100)
        self.min_font_spinbox.setValue(9)

        self.max_font_spinbox = MSpinBox().small()
        self.max_font_spinbox.setFixedWidth(60)
        self.max_font_spinbox.setMaximum(100)
        self.max_font_spinbox.setValue(40)

        min_font_layout.addWidget(min_font_label)
        min_font_layout.addWidget(self.min_font_spinbox)
        min_font_layout.addStretch()

        max_font_layout.addWidget(max_font_label)
        max_font_layout.addWidget(self.max_font_spinbox)
        max_font_layout.addStretch()

        font_label = MLabel(self.tr("Font:")).h4()

        font_browser_layout = QtWidgets.QHBoxLayout()
        import_font_label = MLabel(self.tr("Import Font:"))
        self.font_browser = MClickBrowserFileToolButton(multiple=True)
        self.font_browser.set_dayu_filters([".ttf", ".ttc", ".otf", ".woff", ".woff2"])
        self.font_browser.setToolTip(self.tr("Import the Font to use for Rendering Text on Images"))

        font_browser_layout.addWidget(import_font_label)
        font_browser_layout.addWidget(self.font_browser)
        font_browser_layout.addStretch()

        font_layout.addWidget(font_label)
        font_layout.addLayout(font_browser_layout)
        font_layout.addLayout(min_font_layout)
        font_layout.addLayout(max_font_layout)

        self.emotion_fonts_checkbox = MCheckBox(self.tr("เลือกฟอนต์ตามรูปแบบคำพูดอัตโนมัติ"))
        self.emotion_fonts_checkbox.setToolTip(self.tr("ให้ AI เลือกรูปแบบคำพูดขณะแปลและใช้ฟอนต์จากชุดที่กำหนด"))
        self.emotion_fonts_checkbox.setChecked(automatic_fonts_enabled())
        self.emotion_fonts_checkbox.toggled.connect(set_automatic_fonts_enabled)
        self.emotion_fonts_button = QtWidgets.QPushButton(self.tr("ตั้งค่าฟอนต์ 4 รูปแบบ..."))
        self.emotion_fonts_button.clicked.connect(self._edit_emotion_fonts)
        font_layout.addSpacing(12)
        font_layout.addWidget(self.emotion_fonts_checkbox)
        font_layout.addWidget(self.emotion_fonts_button)

        # Uppercase
        self.uppercase_checkbox = MCheckBox(self.tr("Render Text in UpperCase"))

        layout.addWidget(self.uppercase_checkbox)
        layout.addSpacing(10)
        layout.addLayout(font_layout)
        layout.addSpacing(10)
        layout.addStretch(1)

    def _edit_emotion_fonts(self):
        saved_default = QSettings("Moxzk", "Moxzk").value("text_rendering/font_family", "")
        window = self.window()
        owner = window.parentWidget() if isinstance(window, QtWidgets.QDialog) else window
        base_font = getattr(owner, "default_font_family", saved_default)
        EmotionFontDialog(base_font, self).exec()
