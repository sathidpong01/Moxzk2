import os
from types import SimpleNamespace
from unittest.mock import Mock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6 import QtWidgets

from app.ui.settings.settings_ui import SettingsPageUI
from app.ui.translation_context_panel import TranslationContextPanel


def test_visible_provider_selection_is_used_by_translation_config(monkeypatch):
    from app.ui.settings.settings_page import SettingsPage
    from modules.translation.config import TranslationConfig

    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    page = SettingsPage()
    try:
        ui = page.ui
        ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Gemini"))
        assert page.get_tool_selection("translator") == "Gemini-3.8-Flash"
        ui.credential_widgets["Google Gemini_api_key"].setText("synthetic-key")
        config = TranslationConfig.from_settings(page)
        assert config.translator_key == "Gemini-3.8-Flash"
        from modules.translation.factory import TranslationFactory
        from modules.translation.llm.gemini import GeminiTranslation
        post = Mock(return_value=Mock(status_code=200, headers={}, json=Mock(return_value={
            "candidates": [{"finishReason": "STOP", "content": {"parts": [{"text": "OK"}]}}],
        })))
        monkeypatch.setattr("modules.translation.llm.gemini.requests.post", post)
        engine = TranslationFactory.create_engine_from_config(config)
        assert isinstance(engine, GeminiTranslation)
        assert engine._perform_translation("Reply OK", "", None) == "OK"
        assert post.call_args.args[0] == "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash:generateContent"
        ui.gemini_model_combo.setCurrentText("Gemini-3.5-Flash-Lite")
        assert page.get_tool_selection("translator") == "Gemini-3.5-Flash-Lite"
        ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Ollama"))
        assert page.get_tool_selection("translator") == "Ollama"
    finally:
        page.deleteLater()
        app.processEvents()


def test_provider_fields_and_model_selection_survive_switching():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    ui = SettingsPageUI()
    assert ui.stacked_widget.currentWidget() is ui.llms_page
    assert ui.llms_page.get_ollama_settings()["mode"] == "cloud"
    ui.llms_page.ollama_api_key_input.setText("test-key")
    ui.llms_page.ollama_show_key.setChecked(True)
    assert ui.llms_page.ollama_api_key_input.echoMode() == QtWidgets.QLineEdit.Normal
    ui.llms_page.ollama_show_key.setChecked(False)
    assert ui.llms_page.ollama_api_key_input.echoMode() == QtWidgets.QLineEdit.Password
    gemini_key = ui.credential_widgets["Google Gemini_api_key"]
    ui.credentials_page.key_visibility_controls["Google Gemini"].setChecked(True)
    assert gemini_key.echoMode() == QtWidgets.QLineEdit.Normal
    assert ui.llms_page.ollama_api_key_input.echoMode() == QtWidgets.QLineEdit.Password
    custom_key = ui.credential_widgets["Custom_api_key"]
    assert custom_key.echoMode() == QtWidgets.QLineEdit.Password
    ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Gemini"))
    ui.gemini_model_combo.setCurrentText("Gemini-3.5-Flash-Lite")
    assert not ui.credentials_page.provider_sections["Google Gemini"].isHidden()
    assert ui.llms_page.ollama_group.isHidden()
    ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Ollama"))
    assert ui.translator_combo.currentText() == "Ollama"
    assert ui.llms_page.ollama_api_key_input.text() == "test-key"
    ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Gemini"))
    assert ui.translator_combo.currentText() == "Gemini-3.5-Flash-Lite"
    ui.deleteLater()
    app.processEvents()


def test_story_panel_uses_same_project_controls_and_preserves_local_mode():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    ui = SettingsPageUI()
    ui.llms_page.load_ollama_settings({"mode": "local", "model": "existing"})
    panel = TranslationContextPanel(ui.llms_page)
    assert panel.glossary is ui.llms_page.project_glossary
    assert panel.story_rules is ui.extra_context
    panel.story_notes.setPlainText("Existing story")
    assert ui.llms_page.project_memory.toPlainText() == "Existing story"
    assert ui.llms_page.get_ollama_settings()["mode"] == "local"
    panel.deleteLater()
    ui.deleteLater()
    app.processEvents()


def test_connection_test_is_explicit_and_results_become_stale(monkeypatch):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    ui = SettingsPageUI()
    page = ui.llms_page
    client = Mock()
    client.chat.return_value = {"message": {"content": "OK"}}
    factory = Mock(return_value=client)
    monkeypatch.setattr("modules.translation.llm.ollama_provider.create_client", factory)
    monkeypatch.setattr("PySide6.QtCore.QThreadPool.globalInstance", lambda: SimpleNamespace(start=lambda worker: worker.run()))
    page.ollama_api_key_input.setText("synthetic")
    page.ollama_model_combo.setCurrentText("test-model")
    factory.assert_not_called()
    page.test_ollama_connection()
    assert "passed" in page.ollama_test_status.text()
    assert page.ollama_test_button.isEnabled()
    old_generation = page._test_generation
    page.ollama_model_combo.setCurrentText("another-model")
    page._on_test_result((old_generation, ""))
    assert "Not tested" in page.ollama_test_status.text()
    client.chat.side_effect = ConnectionError("synthetic secret must not be displayed")
    page.test_ollama_connection()
    assert "Cannot connect" in page.ollama_test_status.text()
    assert "secret" not in page.ollama_test_status.text()
    assert page.ollama_test_button.isEnabled()
    ui.deleteLater()
    app.processEvents()


