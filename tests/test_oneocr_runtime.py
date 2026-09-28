import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from PIL import Image

from modules.ocr import oneocr_runtime
from modules.ocr.oneocr_worker import _crop_with_minimum, _reading_order_text


class OneOCRRuntimeTests(unittest.TestCase):
    def test_lines_follow_geometry_and_correct_inverted_latin_line(self):
        def line(text, x1, y1, x2, y2, x4, y4):
            return {"text": text, "bounding_rect": {
                "x1": x1, "y1": y1, "x2": x2, "y2": y2,
                "x3": x4, "y3": y4, "x4": x4, "y4": y4,
            }}

        result = {"text": "IT'S SO\n~HHO\nSPACIOUS\n!", "lines": [
            line("IT'S SO", 40, 77, 243, 77, 40, 126),
            line("~HHO", 212, 61, 59, 61, 212, 12),
            line("SPACIOUS", 40, 141, 243, 141, 40, 196),
            line("!", 110, 209, 125, 209, 110, 258),
        ]}
        self.assertEqual(_reading_order_text(result), "OHH~\nIT'S SO\nSPACIOUS\n!")
        self.assertEqual(_reading_order_text({"text": "fallback"}), "fallback")

    def test_crop_is_padded_to_native_minimum(self):
        image = Image.new("RGB", (100, 100), "black")
        crop = _crop_with_minimum(image, [10, 10, 25, 30])
        self.assertEqual(crop.size, (50, 50))

    def test_install_copies_only_required_runtime_files(self):
        with tempfile.TemporaryDirectory() as source_temp, tempfile.TemporaryDirectory() as data_temp:
            source = Path(source_temp)
            root = Path(data_temp) / "oneocr"
            for name in oneocr_runtime.REQUIRED_FILES:
                (source / name).write_bytes(name.encode("ascii"))
            (source / "unrelated.exe").write_bytes(b"ignore")
            with (
                patch.object(oneocr_runtime, "runtime_root", return_value=root),
                patch.object(
                    oneocr_runtime,
                    "discover_snipping_tool",
                    return_value=(source, "1.2.3.4", "X64"),
                ),
            ):
                installed = oneocr_runtime.install_from_snipping_tool()
                self.assertEqual(set(path.name for path in installed.iterdir()), set(oneocr_runtime.REQUIRED_FILES))
                self.assertEqual(oneocr_runtime.installed_version(), "1.2.3.4")
                metadata = json.loads((root / "active.json").read_text(encoding="utf-8"))
                self.assertEqual(metadata["architecture"], "X64")


if __name__ == "__main__":
    unittest.main()
