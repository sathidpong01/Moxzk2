import io
import os
import unittest
from contextlib import redirect_stderr

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtCore import QPoint
from PySide6.QtWidgets import QApplication, QFrame, QLabel, QWidget, QStyle, QStyleOptionFrame

from app.ui.dayu_widgets import dayu_theme
from app.ui.dayu_widgets.combo_box import MComboBox, MFontComboBox


def _color_distance(first, second):
    return sum(
        abs(a - b)
        for a, b in zip(first.getRgb()[:3], second.getRgb()[:3], strict=True)
    )


class DayuThemeRenderingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.app = QApplication.instance() or QApplication([])
        dayu_theme.apply(cls.app)

    def test_combo_initializes_size_before_theme_reads_property(self):
        errors = io.StringIO()
        with redirect_stderr(errors):
            combo = MComboBox()

        try:
            self.assertNotIn("_dayu_size", errors.getvalue())
        finally:
            combo.close()

    def test_compact_combo_still_paints_its_current_number(self):
        combo = MComboBox().small()
        combo.addItems(["4", "6", "12"])
        combo.setCurrentText("12")
        combo.setFixedWidth(60)
        combo.show()
        self.app.processEvents()

        try:
            image = combo.grab().toImage()
            bright_text_pixels = sum(
                1
                for y in range(image.height())
                for x in range(min(35, image.width()))
                if min(image.pixelColor(x, y).getRgb()[:3]) > 180
            )
            self.assertGreater(bright_text_pixels, 0)
        finally:
            combo.close()
            self.app.processEvents()

    def test_plain_child_does_not_cover_rounded_parent_corner(self):
        parent = QWidget()
        parent.setObjectName("roundingTestRoot")
        parent.setStyleSheet(
            "QWidget#roundingTestRoot { background: rgb(1, 2, 3); }"
            "QFrame#roundingTestFrame {"
            " background: rgb(38, 38, 38); border-radius: 10px; }"
        )
        parent.resize(180, 54)
        frame = QFrame(parent)
        frame.setObjectName("roundingTestFrame")
        frame.setGeometry(10, 10, 160, 34)
        child = QWidget(frame)
        child.setGeometry(frame.rect())
        parent.show()
        self.app.processEvents()

        try:
            image = parent.grab().toImage()
            parent_color = image.pixelColor(QPoint(1, 1))
            corner_color = image.pixelColor(QPoint(10, 10))
            center_color = image.pixelColor(QPoint(90, 27))
            self.assertLess(
                _color_distance(corner_color, parent_color),
                _color_distance(corner_color, center_color),
            )
        finally:
            parent.close()
            self.app.processEvents()

    def test_settings_title_has_vertical_room_for_thai_marks(self):
        label = QLabel("การตั้งค่าส่วนบุคคล")
        label.setObjectName("settingsPageTitle")
        label.ensurePolished()
        label.adjustSize()

        try:
            self.assertGreaterEqual(label.height(), label.fontMetrics().height() + 4)
        finally:
            label.close()

    def test_combobox_line_edit_has_zero_inner_padding_and_centered_text(self):
        """
        Verify that embedded QLineEdit in MComboBox and MFontComboBox
        has zero inner padding/border so text is centered and not shifted downwards.
        """
        for cls in [MComboBox, MFontComboBox]:
            combo = cls().small()
            combo.setFixedWidth(120)
            combo.show()
            self.app.processEvents()

            try:
                line_edit = combo.lineEdit()
                self.assertIsNotNone(line_edit)

                opt = QStyleOptionFrame()
                opt.initFrom(line_edit)
                contents_rect = line_edit.style().subElementRect(
                    QStyle.SubElement.SE_LineEditContents, opt, line_edit
                )
                # SE_LineEditContents must start at (0, 0) - zero inner border/padding
                self.assertEqual(contents_rect.x(), 0)
                self.assertEqual(contents_rect.y(), 0)
                self.assertEqual(contents_rect.width(), line_edit.width())
                self.assertEqual(contents_rect.height(), line_edit.height())

                # The line edit itself must be vertically centered in the combo box
                top_gap = line_edit.pos().y()
                bottom_gap = combo.height() - (line_edit.pos().y() + line_edit.height())
                self.assertLessEqual(abs(top_gap - bottom_gap), 1)
            finally:
                combo.close()
                self.app.processEvents()

    def test_font_size_dropdown_renders_multi_digit_numbers_without_clipping(self):
        """
        Verify that multi-digit font sizes (12, 72, 100, 12.0)
        fit within the dropdown without clipping the leading digits.
        """
        for val in ["12", "72", "100", "12.0"]:
            combo = MComboBox().small()
            combo.addItems(["4", "6", "12", "72", "100"])
            combo.set_editable(True)
            combo.setFixedWidth(112)
            combo.setCurrentText(val)
            combo.show()
            self.app.processEvents()

            try:
                line_edit = combo.lineEdit()
                self.assertEqual(line_edit.text(), val)
                # Verify that available content width is large enough for the text
                text_width = line_edit.fontMetrics().horizontalAdvance(val)
                self.assertGreater(line_edit.width(), text_width)
            finally:
                combo.close()
                self.app.processEvents()


    def test_startup_action_card_accepts_keyboard_activation(self):
        from PySide6 import QtCore, QtTest
        from app.ui.startup_home import _NewCard
        card = _NewCard("+", "Open")
        clicks = []
        card.clicked.connect(lambda: clicks.append(True))
        card.show()
        try:
            QtTest.QTest.keyClick(card, QtCore.Qt.Key_Return)
            QtTest.QTest.keyClick(card, QtCore.Qt.Key_Space)
            self.assertEqual(clicks, [True, True])
        finally:
            card.close()


if __name__ == "__main__":
    unittest.main()
