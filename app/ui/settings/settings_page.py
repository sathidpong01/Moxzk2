import os, shutil
import logging
from dataclasses import asdict, is_dataclass
import keyring

from PySide6 import QtWidgets, QtGui, QtCore
from PySide6.QtCore import Signal, QSettings
from PySide6.QtGui import QFont, QFontDatabase

from app.shortcuts import get_default_shortcuts
from .settings_ui import SettingsPageUI
from modules.utils.device import is_gpu_available, can_install_nvidia_runtime
from modules.utils.paths import get_user_data_dir, get_default_project_autosave_dir

OLLAMA_KEYRING_SERVICE = "Moxzk.Ollama"
OLLAMA_KEYRING_USERNAME = "api_key"


logger = logging.getLogger(__name__)


class _GpuRuntimeWorker(QtCore.QThread):
    progress = Signal(int)
    succeeded = Signal()
    failed = Signal(str)

    def __init__(self, parent=None):
        super().__init__(parent)
        from threading import Event
        self._cancel = Event()

    def cancel(self):
        self._cancel.set()

    def run(self):
        from modules.utils.gpu_runtime import install_nvidia_runtime

        try:
            install_nvidia_runtime(
                progress=lambda received, total: self.progress.emit(min(100, int(received * 100 / total))),
                cancel=self._cancel,
            )
            self.succeeded.emit()
        except Exception as exc:
            self.failed.emit(str(exc))


