from PySide6 import QtWidgets, QtCore
import hashlib
from ..dayu_widgets.label import MLabel
from ..dayu_widgets.line_edit import MLineEdit
from ..dayu_widgets.check_box import MCheckBox
from .utils import set_label_width
from app.thread_worker import GenericWorker
from modules.utils.translator_utils import MODEL_MAP

class CredentialsPage(QtWidgets.QWidget):
    gemini_status_changed = QtCore.Signal(str, str)

    def __init__(self, services: list[str], value_mappings: dict[str, str], parent=None):
        super().__init__(parent)
        self.provider_sections = {}
        self.key_visibility_controls = {}
        self.services = services
        self.value_mappings = value_mappings
        self.credential_widgets: dict[str, MLineEdit] = {}
        self._gemini_worker = None
        self.gemini_model_name = "Gemini-3.8-Flash"
        self.gemini_connection_state = "untested"

        # main layout (no internal scroll here — outer settings scroll handles it)
        main_layout = QtWidgets.QVBoxLayout(self)
        content_layout = QtWidgets.QVBoxLayout()

        self.save_keys_checkbox = MCheckBox(self.tr("Remember API keys on this computer"))

        info_label = MLabel(self.tr(
            "Connection settings for the selected translation service."
        )).secondary()
        info_label.setWordWrap(True)
        
        content_layout.addWidget(info_label)
        content_layout.addSpacing(10)
        content_layout.addWidget(self.save_keys_checkbox)
        content_layout.addSpacing(20)

        for service_label in self.services:
            service_layout = QtWidgets.QVBoxLayout()
            service_header = MLabel(service_label).strong()
            service_header.setAlignment(QtCore.Qt.AlignmentFlag.AlignLeft)
            service_layout.addWidget(service_header)

            normalized = self.value_mappings.get(service_label, service_label)

            if normalized == "Google Gemini":
                help_label = QtWidgets.QLabel(
                    self.tr('Create an API key in <a href="https://aistudio.google.com/apikey">Google AI Studio</a>. '
                            'API billing and quotas are separate from Gemini chat subscriptions. '
                            '<a href="https://aistudio.google.com/usage?tab=rate-limit">Check your API quotas</a> '
                            'before translating a full story.')
                )
                help_label.setWordWrap(True)
                help_label.setOpenExternalLinks(True)
                service_layout.addWidget(help_label)

            if normalized == "Microsoft Azure":
                # OCR
                ocr_label = MLabel(self.tr("OCR")).secondary()
                service_layout.addWidget(ocr_label)

                ocr_api_key_input = MLineEdit()
                ocr_api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
                ocr_api_key_input.setMinimumWidth(160)
                ocr_api_key_prefix = MLabel(self.tr("API Key")).border()
                set_label_width(ocr_api_key_prefix)
                ocr_api_key_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                ocr_api_key_input.set_prefix_widget(ocr_api_key_prefix)
                service_layout.addWidget(ocr_api_key_input)
                self.credential_widgets["Microsoft Azure_api_key_ocr"] = ocr_api_key_input

                endpoint_input = MLineEdit()
                endpoint_input.setMinimumWidth(160)
                endpoint_prefix = MLabel(self.tr("Endpoint URL")).border()
                set_label_width(endpoint_prefix)
                endpoint_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                endpoint_input.set_prefix_widget(endpoint_prefix)
                service_layout.addWidget(endpoint_input)
                self.credential_widgets["Microsoft Azure_endpoint"] = endpoint_input

                # Translator
                # # Translator
                # translate_label = MLabel(self.tr("Translate")).secondary()
                # service_layout.addWidget(translate_label)

                # translator_api_key_input = MLineEdit()
                # translator_api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
                # translator_api_key_input.setMinimumWidth(160)
                # translator_api_key_prefix = MLabel(self.tr("API Key")).border()
                # set_label_width(translator_api_key_prefix)
                # translator_api_key_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                # translator_api_key_input.set_prefix_widget(translator_api_key_prefix)
                # service_layout.addWidget(translator_api_key_input)
                # self.credential_widgets["Microsoft Azure_api_key_translator"] = translator_api_key_input

                # region_input = MLineEdit()
                # region_input.setMinimumWidth(160)
                # region_prefix = MLabel(self.tr("Region")).border()
                # set_label_width(region_prefix)
                # region_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                # region_input.set_prefix_widget(region_prefix)
                # service_layout.addWidget(region_input)
                # self.credential_widgets["Microsoft Azure_region"] = region_input

            elif normalized == "Custom":
                api_key_input = MLineEdit()
                api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
                api_key_input.setMinimumWidth(160)
                api_key_prefix = MLabel(self.tr("API Key")).border()
                set_label_width(api_key_prefix)
                api_key_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                api_key_input.set_prefix_widget(api_key_prefix)
                key_row = QtWidgets.QHBoxLayout()
                key_row.addWidget(api_key_input, 1)
                show_key = QtWidgets.QCheckBox(self.tr("Show API keys"))
                show_key.toggled.connect(lambda visible, field=api_key_input: field.setEchoMode(
                    QtWidgets.QLineEdit.Normal if visible else QtWidgets.QLineEdit.Password))
                key_row.addWidget(show_key)
                service_layout.addLayout(key_row)
                self.key_visibility_controls[normalized] = show_key
                self.credential_widgets[f"{normalized}_api_key"] = api_key_input

                endpoint_input = MLineEdit()
                endpoint_input.setMinimumWidth(160)
                endpoint_prefix = MLabel(self.tr("Endpoint URL")).border()
                set_label_width(endpoint_prefix)
                endpoint_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                endpoint_input.set_prefix_widget(endpoint_prefix)
                service_layout.addWidget(endpoint_input)
                self.credential_widgets[f"{normalized}_api_url"] = endpoint_input

                model_input = MLineEdit()
                model_input.setMinimumWidth(160)
                model_prefix = MLabel(self.tr("Model")).border()
                set_label_width(model_prefix)
                model_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                model_input.set_prefix_widget(model_prefix)
                service_layout.addWidget(model_input)
                self.credential_widgets[f"{normalized}_model"] = model_input

            elif normalized == "Yandex":
                api_key_input = MLineEdit()
                api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
                api_key_input.setMinimumWidth(160)
                api_key_prefix = MLabel(self.tr("Secret Key")).border()
                set_label_width(api_key_prefix)
                api_key_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                api_key_input.set_prefix_widget(api_key_prefix)
                key_row = QtWidgets.QHBoxLayout()
                key_row.addWidget(api_key_input, 1)
                show_key = QtWidgets.QCheckBox(self.tr("Show API keys"))
                show_key.toggled.connect(lambda visible, field=api_key_input: field.setEchoMode(
                    QtWidgets.QLineEdit.Normal if visible else QtWidgets.QLineEdit.Password))
                key_row.addWidget(show_key)
                service_layout.addLayout(key_row)
                self.key_visibility_controls[normalized] = show_key
                self.credential_widgets[f"{normalized}_api_key"] = api_key_input

                folder_id_input = MLineEdit()
                folder_id_input.setMinimumWidth(160)
                folder_id_prefix = MLabel(self.tr("Folder ID")).border()
                set_label_width(folder_id_prefix)
                folder_id_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                folder_id_input.set_prefix_widget(folder_id_prefix)
                service_layout.addWidget(folder_id_input)
                self.credential_widgets[f"{normalized}_folder_id"] = folder_id_input

            else:
                api_key_input = MLineEdit()
                api_key_input.setEchoMode(QtWidgets.QLineEdit.Password)
                api_key_input.setMinimumWidth(160)
                api_key_prefix = MLabel(self.tr("API Key")).border()
                set_label_width(api_key_prefix)
                api_key_prefix.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
                api_key_input.set_prefix_widget(api_key_prefix)
                key_row = QtWidgets.QHBoxLayout()
                key_row.addWidget(api_key_input, 1)
                show_key = QtWidgets.QCheckBox(self.tr("Show API keys"))
                show_key.toggled.connect(lambda visible, field=api_key_input: field.setEchoMode(
                    QtWidgets.QLineEdit.Normal if visible else QtWidgets.QLineEdit.Password))
                key_row.addWidget(show_key)
                service_layout.addLayout(key_row)
                self.key_visibility_controls[normalized] = show_key
                self.credential_widgets[f"{normalized}_api_key"] = api_key_input

            if normalized == "Google Gemini":
                self.gemini_test_button = QtWidgets.QPushButton(self.tr("Test Connection"))
                self.gemini_test_button.clicked.connect(self.test_gemini_connection)
                service_layout.addWidget(self.gemini_test_button, alignment=QtCore.Qt.AlignmentFlag.AlignLeft)
                self.gemini_test_status = QtWidgets.QLabel()
                self.gemini_test_status.setTextFormat(QtCore.Qt.TextFormat.PlainText)
                self.gemini_test_status.setWordWrap(True)
                status_row = QtWidgets.QHBoxLayout()
                self.gemini_test_indicator = QtWidgets.QLabel("●")
                status_row.addWidget(self.gemini_test_indicator)
                status_row.addWidget(self.gemini_test_status, 1)
                service_layout.addLayout(status_row)
                api_key_input.textChanged.connect(self._restore_gemini_test)
                self.set_gemini_model(self.gemini_model_name)

            section = QtWidgets.QWidget()
            section.setLayout(service_layout)
            self.provider_sections[normalized] = section
            content_layout.addWidget(section)
            content_layout.addSpacing(20)

        main_layout.addLayout(content_layout)
        self.setSizePolicy(QtWidgets.QSizePolicy.Preferred, QtWidgets.QSizePolicy.Maximum)

    def show_provider(self, provider):
        selected = "Google Gemini" if provider.startswith("Gemini-") else provider
        for name, section in self.provider_sections.items():
            section.setVisible(name == selected)

    def set_gemini_model(self, model_name):
        self.gemini_model_name = model_name
        self.gemini_test_button.setToolTip(self.tr("Sends a short test request to {0} (uses API quota).").format(model_name))
        self._restore_gemini_test()

    def test_gemini_connection(self):
        if self._gemini_worker is not None:
            return
        key_input = self.credential_widgets["Google Gemini_api_key"]
        key = key_input.text().strip()
        if not key:
            self._set_gemini_status("untested", self.tr("Enter a Google Gemini API key first."))
            return
        from modules.translation.llm.gemini import test_connection

        self.gemini_test_button.setEnabled(False)
        key_input.setEnabled(False)
        self._gemini_test_fingerprint = self._gemini_fingerprint()
        self._set_gemini_status("testing", self.tr("Testing {0}…").format(self.gemini_model_name))
        self._gemini_worker = GenericWorker(test_connection, key, self.gemini_model_name)
        self._gemini_worker.signals.result.connect(self._gemini_test_succeeded)
        self._gemini_worker.signals.error.connect(self._gemini_test_failed)
        self._gemini_worker.signals.finished.connect(self._gemini_test_finished)
        QtCore.QThreadPool.globalInstance().start(self._gemini_worker)

    def _gemini_test_succeeded(self, _result):
        self._remember_gemini_test("passed")

    def _gemini_test_failed(self, error):
        message = str(error[1])
        self._remember_gemini_test("quota" if "HTTP 429" in message else "failed")
        if self._gemini_fingerprint() == self._gemini_test_fingerprint:
            self._set_gemini_status(self.gemini_connection_state, self.tr("Connection failed: {0}").format(message))

    def _gemini_test_finished(self):
        self.gemini_test_button.setEnabled(True)
        self.credential_widgets["Google Gemini_api_key"].setEnabled(True)
        self._gemini_worker = None

    def _gemini_fingerprint(self):
        key = self.credential_widgets["Google Gemini_api_key"].text().strip()
        return hashlib.sha256((MODEL_MAP[self.gemini_model_name] + ":" + key).encode()).hexdigest() if key else ""

    def _set_gemini_status(self, state, message):
        self.gemini_connection_state = state
        color = {"passed": "#22c55e", "failed": "#ef4444", "quota": "#eab308", "testing": "#eab308"}.get(state, "#9ca3af")
        self.gemini_test_indicator.setStyleSheet(f"color: {color};")
        self.gemini_test_status.setText(message)
        self.gemini_status_changed.emit(state, message)

    def _remember_gemini_test(self, state):
        settings = QtCore.QSettings("Moxzk", "Moxzk")
        prefix = f"gemini_connection_tests/{self._gemini_test_fingerprint}"
        settings.setValue(f"{prefix}/state", state)
        settings.setValue(f"{prefix}/checked_at", QtCore.QDateTime.currentDateTimeUtc().toString(QtCore.Qt.DateFormat.ISODate))
        self._restore_gemini_test()

    def _restore_gemini_test(self):
        settings = QtCore.QSettings("Moxzk", "Moxzk")
        fingerprint = self._gemini_fingerprint()
        prefix = f"gemini_connection_tests/{fingerprint}"
        if fingerprint and fingerprint == settings.value("gemini_connection_test/fingerprint", "") and not settings.contains(f"{prefix}/state"):
            prefix = "gemini_connection_test"
        state = settings.value(f"{prefix}/state", "untested") if fingerprint else "untested"
        messages = {
            "passed": self.tr("Last test passed. {0} responded successfully.").format(self.gemini_model_name),
            "failed": self.tr("Last connection test failed. Test again to check the current status."),
            "quota": self.tr("Last test reached the API quota limit. Check AI Studio and test again."),
        }
        if state not in messages:
            state = "untested"
        checked_at = settings.value(f"{prefix}/checked_at", "") if state != "untested" else ""
        self.gemini_test_indicator.setToolTip(self.tr("Last tested: {0}. This is a saved result, not live quota monitoring.").format(checked_at) if checked_at else self.tr("This API key has not been tested with {0}.").format(self.gemini_model_name))
        self._set_gemini_status(state, messages.get(state, ""))
