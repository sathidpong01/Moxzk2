"""Pure offline artifact checks: no Qt, executable, provider or model calls."""
import importlib.util
import ast
import io
import os
from pathlib import Path
import tempfile
import re
import unittest
import zipfile

import numpy as np
from PIL import Image, JpegImagePlugin

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location(
    "chapter_artifacts", ROOT / "docs/rust-migration/tools/verify_native_chapter_artifacts.py")
artifacts = importlib.util.module_from_spec(spec)
spec.loader.exec_module(artifacts)
import imkit as imk


class ChapterArtifactChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="chapter-artifact-test-", dir=ROOT / "build")
        self.addCleanup(self.temporary.cleanup)
        self.directory = Path(self.temporary.name)
        self.raw = np.full((4, 5, 3), 255, dtype=np.uint8)
        stream = io.BytesIO()
        Image.fromarray(self.raw).save(stream, format="PNG")
        self.original = stream.getvalue()

    def test_edited_pixels_calculated_independently(self):
        self.assertFalse(artifacts.is_edited(self.raw, self.original))
        changed = self.raw.copy()
        changed[0, 0] = 0
        self.assertTrue(artifacts.is_edited(changed, self.original))
        with self.assertRaises(ValueError):
            artifacts.is_edited(self.raw[:1], self.original)

    def test_manual_both_canonical_and_rendered_provenance(self):
        marker = dict(ordinal=0, object_id="manual", plain_text="Owner Thai ไทย")
        block = dict(object_id="manual", translation=marker["plain_text"], story_generated_translation="AI draft")
        rows = [dict(image_state=dict(viewer_state=dict(text_items_state=[
            dict(object_id="manual", text=marker["plain_text"])]), blk_list=[dict(type="textblock", data=block)]))]
        self.assertTrue(artifacts.check_manual(marker, rows, lambda text: text)["manual_provenance_protected"])
        block["translation"] = "changed"
        with self.assertRaisesRegex(ValueError, "translation differs"):
            artifacts.check_manual(marker, rows, lambda text: text)
        block["translation"] = marker["plain_text"]
        block["story_generated_translation"] = marker["plain_text"]
        with self.assertRaisesRegex(ValueError, "current AI draft"):
            artifacts.check_manual(marker, rows, lambda text: text)

    def test_actual_archive_exact_selection_pixels_and_no_overwrite(self):
        rendered = self.directory / "rendered.png"
        Image.fromarray(self.raw).save(rendered)
        archive_path = self.directory / "actual.zip"
        with zipfile.ZipFile(archive_path, "w") as archive:
            archive.writestr("001.png", self.original)
        def compare(actual, expected, raw, extension):
            self.assertEqual(extension, "png")
            with Image.open(actual) as image:
                self.assertTrue(np.array_equal(np.asarray(image.convert("RGB")), raw))
        proof = self.directory / "proof"
        result = artifacts.check_archive(archive_path, [1], ["000.png", "001.png"],
                                         [rendered, rendered], proof, lambda number, key: key, compare)
        self.assertEqual(result["ordinals"], [1])
        with self.assertRaises(FileExistsError):
            artifacts.check_archive(archive_path, [1], ["000.png", "001.png"],
                                    [rendered, rendered], proof, lambda number, key: key, compare)
        with self.assertRaisesRegex(ValueError, "independently computed edited"):
            artifacts.check_archive(archive_path, [0], ["000.png", "001.png"],
                                    [rendered, rendered], self.directory / "wrong", lambda number, key: key, compare)

    def test_outside_build_input_refused(self):
        with self.assertRaises(ValueError):
            artifacts.build_path(ROOT / "README.md")

    def test_saved_canonical_text_and_copy_must_agree(self):
        block = dict(object_id="id", text="Original source", translation="Owner manual",
                     story_generated_translation="Earlier draft")
        row = dict(image_state=dict(blk_list=[dict(type="textblock", data=block)]))
        layer = dict(text_blocks=[dict(id="id", source_text="Original source", translation="Owner manual",
                                      story_generated_translation="Earlier draft")])
        artifacts.check_canonical_text(layer, row)
        layer["text_blocks"][0]["story_generated_translation"] = "Owner manual"
        with self.assertRaisesRegex(ValueError, "canonical text or provenance"):
            artifacts.check_canonical_text(layer, row)

    def test_existing_codec_oracle_jpg_jpeg_webp_and_source_names(self):
        # Load the existing pure helpers without initializing their Qt import graph.
        tree = ast.parse((ROOT / "docs/rust-migration/tools/verify_native_export.py").read_text(encoding="utf-8"))
        helpers = [node for node in tree.body if isinstance(node, ast.FunctionDef)
                   and node.name in ("compare_encoded", "source_namer")]
        namespace = dict(ast=ast, ROOT=ROOT, os=os, re=re, imk=imk, np=np,
                         Image=Image, JpegImagePlugin=JpegImagePlugin)
        exec(compile(ast.Module(body=helpers, type_ignores=[]), "existing-codec-oracle", "exec"), namespace)
        y, x = np.indices((13, 17))
        raw = np.stack((x * 11 % 256, y * 17 % 256, (x + y) * 7 % 256), axis=-1).astype(np.uint8)
        for extension in ("jpg", "jpeg", "webp"):
            actual = self.directory / ("actual." + extension)
            imk.write_image(str(actual), raw)
            report = namespace["compare_encoded"](actual, self.directory / ("expected." + extension), raw, extension)
            self.assertTrue(report["decoded_pixel_exact"])
            self.assertEqual(report["quality"], 80 if extension == "webp" else 75)
        namer = namespace["source_namer"]()
        self.assertEqual(namer(1, "C:/read-only-originals/000.WEBP"), "000.webp")
        self.assertEqual(namer(2, "C:/read-only-originals/001.JPEG"), "001.jpeg")


if __name__ == "__main__":
    unittest.main()
