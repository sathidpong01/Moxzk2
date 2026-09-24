import numpy as np
from PySide6.QtCore import QPoint, Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import QApplication

from app.ui.canvas.image_viewer import ImageViewer


def test_restored_page_text_can_drag_after_scene_was_limited_to_an_item():
    app = QApplication.instance() or QApplication([])
    viewer = ImageViewer(None)
    viewer.resize(800, 700)
    viewer.show()
    app.processEvents()

    image = np.full((600, 600, 3), 255, dtype=np.uint8)
    text = {
        "text": "Hello",
        "position": (200, 200),
        "font_size": 20,
        "text_color": "#000000",
        "outline_color": "#ffffff",
    }
    viewer.display_image_array(image)
    item = viewer.add_text_item(text)
    saved = viewer.save_state()

    # The scene may retain an item-sized rectangle during the initial restore.
    # load_state restores the view rectangle, but movement uses the scene rectangle.
    viewer._scene.setSceneRect(item.sceneBoundingRect())
    viewer.display_image_array(image, fit=False)
    viewer.load_state(saved)
    viewer.fitInView()
    app.processEvents()

    item = viewer.text_items[0]
    point = viewer.mapFromScene(item.mapToScene(item.boundingRect().center()))
    assert viewer.itemAt(point) is item
    initial = item.pos()

    QTest.mousePress(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point)
    app.processEvents()
    QTest.mouseMove(viewer.viewport(), point + QPoint(25, 25))
    app.processEvents()
    QTest.mouseRelease(viewer.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.NoModifier, point + QPoint(25, 25))
    app.processEvents()

    assert item.isSelected()
    assert item.pos().x() > initial.x()
    assert item.pos().y() > initial.y()
    viewer.close()
