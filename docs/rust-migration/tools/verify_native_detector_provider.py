"""Dev-only same-provider detector oracle. Run with the caller's prepared Python environment.

No downloads, provider substitutions, or cross-device acceptance. Exit 0 PASS,
1 FAIL, 2 BLOCKED. Inputs are immutable; --output must be a new directory.
"""
from __future__ import annotations

import argparse
import json
import os
from pathlib import Path
import sys
import time

from verify_native_device_matrix import EP, ROOT, read_profile, run_image_inference, sha256_file

DIRECTML_TRANSFORM = {
    "transform_id": "rtdetr-v4-s-int8-directml-reshape-v1",
    "source_sha256": "5fe9e4f576e49d4e7e8b0e029d6d3cdc252abd4694113e1cae120e62c931ea79",
    "derived_sha256": "f499486cee0b4de6890104a79f12a9ea6e784de7464f86e61d0c37adebe7c56e",
}


class Blocked(RuntimeError):
    pass


def validate_oracle_model(model, oracle_model, native, provider):
    """A different Python graph needs native evidence of the exact reviewed transform."""
    source_hash, derived_hash = sha256_file(model), sha256_file(oracle_model)
    if source_hash == derived_hash:
        return {"status": "PASS", "same_model_bytes": True}
    if provider != "directml":
        raise ValueError("different oracle model is only allowed for reviewed DirectML compatibility")
    events = []
    for line in Path(native["stderr_path"]).read_text(encoding="utf-8").splitlines():
        if line.startswith("MOXZK_MODEL_COMPATIBILITY "):
            events.append(json.loads(line.removeprefix("MOXZK_MODEL_COMPATIBILITY ")))
    if (source_hash != DIRECTML_TRANSFORM["source_sha256"]
            or derived_hash != DIRECTML_TRANSFORM["derived_sha256"]
            or len(events) != 1
            or any(events[0].get(key) != value for key, value in DIRECTML_TRANSFORM.items())):
        raise ValueError("different oracle model lacks matching native compatibility event")
    return {"status": "PASS", "same_model_bytes": False, "native_event": events[0]}


def accepted_boxes(values):
    """Independent legacy single-image postprocessing, including Python float threshold."""
    import numpy as np

    labels, boxes, scores = (np.asarray(value) for value in values)
    if labels.ndim == 2 and labels.shape[0] == 1:
        labels = labels[0]
    if boxes.ndim == 3 and boxes.shape[0] == 1:
        boxes = boxes[0]
    if scores.ndim == 2 and scores.shape[0] == 1:
        scores = scores[0]
    if labels.ndim != 1 or scores.shape != labels.shape or boxes.shape != (len(labels), 4):
        raise ValueError("unexpected detector tensor shapes")
    if not all(np.isfinite(value).all() for value in (labels, boxes, scores)):
        raise ValueError("non-finite detector output")
    result = {"bubble_boxes": [], "text_boxes": []}
    for label, box, score in zip(labels, boxes, scores):
        if float(score) < 0.3:
            continue
        if int(label) in (0, 1, 2):
            result["bubble_boxes" if int(label) == 0 else "text_boxes"].append(list(map(int, box)))
    return result


def compare_outputs(values, native_dir):
    import numpy as np

    metadata = json.loads((native_dir / "result.json").read_text(encoding="utf-8"))
    if len(values) != 3 or len(metadata["outputs"]) != 3:
        raise ValueError("expected exactly three detector outputs")
    rows = []
    for index, (value, tensor) in enumerate(zip(values, metadata["outputs"])):
        dtype = {"i64": np.dtype("<i8"), "f32": np.dtype("<f4")}[tensor["dtype"]]
        expected_dtype = np.dtype("<i8" if index == 0 else "<f4")
        path = native_dir / f"output-{index}.bin"
        rows.append({"index": index, "native_sha256": sha256_file(path),
                     "exact": dtype == expected_dtype and value.dtype == expected_dtype
                     and list(value.shape) == tensor["shape"]
                     and value.tobytes(order="C") == path.read_bytes()})
    return rows


