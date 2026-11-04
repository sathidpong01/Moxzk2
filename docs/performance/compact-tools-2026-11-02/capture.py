"""Reproduce native layout evidence with synthetic text and isolated preferences.

Run from the repository root with .venv/Scripts/python.exe; no AI requests.
--baseline reads the pinned pre-change Python/QSS from Git without editing it.
"""
import argparse
import importlib.abc
import importlib.util
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys

parser = argparse.ArgumentParser()
parser.add_argument("--language", choices=("en", "th"), default="en")
parser.add_argument("--theme", choices=("dark", "light"), default="dark")
parser.add_argument("--scale", default="1")
parser.add_argument("--baseline", action="store_true")
parser.add_argument("--output", type=Path, default=Path(__file__).parent)
args = parser.parse_args()
baseline = "3649c5b3bb243c8b1cee140a45015809a0c2bf08"
root = Path(__file__).resolve().parents[3]
os.chdir(root)
os.environ["QT_QPA_PLATFORM"] = "offscreen"
os.environ["QT_SCALE_FACTOR"] = args.scale
sys.path[:0] = [str(root), str(root / "tests")]
runpy.run_path(str(root / "tests/conftest.py"))

if args.baseline:
    class OriginalCode(importlib.abc.MetaPathFinder, importlib.abc.Loader):
        files = {
            path.removesuffix(".py").replace("/", "."): path
            for path in subprocess.check_output(
                ["git", "diff", "--name-only", baseline, "--", "app", "controller.py"], text=True
            ).splitlines() if path.endswith(".py")
        }

        def find_spec(self, fullname, path=None, target=None):
            if fullname in self.files:
                return importlib.util.spec_from_loader(fullname, self, origin=str(root / self.files[fullname]))

        def create_module(self, spec):
            return None

        def exec_module(self, module):
            path = self.files[module.__name__]
            source = subprocess.check_output(["git", "show", baseline + ":" + path])
            module.__file__ = str(root / path)
            exec(compile(source, module.__file__, "exec"), module.__dict__)

    sys.meta_path.insert(0, OriginalCode())

import pytest
from PySide6 import QtCore, QtGui, QtWidgets
from test_text_group_tools import text_window, select
from moxzk import load_translation
from app.ui.dayu_widgets import dayu_theme
from app.ui.dayu_widgets.theme import QssTemplate

app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
if args.language == "th":
    load_translation(app, "ภาษาไทย")
if args.baseline:
    dayu_theme.default_qss = QssTemplate(subprocess.check_output(
        ["git", "show", baseline + ":resources/static/main.qss"], text=True))
monkeypatch = pytest.MonkeyPatch()
fixture = text_window.__wrapped__(monkeypatch)
window, items, _stack = next(fixture)
output = args.output.resolve()
output.mkdir(parents=True, exist_ok=True)
label = ("baseline-" if args.baseline else "native-") + f"{args.language}-{args.theme}-{args.scale}"

try:
    window.apply_theme(window.settings_page.ui.tr("Light") if args.theme == "light" else "Dark")
    window.resize(1366, 768)
    window.image_viewer.fitInView()
    select(window, items[:1])
    window.ocr_review_panel.show_review([(0, "Original OCR", "Corrected OCR"),
                                          (1, "Another line", "Another line")], [])
    window.ocr_review_panel.results.setCurrentItem(window.ocr_review_panel.results.topLevelItem(0))
    panel = window.context_panel
    panel.story_rules.setPlainText("Keep character names consistent. / คงชื่อตัวละครให้เหมือนกัน")
    panel.glossary.setPlainText("Sakura -> ซากุระ # character")
    panel.story_notes.setPlainText("A and B are friends. / A กับ B เป็นเพื่อนกัน")
    panel.set_auto_memory("Sample source-backed memory. / ตัวอย่างความจำจากต้นฉบับ")
    dimensions = {}
    for key in ("tools", "ocr", "story"):
        window.inspector_stack.setCurrentWidget(window.inspector_panels[key])
        app.processEvents()
        if not args.baseline:
            window.floating_text_toolbar.sync()
        window.grab().save(str(output / f"{label}-{key}.png"))
        dimensions[key] = {
            "window": [window.width(), window.height()],
            "dock": [window._inspector_frame.width(), window._inspector_frame.height()],
            "dock_minimum": window._inspector_frame.minimumWidth(),
            "viewport": [window.image_viewer.viewport().width(), window.image_viewer.viewport().height()],
            "active_labels": [window.inspector_tabs.tabText(i) for i in range(5)],
            "properties_scroll_maximum": window._tools_scroll.verticalScrollBar().maximum(),
        }
    if not args.baseline:
        window.image_viewer.zoom_control.grab().save(str(output / f"{label}-zoom.png"))
        panel.manual_toggle.setChecked(False)
        app.processEvents()
        window.grab().save(str(output / f"{label}-memory.png"))
        window.inspector_stack.setCurrentWidget(window.inspector_panels["tools"])
        app.processEvents()

        def capture_popup():
            popup = app.activePopupWidget()
            popup.grab().save(str(output / f"{label}-{popup_name}.png"))
            popup.close()

        for popup_name, button in (("outline", window.outline_popup_button),
                                   ("spacing", window.spacing_popup_button)):
            QtCore.QTimer.singleShot(0, capture_popup)
            button.click()
        inventory = {}

        def inspect_controls(owner, name):
            icons = [button for button in owner.findChildren(QtWidgets.QAbstractButton)
                     if button.isVisible() and not button.text() and not button.icon().isNull()]
            inventory[name] = {"visible_icon_buttons": len(icons), "missing_help": [
                {"class": type(button).__name__, "name": button.objectName(),
                 "parent": type(button.parent()).__name__}
                for button in icons if not button.toolTip() or not button.accessibleName()]}

        for key, surface in window.inspector_panels.items():
            window.inspector_stack.setCurrentWidget(surface)
            app.processEvents()
            inspect_controls(window, "workspace/" + key)
        window.settings_dialog.show()
        pages = window.settings_page.ui.stacked_widget
        for index in range(pages.count()):
            pages.setCurrentIndex(index)
            app.processEvents()
            inspect_controls(window.settings_dialog, "settings/" + str(index))
        window.settings_dialog.close()
        (output / f"{label}-help.json").write_text(json.dumps(inventory, indent=2), encoding="utf-8")
    (output / f"{label}.json").write_text(json.dumps({
        "qt": QtCore.qVersion(), "platform": app.platformName(),
        "device_pixel_ratio": window.devicePixelRatioF(), "font_families": QtGui.QFontDatabase.families(),
        "git_head": subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip(),
        "source": baseline if args.baseline else "working tree",
        "kind": "Geometry only; synthetic project, no provider or timing benchmark", "panels": dimensions,
    }, ensure_ascii=False, indent=2), encoding="utf-8")
finally:
    try:
        next(fixture)
    except StopIteration:
        pass
    monkeypatch.undo()