class _XiaomiInstallWorker(QtCore.QThread):
    progress = Signal(int)
    phase = Signal(str)
    succeeded = Signal()
    failed = Signal(str)

    def __init__(self, parent=None):
        super().__init__(parent)
        from threading import Event
        self._cancel = Event()
        self._percent = -1

    def cancel(self):
        self._cancel.set()

    def _progress(self, received, total):
        percent = min(100, received * 100 // total)
        if percent != self._percent:
            self._percent = percent
            self.progress.emit(percent)

    def run(self):
        from modules.ocr.xiaomi.runtime import install

        try:
            install(progress=self._progress, phase=self.phase.emit, cancel=self._cancel)
            self.succeeded.emit()
        except InterruptedError:
            self.failed.emit('')
        except Exception as exc:  # noqa: BLE001 - keep installation failures on the UI error path.
            self.failed.emit(str(exc))


class SettingsPage(QtWidgets.QWidget):
    theme_changed = Signal(str)
    font_imported = Signal(str)

    def __init__(self, parent=None):
        super(SettingsPage, self).__init__(parent)
        self._owner_window = parent

        self.ui = SettingsPageUI(self)
        self._loading_settings = False
        self._gpu_worker = None
        self._gpu_progress = None
        self._xiaomi_worker = None
        self._xiaomi_progress = None
        self._setup_connections()
        self._current_language = None  # Track current language for revert

        self.catalog = self.ui.catalog

        # Use the Settings UI directly; inner content is scrollable on the
        # right side (see settings_ui.py). This keeps the left navbar fixed.
        layout = QtWidgets.QVBoxLayout()
        layout.addWidget(self.ui)
        layout.setContentsMargins(0, 0, 0, 0)
        self.setLayout(layout)


    def _setup_connections(self):
        # Connect signals to slots
        self.ui.theme_combo.currentTextChanged.connect(self.on_theme_changed)
        self.ui.lang_combo.currentTextChanged.connect(self.on_language_changed)
        self.ui.translator_combo.currentTextChanged.connect(self._sync_extra_context_limit)
        self.ui.llms_page.ollama_vision_changed.connect(self._set_ollama_vision_support)
        self.ui.tools_page.oneocr_install_button.clicked.connect(self.install_windows_oneocr)
        self.ui.tools_page.xiaomi_install_button.clicked.connect(self.install_xiaomi)
        self.ui.use_gpu_checkbox.toggled.connect(self._on_gpu_toggled)
        self.ui.font_browser.sig_files_changed.connect(self.import_font)
        self.ui.shortcuts_page.shortcut_changed.connect(self.on_shortcut_changed)
        self._sync_extra_context_limit(self.ui.translator_combo.currentText())
        self._update_oneocr_status()
        self._update_xiaomi_status()

    def _update_xiaomi_status(self):
        from modules.ocr.xiaomi.runtime import is_installed

        ready = is_installed()
        self.ui.tools_page.xiaomi_status_label.setText(
            self.tr("Ready for offline OCR. Xiaomi always uses an NVIDIA GPU with BF16 support.") if ready else
            self.tr("Not installed. Requires 64-bit Windows and an NVIDIA GPU with BF16 support. First installation downloads about 4.6 GB and needs 12 GiB of free disk space.")
        )
        self.ui.tools_page.xiaomi_install_button.setEnabled(not ready and self._xiaomi_worker is None)

    def install_xiaomi(self):
        if self._xiaomi_worker is not None:
            return
        self.ui.tools_page.xiaomi_install_button.setEnabled(False)
        dialog = QtWidgets.QProgressDialog(self.tr("Checking downloaded files..."), self.tr("Cancel"), 0, 0, self)
        dialog.setWindowTitle(self.tr("Xiaomi-OCR-0 installation"))
        dialog.setWindowModality(QtCore.Qt.WindowModality.ApplicationModal)
        dialog.setMinimumDuration(0)
        dialog.setAutoClose(False)
        dialog.setAutoReset(False)
        self._xiaomi_progress = dialog
        worker = self._xiaomi_worker = _XiaomiInstallWorker(self)
        worker.progress.connect(self._xiaomi_install_progress)
        worker.phase.connect(self._xiaomi_install_phase)
        dialog.canceled.connect(worker.cancel)
        worker.succeeded.connect(self._xiaomi_install_succeeded)
        worker.failed.connect(self._xiaomi_install_failed)
        worker.finished.connect(self._xiaomi_install_finished)
        worker.finished.connect(worker.deleteLater)
        worker.start()

    def _xiaomi_install_phase(self, message):
        self._xiaomi_progress.setLabelText(self.tr(message))
        self._xiaomi_progress.setRange(0, 0)

    def _xiaomi_install_progress(self, percent):
        self._xiaomi_progress.setRange(0, 100)
        self._xiaomi_progress.setValue(percent)

    def _xiaomi_install_succeeded(self):
        from modules.ocr.factory import OCRFactory

        OCRFactory.clear_cache()
        self._xiaomi_progress.close()
        self._update_xiaomi_status()

    def _xiaomi_install_failed(self, message):
        self._xiaomi_progress.close()
        if message:
            QtWidgets.QMessageBox.warning(self, self.tr("Xiaomi-OCR-0 installation"), message)

    def _xiaomi_install_finished(self):
        self._xiaomi_worker = None
        self._xiaomi_progress.deleteLater()
        self._xiaomi_progress = None
        self._update_xiaomi_status()

    def cancel_xiaomi_installation(self):
        if self._xiaomi_worker is not None and self._xiaomi_worker.isRunning():
            self._xiaomi_worker.cancel()
            return False
        return True

    def _set_gpu_checkbox(self, checked: bool) -> None:
        with QtCore.QSignalBlocker(self.ui.use_gpu_checkbox):
            self.ui.use_gpu_checkbox.setChecked(checked)
        self.ui.use_gpu_checkbox.setEnabled(True)

    def _on_gpu_toggled(self, checked: bool) -> None:
        if not checked or self._loading_settings or is_gpu_available():
            return
        if not can_install_nvidia_runtime():
            self._set_gpu_checkbox(False)
            return
        answer = QtWidgets.QMessageBox.question(
            self,
            self.tr("NVIDIA GPU runtime"),
            self.tr("Download the NVIDIA runtime now? This requires about 1.1 GB of internet data and is needed only once."),
        )
        if answer != QtWidgets.QMessageBox.StandardButton.Yes:
            self._set_gpu_checkbox(False)
            return

        self.ui.use_gpu_checkbox.setEnabled(False)
        self._gpu_progress = QtWidgets.QProgressDialog(
            self.tr("Downloading NVIDIA runtime..."), self.tr("Cancel"), 0, 100, self
        )
        self._gpu_progress.setWindowModality(QtCore.Qt.WindowModality.WindowModal)
        self._gpu_progress.setMinimumDuration(0)
        self._gpu_progress.setAutoClose(False)
        self._gpu_worker = _GpuRuntimeWorker(self)
        self._gpu_worker.progress.connect(self._gpu_progress.setValue)
        self._gpu_progress.canceled.connect(self._gpu_worker.cancel)
        self._gpu_worker.succeeded.connect(self._on_gpu_runtime_installed)
        self._gpu_worker.failed.connect(self._on_gpu_runtime_failed)
        self._gpu_worker.finished.connect(self._gpu_worker.deleteLater)
        self._gpu_worker.start()

    def _on_gpu_runtime_installed(self) -> None:
        self._gpu_progress.close()
        if is_gpu_available():
            self._set_gpu_checkbox(True)
        else:
            self._set_gpu_checkbox(False)
            QtWidgets.QMessageBox.warning(self, self.tr("NVIDIA GPU runtime"), self.tr("The GPU runtime was installed but this GPU is not available. CPU mode remains active."))

    def _on_gpu_runtime_failed(self, message: str) -> None:
        self._gpu_progress.close()
        self._set_gpu_checkbox(False)
        if message != "GPU runtime download cancelled.":
            QtWidgets.QMessageBox.warning(self, self.tr("NVIDIA GPU runtime"), message)

    def _update_oneocr_status(self) -> None:
        from modules.ocr.oneocr_runtime import installed_version

        version = installed_version()
        if version:
            self.ui.tools_page.oneocr_status_label.setText(
                self.tr("Installed from Snipping Tool {0}").format(version)
            )
            self.ui.tools_page.oneocr_install_button.setText(
                self.tr("Update from Snipping Tool")
            )
        else:
            self.ui.tools_page.oneocr_status_label.setText(
                self.tr("Not installed; Windows 11 Snipping Tool is required.")
            )

    def install_windows_oneocr(self) -> None:
        from modules.ocr.oneocr_runtime import install_from_snipping_tool

        button = self.ui.tools_page.oneocr_install_button
        button.setEnabled(False)
        try:
            destination = install_from_snipping_tool()
            from modules.ocr.factory import OCRFactory

            OCRFactory._engines.clear()
            self._update_oneocr_status()
            QtWidgets.QMessageBox.information(
                self,
                self.tr("Windows OneOCR"),
                self.tr("Windows OneOCR was installed from Snipping Tool.\n{0}").format(destination),
            )
        except Exception as exc:
            QtWidgets.QMessageBox.warning(self, self.tr("Windows OneOCR"), str(exc))
        finally:
            button.setEnabled(True)

    def _sync_extra_context_limit(self, translator: str) -> None:
        normalized = self.ui.reverse_mappings.get(translator, translator)
        self.ui.llms_page.set_extra_context_unlimited(normalized in {"Custom", "Ollama"})
        if normalized != "Ollama":
            self.ui.image_checkbox.setEnabled(True)

    def _set_ollama_vision_support(self, supported: bool) -> None:
        translator = self.get_tool_selection("translator")
        if translator == "Ollama":
            self.ui.image_checkbox.setEnabled(supported)
            if not supported:
                self.ui.image_checkbox.setChecked(False)

    def on_theme_changed(self, theme: str):
        self.theme_changed.emit(theme)

    def get_language(self):
        return self.ui.lang_combo.currentText()
    
    def get_theme(self):
        return self.ui.theme_combo.currentText()

    def get_tool_selection(self, tool_type):
        tool_combos = {
            'translator': self.ui.translator_combo,
            'ocr': self.ui.ocr_combo,
            'inpainter': self.ui.inpainter_combo,
            'detector': self.ui.detector_combo
        }
        combo = tool_combos[tool_type]
        # Server catalog choices have a stable protocol ID in item data while
        # their visible labels may change at any time.
        return combo.currentData() or combo.currentText()

    def is_gpu_enabled(self):
        if not is_gpu_available():
            return False
        return self.ui.use_gpu_checkbox.isChecked()

    def get_llm_settings(self):
        ollama = self.ui.llms_page.get_ollama_settings()
        ollama.pop("api_key", None)
        return {
            'extra_context': self.ui.extra_context.toPlainText(),
            'general_translation_rules': self.ui.llms_page.general_translation_rules.toPlainText(),
            'project_glossary': self.ui.llms_page.project_glossary.toPlainText(),
            'project_memory': self.ui.llms_page.project_memory.toPlainText(),
            'auto_story_memory_enabled': self.ui.llms_page.auto_story_memory_enabled.isChecked(),
            'image_input_enabled': self.ui.image_checkbox.isChecked(),
            'continuity_enabled': self.ui.llms_page.continuity_enabled.isChecked(),
            'previous_context_pages': self.ui.llms_page.previous_context_pages.value(),
            'next_preview_pages': self.ui.llms_page.next_preview_pages.value(),
            'skip_empty_context_pages': self.ui.llms_page.skip_empty_context_pages.isChecked(),
            'skip_sfx_only_context_pages': self.ui.llms_page.skip_sfx_only_context_pages.isChecked(),
            'ollama': ollama,
        }

    def get_ollama_settings(self):
        values = self.ui.llms_page.get_ollama_settings()
        if not values.get("api_key"):
            try:
                values["api_key"] = keyring.get_password(
                    OLLAMA_KEYRING_SERVICE, OLLAMA_KEYRING_USERNAME
                ) or os.getenv("OLLAMA_API_KEY", "")
            except keyring.errors.KeyringError:
                values["api_key"] = os.getenv("OLLAMA_API_KEY", "")
        return values

    def get_export_settings(self):
        owner = self._owner_window or self.window()
        title_bar = getattr(owner, "title_bar", None)
        settings = QSettings("Moxzk", "Moxzk")
        settings.beginGroup('export')
        persisted_autosave_enabled = settings.value('project_autosave_enabled', False, type=bool)
        settings.endGroup()
        if title_bar is not None:
            autosave_enabled = bool(title_bar.autosave_switch.isChecked())
        else:
            autosave_enabled = bool(persisted_autosave_enabled)
        autosave_folder = self.ui.project_autosave_folder_input.text().strip()
        if not autosave_folder:
            autosave_folder = get_default_project_autosave_dir()
        settings = {
            'project_autosave_enabled': autosave_enabled,
            'project_autosave_interval_min': int(self.ui.project_autosave_interval_spinbox.value()),
            'project_autosave_folder': autosave_folder,
        }
        return settings

    def get_credentials(self, service: str = ""):
        save_keys = self.ui.save_keys_checkbox.isChecked()

        def _text_or_none(widget_key):
            w = self.ui.credential_widgets.get(widget_key)
            return w.text() if w is not None else None

        if service:
            normalized = self.ui.value_mappings.get(service, service)
            if normalized.startswith("Gemini-"):
                normalized = "Google Gemini"
            creds = {'save_key': save_keys}
            if normalized == "Custom":
                for field in ("api_key", "api_url", "model"):
                    creds[field] = _text_or_none(f"Custom_{field}")
            elif normalized == "Google Gemini":
                creds['api_key'] = _text_or_none("Google Gemini_api_key")

            return creds

        # no `service` passed → recurse over all known services
        return {s: self.get_credentials(s) for s in self.ui.credential_services}
        
    def get_hd_strategy_settings(self):
        strategy = self.ui.inpaint_strategy_combo.currentText()
        settings = {
            'strategy': strategy
        }

        if strategy == self.ui.tr("Resize"):
            settings['resize_limit'] = self.ui.resize_spinbox.value()
        elif strategy == self.ui.tr("Crop"):
            settings['crop_margin'] = self.ui.crop_margin_spinbox.value()
            settings['crop_trigger_size'] = self.ui.crop_trigger_spinbox.value()

        return settings
    
    def get_all_settings(self):
        llm_settings = self.get_llm_settings()
        for key in ('extra_context', 'project_glossary', 'project_memory', 'auto_story_memory_enabled'):
            llm_settings.pop(key, None)
        return {
            'language': self.get_language(),
            'theme': self.get_theme(),
            'tools': {
                'translator': self.get_tool_selection('translator'),
                'ocr': self.get_tool_selection('ocr'),
                'detector': self.get_tool_selection('detector'),
                'inpainter': self.get_tool_selection('inpainter'),
                'use_gpu': self.is_gpu_enabled(),
                'hd_strategy': self.get_hd_strategy_settings()
            },
            'llm': llm_settings,
            'export': self.get_export_settings(),
            'shortcuts': self.ui.shortcuts_page.get_shortcuts(),
            'credentials': self.get_credentials(),
            'save_keys': self.ui.save_keys_checkbox.isChecked(),
        }

    def on_shortcut_changed(self, shortcut_id: str, sequence: str) -> None:
        if self._loading_settings:
            return

        settings = QSettings("Moxzk", "Moxzk")
        settings.beginGroup("shortcuts")
        settings.setValue(shortcut_id, sequence)
        settings.endGroup()

        owner = self._owner_window or self.window()
        shortcut_ctrl = getattr(owner, "shortcut_ctrl", None)
        if shortcut_ctrl is not None:
            shortcut_ctrl.apply_shortcuts()

    def import_font(self, file_paths: list[str]):

        file_paths = [f for f in file_paths 
                      if f.lower().endswith((".ttf", ".ttc", ".otf", ".woff", ".woff2"))]
        
        # Determine user font directory
        user_font_dir = os.path.join(get_user_data_dir(), "fonts")

        if not os.path.exists(user_font_dir):
            os.makedirs(user_font_dir, exist_ok=True)

        if file_paths:
            loaded_families = []
            for src in file_paths:
                dst = os.path.join(user_font_dir, os.path.basename(src))
                if os.path.normcase(src) != os.path.normcase(dst):
                    shutil.copy(src, dst)
                font_family = self.add_font_family(dst)
                if font_family:
                    loaded_families.append(font_family)

            if loaded_families:
                self.font_imported.emit(loaded_families[0])

    def select_color(self, outline = False):
        default_color = QtGui.QColor('#000000') if not outline else QtGui.QColor('#FFFFFF')
        color_dialog = QtWidgets.QColorDialog()
        color_dialog.setCurrentColor(default_color)
        
        if color_dialog.exec() == QtWidgets.QDialog.Accepted:
            color = color_dialog.selectedColor()
            if color.isValid():
                button = self.ui.color_button if not outline else self.ui.outline_color_button
                button.setStyleSheet(
                    f"background-color: {color.name()}; border: none; border-radius: 5px;"
                )
                button.setProperty('selected_color', color.name())

    # With the mappings, settings are saved with English values and loaded in the selected language
    def save_settings(self):
        settings = QSettings("Moxzk", "Moxzk")
        all_settings = self.get_all_settings()

        def process_group(group_key, group_value, settings_obj: QSettings):
            """Helper function to process a group and its nested values."""
            if is_dataclass(group_value):
                group_value = asdict(group_value)
            if isinstance(group_value, dict):
                settings_obj.beginGroup(group_key)
                for sub_key, sub_value in group_value.items():
                    process_group(sub_key, sub_value, settings_obj)
                settings_obj.endGroup()
            else:
                # Convert value to English using mappings if available
                mapped_value = self.ui.value_mappings.get(group_value, group_value)
                settings_obj.setValue(group_key, mapped_value)

        for key, value in all_settings.items():
            if key in {"credentials", "save_keys"}:
                continue
            process_group(key, value, settings)

        # Remove deprecated export keys from older versions.
        settings.beginGroup('export')
        settings.remove('auto_save')
        settings.remove('archive_save_as')
        settings.endGroup()

        # Save credentials separately if save_keys is checked
        credentials = self.get_credentials()
        save_keys = self.ui.save_keys_checkbox.isChecked()
        settings.remove('credentials')
        settings.beginGroup('credentials')
        settings.setValue('save_keys', save_keys)
        if save_keys:
            for service, cred in credentials.items():
                translated_service = self.ui.value_mappings.get(service, service)
                
                if translated_service == "Custom":
                    settings.setValue(f"{translated_service}_api_key", cred['api_key'])
                    settings.setValue(f"{translated_service}_api_url", cred['api_url'])
                    settings.setValue(f"{translated_service}_model", cred['model'])
                elif translated_service == "Google Gemini":
                    settings.setValue("Google Gemini_api_key", cred['api_key'])
        settings.endGroup()

        ollama_key = self.ui.llms_page.ollama_api_key_input.text().strip()
        try:
            if save_keys and ollama_key:
                keyring.set_password(
                    OLLAMA_KEYRING_SERVICE, OLLAMA_KEYRING_USERNAME, ollama_key
                )
            elif not save_keys:
                try:
                    keyring.delete_password(OLLAMA_KEYRING_SERVICE, OLLAMA_KEYRING_USERNAME)
                except keyring.errors.PasswordDeleteError:
                    pass
        except keyring.errors.KeyringError as exc:
            logger.warning("Could not update Ollama credentials in the OS keyring: %s", type(exc).__name__)

    def load_settings(self):
        self._loading_settings = True
        settings = QSettings("Moxzk", "Moxzk")

        # Load language
        language = settings.value('language', 'English')
        translated_language = self.ui.reverse_mappings.get(language, language)
        self.ui.lang_combo.setCurrentText(translated_language)

        # Load theme
        theme = settings.value('theme', 'Dark')
        translated_theme = self.ui.reverse_mappings.get(theme, theme)
        self.ui.theme_combo.setCurrentText(translated_theme)
        self.theme_changed.emit(translated_theme)

        # Load tools settings
        settings.beginGroup('tools')
        translator = settings.value('translator', 'Ollama')
        translated_translator = self.ui.reverse_mappings.get(translator, translator)
        translator_index = self.ui.translator_combo.findData(translator)
        if translator_index < 0:
            translator_index = self.ui.translator_combo.findText(translated_translator)
        if translator_index >= 0:
            self.ui.translator_combo.setCurrentIndex(translator_index)
        else:
            ollama_index = self.ui.translator_combo.findData('Ollama')
            if ollama_index < 0:
                ollama_index = self.ui.translator_combo.findText(self.ui.tr('Ollama'))
            self.ui.translator_combo.setCurrentIndex(max(ollama_index, 0))

        ocr = settings.value('ocr', 'Default')
        translated_ocr = self.ui.reverse_mappings.get(ocr, ocr)
        ocr_index = self.ui.ocr_combo.findData(ocr)
        if ocr_index < 0:
            ocr_index = self.ui.ocr_combo.findText(translated_ocr)
        if ocr_index >= 0:
            self.ui.ocr_combo.setCurrentIndex(ocr_index)
        else:
            self.ui.ocr_combo.setCurrentIndex(0)

        inpainter = settings.value('inpainter', 'LaMa')
        translated_inpainter = self.ui.reverse_mappings.get(inpainter, inpainter)
        if self.ui.inpainter_combo.findText(translated_inpainter) != -1:
            self.ui.inpainter_combo.setCurrentText(translated_inpainter)
        else:
            self.ui.inpainter_combo.setCurrentIndex(-1)

        detector = settings.value('detector', 'RT-DETR-v2')
        translated_detector = self.ui.reverse_mappings.get(detector, detector)
        if self.ui.detector_combo.findText(translated_detector) != -1:
            self.ui.detector_combo.setCurrentText(translated_detector)
        else:
            self.ui.detector_combo.setCurrentIndex(-1)

        if is_gpu_available():
            self.ui.use_gpu_checkbox.setChecked(settings.value('use_gpu', True, type=bool))
        else:
            self.ui.use_gpu_checkbox.setChecked(False)

        # Load HD strategy settings
        settings.beginGroup('hd_strategy')
        strategy = settings.value('strategy', 'Resize')
        translated_strategy = self.ui.reverse_mappings.get(strategy, strategy)
        if self.ui.inpaint_strategy_combo.findText(translated_strategy) != -1:
            self.ui.inpaint_strategy_combo.setCurrentText(translated_strategy)
        else:
            self.ui.inpaint_strategy_combo.setCurrentIndex(0)

        if strategy == 'Resize':
            self.ui.resize_spinbox.setValue(settings.value('resize_limit', 960, type=int))
        elif strategy == 'Crop':
            self.ui.crop_margin_spinbox.setValue(settings.value('crop_margin', 512, type=int))
            self.ui.crop_trigger_spinbox.setValue(settings.value('crop_trigger_size', 512, type=int))
        settings.endGroup()  # hd_strategy
        settings.endGroup()  # tools

        # Load LLM settings
        settings.beginGroup('llm')
        self.ui.llms_page.general_translation_rules.setPlainText(settings.value('general_translation_rules', ''))
        # Preserve the old preference as a legacy project draft, never as a general rule.
        self.ui.extra_context.setPlainText(settings.value('extra_context', ''))
        self.ui.image_checkbox.setChecked(settings.value('image_input_enabled', False, type=bool))
        self.ui.llms_page.continuity_enabled.setChecked(
            settings.value('continuity_enabled', True, type=bool)
        )
        self.ui.llms_page.previous_context_pages.setValue(
            settings.value('previous_context_pages', 3, type=int)
        )
        self.ui.llms_page.next_preview_pages.setValue(
            settings.value('next_preview_pages', 1, type=int)
        )
        self.ui.llms_page.skip_empty_context_pages.setChecked(
            settings.value('skip_empty_context_pages', True, type=bool)
        )
        self.ui.llms_page.skip_sfx_only_context_pages.setChecked(
            settings.value('skip_sfx_only_context_pages', True, type=bool)
        )
        settings.beginGroup('ollama')
        ollama_values = {
            "mode": settings.value('mode', 'cloud', type=str),
            "host": settings.value('host', 'http://localhost:11434', type=str),
            "model": settings.value('model', '', type=str),
            "temperature": settings.value('temperature', 0.2, type=float),
            "num_ctx": settings.value('num_ctx', 8192, type=int),
            "num_predict": settings.value('num_predict', 5000, type=int),
            "timeout": settings.value('timeout', 300, type=int),
        }
        settings.endGroup()
        try:
            ollama_values["api_key"] = keyring.get_password(
                OLLAMA_KEYRING_SERVICE, OLLAMA_KEYRING_USERNAME
            ) or ""
        except keyring.errors.KeyringError:
            ollama_values["api_key"] = ""
        self.ui.llms_page.load_ollama_settings(ollama_values)
        settings.endGroup()

        # Load export settings
        settings.beginGroup('export')
        autosave_enabled = settings.value('project_autosave_enabled', False, type=bool)
        owner = self.parent()
        title_bar = getattr(owner, "title_bar", None)
        if title_bar is not None:
            title_bar.set_autosave_checked(bool(autosave_enabled))
        self.ui.project_autosave_interval_spinbox.setValue(
            settings.value('project_autosave_interval_min', 3, type=int)
        )
        self.ui.project_autosave_folder_input.setText(
            settings.value('project_autosave_folder', get_default_project_autosave_dir(), type=str)
        )

        settings.endGroup()  # export

        settings.beginGroup('shortcuts')
        default_shortcuts = get_default_shortcuts()
        shortcut_values = {}
        for shortcut_id, default_value in default_shortcuts.items():
            shortcut_values[shortcut_id] = settings.value(shortcut_id, default_value, type=str)
        settings.endGroup()
        self.ui.shortcuts_page.load_shortcuts(shortcut_values)
        owner = self._owner_window or self.window()
        shortcut_ctrl = getattr(owner, "shortcut_ctrl", None)
        if shortcut_ctrl is not None:
            shortcut_ctrl.apply_shortcuts()

        # Load credentials
        settings.beginGroup('credentials')
        save_keys = settings.value('save_keys', False, type=bool)
        self.ui.save_keys_checkbox.setChecked(save_keys)
        if save_keys:
            for service in self.ui.credential_services:
                translated_service = self.ui.value_mappings.get(service, service)
                
                if translated_service == "Custom":
                    self.ui.credential_widgets[f"{translated_service}_api_key"].setText(settings.value(f"{translated_service}_api_key", ''))
                    self.ui.credential_widgets[f"{translated_service}_api_url"].setText(settings.value(f"{translated_service}_api_url", ''))
                    self.ui.credential_widgets[f"{translated_service}_model"].setText(settings.value(f"{translated_service}_model", ''))
                elif translated_service == "Google Gemini":
                    self.ui.credential_widgets["Google Gemini_api_key"].setText(settings.value("Google Gemini_api_key", ''))
        settings.endGroup()

        # Initialize current language tracker after loading
        self._current_language = self.ui.lang_combo.currentText()

        self._loading_settings = False


    def on_language_changed(self, new_language):
        if not self._loading_settings:  
            # Pass the previous language so we can revert if needed
            self.show_restart_dialog(new_language)

    def _ask_yes_no(self, title: str, text: str, default_yes: bool = False) -> bool:
        msg_box = QtWidgets.QMessageBox(self)
        msg_box.setIcon(QtWidgets.QMessageBox.Icon.Question)
        msg_box.setWindowTitle(title)
        msg_box.setText(text)
        yes_btn = msg_box.addButton(self.tr("Yes"), QtWidgets.QMessageBox.ButtonRole.AcceptRole)
        no_btn = msg_box.addButton(self.tr("No"), QtWidgets.QMessageBox.ButtonRole.RejectRole)
        msg_box.setDefaultButton(yes_btn if default_yes else no_btn)
        msg_box.exec()
        return msg_box.clickedButton() == yes_btn

    def show_restart_dialog(self, new_language):
        from modules.utils.common_utils import restart_application
        
        response = self._ask_yes_no(
            self.tr("Restart Required"),
            self.tr("The application needs to restart for the language changes to take effect.\nRestart now?"),
            default_yes=True
        )
        
        if response:
            # Save settings before restarting
            self.save_settings()
            self._current_language = new_language  # Update tracking
            restart_application()
        else:
            # User declined - revert to previous language
            self._loading_settings = True  # Prevent triggering the handler again
            self.ui.lang_combo.setCurrentText(self._current_language)
            self._loading_settings = False



    def get_min_font_size(self):
        return int(self.ui.min_font_spinbox.value())
    
    def get_max_font_size(self):
        return int(self.ui.max_font_spinbox.value())

    def add_font_family(self, font_input: str) -> QFont:
        # Check if font_input is a file path
        if os.path.splitext(font_input)[1].lower() in [".ttf", ".ttc", ".otf", ".woff", ".woff2"]:
            font_id = QFontDatabase.addApplicationFont(font_input)
            if font_id != -1:
                from modules.rendering.emotion_fonts import refresh_available_fonts
                refresh_available_fonts()
                font_families = QFontDatabase.applicationFontFamilies(font_id)
                if font_families:
                    return font_families[0]
        
        # If not a file path or loading failed, treat as font family name
        return font_input
    