def python_oracle(model, image, provider, output, report):
    import numpy as np
    import onnxruntime as ort
    from onnxruntime.capi import onnxruntime_pybind11_state as wrapper
    from PIL import Image, __version__ as pillow_version

    report["python"] = {"executable": sys.executable, "version": sys.version,
                        "ort_version": ort.__version__, "runtime_info": ort.get_build_info(),
                        "numpy_version": np.__version__, "pillow_version": pillow_version,
                        "wrapper_path": str(Path(wrapper.__file__).resolve()),
                        "wrapper_sha256": sha256_file(Path(wrapper.__file__)),
                        "available_providers": ort.get_available_providers(),
                        "runtime_identity_limit": "Python wrapper may statically link ORT; passed native DLL identity is separate. Build info must match exactly."}
    if EP[provider] not in ort.get_available_providers():
        raise Blocked(f"Python runtime does not support {EP[provider]}")
    with Image.open(image) as source:
        rgb = source.convert("RGB")
        arr = np.asarray(rgb.resize((640, 640)), dtype=np.float32) / 255.0
        inputs = np.ascontiguousarray(arr.transpose(2, 0, 1)[np.newaxis, ...])
        sizes = np.array([rgb.size], dtype=np.int64)
    (output / "python-image-input.bin").write_bytes(inputs.tobytes())
    (output / "python-orig-target-sizes.bin").write_bytes(sizes.tobytes())
    options = ort.SessionOptions()
    options.log_severity_level = 3
    options.intra_op_num_threads = 4
    options.inter_op_num_threads = 1
    options.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    options.enable_cpu_mem_arena = True
    options.enable_mem_pattern = provider != "directml"
    options.enable_profiling = True
    options.profile_file_prefix = str(output / "python-profile")
    # Legacy get_providers supplies no CUDA/DML overrides; don't call its cache-creating helper.
    providers = [EP[provider]] + ([EP["cpu"]] if provider != "cpu" else [])
    report["python"]["requested_providers"] = providers
    report["python"]["session_options"] = {
        "intra_op_num_threads": 4, "inter_op_num_threads": 1, "execution_mode": "sequential",
        "graph_optimization": "all", "cpu_mem_arena": True,
        "memory_pattern": provider != "directml", "provider_overrides": {},
        "cuda_tf32": "legacy runtime default"}
    session = ort.InferenceSession(str(model), sess_options=options, providers=providers)
    report["python"]["registered_providers"] = session.get_providers()
    report["python"]["effective_provider_options"] = session.get_provider_options()
    try:
        values = session.run(None, {"images": inputs, "orig_target_sizes": sizes})
    finally:
        profile_path = Path(session.end_profiling())
        report["python"]["profile"] = read_profile(profile_path, provider)
    for index, value in enumerate(values):
        (output / f"python-output-{index}.bin").write_bytes(value.tobytes(order="C"))
    return values


