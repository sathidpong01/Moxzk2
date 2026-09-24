from types import SimpleNamespace

import imkit as imk
import numpy as np
from PySide6 import QtWidgets

from app.controllers.image import ImageStateController
from controller import Moxzk


_qt_app = None


def test_load_image_with_incomplete_old_history_metadata(tmp_path):
    path = str(tmp_path / "saved-page.png")
    expected = np.full((3, 4, 3), 42, dtype=np.uint8)
    imk.write_image(path, expected)
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = SimpleNamespace(
        image_data={}, image_history={path: [path]}, current_history_index={}
    )

    assert np.array_equal(controller.load_image(path), expected)


def test_navigation_tolerates_stale_loaded_image_entry():
    old_path = "old.webp"
    new_path = "new.webp"
    image = np.zeros((2, 2, 3), dtype=np.uint8)
    main = SimpleNamespace(
        image_files=[new_path],
        image_data={},
        image_history={},
        in_memory_history={old_path: [image]},
        current_history_index={},
        loaded_images=[old_path],
        max_images_in_memory=1,
        in_memory_patches={},
    )
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = main
    controller.display_image = lambda *_args: controller._remember_loaded_image(new_path)

    controller.display_image_from_loaded(image, 0)

    assert main.loaded_images == [new_path]
    assert new_path in main.image_data
    assert main.in_memory_history[old_path] == []


def test_text_layers_can_open_evicted_page(tmp_path):
    global _qt_app
    _qt_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    window = Moxzk()
    try:
        first = str(tmp_path / "first.png")
        second = str(tmp_path / "second.png")
        image = np.full((30, 30, 3), 255, dtype=np.uint8)
        imk.write_image(first, image)
        imk.write_image(second, image)
        window.image_files = [first, second]
        window.curr_img_idx = 0
        window.image_data[first] = image
        window.image_viewer.display_image_array(image)
        # Older saved projects can restore a cache list containing pages whose
        # image_data bytes were not restored into memory.
        window.loaded_images = [first, second]
        window.max_images_in_memory = 1

        window.layers_ctrl.activate(second, 999)

        assert window.curr_img_idx == 1
        assert second in window.image_data
        assert window.loaded_images == [second]
    finally:
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        _qt_app.processEvents()
