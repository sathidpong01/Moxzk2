from PySide6 import QtWidgets
from PySide6.QtGui import QFontMetrics

from ..dayu_widgets.label import MLabel
from ..dayu_widgets.combo_box import MComboBox


def create_title_and_combo(title: str, options: list[str], h4: bool = True) -> tuple[QtWidgets.QWidget, MComboBox]:
    """Create a small widget containing a title label and a combo box.

    Returns (widget, combo_box).
    """
    w = QtWidgets.QWidget()
    v = QtWidgets.QFormLayout(w)
    v.setContentsMargins(0, 0, 0, 0)
    v.setSpacing(8)
    v.setRowWrapPolicy(QtWidgets.QFormLayout.WrapLongRows)
    label = MLabel(title)
    combo = MComboBox().small()
    combo.addItems(options)
    label.setBuddy(combo)
    v.addRow(label, combo)
    return w, combo

def set_combo_box_width(combo_box: MComboBox, items: list[str], padding: int = 40) -> None:
    """Keep settings selectors aligned while accommodating long option names."""
    metrics = QFontMetrics(combo_box.font())
    max_width = max((metrics.horizontalAdvance(i) for i in items), default=100)
    combo_box.setMinimumWidth(220)
    combo_box.setMaximumWidth(max(320, max_width + padding))

def set_label_width(label: MLabel, padding: int = 20) -> None:
    """Set a fixed width on a label based on its text."""
    metrics = label.fontMetrics()
    text_width = metrics.horizontalAdvance(label.text())
    label.setFixedWidth(text_width + padding)
