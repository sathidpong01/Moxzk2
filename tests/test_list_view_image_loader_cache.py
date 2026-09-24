import os
import unittest
from unittest.mock import patch

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")

from PySide6.QtGui import QImage
from PySide6.QtWidgets import QApplication, QListWidget, QListWidgetItem

from app.ui.list_view_image_loader import ListViewImageLoader


class ListViewImageLoaderCacheTest(unittest.TestCase):
    def test_loaded_thumbnail_is_reused_after_it_leaves_visible_range(self):
        app = QApplication.instance() or QApplication([])
        list_widget = QListWidget()
        file_paths = [f"page-{index}.webp" for index in range(25)]
        for file_path in file_paths:
            list_widget.addItem(QListWidgetItem(file_path))
        loader = ListViewImageLoader(list_widget)
        queued_indices = []
        loader.queue_image_load_requested.disconnect()
        loader.queue_image_load_requested.connect(
            lambda index, _path, _size: queued_indices.append(index)
        )

        try:
            loader.set_file_paths(file_paths)
            for index, file_path in enumerate(file_paths):
                loader._on_image_loaded(
                    index, file_path, QImage(60, 80, QImage.Format_RGB32)
                )
            self.assertIn(0, loader.loaded_images)

            # Mimic scrolling far enough that the first row leaves the preload range,
            # then returning to it. The working set may evict the row, but queuing it
            # again must restore the decoded thumbnail without reading the file again.
            loader._manage_memory(set(range(5, 25)))
            self.assertNotIn(0, loader.loaded_images)
            with (
                patch(
                    "app.ui.list_view_image_loader.ensure_path_materialized",
                    return_value=False,
                ),
                patch("app.ui.list_view_image_loader.os.path.exists", return_value=True),
            ):
                loader._queue_image_load(0)

            self.assertIn(0, loader.loaded_images)
            self.assertEqual(queued_indices, [])
        finally:
            loader.shutdown()
            list_widget.close()
            app.processEvents()


if __name__ == "__main__":
    unittest.main()
