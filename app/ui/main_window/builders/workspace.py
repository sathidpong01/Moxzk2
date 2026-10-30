from PySide6 import QtCore, QtWidgets
from PySide6.QtCore import QSettings
from PySide6.QtGui import QIntValidator

from app.ui.dayu_widgets import dayu_theme
from app.ui.dayu_widgets.browser import MDragFileButton
from app.ui.dayu_widgets.button_group import MPushButtonGroup, MToolButtonGroup
from app.ui.dayu_widgets.check_box import MCheckBox
from app.ui.dayu_widgets.combo_box import MComboBox, MFontComboBox
from app.ui.dayu_widgets.divider import MDivider
from app.ui.dayu_widgets.line_edit import MLineEdit
from app.ui.dayu_widgets.loading import MLoading
from app.ui.dayu_widgets.progress_bar import MProgressBar
from app.ui.dayu_widgets.push_button import MPushButton
from app.ui.dayu_widgets.radio_button import MRadioButton
from app.ui.dayu_widgets.slider import MSlider
from app.ui.dayu_widgets.spin_box import MDoubleSpinBox
from app.ui.dayu_widgets.text_edit import MTextEdit
from app.ui.dayu_widgets.tool_button import MToolButton
from app.ui.dayu_widgets.qt import MPixmap, MIcon
from app.ui.search_replace_panel import SearchReplacePanel
from app.ui.text_layers_panel import TextLayersPanel
from app.ui.ocr_review_panel import OCRReviewPanel
from app.ui.translation_context_panel import TranslationContextPanel
from app.ui.main_window.constants import supported_source_languages, supported_target_languages


