"""Compact editor controls sharing the existing widgets and project values."""
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.color_picker import ColorPickerPopup
from app.ui.dayu_widgets.spin_box import MDoubleSpinBox


class MixedValueLabel(QtWidgets.QLabel):
    """Show mixed selection without changing the value used for new text/rendering."""

    def __init__(self, control):
        super().__init__("—", control.lineEdit())
        self.control = control
        self.setAlignment(QtCore.Qt.AlignVCenter | QtCore.Qt.AlignLeft)
        self.setAttribute(QtCore.Qt.WA_TransparentForMouseEvents)
        self.setAutoFillBackground(True)
        self.setMargin(3)
        control.lineEdit().installEventFilter(self)
        self.hide()

    def eventFilter(self, watched, event):
        if event.type() in (QtCore.QEvent.Resize, QtCore.QEvent.FocusIn, QtCore.QEvent.FocusOut):
            self.update_mixed()
        return False

    def update_mixed(self):
        self.setGeometry(self.parentWidget().rect())
        self.setVisible(bool(self.control.property("mixed")) and not self.parentWidget().hasFocus())
        self.raise_()


def set_mixed(control, mixed):
    control.setProperty("mixed", bool(mixed))
    if hasattr(control, "lineEdit") and control.lineEdit() is not None:
        if not hasattr(control, "_mixed_label"):
            control._mixed_label = MixedValueLabel(control)
        control._mixed_label.update_mixed()
    control.style().unpolish(control)
    control.style().polish(control)


def properties_popup(anchor, main, title, fields):
    """Apply each edit through the existing controls; dismissing keeps changes."""
    controller = main.text_ctrl
    target = controller.capture_format_target()
    menu = QtWidgets.QMenu(anchor)
    body = QtWidgets.QWidget()
    layout = QtWidgets.QFormLayout(body)
    layout.addRow(QtWidgets.QLabel(title))
    bar = getattr(main, "floating_text_toolbar", None)

    def apply_value(source, value):
        nonlocal target
        if not controller.restore_format_target(target):
            menu.close()
            return
        if bar is not None:
            bar.interacting = False
        controller._commit_pending_text_command()
        if isinstance(source, QtWidgets.QAbstractSpinBox):
            unchanged = source.value() == value
            source.setValue(value)
            if unchanged and source.property("mixed"):
                handlers = {main.outline_width_dropdown: controller.on_outline_width_change,
                            main.line_spacing_spinbox: controller.on_line_spacing_change,
                            main.rotation_spinbox: controller.on_rotation_change}
                handlers[source](value)
        elif isinstance(source, QtWidgets.QCheckBox):
            unchanged = source.isChecked() == value
            source.setChecked(value)
            if unchanged and source.property("mixed"):
                controller.toggle_outline_settings(2 if value else 0)
        else:
            controller.set_outline_color(value)
        target = controller.capture_format_target()
        if bar is not None:
            bar.context = target
            bar.interacting = True

    for label, source in fields:
        if isinstance(source, QtWidgets.QAbstractSpinBox):
            factor = 100 if source is main.line_spacing_spinbox else 1
            control = MDoubleSpinBox().small()
            control.setLocale(source.locale())
            control.setRange(source.minimum() * factor, source.maximum() * factor)
            control.setDecimals(0 if factor == 100 else source.decimals())
            control.setSingleStep(source.singleStep() * factor)
            control.setSuffix("%" if factor == 100 else source.suffix())
            control.setValue(source.value() * factor)
            set_mixed(control, source.property("mixed"))
            def edit(value, original=source, field=control, scale=factor):
                set_mixed(field, False)
                apply_value(original, value / scale)
            control.valueChanged.connect(edit)
        elif isinstance(source, QtWidgets.QCheckBox):
            control = QtWidgets.QCheckBox()
            control.setChecked(source.isChecked())
            if source.property("mixed"):
                control.setTristate(True)
                control.setCheckState(QtCore.Qt.PartiallyChecked)
            control.checkStateChanged.connect(lambda state, original=source:
                apply_value(original, state == QtCore.Qt.Checked) if state != QtCore.Qt.PartiallyChecked else None)
        else:
            control = QtWidgets.QPushButton()
            control.setProperty("selected_color", source.property("selected_color"))
            def choose(_checked=False, button=control, original=source, caption=label):
                colour = ColorPickerPopup(button, QtGui.QColor(button.property("selected_color")), caption,
                                          main.image_viewer).choose()
                if colour is not None:
                    apply_value(original, colour)
                    button.setProperty("selected_color", colour.name())
                    button.setStyleSheet(f"background-color:{colour.name()};border:1px solid #888")
            control.setStyleSheet(f"background-color:{control.property('selected_color')};border:1px solid #888")
            control.clicked.connect(choose)
        control.setAccessibleName(label)
        control.setEnabled(source.isEnabled())
        control.setToolTip(source.toolTip() or label)
        layout.addRow(label, control)
    action = QtWidgets.QWidgetAction(menu)
    action.setDefaultWidget(body)
    menu.addAction(action)
    try:
        menu.exec(anchor.mapToGlobal(QtCore.QPoint(0, anchor.height())))
    finally:
        if bar is not None:
            bar.interacting = False
            bar.schedule()
        menu.deleteLater()


