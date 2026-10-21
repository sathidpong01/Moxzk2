"""Native HD Crop parity using retained cached models, no downloads or APIs."""
from __future__ import annotations
import argparse
import gc
import json
from pathlib import Path
import subprocess
import sys
import traceback

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
from verify_native_images import compare_pixels, sha256
from verify_native_vision import ROOT, compare_tensors, forward_method, read_tensors


def fixtures():
    yy, xx = np.indices((129, 257))
    image = np.stack(((3*xx+5*yy) % 256, (7*xx+yy) % 256, (xx+11*yy) % 256), axis=2).astype(np.uint8)
    empty = np.zeros(image.shape[:2], dtype=np.uint8)
    mask = empty.copy()
    mask[0:15, 0:19] = 255
    mask[110:129, 233:257] = 128
    mask[50:57, 91:100] = 127
    ring = empty.copy()
    ring[30:75, 55:100] = 255
    ring[40:65, 65:90] = 0
    ring[48:56, 72:81] = 255
    ring[65:82, 108:119] = 255
    return image, {"edges-threshold": (mask, 16, 64), "nested-overlap": (ring, 12, 64),
                   "empty": (empty, 16, 64), "trigger-equality": (mask, 16, 257)}


def verify(kind, model, binary, dll, image, mask, margin, trigger, directory):
    import onnxruntime as ort
    from imkit.utils import ensure_uint8
    from modules.inpainting.schema import Config
    from modules.utils.inpainting import boxes_from_mask

    directory.mkdir()
    Image.fromarray(image).save(directory / "image.png")
    Image.fromarray(mask).save(directory / "mask.png")
    config = {"hd_strategy": "Crop", "hd_strategy_resize_limit": 960,
              "hd_strategy_crop_margin": margin, "hd_strategy_crop_trigger_size": trigger}
    (directory / "config.json").write_text(json.dumps(config), encoding="utf-8")
    engine, capture, run = forward_method(kind, model)
    calls = []
    record_one = capture.run

    def record_many(names, inputs):
        capture.inputs, capture.outputs = [], []
        outputs = record_one(names, inputs)
        calls.append((capture.inputs, capture.outputs))
        return outputs

    capture.run = record_many
    cropping = max(image.shape) > trigger
    crop_boxes = ([list(map(int, engine._crop_box(image, mask, box, Config(**config))[2]))
                   for box in boxes_from_mask(mask)] if cropping else [])
    reference = ensure_uint8(engine(image.copy(), mask, Config(**config)))
    del engine, run
    capture.session = None
    gc.collect()
    native = directory / "native"
    completed = subprocess.run([str(binary), "image", str(dll), str(model), kind,
                                str(directory / "image.png"), str(directory / "mask.png"),
                                str(native), str(directory / "config.json")],
                               capture_output=True, timeout=180,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    (directory / "stderr.txt").write_bytes(completed.stderr)
    if completed.returncode:
        return {"passed": False, "exit_code": completed.returncode}
    report = json.loads((native / "image-result.json").read_text(encoding="utf-8"))
    geometry = not cropping or report["crop_boxes"] == crop_boxes
    expected_count = len(crop_boxes) if cropping else 1
    tensors = []
    runtime = report["runtime_info"] == ort.get_build_info()
    for index, (inputs, outputs) in enumerate(calls):
        path = native / f"crop-{index}" if cropping else native
        result = json.loads((path / "result.json").read_text(encoding="utf-8"))
        runtime = runtime and result["runtime_info"] == ort.get_build_info()
        tensors.extend(compare_tensors(outputs, read_tensors(path, result["outputs"])))
        for input_index, (_, expected) in enumerate(inputs):
            filename = "image-input.bin" if input_index == 0 else "mask-input.bin"
            actual = np.fromfile(path / filename, dtype="<f4").reshape(expected.shape)
            tensors.append({"name": filename, "passed": bool(np.array_equal(expected, actual)),
                            "max_absolute_error": float(np.abs(expected-actual).max(initial=0))})
    with Image.open(native / "cleaned.png") as actual:
        pixels = compare_pixels(reference, np.asarray(actual))
    with Image.open(native / "decoded.png") as actual:
        decoding = compare_pixels(image, np.asarray(actual))
    return {"passed": geometry and len(calls) == expected_count and runtime and pixels["passed"]
            and decoding["passed"] and all(row["passed"] for row in tensors),
            "crop_boxes": crop_boxes, "geometry_exact": geometry, "model_calls": len(calls),
            "tensors": tensors, "pixels": pixels, "decoding": decoding, "runtime_matches": runtime}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--ort-dll", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    args = parser.parse_args(argv)
    output = args.output_directory.resolve()
    if output == ROOT / "build" or not output.is_relative_to(ROOT / "build") or output.exists():
        parser.error("Output must be a new ignored build subdirectory")
    if not args.binary.is_file() or not args.ort_dll.is_file():
        parser.error("Native binary or supplied ORT DLL missing")
    sys.path.insert(0, str(ROOT))
    from modules.utils.paths import get_user_data_dir
    from modules.utils.download import ModelDownloader, ModelID
    models_root = Path(get_user_data_dir()) / "models"
    models = [("lama", ModelID.LAMA_ONNX, "inpainting/lama-manga-dynamic.onnx"),
              ("aot", ModelID.AOT_ONNX, "inpainting/aot.onnx")]
    identities = []
    for kind, model_id, relative in models:
        model = models_root / relative
        if not model.is_file() or sha256(model) != ModelDownloader.registry[model_id].sha256[0]:
            parser.error(f"Missing or mismatched cached {kind}; downloads disabled")
        identities.append({"kind": kind, "model_sha256": sha256(model)})
    output.mkdir(parents=True)
    report = {"scope": "native CPU HD Crop synthetic parity; not real cleaning quality or G8",
              "binary_sha256": sha256(args.binary), "ort_dll_sha256": sha256(args.ort_dll),
              "models": identities, "cases": []}
    image, masks = fixtures()
    for kind, _, relative in models:
        for name, (mask, margin, trigger) in masks.items():
            directory = output / f"{kind}-{name}"
            try:
                row = verify(kind, models_root / relative, args.binary.resolve(), args.ort_dll.resolve(),
                             image, mask, margin, trigger, directory)
            except Exception:
                directory.mkdir(exist_ok=True)
                (directory / "error.txt").write_text(traceback.format_exc(), encoding="utf-8")
                row = {"passed": False, "error": "see retained error.txt"}
            row.update(kind=kind, case=name)
            report["cases"].append(row)
            print(f"{kind} {name}: {'PASS' if row['passed'] else 'FAIL'}", flush=True)
            (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    report["passed"] = all(row["passed"] for row in report["cases"])
    (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
