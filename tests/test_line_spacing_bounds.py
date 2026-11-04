import os
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtWidgets
from app.ui.canvas.text_item import TextBlockItem


@pytest.mark.parametrize("spacing", [0.2, 0.5, 0.8, 1.0, 1.5])
def test_compressed_thai_text_bounds_include_last_line_ink(spacing):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    QtGui.QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf")
    item = TextBlockItem(font_family="Tahoma", font_size=32, outline_color=None)
    item.set_plain_text("สทอาจจะดีแท้ๆ ดัน\nเลอะเทอะเหนียวเหนอะหนะ\nไปหมดเลย!")
    item.setTextWidth(450)
    item.set_line_spacing(spacing)
    image = QtGui.QImage(600, 400, QtGui.QImage.Format_RGBA8888)
    image.fill(QtCore.Qt.transparent)
    painter = QtGui.QPainter(image)
    painter.translate(30, 30)
    item.paint(painter, QtWidgets.QStyleOptionGraphicsItem())
    painter.end()
    ink = np.frombuffer(image.bits(), np.uint8).reshape(400, 600, 4)[:, :, 3] > 0
    reference_bottom = np.where(ink)[0].max()
    assert reference_bottom <= item.boundingRect().bottom() + 30
    bottom_x = np.where(ink[reference_bottom])[0][0]
    assert item.contains(QtCore.QPointF(float(bottom_x - 30), float(reference_bottom - 30)))

    scene = QtWidgets.QGraphicsScene()
    scene.setSceneRect(0, 0, 600, 400)
    item.setPos(30, 30)
    scene.addItem(item)
    rendered = QtGui.QImage(600, 400, QtGui.QImage.Format_RGBA8888)
    rendered.fill(QtCore.Qt.transparent)
    painter = QtGui.QPainter(rendered)
    scene.render(painter)
    painter.end()
    cached_ink = np.frombuffer(rendered.bits(), np.uint8).reshape(400, 600, 4)[:, :, 3] > 0
    assert abs(np.where(cached_ink)[0].max() - reference_bottom) <= 1
    assert item.line_spacing == spacing

    from app.ui.canvas.save_renderer import ImageSaveRenderer
    from app.ui.canvas.text.text_item_properties import TextItemProperties
    state = TextItemProperties.from_text_item(item).to_dict()
    renderer = ImageSaveRenderer(np.full((400, 600, 3), 255, np.uint8))
    renderer.add_state_to_image({"text_items_state": [state]})
    exported = renderer.render_to_image()
    export_ink = exported.min(axis=2) < 128
    assert abs(np.where(export_ink)[0].max() - reference_bottom) <= 1
    assert renderer.scene.items()[0].line_spacing == spacing
    assert item.layout_content_size()[1] >= item.boundingRect().height()