def verify(binary, runtime, model, image, provider, output, oracle_model=None):
    if not output.resolve().is_relative_to((ROOT / "build").resolve()):
        raise ValueError("--output must be under the ignored repository build directory")
    output.mkdir(parents=True, exist_ok=False)
    report_path = output / "detector-provider.json"
    report = {"status": "FAIL", "passed": False, "provider": provider,
              "scope": "Legacy Python/native same-provider single-image raw tensor and accepted-box parity",
              "quality_review": "MANUAL REQUIRED", "cross_device_parity": "NOT RUN",
              "timing_scope": "Profiled single runs; no performance claim", "inputs": {}}
    oracle_model = oracle_model or model
    report.update(model_path=str(model), oracle_model_path=str(oracle_model))
    paths = [binary, runtime, model, oracle_model, image, Path(__file__).resolve(),
             ROOT / "docs/rust-migration/tools/verify_native_device_matrix.py",
             ROOT / "modules/detection/rtdetr_v2_onnx.py", ROOT / "modules/utils/device.py",
             ROOT / "modules/utils/onnx.py", ROOT / "rust/spikes/vision/src/lib.rs",
             ROOT / "rust/spikes/vision/src/images.rs"]
    compatibility_source = ROOT / "rust/spikes/vision/src/detector_compat.rs"
    if compatibility_source.is_file():
        paths.append(compatibility_source)
    try:
        for path in paths:
            report["inputs"][str(path)] = {"sha256_before": sha256_file(path)}
        report["python_caller"] = {"executable": sys.executable, "version": sys.version}
        env = dict(os.environ, PATH=str(runtime.parent) + os.pathsep + os.environ.get("PATH", ""))
        report["native"] = run_image_inference(binary, runtime, model, "detector", image,
                                                "-", output / "native", provider, env)
        if report["native"]["status"] == "BLOCKED":
            raise Blocked("Native runtime explicitly reports provider unsupported; inspect retained sidecar/logs")
        if report["native"]["status"] != "PASS":
            raise ValueError("Native inference/provider profile failed; inspect retained sidecar/logs")
        report["model_compatibility"] = validate_oracle_model(model, oracle_model, report["native"], provider)
        values = python_oracle(oracle_model, image, provider, output, report)
        if report["python"]["profile"]["status"] != "PASS":
            raise ValueError("Python profile does not prove execution on requested provider")
        native_dir = output / "native"
        metadata = json.loads((native_dir / "result.json").read_text(encoding="utf-8"))
        report["native_runtime_info"] = metadata["runtime_info"]
        if metadata["runtime_info"] != report["python"]["runtime_info"]:
            raise Blocked("Python/native ORT build info differs; runtime compatibility unproven")
        report["input_exact"] = ((output / "python-image-input.bin").read_bytes()
                                 == (native_dir / "image-input.bin").read_bytes())
        report["raw_outputs"] = compare_outputs(values, native_dir)
        report["python_boxes"] = accepted_boxes(values)
        report["boxes_exact"] = all(report["python_boxes"][key] == report["native"]["result"][key]
                                     for key in ("bubble_boxes", "text_boxes"))
        report["status"] = "PASS" if (report["input_exact"] and report["boxes_exact"]
                                                and all(row["exact"] for row in report["raw_outputs"])) else "FAIL"
    except (Blocked, ImportError) as error:
        report.update(status="BLOCKED", error=str(error))
    except Exception as error:
        report.update(status="FAIL", error=f"{type(error).__name__}: {error}")
    finally:
        for path, identity in report["inputs"].items():
            try:
                identity["sha256_after"] = sha256_file(Path(path))
                identity["unchanged"] = identity["sha256_before"] == identity["sha256_after"]
            except OSError as error:
                identity.update(unchanged=False, error=str(error))
        if any(not identity["unchanged"] for identity in report["inputs"].values()):
            report.update(status="FAIL", error="Input/source changed during oracle run")
        report["passed"] = report["status"] == "PASS"
        report["exit_code"] = {"PASS": 0, "FAIL": 1, "BLOCKED": 2}[report["status"]]
        report["timestamp"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
        report["artifacts"] = {str(path.relative_to(output)): sha256_file(path)
                               for path in sorted(output.rglob("*")) if path.is_file()}
        report_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report_path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("binary", "runtime", "model", "image", "output"):
        parser.add_argument(f"--{name}", type=Path, required=True)
    parser.add_argument("--provider", choices=tuple(EP), required=True)
    parser.add_argument("--oracle-model", type=Path,
                        help="Validated DirectML derived model; requires matching native compatibility event")
    args = parser.parse_args()
    try:
        path = verify(*(getattr(args, key).resolve() for key in ("binary", "runtime", "model", "image")),
                      args.provider, args.output.resolve(), args.oracle_model.resolve() if args.oracle_model else None)
    except FileExistsError:
        parser.error("--output must be a new directory")
    report = json.loads(path.read_text(encoding="utf-8"))
    print(f"{report['status']}: {path}")
    return report["exit_code"]


if __name__ == "__main__":
    raise SystemExit(main())
