"""Offline guards for the completed-run Paddle oracle; no model/runtime loads."""
import json
from pathlib import Path
import tempfile
import unittest

from verify_native_device_matrix import sha256_file
from verify_native_ocr_provider import Blocked, check_bindings, compare_blocks


class EvidenceTests(unittest.TestCase):
    def fixture(self, root):
        native = root / "native"
        native.mkdir()
        request, rgb = root / "request.json", root / "image.rgb"
        request.write_text("{}")
        rgb.write_bytes(b"rgb")
        models = root / "models"
        models.mkdir()
        paths = [root / "provider_policy.exe", root / "onnxruntime.dll",
                 *[models / name for name in ("det.onnx", "rec.onnx", "dict.txt")],
                 native / "result.json", native / "evidence.json",
                 native / "paddle-detector-profile.json", native / "paddle-recognition-profile.json"]
        for path in paths:
            path.write_text("fixture")
        entry = lambda path: {"path": str(path), "sha256": sha256_file(path)}
        binding = {"binary": entry(paths[0]), "runtime": entry(paths[1]),
                   "models": [entry(path) for path in paths[2:5]],
                   "request_sha256": sha256_file(request), "rgb_sha256": sha256_file(rgb),
                   "command": [str(paths[0]), str(paths[1]), str(models), str(request), str(native),
                               str(root / "detector.onnx"), "before", "directml"],
                   "exit_code": 0, "artifacts": [entry(path) for path in paths[5:]]}
        evidence = {"profiles": [{"profile": str(path)} for path in paths[7:]]}
        return native, request, rgb, binding, evidence

    def test_missing_bindings_is_blocked(self):
        with tempfile.TemporaryDirectory() as directory:
            with self.assertRaises(Blocked):
                check_bindings(Path(directory), Path("request"), Path("rgb"), "directml", {})

    def test_binds_command_inputs_and_every_native_profile(self):
        with tempfile.TemporaryDirectory() as directory:
            native, request, rgb, binding, evidence = self.fixture(Path(directory).resolve())
            path = native / "bindings.json"
            path.write_text(json.dumps(binding))
            check_bindings(native, request, rgb, "directml", evidence)
            binding["artifacts"].pop()
            path.write_text(json.dumps(binding))
            with self.assertRaises(Blocked):
                check_bindings(native, request, rgb, "directml", evidence)

    def test_rejects_wrong_provider_command_or_modified_input(self):
        with tempfile.TemporaryDirectory() as directory:
            native, request, rgb, binding, evidence = self.fixture(Path(directory).resolve())
            path = native / "bindings.json"
            path.write_text(json.dumps(binding))
            with self.assertRaises(ValueError):
                check_bindings(native, request, rgb, "cuda", evidence)
            rgb.write_bytes(b"changed")
            with self.assertRaises(ValueError):
                check_bindings(native, request, rgb, "directml", evidence)

    def test_compares_source_metadata_and_identity_without_using_native_lines_as_oracle(self):
        source = {"block_id": "manual-region", "xyxy": [0, 1, 50, 40]}
        expected = {**source, "text": "Translation test 123", "texts": [], "skipped_small_texts": []}
        native = {**expected, "lines": [{"native_diagnostic": True}]}
        self.assertTrue(all(compare_blocks([source], [native], [expected])[0]["fields"].values()))
        native["text"] = "wrong"
        self.assertFalse(compare_blocks([source], [native], [expected])[0]["fields"]["text"])
        native["block_id"] = "different"
        with self.assertRaises(ValueError):
            compare_blocks([source], [native], [expected])


if __name__ == "__main__":
    unittest.main()
