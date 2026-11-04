"""Screen-space text formatting sharing TextController and its page Undo stack."""
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.compact_controls import set_mixed
from app.ui.dayu_widgets.combo_box import MFontComboBox
from app.ui.dayu_widgets.qt import MIcon
from app.ui.dayu_widgets.spin_box import MDoubleSpinBox


class FloatingTextToolbar(QtWidgets.QFrame):
    def __init__(self, main):
        super().__init__(main.image_viewer.viewport())
        self.main = main
        self.viewer = main.image_viewer
        self.controller = main.text_ctrl
        self.context = None
        self.interacting = False
        self.dismissed = None
        self.canvas_pressed = False
        self.disposed = False
        self.setObjectName("floatingTextToolbar")
        self.setAttribute(QtCore.Qt.WA_StyledBackground)
        self.setFrameShape(QtWidgets.QFrame.StyledPanel)
        self.setAccessibleName(self.tr("Selected text formatting"))
        layout = QtWidgets.QHBoxLayout(self)
        layout.setContentsMargins(6, 5, 6, 5)
        layout.setSpacing(3)
        self.font = MFontComboBox().small()
        self.font.setFixedWidth(145)
        self.font.setAccessibleName(self.tr("Font"))
        self.size = MDoubleSpinBox().small()
        self.size.setLocale(main.font_size_dropdown.locale())
        self.size.setRange(1, 2147483647)
        self.size.setDecimals(1)
        self.size.setSingleStep(1)
        self.size.setKeyboardTracking(False)
        self.size.setFixedWidth(72)
        self.size.setToolTip(self.tr("Font size"))
        layout.addWidget(self.font)
        layout.addWidget(self.size)
        self.colour = self._button("", self.tr("Text color"), "")
        self.colour.setText("A")
        self.bold = self._button("bold.svg", self.tr("Bold"), "bold")
        self.italic = self._button("italic.svg", self.tr("Italic"), "italic")
        self.underline = self._button("underline.svg", self.tr("Underline"), "underline")
        self.align = self._button("tabler--align-center.svg", self.tr("Text alignment"), "")
        alignment = QtWidgets.QMenu(self.align)
        alignment.setTitle(self.tr("Text alignment"))
        for label, value in (("Align Left", QtCore.Qt.AlignLeft), ("Align Center", QtCore.Qt.AlignCenter),
                             ("Align Right", QtCore.Qt.AlignRight)):
            alignment.addAction(self.tr(label), lambda v=value: self.apply(self.controller.set_alignment, v))
        self.align.setMenu(alignment)
        self.align.setPopupMode(QtWidgets.QToolButton.InstantPopup)
        self.more = self._button("more.svg", self.tr("More text properties"), "")
        menu = QtWidgets.QMenu(self.more)
        menu.addMenu(alignment)
        menu.addAction(self.tr("Fit selected text"), lambda: self.apply(self.controller.refit_selected))
        menu.addAction(self.tr("Expand text area"), lambda: self.apply(self.controller.expand_selected_text_area))
        menu.addSeparator()
        self._style_actions = {}
        for label, name in (("Bold", "bold"), ("Italic", "italic"), ("Underline", "underline")):
            action = menu.addAction(self.tr(label))
            self._style_actions[name] = action
            action.setCheckable(True)
            action.triggered.connect(lambda value, method=name: self.apply(getattr(self.controller, method), value))
        menu.addAction(self.tr("Text color"), self._choose_colour)
        menu.addAction(self.tr("Outline…"), lambda: self._properties(self.main.outline_popup_button))
        menu.addAction(self.tr("Spacing and rotation…"), lambda: self._properties(self.main.spacing_popup_button))
        menu.addAction(self.tr("More text properties"),
                       lambda: main.inspector_stack.setCurrentWidget(main.inspector_panels["tools"]))
        self.more.setMenu(menu)
        self.more.setPopupMode(QtWidgets.QToolButton.InstantPopup)
        self.font.activated.connect(lambda _index: self.apply(self.controller.on_font_dropdown_change, self.font.currentText()))
        self.size.valueChanged.connect(lambda value: self.apply(self.controller.on_font_size_change, value))
        self.size.editingFinished.connect(self._return_text_focus)
        self.colour.clicked.connect(self._choose_colour)
        self._refresh = QtCore.QTimer(self)
        self._refresh.setSingleShot(True)
        self._refresh.timeout.connect(self.sync)
        self.viewer._scene.selectionChanged.connect(self.selection_changed)
        self.viewer._scene.changed.connect(self.schedule)
        self.viewer.horizontalScrollBar().valueChanged.connect(self.schedule)
        self.viewer.verticalScrollBar().valueChanged.connect(self.schedule)
        self.viewer.transform_changed.connect(self.schedule)
        main.undo_group.indexChanged.connect(self.schedule)
        self.viewer.viewport().installEventFilter(self)
        QtWidgets.QApplication.instance().installEventFilter(self)
        main.destroyed.connect(self.dispose)
        self.hide()

    def dispose(self, *_args):
        self.disposed = True
        self._refresh.stop()
        QtWidgets.QApplication.instance().removeEventFilter(self)

    def _button(self, svg, label, property_name):
        button = QtWidgets.QToolButton()
        button.setFixedSize(32, 32)
        button.setIcon(MIcon(svg)) if svg else None
        button.setAccessibleName(label)
        button.setToolTip(label)
        if property_name:
            button.setCheckable(True)
            button.clicked.connect(lambda value, name=property_name: self.apply(getattr(self.controller, name), value))
        self.layout().addWidget(button)
        return button

    def _properties(self, button):
        if self.controller.restore_format_target(self.context):
            button.click()
        self.interacting = False
        self.sync()
        self._return_text_focus()

    def _choose_colour(self):
        target = self.context
        colour = self.main.get_color(self.colour, self.tr("Text color"))
        if colour is not None and self.controller.restore_format_target(target):
            self.controller.set_font_color(colour)
        self.interacting = False
        self.sync()
        self._return_text_focus()

    def _return_text_focus(self):
        items = self.controller._selected_text_items()
        if len(items) == 1 and items[0].editing_mode:
            self.viewer.setFocus(QtCore.Qt.OtherFocusReason)
            items[0].setFocus(QtCore.Qt.OtherFocusReason)

    def apply(self, callback, *values):
        if not self.controller.restore_format_target(self.context):
            self.dismissed = tuple(sorted(item.object_id for item in self.controller._selected_text_items()))
            self.context = None
            self.interacting = False
            self.hide()
            return
        callback(*values)
        self.interacting = False
        self.sync()
        focus = QtWidgets.QApplication.focusWidget()
        if focus is not self.size and not self.size.isAncestorOf(focus):
            self._return_text_focus()

    def selection_changed(self):
        if self.disposed:
            return
        self.interacting = False
        self.dismissed = None
        self.context = None
        self.controller.show_mixed_controls()
        self.schedule()

    def schedule(self, *_args):
        if not self.disposed:
            self._refresh.start(0)

    def sync(self):
        if self.disposed:
            return
        items = self.controller._selected_text_items()
        if (not items or self.canvas_pressed or self.viewer.current_tool in {"brush", "eraser", "repair", "pan"}
                or self.viewer._space_pan_active or not self.viewer.isVisible()
                or any(item.resizing or item.rotating for item in items)):
            self.hide()
            return
        if not self.interacting:
            self.context = self.controller.capture_format_target()
        if not self.controller.format_target_is_current(self.context):
            self.hide()
            return
        if self.interacting and QtWidgets.QApplication.activePopupWidget() is not None:
            return
        key = tuple(sorted(item.object_id for item in items))
        if self.dismissed == key:
            self.hide()
            return
        state = self.controller.format_state()
        for name, action in self._style_actions.items():
            action.setChecked(bool(state[name]))
        self.align.setIcon(MIcon({QtCore.Qt.AlignLeft: "tabler--align-left.svg",
                                  QtCore.Qt.AlignRight: "tabler--align-right.svg"}.get(
                                      state["alignment"], "tabler--align-center.svg")))
        for control, name in ((self.font, "font_family"), (self.size, "font_size"),
                              (self.bold, "bold"), (self.italic, "italic"), (self.underline, "underline")):
            with QtCore.QSignalBlocker(control):
                value = state[name]
                if value is not None:
                    if control is self.font:
                        control.setCurrentFont(QtGui.QFont(value))
                    elif control is self.size:
                        control.setValue(value)
                    else:
                        control.setChecked(value)
                set_mixed(control, value is None)
        colour = state["text_color"]
        self.colour.setProperty("selected_color", colour.name() if colour is not None else "#000000")
        self.colour.setText("A" if colour is not None else "—")
        self.colour.setStyleSheet(f"border-bottom: 3px solid {colour.name() if colour is not None else 'transparent'};")
        self.adjustSize()
        available = self.viewer.viewport().width() - 12
        for button in (self.align, self.underline, self.italic, self.bold, self.colour):
            button.show()
        self.font.show()
        self.size.show()
        self.font.setFixedWidth(145)
        self.adjustSize()
        for button in (self.align, self.underline, self.italic, self.bold, self.colour):
            if self.width() <= available:
                break
            button.hide()
            self.adjustSize()
        if self.width() > available:
            self.font.setFixedWidth(max(70, 145 - (self.width() - available)))
            self.adjustSize()
        if self.width() > available:
            self.font.hide()
            self.size.hide()
            self.adjustSize()
        bounds = QtCore.QRectF()
        for item in items:
            bounds = bounds.united(item.sceneBoundingRect())
        rect = self.viewer.mapFromScene(bounds).boundingRect()
        viewport = self.viewer.viewport().rect()
        if not viewport.intersects(rect):
            self.hide()
            return
        x = max(6, min(rect.center().x() - self.width() // 2, viewport.width() - self.width() - 6))
        y = rect.top() - self.height() - 10
        if y < 6:
            y = rect.bottom() + 10
        self.move(x, max(6, min(y, viewport.height() - self.height() - 6)))
        self.show()
        self.raise_()
        self.controller.show_mixed_controls(state)

    def eventFilter(self, watched, event):
        if self.disposed:
            return False
        kind = event.type()
        if kind == QtCore.QEvent.MouseButtonPress and isinstance(watched, QtWidgets.QWidget):
            sources = (self, self.main.font_dropdown, self.main.font_size_dropdown,
                       self.main.bold_button, self.main.italic_button, self.main.underline_button,
                       self.main.block_font_color_button, self.main.outline_popup_button,
                       self.main.spacing_popup_button)
            if any(watched is source or source.isAncestorOf(watched) for source in sources):
                self.context = self.controller.capture_format_target()
                self.interacting = True
            elif watched is self.viewer.viewport():
                self.canvas_pressed = True
                self.hide()
        elif kind == QtCore.QEvent.MouseButtonRelease and watched is self.viewer.viewport():
            self.canvas_pressed = False
            self.schedule()
        elif kind == QtCore.QEvent.Resize and watched is self.viewer.viewport():
            self.schedule()
        elif kind == QtCore.QEvent.KeyPress and event.key() == QtCore.Qt.Key_Escape and self.isVisible():
            if QtWidgets.QApplication.activePopupWidget() is None:
                self.dismissed = tuple(sorted(item.object_id for item in self.controller._selected_text_items()))
                self.hide()
                return True
        return False