def test_workspace_context_shortcut_and_shared_dirty_state(monkeypatch, tmp_path):
    from PySide6 import QtCore
    from controller import Moxzk
    from app.controllers import projects
    from app.ui.settings import settings_page
    from app.ui.settings.llms_page import LlmsPage

    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    settings = QtCore.QSettings(str(tmp_path / "settings.ini"), QtCore.QSettings.IniFormat)
    monkeypatch.setattr(projects, "QSettings", lambda *_: settings)
    monkeypatch.setattr(settings_page, "QSettings", lambda *_: settings)
    monkeypatch.setattr(settings_page.SettingsPage, "save_settings", lambda *_: None)
    monkeypatch.setattr(LlmsPage, "refresh_ollama_models", lambda *_: None)
    from PySide6.QtGui import QFontDatabase
    from pathlib import Path
    for name in ("segoeui.ttf", "LeelawUI.ttf"):
        path = Path("C:/Windows/Fonts") / name
        if path.exists():
            QFontDatabase.addApplicationFont(str(path))
    window = Moxzk()
    try:
        window.image_files = [str(tmp_path / "synthetic.png")]
        ui = window.settings_page.ui
        ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Gemini"))
        assert window.settings_page.get_tool_selection("translator") == "Gemini-3.8-Flash"
        assert window.ollama_model_toolbar_combo.currentText() == "Gemini-3.8-Flash"
        ui.gemini_model_combo.setCurrentText("Gemini-3.5-Flash-Lite")
        assert window.ollama_model_toolbar_combo.currentText() == "Gemini-3.5-Flash-Lite"
        ui.provider_combo.setCurrentIndex(ui.provider_combo.findData("Ollama"))
        window.show_main_page()
        window.resize(1366, 768)
        window.show()
        app.processEvents()
        assert window.width() <= 1366
        window.resize(1920, 1080)
        app.processEvents()
        assert window.translate_button.width() <= window.translate_button.sizeHint().width() + 8
        toolbar = window.findChild(QtWidgets.QToolBar, "workspaceToolbar")
        assert toolbar is not None
        assert window.translate_button.geometry().center().y() == window.manual_radio.geometry().center().y()
        assert window.translate_button.isVisible()
        assert toolbar.width() - window.batch_report_button.geometry().right() <= 32
        assert window.translate_button.geometry().left() > toolbar.width() // 2
        assert window.hbutton_group.isVisible()
        probe = QtWidgets.QPushButton("Overflow probe")
        probe.setMinimumWidth(400)
        called = []
        probe.clicked.connect(lambda: called.append(True))
        toolbar.addWidget(probe)
        window.resize(1366, 768)
        app.processEvents()
        assert not probe.isVisible()
        window._populate_toolbar_overflow()
        extension = toolbar.findChild(QtWidgets.QToolButton, "qt_toolbar_ext_button")
        probe_action = next(action for action in extension.menu().actions() if action.text() == "Overflow probe")
        probe_action.trigger()
        assert called == [True]
        toolbar.removeAction(toolbar.actions()[-1])
        window.resize(1920, 1080)
        app.processEvents()
        assert 0 <= (window.inspector_tabs.geometry().top()
                     - window.editor_tool_row.geometry().bottom()) <= 12
        tools_scroll = window.findChild(QtWidgets.QScrollArea, "workspaceToolsScroll")
        inspector = window.inspector_stack.parentWidget()
        splitter = inspector.parentWidget()
        splitter.setSizes([200, 1600, 80])
        app.processEvents()
        assert tools_scroll.widget().width() <= tools_scroll.viewport().width()
        for index in range(window.inspector_tabs.count()):
            from PySide6 import QtTest
            QtTest.QTest.mouseClick(window.inspector_tabs, QtCore.Qt.LeftButton,
                                  pos=window.inspector_tabs.tabRect(index).center())
            assert not window.inspector_tabs.tabIcon(index).isNull()
            assert window.inspector_stack.currentWidget() is window.inspector_panels[window.inspector_tabs.tabData(index)]
        window._open_story_context()
        assert window.inspector_stack.currentIndex() == window.inspector_stack.count() - 1
        assert window.inspector_tabs.currentIndex() == window.inspector_stack.currentIndex()
        window.context_panel.story_rules.setPlainText("Rules for this story")
        assert window.has_unsaved_changes()
        assert window.settings_page.get_llm_settings()["extra_context"] == "Rules for this story"
    finally:
        window.image_files = []
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        app.processEvents()
