import os
from app.catalog import ClientCatalog

from PySide6 import QtWidgets
from PySide6 import QtCore

from ..dayu_widgets.clickable_card import ClickMeta
from ..dayu_widgets.divider import MDivider
from ..dayu_widgets.qt import MPixmap

# New imports for refactored pages
from .personalization_page import PersonalizationPage
from .tools_page import ToolsPage
from .credentials_page import CredentialsPage
from .llms_page import LlmsPage
from .text_rendering_page import TextRenderingPage
from .project_page import ProjectPage
from .shortcuts_page import ShortcutsPage
from .about_page import AboutPage
from .utils import set_combo_box_width


class CurrentPageStack(QtWidgets.QStackedWidget):
    """A QStackedWidget that reports size based on the current page only.
    This ensures the scroll area uses only the active page's size and
    avoids empty scroll space from larger sibling pages.
    """
    def sizeHint(self):
        w = self.currentWidget()
        if w is not None:
            # Use the current page's hint without forcing a resize,
            # to avoid constraining horizontal expansion.
            return w.sizeHint()
        return super().sizeHint()

    def minimumSizeHint(self):
        w = self.currentWidget()
        if w is not None:
            return w.minimumSizeHint()
        return super().minimumSizeHint()

    def hasHeightForWidth(self):
        w = self.currentWidget()
        return w.hasHeightForWidth() if w is not None else False

    def heightForWidth(self, width):
        w = self.currentWidget()
        return w.heightForWidth(width) if w is not None else -1


