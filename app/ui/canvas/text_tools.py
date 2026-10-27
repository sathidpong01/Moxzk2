import json
import math

from PySide6 import QtCore, QtGui, QtWidgets


class TextTools(QtWidgets.QWidget):
    def __init__(self, controller):
        super().__init__(controller.main)
        self.controller = controller
        self.settings = QtCore.QSettings("Moxzk", "Moxzk")
        self.presets = self._read_presets()
        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(0, 0, 0, 0)
        hint = QtWidgets.QLabel(self.tr("ลากพื้นที่ว่างเพื่อเลือกหลายข้อความ · Ctrl คลิกเพื่อเลือกเพิ่ม"))
        hint.setWordWrap(True)
        layout.addWidget(hint)
        self.presets_toggle = QtWidgets.QToolButton()
        self.presets_toggle.setText(self.tr("ชุดรูปแบบข้อความ / Font presets"))
        self.presets_toggle.setToolButtonStyle(QtCore.Qt.ToolButtonTextBesideIcon)
        self.presets_toggle.setArrowType(QtCore.Qt.RightArrow)
        self.presets_toggle.setCheckable(True)
        layout.addWidget(self.presets_toggle)
        self.presets_panel = QtWidgets.QWidget()
        preset_layout = QtWidgets.QVBoxLayout(self.presets_panel)
        preset_layout.setContentsMargins(0, 0, 0, 0)
        self.presets_panel.setVisible(False)
        self.presets_toggle.toggled.connect(self.presets_panel.setVisible)
        self.presets_toggle.toggled.connect(lambda opened: self.presets_toggle.setArrowType(
            QtCore.Qt.DownArrow if opened else QtCore.Qt.RightArrow))
        layout.addWidget(self.presets_panel)
        self.names = QtWidgets.QComboBox()
        self.names.setAccessibleName(self.tr("ชุดรูปแบบข้อความ"))
        preset_layout.addWidget(self.names)
        row = QtWidgets.QHBoxLayout()
        for label, callback in (("บันทึกรูปแบบ…", self.save_named), ("ลบรูปแบบ", self.delete_named)):
            button = QtWidgets.QPushButton(self.tr(label))
            button.clicked.connect(callback)
            row.addWidget(button)
        preset_layout.addLayout(row)
        row = QtWidgets.QHBoxLayout()
        for label, fit in (("ใช้ขนาดที่บันทึก", False), ("ใช้และจัดให้พอดี", True)):
            button = QtWidgets.QPushButton(self.tr(label))
            button.clicked.connect(lambda _checked=False, fit=fit: self.apply_named(fit))
            row.addWidget(button)
        preset_layout.addLayout(row)
        self.refit_button = QtWidgets.QPushButton(self.tr("จัดข้อความที่เลือกให้พอดี"))
        self.refit_button.clicked.connect(self.refit_selected)
        layout.addWidget(self.refit_button)
        self.expand_button = QtWidgets.QPushButton(self.tr("ขยายพื้นที่ให้พอดีข้อความที่เลือก"))
        self.expand_button.clicked.connect(self.expand_selected)
        layout.addWidget(self.expand_button)
        self.status = QtWidgets.QLabel()
        self.status.setWordWrap(True)
        layout.addWidget(self.status)
        self.refresh_names()

    def refit_selected(self):
        if not self.controller._selected_text_items():
            self.status.setText(self.tr("เลือกข้อความก่อนจัดให้พอดี"))
            return
        count = self.controller.refit_selected()
        self.status.setText(self.tr("ยังล้น %n กรอบเมื่อถึงขนาดขั้นต่ำ ให้ขยายกรอบหรือแก้ข้อความ", None, count)
                            if count else self.tr("ข้อความที่เลือกพอดีกรอบแล้ว"))

    def expand_selected(self):
        self.controller.expand_selected_text_area()
        self.status.setText(self.tr("ขยายพื้นที่แล้ว ตรวจขอบฟองและตำแหน่งข้อความอีกครั้ง"))

    def _read_presets(self):
        try:
            presets = json.loads(self.settings.value("text_styles/named", "{}"))
            if not isinstance(presets, dict):
                return {}
            return {name: style for name, style in presets.items()
                    if isinstance(name, str) and isinstance(style, dict) and self.valid_style(style)}
        except (TypeError, ValueError):
            return {}

    @staticmethod
    def valid_style(style):
        required = ("font_family", "font_size", "line_spacing", "text_color", "bold", "italic",
                    "underline", "alignment", "outline", "outline_color", "outline_width", "rotation")
        if not all(key in style for key in required):
            return False
        numbers = ("font_size", "line_spacing", "outline_width", "rotation")
        return (isinstance(style["font_family"], str)
                and all(isinstance(style[key], (int, float)) and math.isfinite(style[key]) for key in numbers)
                and 1 <= style["font_size"] <= 1000 and 0 < style["line_spacing"] <= 10
                and 0 <= style["outline_width"] <= 100
                and style["alignment"] in (1, 2, 4, 132)
                and all(isinstance(style[key], bool) for key in ("bold", "italic", "underline", "outline"))
                and isinstance(style["text_color"], str) and QtGui.QColor(style["text_color"]).isValid()
                and (style["outline_color"] is None and not style["outline"]
                     or isinstance(style["outline_color"], str) and QtGui.QColor(style["outline_color"]).isValid()))

    def refresh_names(self, selected=""):
        self.names.clear()
        self.names.addItems(sorted(self.presets))
        if selected:
            self.names.setCurrentText(selected)

    def save_style(self, name):
        items = self.controller._selected_text_items()
        if not items or not name.strip():
            return False
        item = self.controller.main.curr_tblock_item or items[0]
        style = {key: getattr(item, key) for key in ("font_family", "font_size", "line_spacing",
                 "bold", "italic", "underline", "outline", "outline_width")}
        style.update(text_color=item.text_color.name(QtGui.QColor.HexArgb),
                     outline_color=item.outline_color.name(QtGui.QColor.HexArgb) if item.outline_color else None,
                     alignment=item.alignment.value, rotation=item.rotation())
        if not self.valid_style(style):
            return False
        self.presets[name.strip()] = style
        self.settings.setValue("text_styles/named", json.dumps(self.presets, ensure_ascii=False))
        self.refresh_names(name.strip())
        return True

    def save_named(self):
        if not self.controller._selected_text_items():
            self.status.setText(self.tr("เลือกข้อความต้นแบบก่อนบันทึกรูปแบบ"))
            return
        name, accepted = QtWidgets.QInputDialog.getText(self, self.tr("บันทึกรูปแบบ"), self.tr("ชื่อรูปแบบ"))
        if not accepted or not name.strip():
            return
        if name.strip() in self.presets and QtWidgets.QMessageBox.question(
                self, self.tr("แทนที่รูปแบบ"), self.tr("แทนที่รูปแบบที่มีชื่อนี้หรือไม่?")) != QtWidgets.QMessageBox.Yes:
            return
        if self.save_style(name):
            self.status.setText(self.tr("บันทึกรูปแบบจากข้อความปัจจุบันแล้ว"))

    def delete_named(self):
        name = self.names.currentText()
        if name in self.presets and QtWidgets.QMessageBox.question(
                self, self.tr("ลบรูปแบบ"), self.tr("ลบรูปแบบที่เลือกหรือไม่?")) == QtWidgets.QMessageBox.Yes:
            del self.presets[name]
            self.settings.setValue("text_styles/named", json.dumps(self.presets, ensure_ascii=False))
            self.refresh_names()

    def apply_named(self, fit=False):
        style = self.presets.get(self.names.currentText())
        items = self.controller._selected_text_items()
        stack = self.controller.main.undo_group.activeStack()
        if style is None or not items or stack is None:
            self.status.setText(self.tr("เลือกรูปแบบและข้อความก่อนใช้งาน"))
            return

        def apply(item):
            cursor = item.textCursor()
            cursor.clearSelection()
            item.setTextCursor(cursor)
            item.set_font(style["font_family"], style["font_size"])
            item.font_manual = True
            item.set_line_spacing(style["line_spacing"])
            item.set_bold(style["bold"])
            item.set_italic(style["italic"])
            item.set_underline(style["underline"])
            item.set_alignment(QtCore.Qt.AlignmentFlag(style["alignment"]))
            self.controller._set_user_color(item, QtGui.QColor(style["text_color"]))
            item.set_outline(QtGui.QColor(style["outline_color"]) if style["outline"] else None,
                             style["outline_width"] if style["outline"] else None)

        stack.beginMacro("Apply text style")
        try:
            self.controller._apply_format_to_selected("Apply text style", apply)
            self.controller.on_rotation_change(style["rotation"])
            if fit:
                self.controller.refit_selected()
        finally:
            stack.endMacro()
        self.status.setText(self.tr("ใช้รูปแบบแล้ว ตรวจเครื่องหมาย ! และขยายกรอบหากข้อความยังล้น"))
