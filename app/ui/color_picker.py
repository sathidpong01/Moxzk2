"""Anchored, single-color picker; sampling never edits the canvas."""

import re

from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.dayu_widgets import dayu_theme


class SaturationValuePicker(QtWidgets.QWidget):
    changed = QtCore.Signal(float, float)

    def __init__(self, parent=None):
        super().__init__(parent)
        self.hue = 0
        self.saturation = self.value = 0.0
        self.setFixedHeight(154)
        self.setFocusPolicy(QtCore.Qt.StrongFocus)
        self.setAccessibleName(self.tr("Saturation and brightness"))
        self.setToolTip(self.tr("Drag to choose a color; arrow keys adjust it."))

    def paintEvent(self, event):
        painter = QtGui.QPainter(self)
        rect = self.rect().adjusted(1, 1, -1, -1)
        gradient = QtGui.QLinearGradient(rect.topLeft(), rect.topRight())
        gradient.setColorAt(0, QtGui.QColor("white"))
        gradient.setColorAt(1, QtGui.QColor.fromHsv(self.hue, 255, 255))
        painter.fillRect(rect, gradient)
        shade = QtGui.QLinearGradient(rect.topLeft(), rect.bottomLeft())
        shade.setColorAt(0, QtGui.QColor(0, 0, 0, 0))
        shade.setColorAt(1, QtGui.QColor("black"))
        painter.fillRect(rect, shade)
        painter.setRenderHint(QtGui.QPainter.Antialiasing)
        position = QtCore.QPointF(
            rect.left() + self.saturation * rect.width(),
            rect.top() + (1 - self.value) * rect.height(),
        )
        painter.setPen(QtGui.QPen(QtGui.QColor("black"), 3))
        painter.drawEllipse(position, 5, 5)
        painter.setPen(QtGui.QPen(QtGui.QColor("white"), 1.5))
        painter.drawEllipse(position, 5, 5)
        if self.hasFocus():
            painter.setPen(QtGui.QPen(QtGui.QColor(dayu_theme.primary_color), 2))
            painter.drawRect(rect)

    def _pick(self, position):
        rect = self.rect().adjusted(1, 1, -1, -1)
        self.saturation = max(0, min(1, (position.x() - rect.left()) / rect.width()))
        self.value = 1 - max(0, min(1, (position.y() - rect.top()) / rect.height()))
        self.changed.emit(self.saturation, self.value)
        self.update()

    def mousePressEvent(self, event):
        if event.button() == QtCore.Qt.LeftButton:
            self._pick(event.position())

    def mouseMoveEvent(self, event):
        if event.buttons() & QtCore.Qt.LeftButton:
            self._pick(event.position())

    def keyPressEvent(self, event):
        steps = {
            QtCore.Qt.Key_Left: (-0.01, 0), QtCore.Qt.Key_Right: (0.01, 0),
            QtCore.Qt.Key_Up: (0, 0.01), QtCore.Qt.Key_Down: (0, -0.01),
        }
        if event.key() not in steps:
            return super().keyPressEvent(event)
        ds, dv = steps[event.key()]
        self.saturation = max(0, min(1, self.saturation + ds))
        self.value = max(0, min(1, self.value + dv))
        self.changed.emit(self.saturation, self.value)
        self.update()


