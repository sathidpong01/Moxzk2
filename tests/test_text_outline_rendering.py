import os

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

import numpy as np
import pytest
from PySide6.QtCore import Qt, QRectF
from PySide6.QtGui import QColor, QFontDatabase, QImage, QPainter, QTextCursor
from PySide6.QtWidgets import QApplication, QGraphicsScene, QStyleOptionGraphicsItem

from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.canvas.text_item import TextBlockItem


@pytest.fixture(scope="module", autouse=True)
def application():
    app = QApplication.instance() or QApplication([])
    if os.name == "nt":
        assert QFontDatabase.addApplicationFont("C:/Windows/Fonts/tahoma.ttf") >= 0
    yield app


def make_item(text="O", vertical=False):
    item = TextBlockItem(
        font_family="Tahoma", font_size=32, render_color=QColor("blue"),
        alignment=Qt.AlignLeft, outline_color=None,
    )
    item.set_plain_text(text)
    item.setTextWidth(200)
    item.set_vertical(vertical)
    if item.layout:
        item.layout.set_max_size(200, 200)
    return item


def render_item(item):
    image = QImage(500, 500, QImage.Format_RGBA8888)
    image.fill(Qt.transparent)
    painter = QPainter(image)
    painter.setRenderHint(QPainter.Antialiasing)
    painter.setRenderHint(QPainter.TextAntialiasing)
    painter.setPen(item.text_color)
    painter.scale(2, 2)
    painter.translate(20, 20)
    item.paint(painter, QStyleOptionGraphicsItem())
    painter.end()
    return np.frombuffer(image.bits(), np.uint8).reshape(500, 500, 4).copy()


@pytest.mark.parametrize("text,vertical", [("O", False), ("อุ้ม\nน้ำขึ้น", False), ("AB!?", True)])
def test_thick_outline_stays_within_requested_radius(text, vertical):
    item = make_item(text, vertical)
    plain = render_item(item)
    item.set_outline(QColor("black"), 5)
    outlined = render_item(item)
    glyph = np.argwhere(plain[:, :, 3] > 128)
    border = np.argwhere((outlined[:, :, 3] > 128) & (plain[:, :, 3] == 0))
    assert len(glyph) and len(border)
    furthest = max(
        np.sqrt(((chunk[:, None, :] - glyph[None, :, :]) ** 2).sum(axis=2).min(axis=1)).max()
        for chunk in np.array_split(border, max(1, len(border) // 100))
    )
    assert furthest <= 11.5, f"A 5px outline at 2x scale extends {furthest:.2f}px"


@pytest.mark.parametrize("text,vertical", [("อุ้ม\nน้ำขึ้น", False), ("AB!?", True)])
def test_outline_preserves_glyph_positions_and_document(text, vertical):
    item = make_item(text, vertical)
    plain = render_item(item)
    item.set_outline(QColor("black"), 5)
    html = item.toHtml()
    size = item.boundingRect()
    outlined = render_item(item)
    # Solid fill pixels, including Thai marks, must stay at the same positions.
    fill = (plain[:, :, 2] == 255) & (plain[:, :, 3] == 255)
    assert np.any(fill)
    assert np.all(outlined[fill, 2] == 255)
    assert item.toHtml() == html
    assert item.boundingRect() == size


def test_selection_outline_only_surrounds_selected_text():
    item = make_item("O      O")
    plain = render_item(item)
    cursor = item.textCursor()
    cursor.setPosition(0)
    cursor.setPosition(1, QTextCursor.KeepAnchor)
    item.setTextCursor(cursor)
    item.set_outline(QColor("red"), 2.25)
    cursor.clearSelection()
    item.setTextCursor(cursor)
    outlined = render_item(item)
    red = (outlined[:, :, 0] > 128) & (outlined[:, :, 1] < 30) & (outlined[:, :, 2] < 30)
    assert np.any(red[:, :160])
    assert not np.any(red[:, 160:])
    assert np.array_equal(plain[:, 160:], outlined[:, 160:])


def test_zero_width_does_not_draw_a_cosmetic_hairline():
    item = make_item()
    plain = render_item(item)
    item.set_outline(QColor("red"), 0)
    assert np.array_equal(plain, render_item(item))


@pytest.mark.parametrize("vertical", [False, True])
def test_saved_text_exports_the_same_outline_as_editor(vertical):
    item = make_item("อุ้ม!?" if not vertical else "AB!?", vertical)
    item.set_outline(QColor("black"), 5)
    item.setPos(20, 20)
    item.setRotation(8)
    scene = QGraphicsScene()
    scene.setSceneRect(0, 0, 300, 300)
    scene.addItem(item)
    image = QImage(300, 300, QImage.Format_RGBA8888)
    image.fill(Qt.white)
    painter = QPainter(image)
    painter.setRenderHint(QPainter.Antialiasing)
    painter.setRenderHint(QPainter.TextAntialiasing)
    scene.render(painter, QRectF(0, 0, 300, 300), scene.sceneRect())
    painter.end()
    editor = np.frombuffer(image.bits(), np.uint8).reshape(300, 300, 4)[:, :, :3].copy()
    state = TextItemProperties.from_text_item(item).to_dict()
    renderer = ImageSaveRenderer(np.full((300, 300, 3), 255, dtype=np.uint8))
    renderer.add_state_to_image({"text_items_state": [state]})
    exported = renderer.render_to_image()
    assert np.array_equal(editor, exported)