class WorkspaceMixin:
    def _create_tools_card(self, title: str, icon_svg: str = None, extra_widget: QtWidgets.QWidget = None):
        card = QtWidgets.QFrame()
        card.setObjectName("toolsCard")
        card.setProperty("toolsCard", True)

        card_layout = QtWidgets.QVBoxLayout(card)
        card_layout.setContentsMargins(10, 8, 10, 8)
        card_layout.setSpacing(6)

        header_layout = QtWidgets.QHBoxLayout()
        header_layout.setContentsMargins(0, 0, 0, 0)
        header_layout.setSpacing(6)

        if icon_svg:
            icon_label = QtWidgets.QLabel()
            icon_label.setPixmap(
                MPixmap(icon_svg).scaled(16, 16, QtCore.Qt.AspectRatioMode.KeepAspectRatio, QtCore.Qt.TransformationMode.SmoothTransformation)
            )
            icon_label.setFixedSize(16, 16)
            icon_label.setStyleSheet("background: transparent;")
            header_layout.addWidget(icon_label)

        title_label = QtWidgets.QLabel(title)
        title_label.setObjectName("toolsCardTitle")
        header_layout.addWidget(title_label)
        header_layout.addStretch()

        if extra_widget:
            header_layout.addWidget(extra_widget)

        card_layout.addLayout(header_layout)
        return card, card_layout

    def _create_main_content(self):
        content_widget = QtWidgets.QWidget()
        content_widget.setObjectName("workspaceRoot")


        self.undo_tool_group = MToolButtonGroup(orientation=QtCore.Qt.Horizontal, exclusive=True)
        undo_tools = [
            {"svg": "undo.svg", "checkable": False, "tooltip": self.tr("Undo")},
            {"svg": "redo.svg", "checkable": False, "tooltip": self.tr("Redo")},
        ]
        self.undo_tool_group.set_button_list(undo_tools)

        button_config_list = [
            {"text": self.tr("Detect"), "dayu_type": MPushButton.DefaultType, "enabled": False},
            {"text": self.tr("Recognize"), "dayu_type": MPushButton.DefaultType, "enabled": False},
            {"text": self.tr("Translate"), "dayu_type": MPushButton.DefaultType, "enabled": False},
            {"text": self.tr("Segment"), "dayu_type": MPushButton.DefaultType, "enabled": False},
            {"text": self.tr("Clean"), "dayu_type": MPushButton.DefaultType, "enabled": False},
            {"text": self.tr("Render"), "dayu_type": MPushButton.DefaultType, "enabled": False},
        ]

        self.hbutton_group = MPushButtonGroup()
        self.hbutton_group.set_dayu_size(dayu_theme.small)
        self.hbutton_group.set_button_list(button_config_list)
        self.hbutton_group.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        for button in self.hbutton_group.get_button_group().buttons():
            button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.progress_bar = MProgressBar().auto_color()
        self.progress_bar.setValue(0)
        self.progress_bar.setVisible(False)

        self.loading = MLoading().small()
        self.loading.setVisible(False)

        self.manual_radio = MRadioButton(self.tr("Manual"))
        self.manual_radio.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.automatic_radio = MRadioButton(self.tr("Automatic"))
        self.automatic_radio.setChecked(True)
        self.automatic_radio.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.use_existing_regions_checkbox = MCheckBox(self.tr("Use existing text regions"))
        self.use_existing_regions_checkbox.setToolTip(
            self.tr("Keep edited text regions on each page and continue with recognition and translation. Pages without regions are detected automatically.")
        )
        self.use_existing_regions_checkbox.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)



        self.translate_button = MPushButton(self.tr("Translate All")).small()
        self.translate_button.setEnabled(True)
        self.translate_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.retranslate_page_button = MPushButton(self.tr("Retranslate")).small()
        self.retranslate_page_button.setEnabled(False)
        retranslate_menu = QtWidgets.QMenu(self.retranslate_page_button)
        self.retranslate_current_page_action = retranslate_menu.addAction(self.tr("Retranslate current page"))
        self.retranslate_all_pages_action = retranslate_menu.addAction(self.tr("Retranslate entire story"))
        self.retranslate_page_button.setMenu(retranslate_menu)
        self.retranslate_page_button.setToolTip(
            self.tr("Translate existing source text again with the selected AI model")
        )
        self.retranslate_page_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.cancel_button = MPushButton(self.tr("Cancel")).small()
        self.cancel_button.setEnabled(False)
        self.cancel_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.batch_report_button = MPushButton(self.tr("Report")).small()
        self.batch_report_button.setEnabled(False)
        self.batch_report_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.retry_failed_button = MPushButton(self.tr("Retry Failed")).small()
        self.retry_failed_button.setProperty("base_text", self.retry_failed_button.text())
        self.retry_failed_button.setEnabled(False)
        self.retry_failed_button.setToolTip(self.tr("Retry pages that failed in the latest batch"))
        self.retry_failed_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.ollama_model_toolbar_label = QtWidgets.QLabel(self.tr("AI Model"))
        self.ollama_model_toolbar_combo = QtWidgets.QComboBox()
        self.ollama_model_toolbar_combo.setMinimumWidth(140)
        self.ollama_model_toolbar_combo.setMaximumWidth(260)
        self.ollama_model_toolbar_combo.setToolTip(
            self.tr("Model used for the next translation")
        )
        self.ollama_model_toolbar_combo.setFocusPolicy(QtCore.Qt.FocusPolicy.StrongFocus)
        self.gemini_connection_indicator = QtWidgets.QLabel()
        self.gemini_connection_indicator.setVisible(False)

        self.translation_settings_button = QtWidgets.QPushButton(self.tr("Configure translation"))
        self.translation_settings_button.clicked.connect(self._open_translation_settings)

        toolbar = QtWidgets.QToolBar(content_widget)
        toolbar.setObjectName("workspaceToolbar")
        toolbar.setMovable(False)
        toolbar.setFloatable(False)
        toolbar.setContentsMargins(8, 4, 8, 4)
        for widget in (
            self.hbutton_group, self.loading, self.ollama_model_toolbar_label,
            self.ollama_model_toolbar_combo, self.translation_settings_button,
            self.gemini_connection_indicator, self.manual_radio, self.automatic_radio,
            self.use_existing_regions_checkbox, self.translate_button,
            self.retranslate_page_button, self.cancel_button, self.retry_failed_button,
            self.batch_report_button,
        ):
            if widget is self.translate_button:
                spacer = QtWidgets.QWidget()
                spacer.setSizePolicy(QtWidgets.QSizePolicy.Expanding, QtWidgets.QSizePolicy.Preferred)
                toolbar.addWidget(spacer)
            if widget in (self.ollama_model_toolbar_label, self.manual_radio, self.translate_button, self.retry_failed_button):
                toolbar.addSeparator()
            widget.setSizePolicy(QtWidgets.QSizePolicy.Maximum, QtWidgets.QSizePolicy.Fixed)
            toolbar.addWidget(widget)
        self._workspace_toolbar = toolbar
        extension = toolbar.findChild(QtWidgets.QToolButton, "qt_toolbar_ext_button")
        extension.menu().aboutToShow.connect(self._populate_toolbar_overflow)

        self.search_panel = SearchReplacePanel(self)
        self.search_panel.setObjectName("workspaceSearchPanel")
        self.search_panel.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)

        left_layout = QtWidgets.QVBoxLayout()
        left_layout.setContentsMargins(12, 12, 12, 12)

        self.image_card_layout = None
        left_layout.addWidget(self.page_list)
        left_widget = QtWidgets.QWidget()
        left_widget.setObjectName("workspaceLeftPanel")
        left_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        left_widget.setLayout(left_layout)

        self.central_stack = QtWidgets.QStackedWidget()

        self.drag_browser = MDragFileButton(text=self.tr("Click or drag files here"), multiple=True)
        self.drag_browser.set_dayu_svg("attachment_line.svg")
        self.drag_browser.set_dayu_filters(
            [
                ".png",
                ".jpg",
                ".jpeg",
                ".webp",
                ".bmp",
                ".avif",
                ".zip",
                ".cbz",
                ".cbr",
                ".cb7",
                ".cbt",
                ".pdf",
                ".epub",
                ".mxpr",
                ".psd",
            ]
        )
        self.drag_browser.setToolTip(
            self.tr("Import Images, PDFs, Epubs or Comic Book Archive Files(cbr, cbz, etc)")
        )
        self.central_stack.addWidget(self.drag_browser)
        self.central_stack.addWidget(self.image_viewer)

        central_widget = QtWidgets.QWidget()
        central_widget.setObjectName("workspaceCanvasPanel")
        central_layout = QtWidgets.QVBoxLayout(central_widget)
        central_layout.addWidget(self.central_stack)
        central_layout.setContentsMargins(10, 10, 10, 10)

        # ─── SECTION 1: TEXT & TRANSLATION ─────────────────────────────
        self.set_all_button = MPushButton(self.tr("Set for all")).small()
        self.set_all_button.setToolTip(
            self.tr("Sets the Source and Target Language on the current page for all pages")
        )
        self.set_all_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        trans_card, trans_card_lay = self._create_tools_card(
            self.tr("Text & Translation"),
            icon_svg="pipeline_translate.svg",
            extra_widget=self.set_all_button,
        )

        lang_layout = QtWidgets.QHBoxLayout()
        lang_layout.setSpacing(6)
        self.s_combo = MComboBox().small()
        self.s_combo.addItems([self.tr(lang) for lang in supported_source_languages])
        self.s_combo.setToolTip(self.tr("Source Language"))

        arrow_label = QtWidgets.QLabel("→")
        arrow_label.setStyleSheet(
            f"color: {dayu_theme.secondary_text_color}; font-size: 13px; font-weight: bold;"
        )
        arrow_label.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)

        self.t_combo = MComboBox().small()
        self.t_combo.addItems([item["label"] for item in self.settings_page.catalog["target_languages"]])
        self.t_combo.setToolTip(self.tr("Target Language"))

        lang_layout.addWidget(self.s_combo, 1)
        lang_layout.addWidget(arrow_label)
        lang_layout.addWidget(self.t_combo, 1)

        text_layout = QtWidgets.QHBoxLayout()
        text_layout.setSpacing(6)

        self.s_text_edit = MTextEdit()
        self.s_text_edit.setFixedHeight(105)
        self.s_text_edit.setMinimumWidth(60)
        self.s_text_edit.setPlaceholderText(self.tr("Source text (OCR)"))

        self.t_text_edit = MTextEdit()
        self.t_text_edit.setFixedHeight(105)
        self.t_text_edit.setMinimumWidth(60)
        self.t_text_edit.setPlaceholderText(self.tr("Translation"))

        text_layout.addWidget(self.s_text_edit, 1)
        text_layout.addWidget(self.t_text_edit, 1)

        trans_card_lay.addLayout(lang_layout)
        trans_card_lay.addLayout(text_layout)

        # ─── SECTION 2: TYPOGRAPHY ─────────────────────────────────────
        typo_card, typo_card_lay = self._create_tools_card(
            self.tr("Typography"),
            icon_svg="pipeline_render.svg",
        )

        font_settings_layout = QtWidgets.QHBoxLayout()
        font_settings_layout.setSpacing(6)

        self.font_dropdown = MFontComboBox().small()
        self.font_dropdown.setToolTip(self.tr("Font"))
        self.default_font_family = self.font_dropdown.currentText()

        self.font_size_dropdown = MDoubleSpinBox().small()
        self.font_size_dropdown.setToolTip(self.tr("Font Size"))
        self.font_size_dropdown.setDecimals(1)
        self.font_size_dropdown.setRange(1.0, 2147483647.0)
        self.font_size_dropdown.setSingleStep(1.0)
        self.font_size_dropdown.setValue(12.0)
        self.font_size_dropdown.setFixedWidth(112)

        font_settings_layout.addWidget(self.font_dropdown, 1)
        font_settings_layout.addWidget(self.font_size_dropdown)

        settings = QSettings("Moxzk", "Moxzk")
        settings.beginGroup("text_rendering")
        dflt_clr = settings.value("color", "#000000")
        dflt_outline_check = settings.value("outline", True, type=bool)
        settings.endGroup()

        main_text_settings_layout = QtWidgets.QHBoxLayout()
        main_text_settings_layout.setSpacing(4)

        self.block_font_color_button = QtWidgets.QPushButton()
        self.block_font_color_button.setToolTip(self.tr("Font Color"))
        self.block_font_color_button.setFixedSize(26, 26)
        self.block_font_color_button.setStyleSheet(
            f"background-color: {dflt_clr}; border: 1px solid {dayu_theme.border_color}; border-radius: 4px;"
        )
        self.block_font_color_button.setProperty("selected_color", dflt_clr)

        self.alignment_tool_group = MToolButtonGroup(orientation=QtCore.Qt.Orientation.Horizontal, exclusive=True)
        alignment_tools = [
            {"svg": "tabler--align-left.svg", "checkable": True, "tooltip": self.tr("Align Left")},
            {"svg": "tabler--align-center.svg", "checkable": True, "tooltip": self.tr("Align Center")},
            {"svg": "tabler--align-right.svg", "checkable": True, "tooltip": self.tr("Align Right")},
        ]
        self.alignment_tool_group.set_button_list(alignment_tools)
        self.alignment_tool_group.set_dayu_checked(1)

        self.bold_button = self.create_tool_button(svg="bold.svg", checkable=True).small()
        self.bold_button.setToolTip(self.tr("Bold"))
        self.italic_button = self.create_tool_button(svg="italic.svg", checkable=True).small()
        self.italic_button.setToolTip(self.tr("Italic"))
        self.underline_button = self.create_tool_button(svg="underline.svg", checkable=True).small()
        self.underline_button.setToolTip(self.tr("Underline"))

        main_text_settings_layout.addWidget(self.block_font_color_button)
        main_text_settings_layout.addWidget(self.alignment_tool_group)
        main_text_settings_layout.addWidget(self.bold_button)
        main_text_settings_layout.addWidget(self.italic_button)
        main_text_settings_layout.addWidget(self.underline_button)
        main_text_settings_layout.addStretch()

        outline_spacing_layout = QtWidgets.QHBoxLayout()
        outline_spacing_layout.setSpacing(6)

        self.outline_checkbox = MCheckBox(self.tr("Outline"))
        self.outline_checkbox.setChecked(dflt_outline_check)

        self.outline_font_color_button = QtWidgets.QPushButton()
        self.outline_font_color_button.setToolTip(self.tr("Outline Color"))
        self.outline_font_color_button.setFixedSize(26, 26)
        self.outline_font_color_button.setStyleSheet(
            f"background-color: white; border: 1px solid {dayu_theme.border_color}; border-radius: 4px;"
        )
        self.outline_font_color_button.setProperty("selected_color", "#ffffff")

        self.outline_width_dropdown = MDoubleSpinBox().small()
        self.outline_width_dropdown.setFixedWidth(96)
        self.outline_width_dropdown.setToolTip(
            self.tr("Outline width: use arrows, type a value, or scroll")
        )
        self.outline_width_dropdown.setRange(0.1, 5.0)
        self.outline_width_dropdown.setSingleStep(0.05)
        self.outline_width_dropdown.setDecimals(2)
        self.outline_width_dropdown.setValue(1.0)

        line_spacing_label = QtWidgets.QLabel(self.tr("Line spacing:"))
        line_spacing_label.setObjectName("toolsSubLabel")
        line_spacing_label.setToolTip(self.tr("Line spacing: use arrows, type a value, or scroll"))

        self.line_spacing_spinbox = MDoubleSpinBox().small()
        self.line_spacing_spinbox.setToolTip(line_spacing_label.toolTip())
        self.line_spacing_spinbox.setRange(0.1, 5.0)
        self.line_spacing_spinbox.setSingleStep(0.1)
        self.line_spacing_spinbox.setDecimals(2)
        self.line_spacing_spinbox.setValue(1.0)
        self.line_spacing_spinbox.setFixedWidth(96)

        outline_spacing_layout.addWidget(self.outline_checkbox)
        outline_spacing_layout.addWidget(self.outline_font_color_button)
        outline_spacing_layout.addWidget(self.outline_width_dropdown)
        outline_spacing_layout.addStretch()
        line_spacing_layout = QtWidgets.QHBoxLayout()
        line_spacing_layout.addWidget(line_spacing_label)
        line_spacing_layout.addWidget(self.line_spacing_spinbox)
        line_spacing_layout.addStretch()

        rotation_layout = QtWidgets.QHBoxLayout()
        rotation_label = QtWidgets.QLabel(self.tr("Rotation:"))
        rotation_label.setObjectName("toolsSubLabel")
        self.rotation_spinbox = MDoubleSpinBox().small()
        self.rotation_spinbox.setRange(-360.0, 360.0)
        self.rotation_spinbox.setDecimals(1)
        self.rotation_spinbox.setSingleStep(1.0)
        self.rotation_spinbox.setSuffix("°")
        self.rotation_spinbox.setToolTip(self.tr("Text rotation: type an angle, use arrows, or scroll; 0 resets it"))
        self.rotation_spinbox.setFixedWidth(100)
        self.rotation_spinbox.setEnabled(False)
        rotation_label.setBuddy(self.rotation_spinbox)
        rotation_layout.addWidget(rotation_label)
        rotation_layout.addWidget(self.rotation_spinbox)
        rotation_layout.addStretch()

        emotion_layout = QtWidgets.QHBoxLayout()
        emotion_layout.setSpacing(6)

        self.emotion_fonts_status = QtWidgets.QLabel(self.tr("รูปแบบ: บทพูดปกติ"))
        self.emotion_fonts_status.setObjectName("emotionStatusBadge")
        self.font_auto_button = QtWidgets.QPushButton(self.tr("ใช้ฟอนต์อัตโนมัติ"))
        self.font_auto_button.setToolTip(self.tr("ยกเลิกการเลือกฟอนต์เองสำหรับกล่องข้อความที่เลือก"))
        self.font_auto_button.setEnabled(False)

        emotion_layout.addWidget(self.emotion_fonts_status)
        emotion_layout.addWidget(self.font_auto_button)
        emotion_layout.addStretch()

        typo_card_lay.addLayout(font_settings_layout)
        typo_card_lay.addLayout(main_text_settings_layout)
        typo_card_lay.addLayout(outline_spacing_layout)
        typo_card_lay.addLayout(line_spacing_layout)
        typo_card_lay.addLayout(rotation_layout)
        typo_card_lay.addLayout(emotion_layout)
        self.text_tools_layout = typo_card_lay

        # ─── SECTION 3: TEXT BOXES ─────────────────────────────────────
        box_card, box_card_lay = self._create_tools_card(
            self.tr("Box Drawing"),
            icon_svg="select.svg",
        )

        box_tools_lay = QtWidgets.QHBoxLayout()
        box_tools_lay.setSpacing(4)

        self.box_button = self.create_tool_button(svg="select.svg", checkable=True)
        self.box_button.setToolTip(self.tr("Draw or Select Text Boxes"))
        self.box_button.clicked.connect(self.toggle_box_tool)
        self.tool_buttons["box"] = self.box_button

        self.pan_button = self.create_tool_button(svg="pan_tool.svg", checkable=True)
        self.pan_button.setToolTip(self.tr("Pan Image"))
        self.pan_button.clicked.connect(self.toggle_pan_tool)
        self.tool_buttons["pan"] = self.pan_button

        self.draw_blklist_blks = self.create_tool_button(svg="gridicons--create.svg")
        self.draw_blklist_blks.setToolTip(
            self.tr(
                "Draws all the Text Blocks in the existing Text Block List\n"
                "back on the Image (for further editing)"
            )
        )

        self.clear_rectangles_button = self.create_tool_button(svg="clear-outlined.svg")
        self.clear_rectangles_button.setToolTip(self.tr("Remove all the Boxes on the Image"))

        self.delete_button = self.create_tool_button(svg="trash_line.svg", checkable=False)
        self.delete_button.setToolTip(self.tr("Delete Selected Box"))

        box_tools_lay.addWidget(self.box_button)
        box_tools_lay.addWidget(self.pan_button)
        box_tools_lay.addWidget(self.draw_blklist_blks)
        box_tools_lay.addWidget(self.clear_rectangles_button)
        box_tools_lay.addWidget(self.delete_button)
        box_tools_lay.addStretch()

        resize_lay = QtWidgets.QHBoxLayout()
        resize_lay.setSpacing(6)

        resize_label = QtWidgets.QLabel(self.tr("Resize boxes:"))
        resize_label.setObjectName("toolsSubLabel")
        resize_label.setToolTip(self.tr("Increase or decrease the size of all text boxes"))

        self.change_all_blocks_size_dec = self.create_tool_button(svg="minus_line.svg").small()
        self.change_all_blocks_size_dec.setToolTip(self.tr("Reduce the size of all blocks"))

        self.change_all_blocks_size_diff = MLineEdit()
        self.change_all_blocks_size_diff.setFixedWidth(64)
        self.change_all_blocks_size_diff.setText("3")
        int_validator = QIntValidator()
        self.change_all_blocks_size_diff.setValidator(int_validator)
        self.change_all_blocks_size_diff.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)

        self.change_all_blocks_size_inc = self.create_tool_button(svg="add_line.svg").small()
        self.change_all_blocks_size_inc.setToolTip(self.tr("Increase the size of all blocks"))

        px_label = QtWidgets.QLabel("px")
        px_label.setObjectName("toolsSubLabel")

        resize_lay.addWidget(resize_label)
        resize_lay.addWidget(self.change_all_blocks_size_dec)
        resize_lay.addWidget(self.change_all_blocks_size_diff)
        resize_lay.addWidget(self.change_all_blocks_size_inc)
        resize_lay.addWidget(px_label)
        resize_lay.addStretch()

        box_card_lay.addLayout(box_tools_lay)
        box_card_lay.addLayout(resize_lay)

        # ─── SECTION 4: INPAINTING & RETOUCH ───────────────────────────
        inp_card, inp_card_lay = self._create_tools_card(
            self.tr("Inpainting"),
            icon_svg="pipeline_clean.svg",
        )

        inp_tools_lay = QtWidgets.QHBoxLayout()
        inp_tools_lay.setSpacing(4)

        self.brush_button = self.create_tool_button(svg="brush-fill.svg", checkable=True)
        self.brush_button.setToolTip(self.tr("Draw Brush Strokes for Cleaning Image"))
        self.brush_button.clicked.connect(self.toggle_brush_tool)
        self.tool_buttons["brush"] = self.brush_button

        self.eraser_button = self.create_tool_button(svg="eraser_fill.svg", checkable=True)
        self.eraser_button.setToolTip(self.tr("Erase Brush Strokes"))
        self.eraser_button.clicked.connect(self.toggle_eraser_tool)
        self.tool_buttons["eraser"] = self.eraser_button

        self.repair_button = self.create_tool_button(svg="edit_fill.svg", checkable=True)
        self.repair_button.setToolTip(self.tr("Repair Brush (Alt+click to sample color)"))
        self.repair_button.clicked.connect(self.toggle_repair_tool)
        self.tool_buttons["repair"] = self.repair_button

        inp_tools_lay.addWidget(self.brush_button)
        inp_tools_lay.addWidget(self.eraser_button)
        inp_tools_lay.addWidget(self.repair_button)
        inp_tools_lay.addStretch()

        size_lay = QtWidgets.QHBoxLayout()
        size_lay.setSpacing(6)

        size_label = QtWidgets.QLabel(self.tr("Brush size:"))
        size_label.setObjectName("toolsSubLabel")

        self.brush_eraser_slider = MSlider()
        self.brush_eraser_slider.setMinimum(1)
        self.brush_eraser_slider.setMaximum(100)
        self.brush_eraser_slider.setValue(10)
        self.brush_eraser_slider.setToolTip(self.tr("Brush/Eraser Size Slider"))
        self.brush_eraser_slider.valueChanged.connect(self.set_brush_eraser_size)

        self.brush_size_label = QtWidgets.QLabel(f"{self.brush_eraser_slider.value()} px")
        self.brush_size_label.setObjectName("brushSizeBadge")
        self.brush_size_label.setAlignment(QtCore.Qt.AlignmentFlag.AlignCenter)
        self.brush_size_label.setFixedWidth(52)
        self.brush_eraser_slider.valueChanged.connect(
            lambda v: self.brush_size_label.setText(f"{v} px")
        )

        size_lay.addWidget(size_label)
        size_lay.addWidget(self.brush_eraser_slider, 1)
        size_lay.addWidget(self.brush_size_label)

        action_lay = QtWidgets.QHBoxLayout()
        action_lay.setSpacing(6)

        self.clean_mask_button = MPushButton(
            text=self.tr("Clean Masked Area"),
            icon=MPixmap("pipeline_clean.svg"),
        ).primary().small()
        self.clean_mask_button.setToolTip(self.tr("Run image cleaning on the red mask"))

        self.clear_brush_strokes_button = MPushButton(
            text=self.tr("Clear"),
            icon=MPixmap("clear-outlined.svg"),
        ).small()
        self.clear_brush_strokes_button.setToolTip(self.tr("Remove all the brush strokes on the Image"))

        action_lay.addWidget(self.clean_mask_button, 1)
        action_lay.addWidget(self.clear_brush_strokes_button)

        inp_card_lay.addLayout(inp_tools_lay)
        inp_card_lay.addLayout(size_lay)
        inp_card_lay.addLayout(action_lay)
        self.preview_text_clean_button = MPushButton(
            text=self.tr("Preview text clean…"), icon=MPixmap("pipeline_clean.svg")
        ).small()
        self.preview_text_clean_button.setToolTip(
            self.tr("Choose text, inspect or edit its mask, and preview Clean before applying")
        )
        inp_card_lay.addWidget(self.preview_text_clean_button)

        # ─── TOOLS WRAPPER & SCROLL AREA ───────────────────────────────
        tools_widget = QtWidgets.QWidget()
        tools_widget.setObjectName("workspaceToolsContent")
        tools_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        tools_layout = QtWidgets.QVBoxLayout(tools_widget)
        tools_layout.setContentsMargins(8, 8, 8, 8)
        tools_layout.setSpacing(8)

        tools_layout.addWidget(trans_card)
        tools_layout.addWidget(typo_card)
        tools_layout.addWidget(box_card)
        tools_layout.addWidget(inp_card)
        tools_layout.addStretch()

        tools_scroll = QtWidgets.QScrollArea()
        tools_scroll.setObjectName("workspaceToolsScroll")
        tools_scroll.viewport().setObjectName("workspaceToolsViewport")
        tools_scroll.setFrameShape(QtWidgets.QFrame.Shape.NoFrame)
        tools_scroll.setWidgetResizable(True)
        tools_scroll.setWidget(tools_widget)
        tools_scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        tools_scroll.setVerticalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAsNeeded)
        tools_scroll.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        right_widget = QtWidgets.QWidget()
        right_widget.setObjectName("workspaceRightPanel")
        right_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        right_widget_layout = QtWidgets.QVBoxLayout(right_widget)
        right_widget_layout.setContentsMargins(0, 0, 0, 0)
        right_widget_layout.setSpacing(0)
        self.add_text_button = MPushButton(
            text=self.tr("Add text"), icon=MPixmap("add_line.svg")
        ).small()
        self.add_text_button.setToolTip(self.tr("Place a new text object on the current image"))
        self.add_text_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        tools_header = QtWidgets.QHBoxLayout()
        tools_header.setContentsMargins(8, 8, 8, 0)
        tools_header.addWidget(self.add_text_button)
        right_widget_layout.addLayout(tools_header)
        right_widget_layout.addWidget(tools_scroll)

        self.context_panel = TranslationContextPanel(self.settings_page.ui.llms_page)
        self.settings_page.ui.llms_page.open_story_context.clicked.connect(self._open_story_context)
        context_scroll = QtWidgets.QScrollArea()
        context_scroll.setWidgetResizable(True)
        context_scroll.setFrameShape(QtWidgets.QFrame.Shape.NoFrame)
        context_scroll.setWidget(self.context_panel)
        context_scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        self.layers_panel = TextLayersPanel()
        self.ocr_review_panel = OCRReviewPanel()
        self.inspector_stack = QtWidgets.QStackedWidget()
        self.inspector_tabs = QtWidgets.QTabBar()
        self.inspector_tabs.setObjectName("inspectorPanelTabs")
        self.inspector_tabs.setAccessibleName(self.tr("Panel"))
        self.inspector_tabs.setShape(QtWidgets.QTabBar.RoundedEast)
        self.inspector_tabs.setExpanding(False)
        self.inspector_tabs.setDrawBase(False)
        self.inspector_tabs.setIconSize(QtCore.QSize(20, 20))
        self.inspector_panels = {
            "tools": right_widget, "layers": self.layers_panel, "search": self.search_panel,
            "ocr": self.ocr_review_panel, "story": context_scroll,
        }
        self.inspector_panel_icons = {}
        for key, label, icon in (
            ("tools", "Tools", "settings.svg"),
            ("layers", "Text layers", "tree_view.svg"),
            ("search", "Search", "search_line.svg"),
            ("ocr", "OCR review", "pipeline_translate.svg"),
            ("story", "Story context", "mdi--comic-thought-bubble-outline.svg"),
        ):
            self.inspector_stack.addWidget(self.inspector_panels[key])
            index = self.inspector_tabs.addTab(self.tr(label))
            self.inspector_tabs.setTabData(index, key)
            self.inspector_tabs.setTabToolTip(index, self.tr(label))
            self.inspector_panel_icons[key] = icon
        self._refresh_inspector_icons()
        self.inspector_tabs.currentChanged.connect(self.inspector_stack.setCurrentIndex)
        self.inspector_stack.currentChanged.connect(self.inspector_tabs.setCurrentIndex)
        self.inspector_stack.currentChanged.connect(self._sync_search_tab_button)
        inspector = QtWidgets.QFrame()
        inspector.setObjectName("workspaceInspectorFrame")
        inspector_layout = QtWidgets.QHBoxLayout(inspector)
        inspector_layout.setContentsMargins(8, 8, 4, 8)
        inspector_layout.setSpacing(4)
        inspector_layout.addWidget(self.inspector_stack, 1)
        inspector_layout.addWidget(self.inspector_tabs, 0, QtCore.Qt.AlignTop)
        self._tools_scroll = tools_scroll
        self._tools_content = tools_widget
        self._inspector_frame = inspector
        tools_widget.installEventFilter(self)
        self._sync_tools_minimum_width()

        splitter = QtWidgets.QSplitter()
        splitter.setChildrenCollapsible(False)
        splitter.addWidget(left_widget)
        splitter.addWidget(central_widget)
        splitter.addWidget(inspector)

        right_widget.setMinimumWidth(280)
        self.page_list.setMinimumWidth(150)
        self.page_list.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarAlwaysOff)
        splitter.setSizes([240, 1000, 440])

        splitter.setStretchFactor(0, 0)
        splitter.setStretchFactor(1, 1)
        splitter.setStretchFactor(2, 0)

        content_layout = QtWidgets.QVBoxLayout()
        content_layout.setContentsMargins(8, 8, 8, 8)
        content_layout.setSpacing(8)
        content_layout.addWidget(toolbar)
        self.workflow_status = QtWidgets.QLabel()
        self.workflow_status.setWordWrap(True)
        self.workflow_status.setContentsMargins(12, 0, 12, 0)
        content_layout.addWidget(self.workflow_status)
        content_layout.addWidget(self.progress_bar)
        content_layout.addWidget(splitter)

        content_layout.setStretchFactor(toolbar, 0)
        content_layout.setStretchFactor(splitter, 1)

        content_widget.setLayout(content_layout)

        return content_widget

    def _populate_toolbar_overflow(self):
        # Qt omits default-widget actions from overflow outside QMainWindow toolbars.
        toolbar = self._workspace_toolbar
        menu = toolbar.findChild(QtWidgets.QToolButton, "qt_toolbar_ext_button").menu()
        menu.clear()
        for action in toolbar.actions():
            widget = toolbar.widgetForAction(action)
            if widget is None or widget.isVisibleTo(toolbar):
                continue
            if isinstance(widget, QtWidgets.QAbstractButton):
                buttons = [widget]
            elif isinstance(widget, QtWidgets.QComboBox):
                choices = menu.addMenu(widget.toolTip() or widget.accessibleName() or self.tr("AI Model"))
                for index in range(widget.count()):
                    choice = choices.addAction(widget.itemText(index))
                    choice.setCheckable(True)
                    choice.setChecked(index == widget.currentIndex())
                    choice.triggered.connect(lambda _checked=False, combo=widget, i=index: combo.setCurrentIndex(i))
                continue
            else:
                buttons = widget.findChildren(QtWidgets.QAbstractButton)
            for button in buttons:
                item = menu.addAction(button.icon(), button.text())
                item.setEnabled(button.isEnabled())
                item.setCheckable(button.isCheckable())
                item.setChecked(button.isChecked())
                item.triggered.connect(button.click)

    def _sync_tools_minimum_width(self):
        self._tools_content.ensurePolished()
        minimum = self._tools_content.minimumSizeHint().width()
        scrollbar = self._tools_scroll.style().pixelMetric(QtWidgets.QStyle.PM_ScrollBarExtent)
        self._tools_scroll.setMinimumWidth(minimum + scrollbar + 2)
        self._inspector_frame.setMinimumWidth(max(420, minimum + scrollbar + self.inspector_tabs.sizeHint().width() + 18))

    def _refresh_inspector_icons(self):
        for index in range(self.inspector_tabs.count()):
            key = self.inspector_tabs.tabData(index)
            self.inspector_tabs.setTabIcon(index, MIcon(self.inspector_panel_icons[key]))

    def create_tool_button(self, text: str = "", svg: str = "", checkable: bool = False):
        if text:
            button = MToolButton().svg(svg).text_beside_icon()
            button.setText(text)
        else:
            button = MToolButton().svg(svg)

        button.setCheckable(True) if checkable else button.setCheckable(False)

        return button
