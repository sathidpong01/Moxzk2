import unittest
from pathlib import Path

from PySide6.QtCore import QCoreApplication, QTranslator
from PySide6.QtWidgets import QApplication, QDialogButtonBox
from moxzk import load_translation


class ThaiQtTranslationTests(unittest.TestCase):
    def test_manual_workflow_status_uses_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(QCoreApplication.translate("Moxzk", "Current page"), "หน้าปัจจุบัน")
        self.assertEqual(QCoreApplication.translate("Moxzk", "Draw or generate a mask first."), "ระบายหรือสร้างมาสก์ก่อน")
        self.assertEqual(QCoreApplication.translate("OCRReviewController", "Translate pending source text: {count}").format(count=2),
                         "แปลข้อความต้นฉบับที่รออยู่: 2 รายการ")
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])
        cls.existing_translators = set(cls.app.findChildren(QTranslator))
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

    @classmethod
    def tearDownClass(cls):
        for translator in cls.app.findChildren(QTranslator):
            if translator not in cls.existing_translators:
                cls.app.removeTranslator(translator)
                translator.deleteLater()

    def test_compact_controls_use_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(QCoreApplication.translate("WorkspaceMixin", "Properties"), "คุณสมบัติ")
        self.assertEqual(QCoreApplication.translate("FloatingTextToolbar", "Text alignment"), "การจัดแนวข้อความ")
        self.assertEqual(QCoreApplication.translate("TextTools", "Text style"), "ชุดรูปแบบข้อความ")
        self.assertEqual(QCoreApplication.translate("ShortcutDefinitions", "Zoom In"), "เพิ่มการซูม")
        self.assertEqual(QCoreApplication.translate("ZoomControl", "Zoom percentage"), "อัตราซูม (%)")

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

    def test_ocr_review_highlight_instructions_use_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(
            QCoreApplication.translate("OCRReviewPanel", "Different OCR"),
            "OCR ต่างกัน",
        )
        self.assertEqual(
            QCoreApplication.translate("OCRReviewController", "Highlighted on image. Review before accepting."),
            "ไฮไลต์ตำแหน่งบนภาพแล้ว ตรวจสอบก่อนยอมรับ",
        )
        self.assertEqual(
            QCoreApplication.translate("OCRReviewController", "Create missing translation box"),
            "สร้างกรอบคำแปลที่หายไป",
        )
        self.assertEqual(
            QCoreApplication.translate("OCRReviewController", "Translate and create box"),
            "แปลและสร้างกรอบคำแปล",
        )

    def test_project_replacement_warning_uses_thai(self):
        load_translation(self.app, "ภาษาไทย")
        self.assertEqual(
            QCoreApplication.translate("Moxzk", "Discard unsaved changes and continue?"),
            "ละทิ้งการเปลี่ยนแปลงที่ยังไม่ได้บันทึกแล้วทำต่อหรือไม่?",
        )
        self.assertEqual(
            QCoreApplication.translate("Moxzk", "Discard and continue"),
            "ละทิ้งแล้วทำต่อ",
        )


if __name__ == "__main__":
    unittest.main()
