"""Protocol/comparison checks for the development-only vision oracle; no model runs."""
import importlib.util
import json
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest

spec = importlib.util.spec_from_file_location(
    "vision_oracle", Path(__file__).resolve().parents[1] / "docs/rust-migration/tools/verify_native_vision.py",
)
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)


def test_tensor_roundtrip_preserves_asymmetric_layout_and_int64(tmp_path):
    tensors = [("pixels", np.arange(30, dtype=np.float32).reshape(1, 3, 2, 5)),
               ("size", np.array([[777, 1087]], dtype=np.int64))]
    rows = oracle.write_tensors(tmp_path, tensors, "input")
    loaded = oracle.read_tensors(tmp_path, json.loads(json.dumps(rows)))
    assert all(row["passed"] for row in oracle.compare_tensors(tensors, loaded))
    assert (tmp_path / "input-1.bin").read_bytes() == tensors[1][1].astype("<i8").tobytes()


@pytest.mark.parametrize("update", [
    {"file": "../outside.bin"}, {"file": "C:outside.bin"}, {"file": "sub\\file.bin"},
    {"shape": [True]}, {"shape": [-1]}, {"shape": [3]}, {"dtype": "f64"},
])
def test_malformed_tensor_is_rejected(tmp_path, update):
    rows = oracle.write_tensors(tmp_path, [("pixels", np.ones(2, dtype=np.float32))], "input")
    rows[0].update(update)
    with pytest.raises(ValueError):
        oracle.read_tensors(tmp_path, rows)


def test_int64_comparison_is_exact_even_for_large_labels():
    original = [("labels", np.array([100000000], dtype=np.int64))]
    changed = [("labels", np.array([100000001], dtype=np.int64))]
    assert not oracle.compare_tensors(original, changed)[0]["passed"]


def test_tensor_list_rejects_nonobjects_and_duplicate_names(tmp_path):
    with pytest.raises(ValueError):
        oracle.read_tensors(tmp_path, [123])
    rows = oracle.write_tensors(tmp_path, [("pixels", np.ones(2, dtype=np.float32))], "input")
    with pytest.raises(ValueError):
        oracle.read_tensors(tmp_path, rows + rows)


def test_float_tolerance_does_not_accept_nan_or_large_error():
    original = [("scores", np.array([0.5, 1.0], dtype=np.float32))]
    assert oracle.compare_tensors(original, [("scores", original[0][1] + 1e-6)])[0]["passed"]
    assert not oracle.compare_tensors(original, [("scores", original[0][1] + 0.01)])[0]["passed"]
    with pytest.raises(ValueError):
        oracle.compare_tensors(original, [("scores", np.array([np.nan, 1.0], dtype=np.float32))])


def test_shape_dtype_name_and_count_mismatch_are_rejected():
    original = [("scores", np.ones((1, 2), dtype=np.float32))]
    for changed in [[], [("other", original[0][1])], [("scores", np.ones(2, dtype=np.float32))],
                    [("scores", np.ones((1, 2), dtype=np.int64))]]:
        with pytest.raises(ValueError):
            oracle.compare_tensors(original, changed)


def test_postprocessing_requires_exact_detector_geometry_but_allows_one_clean_pixel_step():
    boxes = (np.array([[1, 2, 8, 9]]), np.empty(0))
    changed = (np.array([[1, 2, 8, 10]]), np.empty(0))
    assert not oracle.compare_postprocessing("detector", boxes, changed)["passed"]
    image = np.zeros((2, 3, 3), dtype=np.uint8)
    assert oracle.compare_postprocessing("lama", image, image + 1)["passed"]
    assert not oracle.compare_postprocessing("lama", image, image + 2)["passed"]


def test_wrong_native_runtime_cannot_pass_with_identical_outputs(tmp_path, monkeypatch):
    import onnxruntime as ort
    tensor = np.ones((1, 3, 2, 2), dtype=np.float32)
    pixels = np.zeros((2, 2, 3), dtype=np.uint8)
    capture = SimpleNamespace(inputs=[("image", tensor)], outputs=[("output", tensor)], inference_ms=1.0)
    monkeypatch.setattr(oracle, "forward_method", lambda *args: (SimpleNamespace(), capture, lambda *args: pixels))
    monkeypatch.setattr(ort, "get_build_info", lambda: "expected-runtime")

    def native_run(args, **kwargs):
        directory = Path(args[-1])
        directory.mkdir()
        rows = oracle.write_tensors(directory, [("output", tensor)], "output")
        (directory / "result.json").write_text(json.dumps({
            "outputs": rows, "inference_ms": 1.0, "runtime_info": "wrong-runtime",
        }), encoding="utf-8")
        return SimpleNamespace(returncode=0)

    monkeypatch.setattr(oracle.subprocess, "run", native_run)
    result = oracle.verify_case("lama", "test", pixels, pixels[:, :, 0], tmp_path / "model",
                                tmp_path / "binary", tmp_path / "dll", tmp_path / "case")
    assert all(row["passed"] for row in result["outputs"])
    assert result["postprocessing"]["passed"]
    assert not result["runtime_info_matches_python"]
    assert not result["passed"]