class SettingsPageUI(QtWidgets.QWidget):
    def __init__(self, parent=None):
        super(SettingsPageUI, self).__init__(parent)

        self.credential_widgets = {}

        self.inpainters = ['LaMa', 'AOT']
        self.detectors = ['RT-DETR-v2']
        self.catalog = ClientCatalog().load()
        self.ocr_engines = [self.tr(item["label"]) for item in self.catalog["ocr_models"]]
        self.inpaint_strategy = [self.tr('Resize'), self.tr('Original'), self.tr('Crop')]
        self.themes = [self.tr('Dark'), self.tr('Light')]
        self.alignment = [self.tr("Left"), self.tr("Center"), self.tr("Right")]

        self.credential_services = [
            self.tr("Google Gemini"),
            self.tr("Custom"), 
        ]
        
        self.supported_translators = [self.tr(item["label"]) for item in self.catalog["translators"]]

        self.languages = [
            'English',
            'ภาษาไทย',
        ]
        
        self.nav_cards = []  
        self.current_highlighted_nav = None

        self.value_mappings = {
            # Language mappings
            "English": "English",
            "ภาษาไทย": "ภาษาไทย",

            # Theme mappings
            self.tr("Dark"): "Dark",
            self.tr("Light"): "Light",

            # Translator mappings
            self.tr("Custom"): "Custom",
            self.tr("Ollama"): "Ollama",
            self.tr("Deepseek"): "Deepseek",
            self.tr("GPT-4.1"): "GPT-4.1",
            self.tr("GPT-4.1-mini"): "GPT-4.1-mini",
            self.tr("DeepL"): "DeepL",
            self.tr("Claude-4.6-Sonnet"): "Claude-4.6-Sonnet",
            self.tr("Claude-4.5-Haiku"): "Claude-4.5-Haiku",
            self.tr("Gemini-3.1-Flash-Lite"): "Gemini-3.1-Flash-Lite",
            self.tr("Gemini-3.5-Flash-Lite"): "Gemini-3.5-Flash-Lite",
            self.tr("Gemini-3.8-Flash"): "Gemini-3.8-Flash",
            self.tr("Gemini-2.5-Pro"): "Gemini-2.5-Pro",
            self.tr("Yandex"): "Yandex",
            self.tr("Microsoft Translator"): "Microsoft Translator",

            # OCR mappings
            self.tr("Default"): "Default",
            self.tr("Microsoft OCR"): "Microsoft OCR",
            self.tr("Google Cloud Vision"): "Google Cloud Vision",
            self.tr("Windows OneOCR (Experimental)"): "Windows OneOCR",
            self.tr("Xiaomi-OCR-0 (Local)"): "Xiaomi-OCR-0",

            # Inpainter mappings
            "LaMa": "LaMa",
            "AOT": "AOT",

            # Detector mappings
            "RT-DETR-v2": "RT-DETR-v2",

            # HD Strategy mappings
            self.tr("Resize"): "Resize",
            self.tr("Original"): "Original",
            self.tr("Crop"): "Crop",

            # Alignment mappings
            self.tr("Left"): "Left",
            self.tr("Center"): "Center",
            self.tr("Right"): "Right",

            # Credential services mappings
            self.tr("Custom"): "Custom",
            self.tr("Deepseek"): "Deepseek",
            self.tr("Open AI GPT"): "Open AI GPT",
            self.tr("Microsoft Azure"): "Microsoft Azure",
            self.tr("Google Cloud"): "Google Cloud",
            self.tr("Google Gemini"): "Google Gemini",
            self.tr("DeepL"): "DeepL",
            self.tr("Anthropic Claude"): "Anthropic Claude",
            self.tr("Yandex"): "Yandex",
        }

        # Create reverse mappings for loading
        self.reverse_mappings = {v: k for k, v in self.value_mappings.items()}

        self._init_ui()
        for combo, items in ((self.translator_combo, self.catalog["translators"]),
                             (self.ocr_combo, self.catalog["ocr_models"])):
            for index, item in enumerate(items):
                combo.setItemData(index, item["id"])
        self._sync_gemini_test_model()


    def _sync_gemini_test_model(self):
        model = self.translator_combo.currentData() or self.value_mappings.get(self.translator_combo.currentText(), self.translator_combo.currentText())
        if model.startswith("Gemini-"):
            self.credentials_page.set_gemini_model(model)


    def _select_provider(self):
        provider = self.provider_combo.currentData()
        value = self._gemini_selection if provider == "Gemini" else provider
        self._select_translator(value)

    def _select_translator(self, translator_id):
        self.translator_combo.setCurrentIndex(self.translator_combo.findData(translator_id))

    def _sync_provider_controls(self):
        provider = self.value_mappings.get(self.translator_combo.currentText(), self.translator_combo.currentText())
        selected = "Gemini" if provider.startswith("Gemini-") else provider
        if selected == "Gemini":
            self._gemini_selection = provider
        with QtCore.QSignalBlocker(self.provider_combo):
            self.provider_combo.setCurrentIndex(self.provider_combo.findData(selected))
        self.tools_page.translator_widget.hide()
        self.gemini_model_combo.setVisible(selected == "Gemini")
        with QtCore.QSignalBlocker(self.gemini_model_combo):
            self.gemini_model_combo.setCurrentText(self._gemini_selection)
        self.llms_page.ollama_group.setVisible(provider == "Ollama")
        self.credentials_page.show_provider(provider)

    def _init_ui(self):
        self.stacked_widget = CurrentPageStack()
        # Keep every settings page in the same readable content column.
        self.stacked_widget.setMaximumWidth(820)
        self.stacked_widget.setSizePolicy(
            QtWidgets.QSizePolicy.Policy.Expanding,
            QtWidgets.QSizePolicy.Policy.Preferred,
        )

        # Instantiate each page widget and keep references as attributes
        self.personalization_page = PersonalizationPage(
            languages=self.languages,
            themes=self.themes,
            parent=self,
        )
        self.tools_page = ToolsPage(
            translators=self.supported_translators,
            ocr_engines=self.ocr_engines,
            detectors=self.detectors,
            inpainters=self.inpainters,
            inpaint_strategy=self.inpaint_strategy,
            parent=self,
        )
        self.credentials_page = CredentialsPage(
            services=self.credential_services,
            value_mappings=self.value_mappings,
            parent=self,
        )
        self.llms_page = LlmsPage(parent=self)
        self.text_rendering_page = TextRenderingPage(parent=self)
        self.project_page = ProjectPage(parent=self)
        self.shortcuts_page = ShortcutsPage(parent=self)
        self.about_page = AboutPage(parent=self)

        # Backward-compatible attribute proxies for existing SettingsPage references
        # Personalization
        self.lang_combo = self.personalization_page.lang_combo
        self.theme_combo = self.personalization_page.theme_combo

        # Tools
        self.translator_combo = self.tools_page.translator_combo
        self.translator_combo.currentIndexChanged.connect(self._sync_gemini_test_model)
        self.ocr_combo = self.tools_page.ocr_combo
        self.detector_combo = self.tools_page.detector_combo
        self.inpainter_combo = self.tools_page.inpainter_combo
        self.inpaint_strategy_combo = self.tools_page.inpaint_strategy_combo
        self.resize_spinbox = self.tools_page.resize_spinbox
        self.crop_margin_spinbox = self.tools_page.crop_margin_spinbox
        self.crop_trigger_spinbox = self.tools_page.crop_trigger_spinbox
        self.use_gpu_checkbox = self.tools_page.use_gpu_checkbox

        # Credentials
        self.save_keys_checkbox = self.credentials_page.save_keys_checkbox
        self.credential_widgets = self.credentials_page.credential_widgets

        # LLMs
        self.image_checkbox = self.llms_page.image_checkbox
        self.extra_context = self.llms_page.extra_context

        # Text rendering
        self.min_font_spinbox = self.text_rendering_page.min_font_spinbox
        self.max_font_spinbox = self.text_rendering_page.max_font_spinbox
        self.font_browser = self.text_rendering_page.font_browser
        self.uppercase_checkbox = self.text_rendering_page.uppercase_checkbox

        # Export
        self.project_autosave_interval_spinbox = self.project_page.project_autosave_interval_spinbox
        self.project_autosave_folder_input = self.project_page.project_autosave_folder_input

        translation_layout = self.llms_page.layout()
        self.provider_combo = QtWidgets.QComboBox()
        for label, value in (("Ollama", "Ollama"), ("Google Gemini", "Gemini"), ("Custom API", "Custom")):
            self.provider_combo.addItem(label, value)
        self._gemini_selection = next((name for name in self.supported_translators if name.startswith("Gemini-")), "")
        translation_layout.insertWidget(0, QtWidgets.QLabel(self.tr("Translation service")))
        translation_layout.insertWidget(1, self.provider_combo)
        self.tools_page.translator_widget.hide()
        self.gemini_model_combo = QtWidgets.QComboBox()
        self.gemini_model_combo.setAccessibleName(self.tr("Gemini model"))
        self.gemini_model_combo.addItems([name for name in self.supported_translators if name.startswith("Gemini-")])
        self.gemini_model_combo.currentTextChanged.connect(self._select_translator)
        translation_layout.insertWidget(2, self.gemini_model_combo)
        self.provider_combo.currentIndexChanged.connect(self._select_provider)
        translation_layout.insertWidget(3, self.credentials_page)
        self.translator_combo.currentTextChanged.connect(self._sync_provider_controls)
        self._sync_provider_controls()
        pages = (
            self.llms_page, self.tools_page, self.text_rendering_page,
            self.project_page, self.personalization_page, self.shortcuts_page, self.about_page,
        )
        self._page_titles = [
            self.tr("Translation"), self.tr("Image Processing"), self.tr("Text & Fonts"),
            self.tr("Saving & Recovery"), self.tr("Appearance & Language"),
            self.tr("Shortcuts"), self.tr("About"),
        ]
        for page in pages:
            self.stacked_widget.addWidget(page)
            page.layout().setContentsMargins(0, 0, 0, 0)
            page.layout().setSpacing(14)
            page.installEventFilter(self)

        for field in self.findChildren(QtWidgets.QAbstractSpinBox):
            field.ensurePolished()
            field.setMaximumWidth(16777215)
            field.setMinimumWidth(max(96, field.fontMetrics().horizontalAdvance("999999") + 36))
        settings_layout = QtWidgets.QHBoxLayout()
        
        # Create a separate scroll area for the left navbar
        navbar_scroll = QtWidgets.QScrollArea()
        navbar_scroll.setObjectName("settingsNavScroll")
        navbar_scroll.viewport().setObjectName("settingsNavViewport")
        navbar_scroll.setWidget(self._create_navbar_widget())
        navbar_scroll.setWidgetResizable(True)
        navbar_scroll.setFrameShape(QtWidgets.QFrame.NoFrame)
        navbar_scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        navbar_scroll.setVerticalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAsNeeded)
        # Keep navbar at a reasonable width without over-constraining layout
        navbar_scroll.setMinimumWidth(200)
        navbar_scroll.setMaximumWidth(260)
        
        settings_layout.addWidget(navbar_scroll)
        settings_layout.addWidget(MDivider(orientation=QtCore.Qt.Orientation.Vertical))

        # Make only the right-side content scrollable so the left navbar
        # remains fixed and doesn't scroll when the content is scrolled.
        content_host = QtWidgets.QWidget()
        content_host.setObjectName("settingsContentHost")
        content_layout = QtWidgets.QVBoxLayout(content_host)
        content_layout.setContentsMargins(32, 24, 32, 32)
        content_layout.setSpacing(16)
        self.page_title = QtWidgets.QLabel(self._page_titles[0])
        self.page_title.setObjectName("settingsPageTitle")
        content_layout.addWidget(self.page_title)
        content_layout.addWidget(self.stacked_widget)
        content_layout.addStretch(1)

        self.content_scroll = QtWidgets.QScrollArea()
        self.content_scroll.setObjectName("settingsContentScroll")
        self.content_scroll.setWidget(content_host)
        self.content_scroll.setWidgetResizable(True)
        self.content_scroll.setFrameShape(QtWidgets.QFrame.NoFrame)
        self.content_scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self.content_scroll.setVerticalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAsNeeded)
        # Allow the scroll area to take available space
        self.content_scroll.setSizePolicy(
            QtWidgets.QSizePolicy.Policy.Expanding,
            QtWidgets.QSizePolicy.Policy.Expanding,
        )
        settings_layout.addWidget(self.content_scroll, 1)
        settings_layout.setContentsMargins(3, 3, 3, 3)

        # Connect to stacked widget page changes to ensure scroll area recalculates
        self.stacked_widget.currentChanged.connect(self._on_page_changed)

        self.setLayout(settings_layout)
        self._sync_current_page_height()

    def _create_navbar_widget(self):
        """Create the navbar as a widget that can be scrolled."""
        navbar_widget = QtWidgets.QWidget()
        navbar_widget.setObjectName("settingsNavContent")
        navbar_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        navbar_layout = QtWidgets.QVBoxLayout(navbar_widget)
        navbar_layout.setContentsMargins(8, 10, 8, 10)
        navbar_layout.setSpacing(4)

        for page_index, title in enumerate(self._page_titles):
            nav_card = ClickMeta(extra=False)
            nav_card.setup_data({"title": title, "avatar": MPixmap(".svg")})
            nav_card.clicked.connect(lambda i=page_index, c=nav_card: self.on_nav_clicked(i, c))
            navbar_layout.addWidget(nav_card)
            self.nav_cards.append(nav_card)

        self.nav_cards[0].set_highlight(True)
        self.current_highlighted_nav = self.nav_cards[0]
        navbar_layout.addStretch(1)
        return navbar_widget

    def on_nav_clicked(self, index: int, clicked_nav: ClickMeta):
        # Remove highlight from the previously highlighted nav item
        if self.current_highlighted_nav:
            self.current_highlighted_nav.set_highlight(False)

        # Highlight the clicked nav item
        clicked_nav.set_highlight(True)
        self.current_highlighted_nav = clicked_nav

        # Set the current index of the stacked widget
        self.stacked_widget.setCurrentIndex(index)
        self.page_title.setText(self._page_titles[index])
        # Update geometry so scroll range recalculates for the new page
        self.stacked_widget.updateGeometry()
        # Reset scroll position to top for a better UX
        self.content_scroll.verticalScrollBar().setValue(0)

    def _on_page_changed(self, index):
        """Handle page changes to ensure scroll area recalculates properly."""
        self._sync_current_page_height()
        # Force the stacked widget to update its size hint
        self.stacked_widget.updateGeometry()
        # Force the scroll area to recalculate
        self.content_scroll.widget().updateGeometry()
        self.content_scroll.updateGeometry()
        # Reset scroll position
        self.content_scroll.verticalScrollBar().setValue(0)

    def eventFilter(self, watched, event):
        if (
            event.type() == QtCore.QEvent.Type.LayoutRequest
            and watched is self.stacked_widget.currentWidget()
        ):
            QtCore.QTimer.singleShot(0, self.stacked_widget, self._sync_current_page_height)
        return super().eventFilter(watched, event)

    def _sync_current_page_height(self):
        page = self.stacked_widget.currentWidget()
        if page is None:
            return
        height = max(page.sizeHint().height(), page.minimumSizeHint().height())
        if height > 0 and self.stacked_widget.height() != height:
            self.stacked_widget.setFixedHeight(height)
