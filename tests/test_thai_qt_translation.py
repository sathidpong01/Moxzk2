import unittest
from pathlib import Path

from PySide6.QtCore import QCoreApplication, QTranslator
from PySide6.QtWidgets import QApplication, QDialogButtonBox
from moxzk import load_translation


class ThaiQtTranslationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])
        catalog = (
            Path(__file__).parents[1]
            / "resources"
            / "translations"
            / "compiled"
            / "qtbase_th.qm"
        )
        cls.translator = QTranslator(cls.app)
        if not cls.translator.load(str(catalog)):
            raise AssertionError(f"Could not load {catalog}")
        cls.app.installTranslator(cls.translator)

    def test_standard_qt_strings_are_translated(self):
        self.assertEqual(QCoreApplication.translate("QPlatformTheme", "Cancel"), "ยกเลิก")
        self.assertEqual(QCoreApplication.translate("QFileDialog", "File &name:"), "&ชื่อไฟล์:")

    def test_standard_dialog_button_uses_thai(self):
        buttons = QDialogButtonBox(QDialogButtonBox.Cancel)
        self.assertEqual(buttons.button(QDialogButtonBox.Cancel).text(), "ยกเลิก")

    def test_moxzk_ollama_strings_are_translated(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(
            QCoreApplication.translate("LlmsPage", "Refresh Models"),
            "รีเฟรชโมเดล",
        )
        self.assertEqual(
            QCoreApplication.translate("ToolsPage", "Install from Snipping Tool"),
            "ติดตั้งจาก Snipping Tool",
        )
        self.assertEqual(
            QCoreApplication.translate("WorkspaceMixin", "Clean Masked Area"),
            "ล้างพื้นที่ที่ระบาย",
        )
        self.assertEqual(
            QCoreApplication.translate("WorkspaceMixin", "Repair Brush (Alt+click to sample color)"),
            "แปรงซ่อมภาพ (Alt+คลิกเพื่อดูดสี)",
        )
        self.assertEqual(
            QCoreApplication.translate("CredentialsPage", "Testing {0}…").format("Gemini-3.5-Flash-Lite"),
            "กำลังทดสอบ Gemini-3.5-Flash-Lite…",
        )

    def test_correction_rule_controls_use_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(
            QCoreApplication.translate("TranslationContextPanel", "Remember this correction for this story"),
            "จำข้อแก้นี้สำหรับเรื่องนี้",
        )
        self.assertEqual(
            QCoreApplication.translate("TranslationRuleDialog", "Story notes"),
            "โน้ตเนื้อเรื่อง",
        )
        self.assertEqual(
            QCoreApplication.translate("LlmsPage", "General translation preferences (all stories):"),
            "แนวทางการแปลทั่วไป (ทุกเรื่อง):",
        )

    def test_search_result_position_uses_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(
            QCoreApplication.translate("SearchReplacePanel", "Result {0} of {1}").format(2, 90),
            "ผลลัพธ์ที่ 2 จาก 90",
        )


if __name__ == "__main__":
    unittest.main()
