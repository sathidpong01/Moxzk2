"""Offline trace validation/comparison only; never loads a native DLL or Qt."""
import importlib.util
import json
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location(
    "compose_trace_replay", ROOT / "docs/rust-migration/tools/replay_native_compose_trace.py")
replay = importlib.util.module_from_spec(spec)
spec.loader.exec_module(replay)


class ComposeTraceValidation(unittest.TestCase):
    def request(self, **fields):
        request = dict(width=2, height=3, text_items_state=[], patches=[])
        request.update(fields)
        return json.dumps(request).encode()

    def test_exact_header_and_packed_patch_bounds(self):
        patch = dict(width=1, height=2, offset=24, position=[1.5, 0])
        request, width, height = replay.validate_request(self.request(patches=[patch]), 32, 24)
        self.assertEqual((width, height), (2, 3))
        self.assertEqual(request["patches"][0], patch)
        for offset in (23, 25, -1, 24.5):
            with self.assertRaises(ValueError):
                replay.validate_request(self.request(patches=[dict(patch, offset=offset)]), 32, 24)

    def test_length_dimension_and_json_guards(self):
        for raw, packed, output in ((self.request(), 23, 24), (self.request(), 24, 23),
                                    (self.request(width=0), 24, 24),
                                    (self.request(width=1.5), 24, 24),
                                    (self.request(width=True), 24, 24),
                                    (self.request(width=16385), 24, 24),
                                    (self.request(text_items_state={}), 24, 24),
                                    (self.request(patches={}), 24, 24)):
            with self.assertRaises(ValueError):
                replay.validate_request(raw, packed, output)
        with self.assertRaises(ValueError):
            replay.validate_request(b'{"width":NaN}', 24, 24)
        with self.assertRaises(ValueError):
            replay.json_value(b'{"scale":1e999}')

    def test_exact_rgba_and_single_rgb_pixel_bbox(self):
        hot = bytes([255] * 24)
        self.assertTrue(replay.differences(hot, hot, 2, 3)["raw_rgba_exact"])
        cold = bytearray(hot)
        cold[4 * (1 * 2 + 1)] = 245
        result = replay.differences(hot, bytes(cold), 2, 3)
        self.assertEqual(result["different_rgb_pixels"], 1)
        self.assertEqual(result["maximum_rgb_error"], 10)
        self.assertEqual(result["rgb_bbox_xyxy_exclusive"], [1, 1, 2, 2])
        self.assertFalse(result["raw_rgba_exact"])

    def test_alpha_only_difference_still_fails_exact_rgba(self):
        hot = bytes([255] * 24)
        cold = bytearray(hot)
        cold[3] = 0
        result = replay.differences(hot, bytes(cold), 2, 3)
        self.assertFalse(result["raw_rgba_exact"])
        self.assertEqual(result["different_rgb_pixels"], 0)
        self.assertEqual(result["different_alpha_pixels"], 1)
        self.assertIsNone(result["rgb_bbox_xyxy_exclusive"])
        with self.assertRaises(ValueError):
            replay.differences(hot, bytes(cold[:-1]), 2, 3)

    def test_outside_build_and_traversal_refused(self):
        for path in (ROOT, ROOT / "build", ROOT / "build/../outside-compose"):
            with self.assertRaises(ValueError):
                replay.under_build(path, exists=False)


if __name__ == "__main__":
    unittest.main()
