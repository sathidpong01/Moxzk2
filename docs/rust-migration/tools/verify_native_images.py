"""Development-only native raster/preprocessing/HD Resize 960 parity oracle.

No downloads or online calls. Uses the current Python pipeline as reference;
native executable reads raster/mask directly and has no Python runtime dependency.
"""
from __future__ import annotations

import argparse
import gc
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import traceback

import numpy as np
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parent))
from verify_native_vision import ROOT, compare_tensors, forward_method, read_tensors


def compare_pixels(expected, actual):
    if expected.shape != actual.shape or expected.dtype != actual.dtype:
        return {"passed": False, "reason": "pixel shape or dtype differs"}
    delta = np.abs(expected.astype(np.int16) - actual.astype(np.int16))
    return {"passed": bool(np.array_equal(expected, actual)),
            "max_pixel_error": int(delta.max(initial=0)),
            "different_channels": int(np.count_nonzero(delta))}


def make_mask(image):
    height, width = image.shape[:2]
    mask = np.zeros((height, width), dtype=np.uint8)
    mask[height // 4:height // 2, width // 5:width // 2] = 255
    mask[height * 3 // 4:height * 7 // 8, width * 2 // 3:width * 3 // 4] = 127
    mask[height // 8:height // 5, width * 3 // 4:width * 4 // 5] = 128
    return mask


def verify_case(kind, model, binary, dll, image_path, directory, hd_config=None):
    from imkit.utils import ensure_uint8
    import onnxruntime as ort
    from modules.inpainting.schema import Config, HDStrategy

    directory.mkdir()
    with Image.open(image_path) as source:
        image = np.asarray(source.convert("RGB")).copy()
    mask = make_mask(image)
    Image.fromarray(mask).save(directory / "mask.png")
    engine, capture, run = forward_method(kind, model)
    config = hd_config or {"hd_strategy": HDStrategy.RESIZE, "hd_strategy_resize_limit": 960}
    reference = (run(image, mask) if kind == "detector" else ensure_uint8(engine(
        image, mask, Config(**config))))
    # Two full-HD model sessions can exceed this host's RAM. Keep only copied evidence.
    del engine, run
    capture.session = None
    gc.collect()
    native_dir = directory / "native"
    command = [str(binary), "image", str(dll), str(model), kind,
               str(image_path), str(directory / "mask.png"), str(native_dir)]
    if hd_config is not None:
        config_path = directory / "hd-config.json"
        config_path.write_text(json.dumps(hd_config), encoding="utf-8")
        command.append(str(config_path))
    completed = subprocess.run(command,
                               capture_output=True, timeout=180, check=False,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    (directory / "native-stderr.txt").write_bytes(completed.stderr)
    if completed.returncode:
        return {"passed": False, "native_exit_code": completed.returncode}
    report = json.loads((native_dir / "image-result.json").read_text(encoding="utf-8"))
    tensors = json.loads((native_dir / "result.json").read_text(encoding="utf-8"))
    comparisons = compare_tensors(capture.outputs, read_tensors(native_dir, tensors["outputs"]))
    input_comparisons = []
    for index, (_, expected) in enumerate(capture.inputs):
        if kind == "detector" and index == 1:
            # Actual original sizes are observable in geometry parity below.
            continue
        file = "image-input.bin" if index == 0 else "mask-input.bin"
        actual = np.fromfile(native_dir / file, dtype="<f4").reshape(expected.shape)
        input_comparisons.append({"index": index, "passed": bool(np.array_equal(expected, actual)),
                                  "max_absolute_error": float(np.abs(expected - actual).max(initial=0))})
    with Image.open(native_dir / "decoded.png") as decoded:
        decoding = compare_pixels(image, np.asarray(decoded))
    if kind == "detector":
        expected = [np.asarray(boxes).reshape(-1, 4).tolist() for boxes in reference]
        post = {"passed": expected == [report["bubble_boxes"], report["text_boxes"]],
                "bubble_box_count": len(expected[0]), "text_box_count": len(expected[1])}
    else:
        with Image.open(native_dir / "cleaned.png") as cleaned:
            post = compare_pixels(reference, np.asarray(cleaned))
    runtime_matches = report["runtime_info"] == tensors["runtime_info"] == ort.get_build_info()
    return {"passed": decoding["passed"] and post["passed"] and runtime_matches
            and all(row["passed"] for row in comparisons + input_comparisons),
            "shape": list(image.shape), "image_sha256": hashlib.sha256(image.tobytes()).hexdigest(),
            "mask_sha256": hashlib.sha256(mask.tobytes()).hexdigest(),
            "decoding": decoding, "prepared_inputs": input_comparisons, "outputs": comparisons,
            "postprocessing": post, "runtime_matches": runtime_matches,
            "inference_size": report["inference_size"], "native_inference_ms": report["inference_ms"],
            "python_inference_ms": capture.inference_ms}


def sha256(path):
    with path.open("rb") as handle:
        return hashlib.file_digest(handle, "sha256").hexdigest()


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--ort-dll", type=Path, required=True)
    parser.add_argument("--image", type=Path, action="append", default=[])
    parser.add_argument("--engine", choices=["detector", "lama", "aot"], action="append")
    parser.add_argument("--hd-strategy", choices=["Original", "Resize"], default="Resize")
    parser.add_argument("--hd-resize-limit", type=int, default=960)
    parser.add_argument("--output-directory", type=Path, required=True)
    args = parser.parse_args(argv)
    if not 1 <= args.hd_resize_limit <= 16384:
        parser.error("HD resize limit must be 1–16,384")
    sys.path.insert(0, str(ROOT))
    from modules.utils.paths import get_user_data_dir
    from modules.utils.download import ModelDownloader, ModelID
    import onnxruntime as ort

    output = args.output_directory.resolve()
    if output == ROOT / "build" or not output.is_relative_to(ROOT / "build") or output.exists():
        parser.error("Output must be a new subdirectory of ignored build/")
    for path in [args.binary, args.ort_dll, *args.image]:
        if not path.is_file():
            parser.error("Missing binary, DLL or image input")
    models_root = Path(get_user_data_dir()) / "models"
    models = [("detector", ModelID.RTDETR_INT8_ONNX, "detection/detector-v4-s_int8.onnx"),
              ("lama", ModelID.LAMA_ONNX, "inpainting/lama-manga-dynamic.onnx"),
              ("aot", ModelID.AOT_ONNX, "inpainting/aot.onnx")]
    if args.engine:
        models = [entry for entry in models if entry[0] in args.engine]
    identities = []
    for kind, model_id, relative in models:
        path = models_root / relative
        if not path.is_file() or sha256(path) != ModelDownloader.registry[model_id].sha256[0]:
            parser.error(f"Missing or mismatched cached {kind} artifact; downloads disabled")
        identities.append({"kind": kind, "file": relative, "sha256": sha256(path)})
    output.mkdir(parents=True)
    images = []
    for name, width, height in [("odd", 257, 129), ("small", 49, 17)]:
        y, x = np.indices((height, width))
        pixels = np.stack(((3*x+5*y) % 256, (7*x+y) % 256, (x+11*y) % 256), axis=2).astype(np.uint8)
        path = output / f"{name}.png"
        Image.fromarray(pixels).save(path)
        images.append((name, path))
    for index, path in enumerate(args.image, 1):
        images.append((f"page-{index}-direct-{path.suffix[1:]}", path.resolve()))
        with Image.open(path) as source:
            pixels = source.convert("RGB")
            png = output / f"page-{index}.png"
            pixels.save(png)
            crop = output / f"page-{index}-crop.png"
            pixels.crop((0, 0, min(257, pixels.width), min(129, pixels.height))).save(crop)
        images.extend([(f"page-{index}-png", png), (f"page-{index}-crop", crop)])
    hd_config = {"hd_strategy": args.hd_strategy, "hd_strategy_resize_limit": args.hd_resize_limit}
    summary = {"scope": "native raster/CPU selected vision engines; Crop/device/OCR/full geometry pending",
               "hd_config": hd_config,
               "binary_sha256": sha256(args.binary), "ort_dll_sha256": sha256(args.ort_dll),
               "runtime_info": ort.get_build_info(), "models": identities, "cases": []}
    for kind, _, relative in models:
        for name, path in images:
            try:
                result = verify_case(kind, models_root / relative, args.binary.resolve(), args.ort_dll.resolve(),
                                     path, output / f"{kind}-{name}",
                                     None if kind == "detector" else hd_config)
            except Exception as exc:
                (output / f"{kind}-{name}" / "error.txt").write_text(traceback.format_exc(), encoding="utf-8")
                result = {"passed": False, "error_type": type(exc).__name__}
            result.update(kind=kind, case=name)
            summary["cases"].append(result)
            print(f"{kind} {name}: {'PASS' if result['passed'] else 'FAIL'}", flush=True)
    summary["passed"] = all(row["passed"] for row in summary["cases"])
    (output / "summary.json").write_text(json.dumps(summary, indent=2, allow_nan=False), encoding="utf-8")
    return 0 if summary["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
