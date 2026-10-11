import os
import unittest
from types import SimpleNamespace

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets

from app.ui.translation_context_panel import TranslationContextPanel


class TranslationContextPanelTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def setUp(self):
        self.settings = SimpleNamespace(
            extra_context=QtWidgets.QPlainTextEdit(),
            project_glossary=QtWidgets.QPlainTextEdit(),
            project_memory=QtWidgets.QPlainTextEdit(),
            auto_story_memory=QtWidgets.QPlainTextEdit(),
            auto_story_memory_enabled=QtWidgets.QCheckBox(),
            clear_auto_story_memory=QtWidgets.QPushButton(),
        )
        self.settings.clear_auto_story_memory.clicked.connect(
            self.settings.auto_story_memory.clear
        )
        self.panel = TranslationContextPanel(self.settings)

    def test_edits_sync_both_ways(self):
        self.panel.story_rules.setPlainText("A calls B นาย only in private")
        self.assertEqual(self.settings.extra_context.toPlainText(), "A calls B นาย only in private")
        self.panel.glossary.setPlainText("Sakura -> ซากุระ")
        self.panel.story_notes.setPlainText("Sakura is the protagonist")
        self.panel.auto_memory.setPlainText("Met her brother")
        self.panel.auto_enabled.setChecked(True)

        self.assertEqual(self.settings.project_glossary.toPlainText(), "Sakura -> ซากุระ")
        self.assertEqual(self.settings.project_memory.toPlainText(), "Sakura is the protagonist")
        self.assertEqual(self.settings.auto_story_memory.toPlainText(), "Met her brother")
        self.assertTrue(self.settings.auto_story_memory_enabled.isChecked())

        self.settings.project_glossary.setPlainText("Hana -> ฮานะ")
        self.settings.project_memory.setPlainText("Hana is her friend")
        self.settings.auto_story_memory_enabled.setChecked(False)
        self.assertEqual(self.panel.glossary.toPlainText(), "Hana -> ฮานะ")
        self.assertEqual(self.panel.story_notes.toPlainText(), "Hana is her friend")
        self.assertFalse(self.panel.auto_enabled.isChecked())

    def test_clear_and_validation_use_existing_settings_controls(self):
        self.panel.glossary.setPlainText("bad glossary line")
        self.assertIn("Glossary line", self.panel.glossary_status.text())
        self.panel.glossary.setPlainText("Sakura -> ซากุระ")
        self.assertEqual(self.panel.glossary_status.text(), "")

        self.panel.auto_memory.setPlainText("Old memory")
        self.panel.clear_memory.click()
        self.assertEqual(self.settings.auto_story_memory.toPlainText(), "")
        self.assertEqual(self.panel.auto_memory.toPlainText(), "")


if __name__ == "__main__":
    unittest.main()
