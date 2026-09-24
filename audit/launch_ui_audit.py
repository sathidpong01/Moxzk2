"""Launch the real application with isolated QSettings for manual UI auditing."""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from PySide6.QtCore import QSettings

settings_dir = ROOT / "audit" / "ui_flow" / "settings"
settings_dir.mkdir(parents=True, exist_ok=True)
QSettings.setDefaultFormat(QSettings.IniFormat)
QSettings.setPath(QSettings.IniFormat, QSettings.UserScope, str(settings_dir))
QSettings.setPath(QSettings.IniFormat, QSettings.SystemScope, str(settings_dir))
settings = QSettings("Moxzk", "Moxzk")
if not settings.contains("language"):
    settings.setValue("language", "English")
    settings.setValue("export/project_autosave_enabled", False)
    settings.sync()

import moxzk
moxzk.main()
