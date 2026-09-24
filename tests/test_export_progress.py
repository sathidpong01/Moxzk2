import os
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import MagicMock, patch

import numpy as np

from app.controllers.projects import ProjectController


class _FakeRenderer:
    def __init__(self, image):
        self.image = image

    def apply_patches(self, _patches):
        return None

    def add_state_to_image(self, _viewer_state):
        return None

    def save_image(self, _output_path):
        return None


class ExportProgressTests(unittest.TestCase):
    def test_update_export_progress_shows_page_and_packaging_status(self):
        progress_bar = MagicMock()
        controller = ProjectController.__new__(ProjectController)
        controller.main = SimpleNamespace(
            progress_bar=progress_bar,
            tr=lambda message: message,
        )

        controller._update_export_progress(2, 5, os.path.join("chapter", "page.webp"))

        progress_bar.setRange.assert_called_with(0, 5)
        progress_bar.setValue.assert_called_with(1)
        progress_bar.setFormat.assert_called_with(
            "Exporting 2/5: page.webp — %p%"
        )

        controller._update_export_progress(5, 5, None)

        progress_bar.setRange.assert_called_with(0, 0)
        progress_bar.setFormat.assert_called_with("Packaging export archive...")

    def test_save_and_make_reports_each_page_before_processing(self):
        image_files = ["page-1.webp", "page-2.webp", "page-3.webp"]
        main = SimpleNamespace(
            file_handler=SimpleNamespace(should_pre_materialize=lambda _paths: False),
            image_files=image_files,
            image_patches={},
            load_image=lambda _path: np.zeros((8, 8, 3), dtype=np.uint8),
            webtoon_mode=False,
        )
        controller = ProjectController.__new__(ProjectController)
        controller.main = main
        controller._build_export_page_name = (
            lambda page_number, _file_path: f"{page_number:03d}.png"
        )
        states = {path: {"viewer_state": {}} for path in image_files}
        progress = []

        with tempfile.TemporaryDirectory() as output_dir, patch(
            "app.controllers.projects.ImageSaveRenderer", _FakeRenderer
        ), patch("app.controllers.projects.make", return_value=None):
            controller.save_and_make_worker(
                [{"page_indices": [0, 1, 2], "output_path": os.path.join(output_dir, "out.zip")}],
                states,
                progress_callback=lambda current, total, path: progress.append(
                    (current, total, path)
                ),
            )

        self.assertEqual(
            progress,
            [
                (1, 3, "page-1.webp"),
                (2, 3, "page-2.webp"),
                (3, 3, "page-3.webp"),
                (3, 3, None),
            ],
        )


if __name__ == "__main__":
    unittest.main()
