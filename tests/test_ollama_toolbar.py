import os
import unittest
from types import SimpleNamespace
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets

from controller import Moxzk


class OllamaToolbarTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])

    def make_owner(self):
        settings_combo = QtWidgets.QComboBox()
        settings_combo.setEditable(True)
        settings_combo.addItems(["qwen3.5:cloud", "gemma3:cloud"])
        toolbar_combo = QtWidgets.QComboBox()
        owner = SimpleNamespace(
            settings_page=SimpleNamespace(
                ui=SimpleNamespace(
                    llms_page=SimpleNamespace(ollama_model_combo=settings_combo)
                )
            ),
            ollama_model_toolbar_combo=toolbar_combo,
        )
        return owner, settings_combo, toolbar_combo

    def test_toolbar_mirrors_settings_model_list(self):
        owner, _settings_combo, toolbar_combo = self.make_owner()

        Moxzk._sync_ollama_model_toolbar(owner, "gemma3:cloud")

        self.assertEqual(
            [toolbar_combo.itemText(i) for i in range(toolbar_combo.count())],
            ["qwen3.5:cloud", "gemma3:cloud"],
        )
        self.assertEqual(toolbar_combo.currentText(), "gemma3:cloud")

    def test_toolbar_selection_updates_settings_model(self):
        owner, settings_combo, _toolbar_combo = self.make_owner()

        with patch("controller.QtCore.QSettings"):
            Moxzk._set_ollama_model_from_toolbar(owner, "gemma3:cloud")

        self.assertEqual(settings_combo.currentText(), "gemma3:cloud")


if __name__ == "__main__":
    unittest.main()
