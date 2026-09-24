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
from app.ui.search_replace_panel import SearchReplacePanel
from app.ui.text_layers_panel import TextLayersPanel
from app.ui.ocr_review_panel import OCRReviewPanel
from app.ui.translation_context_panel import TranslationContextPanel
from app.ui.main_window.constants import supported_source_languages, supported_target_languages


class WorkspaceMixin:
    def _create_main_content(self):
        content_widget = QtWidgets.QWidget()
        content_widget.setObjectName("workspaceRoot")

        header_layout = QtWidgets.QHBoxLayout()
        header_layout.setContentsMargins(12, 8, 12, 8)
        header_layout.setSpacing(6)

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

        self.webtoon_toggle = MToolButton()
        self.webtoon_toggle.set_dayu_svg("webtoon-toggle.svg")
        self.webtoon_toggle.huge()
        self.webtoon_toggle.setCheckable(True)
        self.webtoon_toggle.setToolTip(
            self.tr("Toggle Webtoon Mode. " "For comics that are read in long vertical strips")
        )
        self.webtoon_toggle.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.translate_button = MPushButton(self.tr("Translate All"))
        self.translate_button.setEnabled(True)
        self.translate_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.retranslate_page_button = MPushButton(self.tr("Retranslate Page"))
        self.retranslate_page_button.setEnabled(False)
        self.retranslate_page_button.setToolTip(
            self.tr("Translate the current page again with the selected AI model")
        )
        self.retranslate_page_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.cancel_button = MPushButton(self.tr("Cancel"))
        self.cancel_button.setEnabled(True)
        self.cancel_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.batch_report_button = MPushButton(self.tr("Report"))
        self.batch_report_button.setEnabled(False)
        self.batch_report_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)
        self.retry_failed_button = MPushButton(self.tr("Retry Failed"))
        self.retry_failed_button.setProperty("base_text", self.retry_failed_button.text())
        self.retry_failed_button.setEnabled(False)
        self.retry_failed_button.setToolTip(self.tr("Retry pages that failed in the latest batch"))
        self.retry_failed_button.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        self.ollama_model_toolbar_label = QtWidgets.QLabel(self.tr("AI Model"))
        self.ollama_model_toolbar_combo = QtWidgets.QComboBox()
        self.ollama_model_toolbar_combo.setMinimumWidth(170)
        self.ollama_model_toolbar_combo.setMaximumWidth(260)
        self.ollama_model_toolbar_combo.setToolTip(
            self.tr("Ollama model used for the next translation")
        )
        self.ollama_model_toolbar_combo.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        header_layout.addWidget(self.hbutton_group)
        header_layout.addWidget(self.loading)
        header_layout.addStretch()
        header_layout.addWidget(self.ollama_model_toolbar_label)
        header_layout.addWidget(self.ollama_model_toolbar_combo)
        header_layout.addWidget(self.webtoon_toggle)
        header_layout.addWidget(self.manual_radio)
        header_layout.addWidget(self.automatic_radio)
        header_layout.addWidget(self.translate_button)
        header_layout.addWidget(self.retranslate_page_button)
        header_layout.addWidget(self.cancel_button)
        header_layout.addWidget(self.retry_failed_button)
        header_layout.addWidget(self.batch_report_button)

        toolbar = QtWidgets.QWidget(content_widget)
        toolbar.setObjectName("workspaceToolbar")
        toolbar.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        toolbar.setLayout(header_layout)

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

        right_layout = QtWidgets.QVBoxLayout()
        right_layout.setContentsMargins(14, 14, 14, 14)
        right_layout.setSpacing(12)

        input_layout = QtWidgets.QHBoxLayout()

        s_combo_text_layout = QtWidgets.QVBoxLayout()
        self.s_combo = MComboBox().medium()
        self.s_combo.addItems([self.tr(lang) for lang in supported_source_languages])
        self.s_combo.setToolTip(self.tr("Source Language"))
        s_combo_text_layout.addWidget(self.s_combo)
        self.s_text_edit = MTextEdit()
        self.s_text_edit.setFixedHeight(120)
        s_combo_text_layout.addWidget(self.s_text_edit)
        input_layout.addLayout(s_combo_text_layout)

        t_combo_text_layout = QtWidgets.QVBoxLayout()
        self.t_combo = MComboBox().medium()
        self.t_combo.addItems([self.tr(lang) for lang in supported_target_languages])
        self.t_combo.setToolTip(self.tr("Target Language"))
        t_combo_text_layout.addWidget(self.t_combo)
        self.t_text_edit = MTextEdit()
        self.t_text_edit.setFixedHeight(120)
        t_combo_text_layout.addWidget(self.t_text_edit)
        input_layout.addLayout(t_combo_text_layout)

        text_render_layout = QtWidgets.QVBoxLayout()
        text_render_layout.setSpacing(8)
        font_settings_layout = QtWidgets.QHBoxLayout()

        self.font_dropdown = MFontComboBox().small()
        self.font_dropdown.setToolTip(self.tr("Font"))
        self.default_font_family = self.font_dropdown.currentText()
        self.font_size_dropdown = MComboBox().small()
        self.font_size_dropdown.setToolTip(self.tr("Font Size"))
        self.font_size_dropdown.addItems(
            ["4", "6", "8", "9", "10", "11", "12", "14", "16", "18", "20", "22", "24", "28", "32", "36", "48", "72"]
        )
        self.font_size_dropdown.setCurrentText("12")
        self.font_size_dropdown.setFixedWidth(84)
        self.font_size_dropdown.set_editable(True)

        self.line_spacing_spinbox = MDoubleSpinBox().small()
        self.line_spacing_spinbox.setToolTip(self.tr("Line spacing: use arrows, type a value, or scroll"))
        self.line_spacing_spinbox.setRange(0.1, 5.0)
        self.line_spacing_spinbox.setSingleStep(0.1)
        self.line_spacing_spinbox.setDecimals(2)
        self.line_spacing_spinbox.setValue(1.0)
        self.line_spacing_spinbox.setFixedWidth(74)
        line_spacing_label = QtWidgets.QLabel(self.tr("Line spacing / ระยะบรรทัด"))
        line_spacing_label.setToolTip(self.line_spacing_spinbox.toolTip())

        font_settings_layout.addWidget(self.font_dropdown)
        font_settings_layout.addWidget(self.font_size_dropdown)
        font_settings_layout.addStretch()

        spacing_layout = QtWidgets.QHBoxLayout()
        spacing_layout.addWidget(line_spacing_label)
        spacing_layout.addWidget(self.line_spacing_spinbox)
        spacing_layout.addStretch()

        self.emotion_fonts_status = QtWidgets.QLabel(self.tr("รูปแบบ: บทพูดปกติ"))
        self.font_auto_button = QtWidgets.QPushButton(self.tr("ใช้ฟอนต์อัตโนมัติ"))
        self.font_auto_button.setToolTip(self.tr("ยกเลิกการเลือกฟอนต์เองสำหรับกล่องข้อความที่เลือก"))
        self.font_auto_button.setEnabled(False)
        emotion_status_layout = QtWidgets.QHBoxLayout()
        emotion_status_layout.addWidget(self.emotion_fonts_status)
        emotion_status_layout.addWidget(self.font_auto_button)
        emotion_status_layout.addStretch()

        main_text_settings_layout = QtWidgets.QHBoxLayout()

        settings = QSettings("Moxzk", "Moxzk")
        settings.beginGroup("text_rendering")
        dflt_clr = settings.value("color", "#000000")
        dflt_outline_check = settings.value("outline", True, type=bool)
        settings.endGroup()

        self.block_font_color_button = QtWidgets.QPushButton()
        self.block_font_color_button.setToolTip(self.tr("Font Color"))
        self.block_font_color_button.setFixedSize(30, 30)
        self.block_font_color_button.setStyleSheet(f"background-color: {dflt_clr}; border: none; border-radius: 5px;")
        self.block_font_color_button.setProperty("selected_color", dflt_clr)

        self.alignment_tool_group = MToolButtonGroup(orientation=QtCore.Qt.Horizontal, exclusive=True)
        alignment_tools = [
            {"svg": "tabler--align-left.svg", "checkable": True, "tooltip": "Align Left"},
            {"svg": "tabler--align-center.svg", "checkable": True, "tooltip": "Align Center"},
            {"svg": "tabler--align-right.svg", "checkable": True, "tooltip": "Align Right"},
        ]
        self.alignment_tool_group.set_button_list(alignment_tools)
        self.alignment_tool_group.set_dayu_checked(1)

        self.bold_button = self.create_tool_button(svg="bold.svg", checkable=True)
        self.bold_button.setToolTip(self.tr("Bold"))
        self.italic_button = self.create_tool_button(svg="italic.svg", checkable=True)
        self.italic_button.setToolTip(self.tr("Italic"))
        self.underline_button = self.create_tool_button(svg="underline.svg", checkable=True)
        self.underline_button.setToolTip(self.tr("Underline"))

        main_text_settings_layout.addWidget(self.block_font_color_button)
        main_text_settings_layout.addWidget(self.alignment_tool_group)
        main_text_settings_layout.addWidget(self.bold_button)
        main_text_settings_layout.addWidget(self.italic_button)
        main_text_settings_layout.addWidget(self.underline_button)
        main_text_settings_layout.addStretch()

        outline_settings_layout = QtWidgets.QHBoxLayout()

        self.outline_checkbox = MCheckBox(self.tr("Outline"))
        self.outline_checkbox.setChecked(dflt_outline_check)

        self.outline_font_color_button = QtWidgets.QPushButton()
        self.outline_font_color_button.setToolTip(self.tr("Outline Color"))
        self.outline_font_color_button.setFixedSize(30, 30)
        self.outline_font_color_button.setStyleSheet("background-color: white; border: none; border-radius: 5px;")
        self.outline_font_color_button.setProperty("selected_color", "#ffffff")

        self.outline_width_dropdown = MDoubleSpinBox().small()
        self.outline_width_dropdown.setFixedWidth(74)
        self.outline_width_dropdown.setToolTip(
            self.tr("Outline width: use arrows, type a value, or scroll")
        )
        self.outline_width_dropdown.setRange(0.1, 5.0)
        self.outline_width_dropdown.setSingleStep(0.05)
        self.outline_width_dropdown.setDecimals(2)
        self.outline_width_dropdown.setValue(1.0)

        outline_settings_layout.addWidget(self.outline_checkbox)
        outline_settings_layout.addWidget(self.outline_font_color_button)
        outline_settings_layout.addWidget(self.outline_width_dropdown)
        outline_settings_layout.addStretch()

        rendering_divider_top = MDivider()
        rendering_divider_bottom = MDivider()
        text_render_layout.addWidget(rendering_divider_top)
        text_render_layout.addLayout(font_settings_layout)
        text_render_layout.addLayout(spacing_layout)
        text_render_layout.addLayout(emotion_status_layout)
        text_render_layout.addLayout(main_text_settings_layout)
        text_render_layout.addLayout(outline_settings_layout)
        text_render_layout.addWidget(rendering_divider_bottom)

        tools_widget = QtWidgets.QWidget()
        tools_widget.setObjectName("workspaceToolsContent")
        tools_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        tools_layout = QtWidgets.QVBoxLayout()

        misc_lay = QtWidgets.QHBoxLayout()

        self.pan_button = self.create_tool_button(svg="pan_tool.svg", checkable=True)
        self.pan_button.setToolTip(self.tr("Pan Image"))
        self.pan_button.clicked.connect(self.toggle_pan_tool)
        self.tool_buttons["pan"] = self.pan_button

        self.set_all_button = MPushButton(self.tr("Set for all"))
        self.set_all_button.setToolTip(
            self.tr("Sets the Source and Target Language on the current page for all pages")
        )

        misc_lay.addWidget(self.pan_button)
        misc_lay.addWidget(self.set_all_button)
        misc_lay.addStretch()

        box_tools_lay = QtWidgets.QHBoxLayout()

        self.box_button = self.create_tool_button(svg="select.svg", checkable=True)
        self.box_button.setToolTip(self.tr("Draw or Select Text Boxes"))
        self.box_button.clicked.connect(self.toggle_box_tool)
        self.tool_buttons["box"] = self.box_button

        self.add_text_button = self.create_tool_button(text=self.tr("Add text"), svg="add_line.svg")
        self.add_text_button.setToolTip(self.tr("Place a new text object on the current image"))

        self.delete_button = self.create_tool_button(svg="trash_line.svg", checkable=False)
        self.delete_button.setToolTip(self.tr("Delete Selected Box"))

        self.clear_rectangles_button = self.create_tool_button(svg="clear-outlined.svg")
        self.clear_rectangles_button.setToolTip(self.tr("Remove all the Boxes on the Image"))

        self.draw_blklist_blks = self.create_tool_button(svg="gridicons--create.svg")
        self.draw_blklist_blks.setToolTip(
            self.tr(
                "Draws all the Text Blocks in the existing Text Block List\n"
                "back on the Image (for further editing)"
            )
        )

        box_tools_lay.addWidget(self.box_button)
        box_tools_lay.addWidget(self.add_text_button)
        box_tools_lay.addWidget(self.delete_button)
        box_tools_lay.addWidget(self.clear_rectangles_button)
        box_tools_lay.addWidget(self.draw_blklist_blks)

        self.change_all_blocks_size_dec = self.create_tool_button(svg="minus_line.svg")
        self.change_all_blocks_size_dec.setToolTip(self.tr("Reduce the size of all blocks"))

        self.change_all_blocks_size_diff = MLineEdit()
        self.change_all_blocks_size_diff.setFixedWidth(30)
        self.change_all_blocks_size_diff.setText("3")

        int_validator = QIntValidator()
        self.change_all_blocks_size_diff.setValidator(int_validator)
        self.change_all_blocks_size_diff.setAlignment(QtCore.Qt.AlignCenter)

        self.change_all_blocks_size_inc = self.create_tool_button(svg="add_line.svg")
        self.change_all_blocks_size_inc.setToolTip(self.tr("Increase the size of all blocks"))

        box_tools_lay.addStretch()
        box_tools_lay.addWidget(self.change_all_blocks_size_dec)
        box_tools_lay.addWidget(self.change_all_blocks_size_diff)
        box_tools_lay.addWidget(self.change_all_blocks_size_inc)
        box_tools_lay.addStretch()

        inp_tools_lay = QtWidgets.QHBoxLayout()

        self.brush_button = self.create_tool_button(svg="brush-fill.svg", checkable=True)
        self.brush_button.setToolTip(self.tr("Draw Brush Strokes for Cleaning Image"))
        self.brush_button.clicked.connect(self.toggle_brush_tool)
        self.tool_buttons["brush"] = self.brush_button

        self.eraser_button = self.create_tool_button(svg="eraser_fill.svg", checkable=True)
        self.eraser_button.setToolTip(self.tr("Erase Brush Strokes"))
        self.eraser_button.clicked.connect(self.toggle_eraser_tool)
        self.tool_buttons["eraser"] = self.eraser_button

        self.clear_brush_strokes_button = self.create_tool_button(svg="clear-outlined.svg")
        self.clear_brush_strokes_button.setToolTip(self.tr("Remove all the brush strokes on the Image"))

        self.clean_mask_button = self.create_tool_button(
            text=self.tr("Clean Masked Area"),
            svg="pipeline_clean.svg",
        )
        self.clean_mask_button.setToolTip(self.tr("Run image cleaning on the red mask"))

        self.repair_button = self.create_tool_button(svg="edit_fill.svg", checkable=True)
        self.repair_button.setToolTip(self.tr("Repair Brush (Alt+click to sample color)"))
        self.repair_button.clicked.connect(self.toggle_repair_tool)
        self.tool_buttons["repair"] = self.repair_button

        inp_tools_lay.addWidget(self.brush_button)
        inp_tools_lay.addWidget(self.eraser_button)
        inp_tools_lay.addWidget(self.clear_brush_strokes_button)
        inp_tools_lay.addWidget(self.clean_mask_button)
        inp_tools_lay.addWidget(self.repair_button)
        inp_tools_lay.addStretch()

        self.brush_eraser_slider = MSlider()
        self.brush_eraser_slider.setMinimum(1)
        self.brush_eraser_slider.setMaximum(100)
        self.brush_eraser_slider.setValue(10)
        self.brush_eraser_slider.setToolTip(self.tr("Brush/Eraser Size Slider"))
        self.brush_eraser_slider.valueChanged.connect(self.set_brush_eraser_size)

        tools_layout.addLayout(misc_lay)
        box_div = MDivider(self.tr("Box Drawing"))
        tools_layout.addWidget(box_div)
        tools_layout.addLayout(box_tools_lay)

        inp_div = MDivider(self.tr("Inpainting"))
        tools_layout.addWidget(inp_div)
        tools_layout.addLayout(inp_tools_lay)
        tools_layout.addWidget(self.brush_eraser_slider)
        tools_layout.addStretch()
        tools_layout.setContentsMargins(0, 0, 0, 0)
        tools_layout.setSpacing(8)
        tools_widget.setLayout(tools_layout)

        tools_scroll = QtWidgets.QScrollArea()
        tools_scroll.setObjectName("workspaceToolsScroll")
        tools_scroll.viewport().setObjectName("workspaceToolsViewport")
        tools_scroll.setFrameShape(QtWidgets.QFrame.Shape.NoFrame)
        tools_scroll.setWidgetResizable(True)
        tools_scroll.setWidget(tools_widget)
        tools_scroll.setHorizontalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        tools_scroll.setVerticalScrollBarPolicy(QtCore.Qt.ScrollBarPolicy.ScrollBarAsNeeded)
        tools_scroll.setFocusPolicy(QtCore.Qt.FocusPolicy.NoFocus)

        right_layout.addLayout(input_layout)
        right_layout.addLayout(text_render_layout)
        right_layout.addWidget(tools_scroll, 1)

        right_widget = QtWidgets.QWidget()
        right_widget.setObjectName("workspaceRightPanel")
        right_widget.setAttribute(QtCore.Qt.WidgetAttribute.WA_StyledBackground, True)
        right_widget.setLayout(right_layout)

        self.context_panel = TranslationContextPanel(self.settings_page.ui.llms_page)
        self.layers_panel = TextLayersPanel()
        self.ocr_review_panel = OCRReviewPanel()
        self.right_tabs = QtWidgets.QTabWidget()
        self.right_tabs.setObjectName("workspaceRightTabs")
        self.right_tabs.addTab(right_widget, self.tr("Tools"))
        self.right_tabs.addTab(self.layers_panel, self.tr("Text layers"))
        self.right_tabs.addTab(self.search_panel, self.tr("Search"))
        self.right_tabs.addTab(self.ocr_review_panel, self.tr("OCR review"))
        self.right_tabs.addTab(self.context_panel, self.tr("Story context"))
        self.right_tabs.currentChanged.connect(self._sync_search_tab_button)
        self.right_tabs.setMinimumWidth(280)
        self.right_tabs.tabBar().setExpanding(True)
        self._style_right_tabs()

        splitter = QtWidgets.QSplitter()
        splitter.addWidget(left_widget)
        splitter.addWidget(central_widget)
        splitter.addWidget(self.right_tabs)

        right_widget.setMinimumWidth(240)

        splitter.setStretchFactor(0, 40)
        splitter.setStretchFactor(1, 80)
        splitter.setStretchFactor(2, 10)

        content_layout = QtWidgets.QVBoxLayout()
        content_layout.setContentsMargins(8, 8, 8, 8)
        content_layout.setSpacing(8)
        content_layout.addWidget(toolbar)
        content_layout.addWidget(self.progress_bar)
        content_layout.addWidget(splitter)

        content_layout.setStretchFactor(toolbar, 0)
        content_layout.setStretchFactor(splitter, 1)

        content_widget.setLayout(content_layout)

        return content_widget

    def _style_right_tabs(self):
        """Keep the active right-side tab legible in both app themes."""
        self.right_tabs.tabBar().setStyleSheet(
            f"""
            QTabBar::tab {{
                color: {dayu_theme.primary_text_color};
                background: {dayu_theme.background_in_color};
                border: 1px solid {dayu_theme.border_color};
                border-bottom: 2px solid {dayu_theme.border_color};
                border-top-left-radius: {dayu_theme.border_radius_base}px;
                border-top-right-radius: {dayu_theme.border_radius_base}px;
                padding: 8px 12px;
                margin-right: 4px;
            }}
            QTabBar::tab:selected {{
                color: {dayu_theme.primary_color};
                background: {dayu_theme.background_out_color};
                border-bottom: 2px solid {dayu_theme.primary_color};
                font-weight: 600;
            }}
            QTabBar::tab:hover:!selected {{
                background: {dayu_theme.background_out_color};
            }}
            """
        )

    def create_tool_button(self, text: str = "", svg: str = "", checkable: bool = False):
        if text:
            button = MToolButton().svg(svg).text_beside_icon()
            button.setText(text)
        else:
            button = MToolButton().svg(svg)

        button.setCheckable(True) if checkable else button.setCheckable(False)

        return button
