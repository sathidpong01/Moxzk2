"""Offline synthetic review generator checks; no model or provider sessions."""
import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image

import prepare_detector_quality_review as review


class DetectorQualityReviewTests(unittest.TestCase):
    def make_report(self, folder):
        source = folder / "source&.png"
        Image.new("RGB", (64, 64), "white").save(source)
        result = {"kind": "detector", "original_size": [64, 64],
                  "text_boxes": [[10, 20, 40, 50]], "bubble_boxes": [[2, 3, 60, 60]]}
        fixture = {"input": str(source), "sha256": review.digest(source.read_bytes()),
                   "input_unchanged": True, "runs": {p: {"status": "PASS", "result": result}
                                                      for p in ("cpu", "cuda")}}
        report = folder / "report.json"
        report.write_text(json.dumps({"fixtures": [fixture]}), encoding="utf-8")
        return report, source

    def test_render_escape_manual_status_immutable_and_no_clobber(self):
        with tempfile.TemporaryDirectory(dir=review.ROOT / "build") as folder:
            root = Path(folder)
            report, source = self.make_report(root)
            before = source.read_bytes()
            output = root / "review"
            page = review.prepare(report, output)
            html = page.read_text(encoding="utf-8")
            self.assertIn("source&amp;.png", html)
            self.assertNotIn("<h2>source&.png", html)
            self.assertIn("MANUAL REQUIRED", html)
            manifest = json.loads((output / "review.json").read_text())
            self.assertEqual(manifest["quality_review"], "MANUAL REQUIRED")
            self.assertNotIn("passed", manifest)
            with Image.open(output / "page-0-cuda.png") as overlay:
                self.assertEqual(overlay.getpixel((10, 30)), (255, 48, 0))
                self.assertEqual(overlay.getpixel((2, 30)), (0, 128, 255))
            self.assertEqual(source.read_bytes(), before)
            with self.assertRaises(FileExistsError):
                review.prepare(report, output)

    def test_reject_changed_source_bad_boxes_and_unbound_oracle(self):
        with tempfile.TemporaryDirectory(dir=review.ROOT / "build") as folder:
            root = Path(folder)
            report, source = self.make_report(root)
            data = json.loads(report.read_text())
            data["fixtures"][0]["sha256"] = "wrong"
            report.write_text(json.dumps(data))
            with self.assertRaisesRegex(ValueError, "identity mismatch"):
                review.prepare(report, root / "changed")
            report, source = self.make_report(root)
            data = json.loads(report.read_text())
            data["fixtures"][0]["runs"]["cpu"]["result"]["text_boxes"] = [[40, 0, 10, 20]]
            report.write_text(json.dumps(data))
            with self.assertRaisesRegex(ValueError, "invalid text_boxes"):
                review.prepare(report, root / "invalid")
            report, source = self.make_report(root)
            oracle = root / "oracle.json"
            oracle.write_text('{}')
            with self.assertRaisesRegex(ValueError, "not bound"):
                review.prepare(report, root / "unbound", [oracle])
            with self.assertRaisesRegex(ValueError, "under repository build"):
                review.prepare(report, review.ROOT / "outside-build")

    def test_attached_oracle_identity_and_html_escape(self):
        with tempfile.TemporaryDirectory(dir=review.ROOT / "build") as folder:
            root = Path(folder)
            report, source = self.make_report(root)
            oracle = root / "oracle.json"
            oracle.write_text(json.dumps({"status": "FAIL", "error": '<script>alert("x")</script>',
                                          "inputs": {str(source.resolve()): {
                                              "sha256_before": review.digest(source.read_bytes())}}}))
            page = review.prepare(report, root / "attached", [oracle])
            self.assertIn("&lt;script&gt;", page.read_text())
            self.assertNotIn("<script>", page.read_text())
            manifest = json.loads((page.parent / "review.json").read_text())
            self.assertEqual(manifest["same_provider_oracles"][0]["report"]["status"], "FAIL")
            self.assertEqual(manifest["input_sha256_before_and_after"][str(oracle.resolve())],
                             review.digest(oracle.read_bytes()))


if __name__ == "__main__":
    unittest.main()
