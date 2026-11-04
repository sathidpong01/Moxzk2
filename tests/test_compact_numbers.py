import os

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import pytest
from PySide6 import QtCore, QtWidgets, QtTest
from app.ui.dayu_widgets.spin_box import MDoubleSpinBox


@pytest.mark.parametrize("locale,value,expected", [
    ("en_US", 33, "33"), ("en_US", 33.5, "33.5"),
    ("en_US", 0, "0"), ("en_US", -12.5, "-12.5"),
    ("en_US", 1.05, "1.05"), ("de_DE", 33.5, "33,5"),
    ("ar_EG", 33, "٣٣"),
])
def test_numbers_hide_only_insignificant_fractional_zeros(locale, value, expected):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    control = MDoubleSpinBox()
    control.setLocale(QtCore.QLocale(locale))
    control.setRange(-100, 100)
    control.setDecimals(2)
    control.setValue(value)
    assert control.text() == expected
    assert control.value() == value
    assert control.decimals() == 2
    control.close()


def test_typing_suffix_and_decimal_steps_keep_precision():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    control = MDoubleSpinBox()
    control.setDecimals(2)
    control.setSingleStep(0.05)
    control.setSuffix("°")
    control.show()
    control.lineEdit().selectAll()
    QtTest.QTest.keyClicks(control.lineEdit(), "33.50")
    QtTest.QTest.keyClick(control, QtCore.Qt.Key_Return)
    assert control.text() == "33.5°"
    assert control.value() == 33.5
    control.stepUp()
    assert control.value() == 33.55 and control.text() == "33.55°"
    control.setValue(33)
    assert control.text() == "33°"
    control.close()
