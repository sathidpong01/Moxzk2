"""Development oracle for the prepared-tensor Rust CPU spike, never a runtime backend.

Uses current Python detector/cleaner forward methods without model initialization
or downloads. Captured inputs and native outputs stay in an ignored build directory.
Proves the ORT boundary and current Python postprocessing, not Rust preprocessing,
full detection geometry/HD cleaning, OCR, GUI, or no-Python application parity.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import subprocess
import sys
import time

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
DTYPES = {"f32": np.dtype("<f4"), "i64": np.dtype("<i8")}
ATOL = RTOL = 1e-5  # Provisional CPU-runtime tolerance; not a clean-quality metric.


def write_tensors(directory: Path, arrays: list[tuple[str, np.ndarray]], prefix: str) -> list[dict]:
    rows = []
    for index, (name, array) in enumerate(arrays):
        dtype = next((key for key, value in DTYPES.items() if array.dtype == value), None)
        if dtype is None:
            raise ValueError("Only float32 and int64 tensors are supported")
        file = f"{prefix}-{index}.bin"
        np.asarray(array, dtype=DTYPES[dtype], order="C").tofile(directory / file)
        rows.append({"name": name, "dtype": dtype, "shape": list(array.shape), "file": file})
    return rows


def read_tensors(directory: Path, rows: list[dict]) -> list[tuple[str, np.ndarray]]:
    if not isinstance(rows, list) or not rows:
        raise ValueError("Expected a nonempty tensor list")
    result, names = [], set()
    for row in rows:
        if not isinstance(row, dict):
            raise ValueError("Tensor entry must be an object")
        name, dtype, shape, file = (row.get(key) for key in ("name", "dtype", "shape", "file"))
        if not isinstance(name, str) or not name or name in names:
            raise ValueError("Tensor names must be nonempty and unique")
        if dtype not in DTYPES:
            raise ValueError("Unsupported tensor dtype")
        if not isinstance(shape, list) or any(type(n) is not int or n <= 0 for n in shape):
            raise ValueError("Tensor shape must contain positive integer dimensions")
        if not isinstance(file, str) or not file or Path(file).name != file or "/" in file or "\\" in file or ":" in file or file in {".", ".."}:
            raise ValueError("Tensor file must be a relative filename")
        path = directory / file
        if path.is_symlink() or path.resolve().parent != directory.resolve():
            raise ValueError("Tensor file must stay within its directory")
        expected = math.prod(shape) * DTYPES[dtype].itemsize
        if path.stat().st_size != expected:
            raise ValueError("Tensor byte length does not match dtype and shape")
        array = np.fromfile(path, dtype=DTYPES[dtype]).reshape(shape)
        if dtype == "f32" and not np.isfinite(array).all():
            raise ValueError("Nonfinite output is not a passing result")
        names.add(name)
        result.append((name, array))
    return result


def compare_tensors(expected: list[tuple[str, np.ndarray]], actual: list[tuple[str, np.ndarray]]) -> list[dict]:
    if len(expected) != len(actual):
        raise ValueError("Native output count differs")
    rows = []
    for (name, reference), (actual_name, native) in zip(expected, actual):
        if name != actual_name or reference.shape != native.shape or reference.dtype != native.dtype:
            raise ValueError("Native output name, shape or dtype differs")
        if reference.dtype == DTYPES["f32"]:
            if not np.isfinite(reference).all() or not np.isfinite(native).all():
                raise ValueError("Nonfinite output is not a passing result")
            delta = np.abs(reference.astype(np.float64) - native.astype(np.float64))
            passed = bool(np.allclose(reference, native, atol=ATOL, rtol=RTOL))
            error = float(delta.max(initial=0))
        elif reference.dtype == DTYPES["i64"]:
            passed = bool(np.array_equal(reference, native))
            error = 0 if passed else None
        else:
            raise ValueError("Unsupported comparison dtype")
        rows.append({"name": name, "shape": list(reference.shape), "dtype": str(reference.dtype),
                     "passed": passed, "max_absolute_error": error})
    return rows


class RecordingSession:
    def __init__(self, session):
        self.session = session
        self.inputs = []
        self.outputs = []
        self.inference_ms = 0.0

    def get_inputs(self):
        return self.session.get_inputs()

    def run(self, output_names, inputs):
        if self.inputs:
            raise ValueError("This spike expects one inference call per forward method")
        self.inputs = [(name, array.copy()) for name, array in inputs.items()]
        started = time.perf_counter()
        outputs = self.session.run(output_names, inputs)
        self.inference_ms = (time.perf_counter() - started) * 1000
        names = output_names or [row.name for row in self.session.get_outputs()]
        self.outputs = [(name, array.copy()) for name, array in zip(names, outputs)]
        return outputs


class ReplaySession:
    def __init__(self, capture: RecordingSession, outputs: list[tuple[str, np.ndarray]]):
        self.capture, self.outputs = capture, outputs

    def get_inputs(self):
        return self.capture.get_inputs()

    def run(self, output_names, inputs):
        if list(inputs) != [name for name, _ in self.capture.inputs]:
            raise ValueError("Replay input names differ")
        for name, reference in self.capture.inputs:
            if reference.dtype != inputs[name].dtype or not np.array_equal(reference, inputs[name]):
                raise ValueError("Replay preprocessing changed input tensors")
        if output_names is not None and output_names != [name for name, _ in self.outputs]:
            raise ValueError("Replay output names differ")
        return [array for _, array in self.outputs]


def compare_postprocessing(kind: str, reference, native) -> dict:
    expected, actual = (reference, native) if kind == "detector" else ([reference], [native])
    if len(expected) != len(actual) or any(a.shape != b.shape or a.dtype != b.dtype for a, b in zip(expected, actual)):
        return {"passed": False, "reason": "postprocessing shape or dtype differs"}
    if kind == "detector":
        return {"passed": all(np.array_equal(a, b) for a, b in zip(expected, actual)),
                "bubble_box_count": len(reference[0]), "text_box_count": len(reference[1]),
                "policy": "exact current Python threshold/integer boxes"}
    delta = np.abs(reference.astype(np.int16) - native.astype(np.int16))
    error = int(delta.max(initial=0))
    return {"passed": error <= 1, "max_pixel_error": error,
            "different_channels": int(np.count_nonzero(delta)),
            "policy": "provisional uint8 absolute error <= 1"}


def synthetic_case() -> tuple[np.ndarray, np.ndarray]:
    y, x = np.indices((128, 256))
    image = np.stack(((x * 3 + y * 5) % 256, (x * 7 + y) % 256, (x + y * 11) % 256), axis=2).astype(np.uint8)
    mask = np.zeros((128, 256), dtype=np.uint8)
    mask[31:72, 53:147] = 255
    mask[90:96, 171:219] = 255
    return image, mask


def forward_method(kind: str, model: Path):
    import onnxruntime as ort
    from modules.detection.rtdetr_v2_onnx import RTDetrV2ONNXDetection, _make_rtdetr_session_options
    from modules.inpainting.aot import AOT, _make_aot_session_options
    from modules.inpainting.lama import LaMa
    from modules.inpainting.schema import Config

    # Match the current detector/AOT options; bound LaMa to the same four threads.
    options = _make_rtdetr_session_options() if kind == "detector" else _make_aot_session_options()
    session = RecordingSession(ort.InferenceSession(str(model), sess_options=options, providers=["CPUExecutionProvider"]))
    if kind == "detector":
        engine = RTDetrV2ONNXDetection()
        engine.session = session
        def run(image, mask):
            return engine._detect_single_image(image)
    else:
        engine = (LaMa if kind == "lama" else AOT).__new__(LaMa if kind == "lama" else AOT)
        engine.backend = "onnx"
        engine.session = session
        def run(image, mask):
            return engine.forward(image, mask, Config())
    return engine, session, run


def verify_case(kind, case, image, mask, model, binary, ort_dll, directory):
    import onnxruntime as ort
    directory.mkdir()
    engine, capture, run = forward_method(kind, model)
    reference = run(image, mask)
    inputs = write_tensors(directory, capture.inputs, "input")
    (directory / "manifest.json").write_text(json.dumps({"inputs": inputs}, indent=2), encoding="utf-8")
    references = write_tensors(directory, capture.outputs, "reference")
    (directory / "reference.json").write_text(json.dumps({"outputs": references}, indent=2), encoding="utf-8")
    native_dir = directory / "native"
    completed = subprocess.run([str(binary), str(ort_dll), str(model), str(directory / "manifest.json"), str(native_dir)],
                               capture_output=True, timeout=180, check=False,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    if completed.returncode:
        # Subprocess diagnostics may contain private absolute paths; keep summary sanitized.
        return {"kind": kind, "case": case, "passed": False, "native_exit_code": completed.returncode}
    result = json.loads((native_dir / "result.json").read_text(encoding="utf-8"))
    native = read_tensors(native_dir, result["outputs"])
    comparisons = compare_tensors(capture.outputs, native)
    runtime_info = result.get("runtime_info")
    runtime_matches = runtime_info == ort.get_build_info()
    engine.session = ReplaySession(capture, native)
    post = compare_postprocessing(kind, reference, run(image, mask))
    return {"kind": kind, "case": case, "passed": all(row["passed"] for row in comparisons) and post["passed"] and runtime_matches,
            "image_shape": list(image.shape), "image_sha256": hashlib.sha256(image.tobytes()).hexdigest(),
            "mask_sha256": hashlib.sha256(mask.tobytes()).hexdigest(), "outputs": comparisons,
            "postprocessing": post, "python_inference_ms": capture.inference_ms,
            "native_inference_ms": result["inference_ms"], "native_runtime_info": runtime_info,
            "runtime_info_matches_python": runtime_matches}


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--ort-dll", type=Path, required=True)
    parser.add_argument("--models-root", type=Path)
    parser.add_argument("--image", type=Path, action="append", default=[])
    parser.add_argument("--output-directory", type=Path, required=True, help="New directory under ignored build/")
    args = parser.parse_args(argv)
    sys.path.insert(0, str(ROOT))
    from modules.utils.paths import get_user_data_dir
    from modules.utils.download import ModelDownloader, ModelID
    import onnxruntime as ort

    output = args.output_directory.resolve()
    if output == ROOT / "build" or not output.is_relative_to(ROOT / "build"):
        parser.error("Output directory must be a new subdirectory of ignored build/")
    if output.exists():
        parser.error("Output directory already exists; use a new directory")
    for path in [args.binary, args.ort_dll, *args.image]:
        if not path.is_file():
            parser.error("A binary, DLL or image input is missing")
    models_root = (args.models_root or Path(get_user_data_dir()) / "models").resolve()
    selected = [("detector", ModelID.RTDETR_INT8_ONNX, "detection/detector-v4-s_int8.onnx"),
                ("lama", ModelID.LAMA_ONNX, "inpainting/lama-manga-dynamic.onnx"),
                ("aot", ModelID.AOT_ONNX, "inpainting/aot.onnx")]
    models = []
    for kind, model_id, relative in selected:
        model = models_root / relative
        if not model.is_file():
            parser.error(f"Missing local {kind} artifact; automatic downloads are disabled")
        with model.open("rb") as handle:
            digest = hashlib.file_digest(handle, "sha256").hexdigest()
        if digest != ModelDownloader.registry[model_id].sha256[0]:
            parser.error(f"Local {kind} artifact does not match the current source registry")
        models.append((kind, model, {"model_id": model_id.value, "file": relative,
                                    "bytes": model.stat().st_size, "sha256": digest}))
    cases = [("synthetic-asymmetric", *synthetic_case())]
    for index, path in enumerate(args.image, 1):
        with Image.open(path) as source:
            image = np.asarray(source.convert("RGB")).copy()
        cases.append((f"page-{index}", image, None))
    output.mkdir(parents=True)
    with args.ort_dll.open("rb") as handle:
        ort_sha256 = hashlib.file_digest(handle, "sha256").hexdigest()
    with args.binary.open("rb") as handle:
        binary_sha256 = hashlib.file_digest(handle, "sha256").hexdigest()
    summary = {"scope": "prepared-tensor CPU inference plus existing Python forward postprocessing; no Rust preprocessing or full pipeline parity",
               "atol": ATOL, "rtol": RTOL, "python_ort_version": ort.__version__,
               "python_runtime_info": ort.get_build_info(),
               "native_ort_dll": {"file": args.ort_dll.name, "sha256": ort_sha256},
               "native_binary": {"file": args.binary.name, "sha256": binary_sha256},
               "models": [identity for _, _, identity in models], "cases": []}
    for kind, model, _ in models:
        for case, image, mask in cases:
            if kind != "detector" and mask is None:
                # Bound CPU cleaning to a real-page crop; full HD/mask composition remains a later gate.
                crop = image[:128, :256]
                image = np.pad(crop, ((0, 128 - crop.shape[0]), (0, 256 - crop.shape[1]), (0, 0)), mode="edge")
                mask = synthetic_case()[1]
                case += "-crop-256x128"
            if mask is None:
                mask = np.zeros(image.shape[:2], dtype=np.uint8)
            try:
                result = verify_case(kind, case, image, mask, model, args.binary.resolve(), args.ort_dll.resolve(), output / f"{kind}-{case}")
            except Exception as exc:
                result = {"kind": kind, "case": case, "passed": False, "error_type": type(exc).__name__}
            summary["cases"].append(result)
            print(f"{kind} {case}: {'PASS' if result['passed'] else 'FAIL'}", flush=True)
    summary["passed"] = all(row["passed"] for row in summary["cases"])
    (output / "summary.json").write_text(json.dumps(summary, indent=2, allow_nan=False), encoding="utf-8")
    return 0 if summary["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
