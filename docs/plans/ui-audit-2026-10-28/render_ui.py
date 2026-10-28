"""Render current UI with synthetic content and isolated preferences; no inference."""
import json
import os
from pathlib import Path
import sys
import tempfile
from contextlib import ExitStack
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

import numpy as np
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.dayu_widgets import dayu_theme
from app.ui.settings.llms_page import LlmsPage
from app.ui.unsaved_changes_dialog import UnsavedChangesDialog
from app.ui.emotion_font_dialog import EmotionFontDialog
from app.ui.export_chapters_dialog import ExportChaptersDialog, ExportChapterRow
from app.ui.translation_rule_dialog import TranslationRuleDialog
from app.ui.clean_preview import CleanPreviewDialog
from controller import Moxzk


def main():
    output = Path(__file__).parent / os.environ.get("MOXZK_RENDER_OUTPUT", "renders-after")
    output.mkdir(exist_ok=True)
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    for filename in ("segoeui.ttf", "LeelawUI.ttf"):
        font = Path("C:/Windows/Fonts") / filename
        if font.exists():
            QtGui.QFontDatabase.addApplicationFont(str(font))
    dayu_theme.apply(app)
    if os.environ.get("MOXZK_THAI_RENDER"):
        from moxzk import load_translation
        load_translation(app, "ภาษาไทย")
    manifest = []

    def capture(name, widget):
        if os.environ.get("MOXZK_NATIVE_RENDER"):
            widget.setAttribute(QtCore.Qt.WA_DontShowOnScreen, True)
        widget.show()
        app.processEvents()
        if name == "02-workspace-0":
            scroll = widget.findChild(QtWidgets.QScrollArea, "workspaceToolsScroll")
            assert scroll.widget().width() <= scroll.viewport().width(), (scroll.widget().width(), scroll.viewport().width())
        assert widget.grab().save(str(output / f"{name}.png"))
        manifest.append({"name": name, "width": widget.width(), "height": widget.height()})

    with tempfile.TemporaryDirectory(prefix="moxzk-ui-audit-") as temporary:
        QtCore.QSettings.setDefaultFormat(QtCore.QSettings.IniFormat)
        QtCore.QSettings.setPath(QtCore.QSettings.IniFormat, QtCore.QSettings.UserScope, temporary)
        QtCore.QSettings.setPath(QtCore.QSettings.IniFormat, QtCore.QSettings.SystemScope, temporary)
        isolated = QtCore.QSettings(str(Path(temporary) / "settings.ini"), QtCore.QSettings.IniFormat)
        with ExitStack() as patches:
            for target in ("app.controllers.projects.QSettings", "app.ui.settings.settings_page.QSettings"):
                patches.enter_context(patch(target, lambda *_: isolated))
            patches.enter_context(patch("keyring.get_password", return_value=""))
            patches.enter_context(patch.object(LlmsPage, "refresh_ollama_models", lambda *_: None))
            patches.enter_context(patch("app.ui.settings.settings_page.SettingsPage.save_settings", lambda *_: None))
            patches.enter_context(patch("app.controllers.projects.ProjectController.get_recent_projects", return_value=[]))
            window = Moxzk()
            try:
                window.resize(1920, 1080) if os.environ.get("MOXZK_FULLSCREEN_LAYOUT") else window.resize(1440, 900)
                capture("01-home", window)
                image = np.full((1200, 800, 3), 235, dtype=np.uint8)
                image[180:400, 120:680] = 255
                path = str(Path(temporary) / "synthetic-page.png")
                window.image_files = [path]
                window.curr_img_idx = 0
                window.image_data[path] = image
                window.page_list.addItem("1 — Synthetic page")
                window.show_main_page()
                window.central_stack.setCurrentWidget(window.image_viewer)
                window.image_viewer.display_image_array(image)
                for index in range(window.inspector_stack.count()):
                    window.inspector_stack.setCurrentIndex(index)
                    capture(f"02-workspace-{index}", window)
                window.resize(1366, 768) if os.environ.get("MOXZK_FULLSCREEN_LAYOUT") else window.resize(1100, 720)
                capture("03-workspace-small", window)
                dialog = window.settings_dialog
                dialog.resize(1000, 720)
                for index in range(window.settings_page.ui.stacked_widget.count()):
                    ui = window.settings_page.ui
                    ui.on_nav_clicked(index, ui.nav_cards[index])
                    capture(f"04-settings-{index}", dialog)
                dialog.hide()
                dialogs = [
                    ("05-unsaved", UnsavedChangesDialog(window)),
                    ("06-fonts", EmotionFontDialog("Segoe UI", window)),
                    ("07-correction", TranslationRuleDialog("Source", "Before", "After", ("note", "A calls B by name."), "", window)),
                    ("08-export", ExportChaptersDialog([ExportChapterRow(0, path, "page.png", "Chapter 1")], temporary, ".png", lambda *args: "page.png", window)),
                    ("09-clean-preview", CleanPreviewDialog(image, [], [], window)),
                ]
                for name, widget in dialogs:
                    capture(name, widget)
                    widget.hide()
                window.apply_theme(window.settings_page.ui.tr("Light"))
                capture("10-light-workspace", window)
            finally:
                window.image_files = []
                window._skip_close_prompt = True
                window.close()
                window.deleteLater()
                app.processEvents()
    (output / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(f"Saved {len(manifest)} current-state renders to {output}")


if __name__ == "__main__":
    main()