class ColorPickerPopup(QtWidgets.QFrame):
    def __init__(self, anchor, initial_color, title, viewer=None, settings=None):
        super().__init__(anchor.window(), QtCore.Qt.Popup)
        self.setAttribute(QtCore.Qt.WA_StyledBackground, True)
        self.anchor = anchor
        self.viewer = viewer
        self.settings = settings if settings is not None else QtCore.QSettings("Moxzk", "Moxzk")
        self.original = QtGui.QColor(initial_color)
        if not self.original.isValid():
            self.original = QtGui.QColor("black")
        self.original.setAlpha(255)
        self.color = QtGui.QColor(self.original)
        self.result = None
        self._finished = False
        self._sampling = False
        self._pending_sample = None
        self._loop = QtCore.QEventLoop(self)
        self.setObjectName("colorPickerPopup")
        self.setMinimumWidth(340)
        layout = QtWidgets.QVBoxLayout(self)
        layout.setContentsMargins(14, 12, 14, 12)
        layout.setSpacing(9)
        heading = QtWidgets.QLabel(title)
        heading.setAccessibleName(title)
        layout.addWidget(heading)
        self.plane = SaturationValuePicker(self)
        layout.addWidget(self.plane)
        self.hue = QtWidgets.QSlider(QtCore.Qt.Horizontal)
        self.hue.setRange(0, 359)
        self.hue.setAccessibleName(self.tr("Hue"))
        self.hue.setStyleSheet("""
            QSlider::groove:horizontal { height: 12px; border-radius: 3px;
                background: qlineargradient(x1:0,y1:0,x2:1,y2:0,
                    stop:0 #ff0000, stop:0.166 #ffff00, stop:0.333 #00ff00,
                    stop:0.5 #00ffff, stop:0.666 #0000ff, stop:0.833 #ff00ff, stop:1 #ff0000); }
            QSlider::handle:horizontal { width: 7px; margin: -3px 0;
                border: 2px solid white; background: #333333; border-radius: 2px; }
        """)
        layout.addWidget(self.hue)
        layout.addWidget(QtWidgets.QLabel(self.tr("Original → New")))
        values = QtWidgets.QHBoxLayout()
        self.old_swatch = self._swatch(self.original.name(), self.tr("Restore original color"))
        self.old_swatch.clicked.connect(lambda: self.set_color(self.original))
        self.new_swatch = QtWidgets.QLabel()
        self.new_swatch.setFixedSize(32, 28)
        self.new_swatch.setAccessibleName(self.tr("New color"))
        values.addWidget(self.old_swatch)
        values.addWidget(QtWidgets.QLabel("→"))
        values.addWidget(self.new_swatch)
        label = QtWidgets.QLabel("HEX")
        self.hex_edit = QtWidgets.QLineEdit()
        self.hex_edit.setMaxLength(7)
        self.hex_edit.setAccessibleName("HEX")
        label.setBuddy(self.hex_edit)
        values.addWidget(label)
        values.addWidget(self.hex_edit, 1)
        layout.addLayout(values)
        rgb = QtWidgets.QHBoxLayout()
        self.rgb = []
        for channel in ("R", "G", "B"):
            spin = QtWidgets.QSpinBox()
            spin.setLocale(QtCore.QLocale.c())
            spin.setRange(0, 255)
            spin.setAccessibleName(channel)
            channel_label = QtWidgets.QLabel(channel)
            channel_label.setBuddy(spin)
            rgb.addWidget(channel_label)
            rgb.addWidget(spin, 1)
            self.rgb.append(spin)
            spin.valueChanged.connect(self._rgb_changed)
            spin.lineEdit().textEdited.connect(self._validate)
        layout.addLayout(rgb)
        self.error = QtWidgets.QLabel(self.tr("Use 6 HEX digits or RGB values from 0 to 255."))
        self.error.setWordWrap(True)
        self.error.setStyleSheet(f"color: {dayu_theme.red};")
        layout.addWidget(self.error)
        self.pick_button = QtWidgets.QPushButton(self.tr("Pick color from page"))
        self.pick_button.setToolTip(self.tr("Sample artwork and cleaned patches. Esc cancels sampling."))
        self.pick_button.setEnabled(viewer is not None and viewer.hasPhoto())
        self.pick_button.clicked.connect(self._start_sampling)
        layout.addWidget(self.pick_button)
        self.recents_layout = QtWidgets.QHBoxLayout()
        self._recent_colors = self._load_colors("recent_colors")
        layout.addWidget(QtWidgets.QLabel(self.tr("Recent colors")))
        layout.addLayout(self.recents_layout)
        self._show_recents()
        layout.addWidget(QtWidgets.QLabel(self.tr("Basic colors")))
        basics = QtWidgets.QHBoxLayout()
        for color in ("#000000", "#ffffff", "#808080", "#b42318", "#eab308", "#16a34a", "#2563eb", "#9333ea"):
            button = self._swatch(color, color.upper())
            button.clicked.connect(lambda checked=False, value=color: self.set_color(QtGui.QColor(value)))
            basics.addWidget(button)
        layout.addLayout(basics)
        footer = QtWidgets.QHBoxLayout()
        footer.addStretch()
        cancel = QtWidgets.QPushButton(self.tr("Cancel"))
        cancel.clicked.connect(lambda: self._finish(None))
        self.apply_button = QtWidgets.QPushButton(self.tr("Apply"))
        self.apply_button.clicked.connect(self._accept)
        footer.addWidget(cancel)
        footer.addWidget(self.apply_button)
        layout.addLayout(footer)
        self.plane.changed.connect(self._sv_changed)
        self.hue.valueChanged.connect(self._hue_changed)
        self.hex_edit.textEdited.connect(self._hex_changed)
        dayu_theme.apply(self)
        self.setStyleSheet(self.styleSheet() + f"""
            QFrame#colorPickerPopup {{ background-color: {dayu_theme.background_color};
                color: {dayu_theme.primary_text_color};
                border: 1px solid {dayu_theme.border_color}; border-radius: 8px; }}
        """)
        self.set_color(self.original)

    def _swatch(self, color, label):
        button = QtWidgets.QPushButton()
        button.setFixedSize(28, 28)
        button.setAccessibleName(label)
        button.setToolTip(label)
        button.setStyleSheet(f"background: {color}; border: 1px solid #888; border-radius: 4px;")
        return button

    def _load_colors(self, key):
        values = self.settings.value("color_picker/" + key, [])
        if not isinstance(values, list):
            values = [values]
        return list(dict.fromkeys(
            QtGui.QColor(value).name() for value in values
            if isinstance(value, str) and re.fullmatch(r"#[0-9a-fA-F]{6}", value)
        ))[:8]

    def _show_recents(self):
        for color in self._recent_colors:
            button = self._swatch(color, color.upper())
            button.clicked.connect(lambda checked=False, value=color: self.set_color(QtGui.QColor(value)))
            self.recents_layout.addWidget(button)
        self.recents_layout.addStretch()

    def set_color(self, color, source=None):
        self.color = QtGui.QColor(color)
        self.color.setAlpha(255)
        hue, saturation, value, _ = self.color.getHsvF()
        if hue >= 0:
            self.plane.hue = min(359, round(hue * 360))
        self.plane.saturation, self.plane.value = saturation, value
        self.plane.setAccessibleDescription(self.tr("Saturation %1%, brightness %2%")
            .replace("%1", str(round(saturation * 100))).replace("%2", str(round(value * 100))))
        self.plane.update()
        with QtCore.QSignalBlocker(self.hue):
            self.hue.setValue(self.plane.hue)
        if source != "hex":
            self.hex_edit.setText(self.color.name().upper())
        if source != "rgb":
            for spin, channel in zip(self.rgb, self.color.getRgb()[:3]):
                with QtCore.QSignalBlocker(spin):
                    spin.setValue(channel)
        self.new_swatch.setStyleSheet(f"background: {self.color.name()}; border: 1px solid #888; border-radius: 4px;")
        self._validate()

    def _validate(self, *_args):
        valid = bool(re.fullmatch(r"#?[0-9a-fA-F]{6}", self.hex_edit.text().strip()))
        valid = valid and all(spin.hasAcceptableInput() for spin in self.rgb)
        self.error.setVisible(not valid)
        self.apply_button.setEnabled(valid)
        return valid

    def _hex_changed(self, value):
        value = value.strip()
        if re.fullmatch(r"#?[0-9a-fA-F]{6}", value):
            self.set_color(QtGui.QColor("#" + value.lstrip("#")), source="hex")
        else:
            self._validate()

    def _rgb_changed(self, *_args):
        if all(spin.hasAcceptableInput() for spin in self.rgb):
            self.set_color(QtGui.QColor(*(spin.value() for spin in self.rgb)), source="rgb")

    def _sv_changed(self, saturation, value):
        self.set_color(QtGui.QColor.fromHsvF(self.plane.hue / 360, saturation, value))

    def _hue_changed(self, hue):
        self.plane.hue = hue
        self._sv_changed(self.plane.saturation, self.plane.value)

    def _accept(self):
        if not self._validate():
            return
        if self.color != self.original:
            colors = [self.color.name()] + [c for c in self._recent_colors if c != self.color.name()]
            self.settings.setValue("color_picker/recent_colors", colors[:8])
        self._finish(QtGui.QColor(self.color))

    def _position(self):
        screen = self.anchor.screen().availableGeometry()
        self.setFixedWidth(min(340, screen.width()))
        self.plane.setFixedHeight(154)
        excess = max(0, self.sizeHint().height() - screen.height())
        if excess:
            self.plane.setFixedHeight(max(64, 154 - excess))
        self.adjustSize()
        below = self.anchor.mapToGlobal(QtCore.QPoint(0, self.anchor.height() + 4))
        x = max(screen.left(), min(below.x(), screen.right() - self.width() + 1))
        y = below.y()
        if y + self.height() > screen.bottom() + 1:
            y = self.anchor.mapToGlobal(QtCore.QPoint(0, -self.height() - 4)).y()
        self.move(x, max(screen.top(), min(y, screen.bottom() - self.height() + 1)))

    def choose(self):
        app = QtWidgets.QApplication.instance()
        app.installEventFilter(self)
        try:
            self._position()
            self.show()
            self.hex_edit.setFocus()
            self.hex_edit.selectAll()
            if not self._finished:
                self._loop.exec()
            return self.result
        finally:
            self._restore_sampling()
            app.removeEventFilter(self)
            self.hide()
            self.deleteLater()

    def _finish(self, result):
        if self._finished:
            return
        self._finished = True
        self.result = result
        self._restore_sampling()
        self.hide()
        self._loop.quit()

    def hideEvent(self, event):
        if not self._sampling and not self._finished:
            self._finish(None)
        super().hideEvent(event)

    def keyPressEvent(self, event):
        if event.key() == QtCore.Qt.Key_Escape:
            self._finish(None)
        elif event.key() in (QtCore.Qt.Key_Return, QtCore.Qt.Key_Enter):
            self._accept()
        else:
            super().keyPressEvent(event)

    def _start_sampling(self):
        viewport = self.viewer.viewport()
        self._sampling = True
        self._pending_sample = None
        self._viewport_cursor = viewport.cursor()
        self._mouse_tracking = viewport.hasMouseTracking()
        self.hide()
        viewport.setMouseTracking(True)
        viewport.setCursor(QtCore.Qt.CrossCursor)

    def _restore_sampling(self):
        if not self._sampling:
            return
        self.viewer.viewport().setCursor(self._viewport_cursor)
        self.viewer.viewport().setMouseTracking(self._mouse_tracking)
        QtWidgets.QToolTip.hideText()
        self._sampling = False
        self._pending_sample = None

    def _return_from_sampling(self):
        self._restore_sampling()
        self._position()
        self.show()
        self.hex_edit.setFocus()

    def eventFilter(self, watched, event):
        kind = event.type()
        if watched is self.anchor.window() and kind == QtCore.QEvent.Close:
            self._finish(None)
        if self._sampling and kind == QtCore.QEvent.ApplicationDeactivate:
            self._finish(None)
        if not self._sampling:
            return False
        if kind == QtCore.QEvent.ShortcutOverride:
            event.accept()
            return True
        if kind == QtCore.QEvent.KeyPress:
            if event.key() == QtCore.Qt.Key_Escape:
                self._return_from_sampling()
            return True
        if kind == QtCore.QEvent.KeyRelease:
            return True
        if kind in (QtCore.QEvent.MouseButtonPress, QtCore.QEvent.MouseButtonDblClick):
            if watched is self.viewer.viewport() and event.button() == QtCore.Qt.LeftButton:
                self._pending_sample = self.viewer.drawing_manager.sample_image_color(
                    self.viewer.mapToScene(event.position().toPoint()))
                if self._pending_sample is not None:
                    self.set_color(self._pending_sample)
            else:
                # Reopen on release so the same click cannot activate another control.
                self._pending_sample = QtGui.QColor(self.color)
            return True
        if kind == QtCore.QEvent.MouseButtonRelease:
            if self._pending_sample is not None:
                self._return_from_sampling()
            return True
        if kind == QtCore.QEvent.MouseMove:
            if watched is self.viewer.viewport():
                color = self.viewer.drawing_manager.sample_image_color(
                    self.viewer.mapToScene(event.position().toPoint()))
                label = color.name().upper() if color is not None else self.tr("Click inside the page")
                QtWidgets.QToolTip.showText(event.globalPosition().toPoint(),
                    label + " · " + self.tr("Esc cancels sampling"), self.viewer.viewport())
            return True
        return kind in (QtCore.QEvent.Wheel, QtCore.QEvent.ContextMenu)
