from PySide6 import QtWidgets, QtCore
from ..dayu_widgets.label import MLabel
from ..dayu_widgets.text_edit import MTextEdit
from ..dayu_widgets.check_box import MCheckBox
from ..dayu_widgets.collapse import MCollapse


class _OllamaModelsWorker(QtCore.QThread):
    loaded = QtCore.Signal(list, dict)
    failed = QtCore.Signal(str)

    def __init__(self, config: dict, parent=None):
        super().__init__(parent)
        self.config = config

    def run(self):
        try:
            from modules.translation.llm.ollama_provider import OllamaConfig, list_models, show_model
            config = OllamaConfig.from_mapping(self.config)
            models = list_models(config)
            selected = config.model or (models[0]["name"] if models else "")
            details = show_model(config, selected) if selected else {}
            self.loaded.emit(models, details)
        except Exception as exc:
            self.failed.emit(str(exc))


class _OllamaPullWorker(QtCore.QThread):
    progress = QtCore.Signal(str)
    succeeded = QtCore.Signal()
    failed = QtCore.Signal(str)

    def __init__(self, config: dict, model: str, parent=None):
        super().__init__(parent)
        self.config = config
        self.model = model

    def run(self):
        try:
            from modules.translation.llm.ollama_provider import (
                OllamaConfig,
                OllamaProviderError,
                create_client,
                list_models,
                map_error,
            )
            config = OllamaConfig.from_mapping(self.config)
            if config.mode == "local":
                list_models(config)  # Starts a stopped local Ollama before pulling.
            client = create_client(config)
            for item in client.pull(self.model, stream=True):
                status = item.get("status", "") if isinstance(item, dict) else getattr(item, "status", "")
                completed = item.get("completed", 0) if isinstance(item, dict) else getattr(item, "completed", 0)
                total = item.get("total", 0) if isinstance(item, dict) else getattr(item, "total", 0)
                if total:
                    status = f"{status} ({int(completed * 100 / total)}%)"
                if status:
                    self.progress.emit(status)
            self.succeeded.emit()
        except OllamaProviderError as exc:
            self.failed.emit(str(exc))
        except Exception as exc:
            try:
                self.failed.emit(str(map_error(exc)))
            except Exception:
                self.failed.emit(str(exc))