class ExpandedTextDialog(QtWidgets.QDialog):
    def __init__(self, source, title, main, *, read_only=False, validate=None):
        super().__init__(main)
        self.setWindowTitle(title)
        self.resize(650, 470)
        self.source = source
        self.original = source.toPlainText()
        self.generation = getattr(main, "_project_generation", 0)
        self.main = main
        self.validate = validate
        layout = QtWidgets.QVBoxLayout(self)
        self.editor = QtWidgets.QPlainTextEdit(self.original)
        self.editor.setReadOnly(read_only)
        self.editor.setAccessibleName(title)
        layout.addWidget(self.editor)
        self.status = QtWidgets.QLabel()
        self.status.setWordWrap(True)
        layout.addWidget(self.status)
        buttons = QtWidgets.QDialogButtonBox(
            QtWidgets.QDialogButtonBox.Close if read_only else
            QtWidgets.QDialogButtonBox.Save | QtWidgets.QDialogButtonBox.Cancel)
        buttons.rejected.connect(self.reject)
        buttons.accepted.connect(self.accept)
        layout.addWidget(buttons)

    def accept(self):
        if (getattr(self.main, "_project_generation", 0) != self.generation
                or self.source.toPlainText() != self.original):
            self.status.setText(self.tr("The project or field changed. Your draft is kept; reopen the current field to continue."))
            return
        value = self.editor.toPlainText()
        try:
            if self.validate:
                self.validate(value)
        except ValueError as error:
            self.status.setText(str(error))
            return
        if value != self.original:
            cursor = self.source.textCursor()
            cursor.beginEditBlock()
            cursor.select(QtGui.QTextCursor.Document)
            cursor.insertText(value)
            cursor.endEditBlock()
        super().accept()


class ApplicationHelp(QtCore.QObject):
    """Fill missing control names and expose existing help on keyboard focus."""

    def __init__(self, parent):
        super().__init__(parent)
        QtWidgets.QApplication.instance().installEventFilter(self)

    def eventFilter(self, watched, event):
        if not isinstance(watched, QtWidgets.QWidget):
            return False
        kind = event.type()
        if kind == QtCore.QEvent.Show:
            if isinstance(watched, QtWidgets.QMenu):
                watched.setToolTipsVisible(True)
            if isinstance(watched, (QtWidgets.QAbstractButton, QtWidgets.QComboBox,
                                    QtWidgets.QAbstractSpinBox, QtWidgets.QLineEdit)):
                name = watched.accessibleName()
                if not name and isinstance(watched, QtWidgets.QAbstractButton):
                    name = watched.text().replace("&", "")
                if not name:
                    name = watched.toolTip().split("\n")[0]
                if (not name and isinstance(watched, QtWidgets.QToolButton)
                        and isinstance(watched.parentWidget(), QtWidgets.QLineEdit)
                        and watched.parentWidget().isClearButtonEnabled()):
                    name = self.tr("Clear field")
                    watched.setToolTip(name)
                if name:
                    watched.setAccessibleName(name)
                    if not watched.toolTip() and not isinstance(watched, QtWidgets.QAbstractButton):
                        watched.setToolTip(name)
        elif kind == QtCore.QEvent.FocusIn and event.reason() in (QtCore.Qt.TabFocusReason, QtCore.Qt.BacktabFocusReason):
            if watched.toolTip():
                QtWidgets.QToolTip.showText(watched.mapToGlobal(QtCore.QPoint(0, watched.height())), watched.toolTip(), watched)
        elif kind == QtCore.QEvent.ToolTip:
            if QtWidgets.QApplication.mouseButtons() != QtCore.Qt.NoButton:
                return True
            if watched.toolTip() and not watched.isEnabled():
                QtWidgets.QToolTip.showText(event.globalPos(), watched.toolTip(), watched)
                return True
        elif kind == QtCore.QEvent.KeyPress and event.key() == QtCore.Qt.Key_Escape:
            QtWidgets.QToolTip.hideText()
        return False
