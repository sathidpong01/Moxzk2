"""Offline evidence-boundary tests; no native binary, GPU, or ORT session runs."""
import json
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import numpy as np

import verify_native_detector_provider as oracle


class DetectorProviderEvidenceTests(unittest.TestCase):
    def test_registered_gpu_without_gpu_kernels_is_not_evidence(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "profile.json"
            path.write_text(json.dumps([{"cat": "Node", "name": "test_kernel_time",
                                        "args": {"provider": "CPUExecutionProvider",
                                                 "node_index": 0, "op_name": "Add"}}]))
            self.assertEqual(oracle.read_profile(path, "cpu")["status"], "PASS")
            for provider in ("cuda", "directml"):
                self.assertEqual(oracle.read_profile(path, provider)["status"], "FAIL")

    def test_raw_single_byte_difference_fails_even_with_identical_boxes(self):
        values = [np.array([[0]], dtype="<i8"), np.array([[[1, 2, 3, 4]]], dtype="<f4"),
                  np.array([[0.8]], dtype="<f4")]
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)
            metadata = {"outputs": []}
            for index, value in enumerate(values):
                (path / f"output-{index}.bin").write_bytes(value.tobytes())
                metadata["outputs"].append({"dtype": "i64" if index == 0 else "f32",
                                             "shape": list(value.shape)})
            (path / "result.json").write_text(json.dumps(metadata))
            self.assertTrue(all(row["exact"] for row in oracle.compare_outputs(values, path)))
            changed = bytearray(values[1].tobytes())
            changed[0] ^= 1
            (path / "output-1.bin").write_bytes(changed)
            self.assertFalse(oracle.compare_outputs(values, path)[1]["exact"])
            changed_boxes = np.frombuffer(changed, dtype="<f4").reshape(1, 1, 4)
            self.assertEqual(oracle.accepted_boxes(values),
                             oracle.accepted_boxes([values[0], changed_boxes, values[2]]))

    def test_threshold_and_integer_boundaries_match_legacy(self):
        threshold = np.float32(0.3)
        scores = np.array([[np.nextafter(threshold, np.float32(0)), threshold, 0.8, 0.9]], dtype="<f4")
        labels = np.array([[0, 0, 2, 9]], dtype="<i8")
        boxes = np.array([[[1, 2, 3, 4], [-1.9, 2.9, 3.99, 4.01], [0, -0.9, 9, 10], [1, 2, 3, 4]]], dtype="<f4")
        self.assertEqual(oracle.accepted_boxes([labels, boxes, scores]),
                         {"bubble_boxes": [[-1, 2, 3, 4]], "text_boxes": [[0, 0, 9, 10]]})

    def test_failed_oracle_retains_json_and_new_directory_guard(self):
        with tempfile.TemporaryDirectory(dir=oracle.ROOT / "build") as folder:
            root = Path(folder)
            source = root / "fixture.bin"
            source.write_bytes(b"immutable")
            output = root / "evidence"
            native = {"status": "PASS", "result": {}, "sidecar": {"operation_status": "PASS"}}
            with patch.object(oracle, "run_image_inference", return_value=native), patch.object(
                    oracle, "python_oracle", side_effect=RuntimeError("fixture oracle failed")):
                path = oracle.verify(source, source, source, source, "cpu", output)
            report = json.loads(path.read_text())
            self.assertEqual(report["status"], "FAIL")
            self.assertEqual(report["exit_code"], 1)
            self.assertIn("fixture oracle failed", report["error"])
            self.assertTrue(all(item["unchanged"] for item in report["inputs"].values()))
            before = path.read_bytes()
            with self.assertRaises(FileExistsError):
                oracle.verify(source, source, source, source, "cpu", output)
            self.assertEqual(path.read_bytes(), before)

    def test_python_false_gpu_fails_and_incompatible_build_is_blocked(self):
        for profile_status, build_info, expected in (("FAIL", "same", "FAIL"), ("PASS", "different", "BLOCKED")):
            with self.subTest(profile=profile_status, build=build_info), tempfile.TemporaryDirectory(
                    dir=oracle.ROOT / "build") as folder:
                root = Path(folder)
                source = root / "fixture.bin"
                source.write_bytes(b"immutable")
                output = root / "evidence"

                def native(*args):
                    native_dir = output / "native"
                    native_dir.mkdir()
                    (native_dir / "result.json").write_text(json.dumps({"runtime_info": "same"}))
                    return {"status": "PASS", "result": {}}

                def python(*args):
                    args[-1]["python"] = {"profile": {"status": profile_status}, "runtime_info": build_info}
                    return []

                with patch.object(oracle, "run_image_inference", side_effect=native), patch.object(
                        oracle, "python_oracle", side_effect=python):
                    report = json.loads(oracle.verify(source, source, source, source, "cuda", output).read_text())
                self.assertEqual(report["status"], expected)
                self.assertFalse(report["passed"])

    def test_native_nonzero_or_false_gpu_profile_is_fail(self):
        for failure in ({"status": "FAIL", "exit_code": 1},
                        {"status": "FAIL", "exit_code": 0, "profile": {"status": "FAIL"}}):
            with self.subTest(native=failure), tempfile.TemporaryDirectory(dir=oracle.ROOT / "build") as folder:
                root = Path(folder)
                source = root / "fixture.bin"
                source.write_bytes(b"immutable")
                with patch.object(oracle, "run_image_inference", return_value=failure), patch.object(
                        oracle, "python_oracle") as python:
                    report = json.loads(oracle.verify(source, source, source, source, "cuda", root / "result").read_text())
                self.assertEqual(report["status"], "FAIL")
                python.assert_not_called()

    def test_model_compatibility_requires_known_hashes_and_native_event(self):
        with tempfile.TemporaryDirectory() as folder:
            stderr = Path(folder) / "native.stderr.txt"
            native = {"stderr_path": str(stderr)}
            hashes = [oracle.DIRECTML_TRANSFORM["source_sha256"], oracle.DIRECTML_TRANSFORM["derived_sha256"]]
            source, derived = Path("original.onnx"), Path("derived.onnx")
            for event in (None, dict(oracle.DIRECTML_TRANSFORM, transform_id="unreviewed"),
                          dict(oracle.DIRECTML_TRANSFORM, derived_sha256="wrong"), oracle.DIRECTML_TRANSFORM):
                stderr.write_text("" if event is None else "MOXZK_MODEL_COMPATIBILITY " + json.dumps(event))
                with self.subTest(event=event), patch.object(oracle, "sha256_file", side_effect=hashes):
                    if event == oracle.DIRECTML_TRANSFORM:
                        result = oracle.validate_oracle_model(source, derived, native, "directml")
                        self.assertEqual(result["status"], "PASS")
                        self.assertFalse(result["same_model_bytes"])
                    else:
                        with self.assertRaises(ValueError):
                            oracle.validate_oracle_model(source, derived, native, "directml")
            stderr.write_text("MOXZK_MODEL_COMPATIBILITY " + json.dumps(oracle.DIRECTML_TRANSFORM))
            with patch.object(oracle, "sha256_file", side_effect=["arbitrary-source", "arbitrary-derived"]):
                with self.assertRaises(ValueError):
                    oracle.validate_oracle_model(source, derived, native, "directml")

    def test_compiled_provider_session_error_is_fail_not_unsupported(self):
        from PIL import Image

        def fail_session(*args, **kwargs):
            raise ValueError("fixture shape bug")

        fake_ort = SimpleNamespace(
            __version__="fixture", get_build_info=lambda: "fixture",
            get_available_providers=lambda: ["CUDAExecutionProvider", "CPUExecutionProvider"],
            SessionOptions=SimpleNamespace,
            ExecutionMode=SimpleNamespace(ORT_SEQUENTIAL=0),
            GraphOptimizationLevel=SimpleNamespace(ORT_ENABLE_ALL=0),
            InferenceSession=fail_session)
        fake_capi = SimpleNamespace(onnxruntime_pybind11_state=SimpleNamespace(__file__=oracle.__file__))
        with tempfile.TemporaryDirectory(dir=oracle.ROOT / "build") as folder:
            root = Path(folder)
            source = root / "fixture.bin"
            source.write_bytes(b"immutable")
            image = root / "fixture.png"
            Image.new("RGB", (2, 2)).save(image)
            with patch.dict("sys.modules", {"onnxruntime": fake_ort, "onnxruntime.capi": fake_capi}), patch.object(
                    oracle, "run_image_inference", return_value={"status": "PASS"}):
                report = json.loads(oracle.verify(source, source, source, image, "cuda", root / "result").read_text())
            self.assertEqual(report["status"], "FAIL")
            self.assertIn("fixture shape bug", report["error"])
            self.assertIn("CUDAExecutionProvider", report["python"]["available_providers"])


if __name__ == "__main__":
    unittest.main()
