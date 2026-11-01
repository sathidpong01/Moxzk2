import os
import time
from types import SimpleNamespace
from unittest.mock import Mock

os.environ.setdefault('QT_QPA_PLATFORM', 'offscreen')
from PySide6 import QtWidgets

from app.ui.settings.settings_page import SettingsPage
from modules.ocr.xiaomi import runtime
from modules.utils.pipeline_config import validate_ocr


def pump_until(app, condition):
    deadline = time.monotonic() + 10
    while not condition():
        assert time.monotonic() < deadline
        app.processEvents()
        time.sleep(0.01)


def test_missing_model_guides_to_settings_before_starting_pipeline(monkeypatch):
    settings = SimpleNamespace(ui=SimpleNamespace(tr=lambda s: s),
                               get_all_settings=lambda: {'tools': {'ocr': 'Xiaomi-OCR-0'}})
    monkeypatch.setattr(runtime, 'is_installed', lambda: False)
    message = Mock()
    monkeypatch.setattr('modules.utils.pipeline_config.Messages.show_xiaomi_not_installed_error', message)
    main = SimpleNamespace(settings_page=settings)
    assert not validate_ocr(main)
    message.assert_called_once_with(main)


def test_install_button_cancel_retry_and_ready_status(monkeypatch):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    state = {'ready': False, 'retry': False}
    monkeypatch.setattr(runtime, 'is_installed', lambda: state['ready'])
    def install(**kwargs):
        kwargs['phase']('Downloading Xiaomi files...')
        kwargs['progress'](50, 100)
        if not state['retry']:
            assert kwargs['cancel'].wait(5)
            raise InterruptedError('cancelled')
        state['ready'] = True
    monkeypatch.setattr(runtime, 'install', install)
    monkeypatch.setattr('modules.ocr.factory.OCRFactory.clear_cache', lambda: None)
    page = SettingsPage()
    try:
        index = page.ui.ocr_combo.findData('Xiaomi-OCR-0')
        assert index >= 0
        page.ui.ocr_combo.setCurrentIndex(index)
        assert page.get_tool_selection('ocr') == 'Xiaomi-OCR-0'
        assert not page.ui.tools_page.xiaomi_widget.isHidden()
        page.install_xiaomi()
        assert not page.ui.tools_page.xiaomi_install_button.isEnabled()
        assert not page.cancel_xiaomi_installation()
        pump_until(app, lambda: page._xiaomi_worker is None)
        assert page.ui.tools_page.xiaomi_install_button.isEnabled()
        state['retry'] = True
        page.install_xiaomi()
        pump_until(app, lambda: page._xiaomi_worker is None)
        assert page.ui.tools_page.xiaomi_status_label.text() == page.tr(
            'Ready for offline OCR. Xiaomi always uses an NVIDIA GPU with BF16 support.')
        assert not page.ui.tools_page.xiaomi_install_button.isEnabled()
        assert page.cancel_xiaomi_installation()
    finally:
        assert page._xiaomi_worker is None
        page.deleteLater()
        app.processEvents()