class LlmsPage(QtWidgets.QWidget):
    ollama_vision_changed = QtCore.Signal(bool)
    ollama_models_changed = QtCore.Signal()
    DEFAULT_EXTRA_CONTEXT_LIMIT = 1000
    FREE_CLOUD_MODELS = (
        "gemma4:31b",
        "gpt-oss:120b",
        "gpt-oss:20b",
        "nemotron-3-nano:30b",
        "nemotron-3-super",
        "nemotron-3-ultra",
    )

    def __init__(self, parent=None):
        super().__init__(parent)
        self._extra_context_limit: int | None = self.DEFAULT_EXTRA_CONTEXT_LIMIT

        v = QtWidgets.QVBoxLayout(self)

        self.image_checkbox = MCheckBox()
        self.image_checkbox.setText(self.tr("Provide Image as Input to AI"))
        self.image_checkbox.setChecked(False)

        prompt_label = MLabel(self.tr("General translation preferences (all stories):"))
        self.general_translation_rules = MTextEdit()
        self.general_translation_rules.setMinimumHeight(100)
        self.general_translation_rules.setPlaceholderText(self.tr(
            "Optional. Default translation instructions already apply. Add preferences shared by all stories, "
            "e.g. concise natural Thai. Put character details in Story notes."))
        self.extra_context = MTextEdit()
        self.extra_context.setMinimumHeight(100)
        self.extra_context.setPlaceholderText(self.tr("Additional translation rules for this story only. Cleared for a new project."))

        continuity_group = QtWidgets.QGroupBox(self.tr("Story Continuity"))
        continuity_form = QtWidgets.QFormLayout(continuity_group)
        self.continuity_enabled = MCheckBox(self.tr("Use context from nearby pages"))
        self.continuity_enabled.setChecked(True)
        continuity_form.addRow(self.continuity_enabled)
        self.previous_context_pages = QtWidgets.QSpinBox()
        self.previous_context_pages.setRange(0, 10)
        self.previous_context_pages.setValue(3)
        continuity_form.addRow(self.tr("Previous meaningful pages"), self.previous_context_pages)
        self.next_preview_pages = QtWidgets.QSpinBox()
        self.next_preview_pages.setRange(0, 2)
        self.next_preview_pages.setValue(1)
        continuity_form.addRow(self.tr("Next-page previews"), self.next_preview_pages)
        self.skip_empty_context_pages = MCheckBox(self.tr("Skip pages with no text"))
        self.skip_empty_context_pages.setChecked(True)
        continuity_form.addRow(self.skip_empty_context_pages)
        self.skip_sfx_only_context_pages = MCheckBox(
            self.tr("Skip likely sound-effect-only pages")
        )
        self.skip_sfx_only_context_pages.setChecked(True)
        self.skip_sfx_only_context_pages.setToolTip(
            self.tr("Uses existing detector classes; text outside bubbles may include narration.")
        )
        continuity_form.addRow(self.skip_sfx_only_context_pages)

        project_context_group = QtWidgets.QGroupBox(self.tr("Project translation context"))
        project_context_form = QtWidgets.QFormLayout(project_context_group)
        project_context_form.setRowWrapPolicy(QtWidgets.QFormLayout.RowWrapPolicy.WrapLongRows)
        project_context_form.addRow(self.tr("Rules for this story"), self.extra_context)
        self.project_glossary = QtWidgets.QPlainTextEdit()
        self.project_glossary.setPlaceholderText(
            self.tr("One term per line, e.g. Sakura -> ซากุระ # character name")
        )
        self.project_glossary.setMinimumHeight(100)
        project_context_form.addRow(self.tr("Glossary"), self.project_glossary)
        self.glossary_status = QtWidgets.QLabel("")
        self.glossary_status.setWordWrap(True)
        project_context_form.addRow(self.glossary_status)
        self.project_memory = QtWidgets.QPlainTextEdit()
        self.project_memory.setPlaceholderText(
            self.tr("Confirmed: A uses ฉัน–นาย with B in private, but polite speech with the boss.\n"
                    "Period: A and B are only friends in chapter 1.\n"
                    "Uncertain: the current speaker may be A. Label guesses explicitly.")
        )
        self.project_memory.setMinimumHeight(100)
        project_context_form.addRow(self.tr("Story notes"), self.project_memory)
        self.auto_story_memory_enabled = MCheckBox()
        self.auto_story_memory_enabled.setChecked(True)
        auto_memory_row = QtWidgets.QWidget()
        auto_memory_layout = QtWidgets.QHBoxLayout(auto_memory_row)
        auto_memory_layout.setContentsMargins(0, 0, 0, 0)
        auto_memory_label = QtWidgets.QLabel(
            self.tr("Keep source-backed memory and review batch translations automatically")
        )
        auto_memory_label.setWordWrap(True)
        auto_memory_label.setBuddy(self.auto_story_memory_enabled)
        auto_memory_layout.addWidget(self.auto_story_memory_enabled)
        auto_memory_layout.addWidget(auto_memory_label, 1)
        project_context_form.addRow(auto_memory_row)
        self.auto_story_memory = QtWidgets.QPlainTextEdit()
        self.auto_story_memory.setReadOnly(True)
        self.auto_story_memory.setMinimumHeight(90)
        project_context_form.addRow(self.tr("Automatic story memory"), self.auto_story_memory)
        self.clear_auto_story_memory = QtWidgets.QPushButton(self.tr("Clear automatic memory"))
        project_context_form.addRow(self.clear_auto_story_memory)
        self.story_memory_status = QtWidgets.QLabel("")
        self.story_memory_status.setWordWrap(True)
        project_context_form.addRow(self.story_memory_status)
        ollama_group = QtWidgets.QGroupBox(self.tr("Ollama"))
        ollama_form = QtWidgets.QFormLayout(ollama_group)
        ollama_form.setRowWrapPolicy(QtWidgets.QFormLayout.RowWrapPolicy.WrapLongRows)
        ollama_form.setFieldGrowthPolicy(
            QtWidgets.QFormLayout.FieldGrowthPolicy.AllNonFixedFieldsGrow
        )

        self.ollama_mode_combo = QtWidgets.QComboBox()
        self.ollama_mode_combo.addItem(self.tr("This computer"), "local")
        self.ollama_mode_combo.addItem(self.tr("Direct Ollama Cloud"), "cloud")
        self.ollama_mode_combo.addItem(self.tr("Remote Ollama"), "remote")
        ollama_form.addRow(self.tr("Connection"), self.ollama_mode_combo)

        self.ollama_host_input = QtWidgets.QLineEdit("http://localhost:11434")
        ollama_form.addRow(self.tr("Host"), self.ollama_host_input)

        self.ollama_api_key_input = QtWidgets.QLineEdit()
        self.ollama_api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
        self.ollama_api_key_input.setPlaceholderText(self.tr("Optional; OLLAMA_API_KEY is also supported"))
        self.ollama_api_key_label = QtWidgets.QLabel(self.tr("API Key"))
        ollama_form.addRow(self.ollama_api_key_label, self.ollama_api_key_input)

        model_row = QtWidgets.QHBoxLayout()
        self.ollama_model_combo = QtWidgets.QComboBox()
        self.ollama_model_combo.setEditable(True)
        self.ollama_refresh_button = QtWidgets.QPushButton(self.tr("Refresh Models"))
        self.ollama_pull_button = QtWidgets.QPushButton(self.tr("Pull Model"))
        model_row.addWidget(self.ollama_model_combo, 1)
        model_row.addWidget(self.ollama_refresh_button)
        model_row.addWidget(self.ollama_pull_button)
        ollama_form.addRow(self.tr("Model"), model_row)

        self.ollama_status_label = QtWidgets.QLabel(
            self.tr("Local Ollama uses your signed-in Ollama account for cloud models automatically.")
        )
        self.ollama_status_label.setWordWrap(True)
        ollama_form.addRow(self.ollama_status_label)

        self.ollama_temperature = QtWidgets.QDoubleSpinBox()
        self.ollama_temperature.setRange(0.0, 2.0)
        self.ollama_temperature.setSingleStep(0.1)
        self.ollama_temperature.setValue(0.2)
        ollama_form.addRow(self.tr("Temperature"), self.ollama_temperature)

        self.ollama_context = QtWidgets.QSpinBox()
        self.ollama_context.setRange(512, 1048576)
        self.ollama_context.setValue(8192)
        self.ollama_context.setToolTip(self.tr(
            "Limits the context Moxzk sends per request. For models on this computer, "
            "it also sets model context. Ollama manages cloud model context separately."
        ))
        ollama_form.addRow(self.tr("Request Context Budget / งบบริบทต่อคำขอ"), self.ollama_context)

        self.ollama_max_tokens = QtWidgets.QSpinBox()
        self.ollama_max_tokens.setRange(128, 1048576)
        self.ollama_max_tokens.setValue(5000)
        ollama_form.addRow(self.tr("Maximum Output Tokens"), self.ollama_max_tokens)

        self.ollama_timeout = QtWidgets.QSpinBox()
        self.ollama_timeout.setRange(10, 3600)
        self.ollama_timeout.setValue(300)
        ollama_form.addRow(self.tr("Timeout (seconds)"), self.ollama_timeout)

        # Keep numeric settings readable regardless of the UI/system locale.
        # Thai QLocale renders native Thai digits in spin boxes by default.
        latin_number_locale = QtCore.QLocale(QtCore.QLocale.Language.English)
        for numeric_input in (
            self.previous_context_pages,
            self.next_preview_pages,
            self.ollama_temperature,
            self.ollama_context,
            self.ollama_max_tokens,
            self.ollama_timeout,
        ):
            numeric_input.setLocale(latin_number_locale)

        v.addWidget(prompt_label)
        v.addWidget(self.general_translation_rules)
        v.addWidget(self.image_checkbox)
        v.addWidget(continuity_group)
        v.addWidget(project_context_group)
        v.addSpacing(12)
        v.addWidget(ollama_group)
        v.addStretch(1)

        self.extra_context.textChanged.connect(self._limit_extra_context)
        self.project_glossary.textChanged.connect(self._validate_glossary)
        self.continuity_enabled.toggled.connect(self._sync_continuity_controls)
        self.ollama_mode_combo.currentIndexChanged.connect(self._on_ollama_mode_changed)
        self.ollama_refresh_button.clicked.connect(self.refresh_ollama_models)
        self.ollama_pull_button.clicked.connect(self.pull_ollama_model)
        self._ollama_worker = None
        self._refresh_after_pull = False
        self._on_ollama_mode_changed()
        self._sync_continuity_controls(True)

    def _validate_glossary(self) -> None:
        from modules.translation.project_context import parse_glossary
        try:
            parse_glossary(self.project_glossary.toPlainText())
        except ValueError as exc:
            self.glossary_status.setText(str(exc))
            self.glossary_status.setStyleSheet("color: #e67575")
        else:
            self.glossary_status.clear()

    def _sync_continuity_controls(self, enabled: bool) -> None:
        self.previous_context_pages.setEnabled(enabled)
        self.next_preview_pages.setEnabled(enabled)
        self.skip_empty_context_pages.setEnabled(enabled)
        self.skip_sfx_only_context_pages.setEnabled(enabled)

    def get_ollama_settings(self) -> dict:
        return {
            "mode": self.ollama_mode_combo.currentData(),
            "host": self.ollama_host_input.text().strip(),
            "api_key": self.ollama_api_key_input.text().strip(),
            "model": self.ollama_model_combo.currentText().strip(),
            "temperature": self.ollama_temperature.value(),
            "num_ctx": self.ollama_context.value(),
            "num_predict": self.ollama_max_tokens.value(),
            "timeout": self.ollama_timeout.value(),
            "keep_alive": "5m",
        }

    def load_ollama_settings(self, values: dict) -> None:
        mode_index = self.ollama_mode_combo.findData(values.get("mode", "local"))
        self.ollama_mode_combo.setCurrentIndex(max(mode_index, 0))
        self.ollama_host_input.setText(values.get("host") or "http://localhost:11434")
        self.ollama_api_key_input.setText(values.get("api_key") or "")
        self.ollama_model_combo.setCurrentText(values.get("model") or "")
        self.ollama_temperature.setValue(float(values.get("temperature", 0.2)))
        self.ollama_context.setValue(int(values.get("num_ctx", 8192)))
        self.ollama_max_tokens.setValue(int(values.get("num_predict", 5000)))
        self.ollama_timeout.setValue(int(values.get("timeout", 300)))
        self._on_ollama_mode_changed()

    def _on_ollama_mode_changed(self) -> None:
        mode = self.ollama_mode_combo.currentData()
        current = self.ollama_host_input.text().strip()
        if mode == "cloud" and current in {"", "http://localhost:11434"}:
            self.ollama_host_input.setText("https://ollama.com")
        elif mode == "local" and current in {"", "https://ollama.com"}:
            self.ollama_host_input.setText("http://localhost:11434")
        self.ollama_host_input.setReadOnly(mode != "remote")
        needs_key = mode in {"cloud", "remote"}
        self.ollama_api_key_label.setVisible(needs_key)
        self.ollama_api_key_input.setVisible(needs_key)
        self.ollama_pull_button.setVisible(mode != "cloud")
        self._sync_cloud_model_suggestions()

    def _sync_cloud_model_suggestions(self) -> None:
        combo = self.ollama_model_combo
        selected = combo.currentText()
        for index in range(combo.count() - 1, -1, -1):
            data = combo.itemData(index)
            if isinstance(data, dict) and data.get("free_cloud_suggestion"):
                combo.removeItem(index)
        if self.ollama_mode_combo.currentData() == "cloud":
            existing = {combo.itemText(index) for index in range(combo.count())}
            for name in self.FREE_CLOUD_MODELS:
                if name not in existing:
                    combo.addItem(name, {"free_cloud_suggestion": True})
        if selected:
            combo.setCurrentText(selected)
        self.ollama_models_changed.emit()

    def refresh_ollama_models(self) -> None:
        if self._ollama_worker and self._ollama_worker.isRunning():
            return
        self.ollama_refresh_button.setEnabled(False)
        self.ollama_status_label.setText(self.tr("Connecting to Ollama…"))
        self._ollama_worker = _OllamaModelsWorker(self.get_ollama_settings(), self)
        self._ollama_worker.loaded.connect(self._on_ollama_models_loaded)
        self._ollama_worker.failed.connect(self._on_ollama_models_failed)
        self._ollama_worker.finished.connect(self._on_ollama_worker_finished)
        self._ollama_worker.start()

    def _on_ollama_models_loaded(self, models: list, details: dict) -> None:
        selected = self.ollama_model_combo.currentText()
        self.ollama_model_combo.clear()
        for model in models:
            self.ollama_model_combo.addItem(model["name"], model)
        self._sync_cloud_model_suggestions()
        if selected:
            self.ollama_model_combo.setCurrentText(selected)
        capabilities = details.get("capabilities", [])
        supports_vision = "vision" in capabilities
        capability_text = ", ".join(capabilities) if capabilities else self.tr("unknown capabilities")
        self.ollama_status_label.setText(
            self.tr("Connected. {0} model(s) available. Selected model: {1}.").format(
                len(models), capability_text
            )
        )
        self.ollama_vision_changed.emit(supports_vision)

    def _on_ollama_models_failed(self, message: str) -> None:
        self.ollama_status_label.setText(message)

    def pull_ollama_model(self) -> None:
        model = self.ollama_model_combo.currentText().strip()
        if not model:
            self.ollama_status_label.setText(self.tr("Enter a model name to pull."))
            return
        if self._ollama_worker and self._ollama_worker.isRunning():
            return
        self.ollama_pull_button.setEnabled(False)
        self._ollama_worker = _OllamaPullWorker(self.get_ollama_settings(), model, self)
        self._ollama_worker.progress.connect(self.ollama_status_label.setText)
        self._ollama_worker.failed.connect(self._on_ollama_models_failed)
        self._ollama_worker.succeeded.connect(self._on_ollama_pull_succeeded)
        self._ollama_worker.finished.connect(self._on_ollama_worker_finished)
        self._ollama_worker.start()

    def _on_ollama_pull_succeeded(self) -> None:
        self._refresh_after_pull = True
        self.ollama_status_label.setText(self.tr("Model pull completed."))

    def _on_ollama_worker_finished(self) -> None:
        refresh = self._refresh_after_pull
        self._refresh_after_pull = False
        self.ollama_refresh_button.setEnabled(True)
        self.ollama_pull_button.setEnabled(True)
        self._ollama_worker = None
        if refresh:
            QtCore.QTimer.singleShot(0, self, self.refresh_ollama_models)

    def set_extra_context_unlimited(self, enabled: bool) -> None:
        self._extra_context_limit = None if enabled else self.DEFAULT_EXTRA_CONTEXT_LIMIT
        self._limit_extra_context()

    def _limit_extra_context(self):
        max_length = self._extra_context_limit
        if max_length is None:
            return
        text = self.extra_context.toPlainText()
        if len(text) > max_length:
            # Preserve cursor position
            cursor = self.extra_context.textCursor()
            position = cursor.position()
            
            # Truncate
            self.extra_context.setPlainText(text[:max_length])
            
            # Restore cursor (clamped to end)
            new_position = min(position, max_length)
            cursor.setPosition(new_position)
            self.extra_context.setTextCursor(cursor)

