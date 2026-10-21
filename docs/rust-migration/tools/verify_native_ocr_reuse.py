"""Measure isolated, pinned rapid-ocr-rs geometry against Moxzk. Differences are evidence, never passes."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def difference(expected, actual):
    import numpy as np
    if expected.shape != actual.shape:
        return {"exact": False, "expected_shape": list(expected.shape), "actual_shape": list(actual.shape)}
    delta = np.abs(expected.astype(np.float64) - actual.astype(np.float64))
    return {"exact": bool(np.array_equal(expected, actual)), "different_values": int(np.count_nonzero(delta)),
            "max_abs": float(delta.max(initial=0))}


def run_native(binary, dll, case, request):
    (case / "request.json").write_text(json.dumps(request), encoding="utf-8")
    completed = subprocess.run([str(binary), str(dll), str(case / "request.json"), str(case / "native")],
                               capture_output=True, text=True, timeout=135, check=False)
    if completed.returncode:
        raise RuntimeError(completed.stderr)
    return json.loads((case / "native/result.json").read_text(encoding="utf-8"))


def verify_guards(binary, dll, output, model):
    cases = [
        ("zero-dimensions", {"width": 0, "height": 1}, b"", "bounded probe dimensions"),
        ("short-rgb", {"width": 2, "height": 2}, b"x", "RGB length mismatch"),
        ("invalid-quad", {"width": 1, "height": 1, "quads": [[[8192, 0], [1, 0], [1, 1], [0, 1]]]}, b"xyz", "invalid quad"),
        ("det-resize-bound", {"width": 320, "height": 1, "model": str(model)}, bytes(960), "det resize exceeds bounded"),
    ]
    report = []
    for name, fields, rgb, message in cases:
        case = output / ("guard-" + name)
        case.mkdir()
        (case / "image.rgb").write_bytes(rgb)
        (case / "request.json").write_text(json.dumps({"rgb_file": "image.rgb", **fields}), encoding="utf-8")
        completed = subprocess.run([str(binary), str(dll), str(case / "request.json"), str(case / "native")],
                                   capture_output=True, text=True, timeout=135, check=False)
        if completed.returncode == 0 or message not in completed.stderr or (case / "native/result.json").exists():
            raise AssertionError(f"probe guard did not reject {name}: {completed.stderr}")
        report.append({"case": name, "returncode": completed.returncode,
                       "stderr": completed.stderr.strip(), "published_result": False})
    return report


def main():
    import numpy as np
    import onnxruntime as ort
    from PIL import Image, ImageDraw, ImageFont
    from modules.utils.download import ModelDownloader, ModelID
    from modules.ocr.ppocr.preprocessing import crop_quad, det_preprocess
    from modules.ocr.ppocr.postprocessing import DBPostProcessor
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--recognizer", type=Path, help="existing native Paddle spike for end-to-end crop comparisons")
    parser.add_argument("--candidate", choices=["rapid-ocr", "pure-onnx-crop"], default="rapid-ocr")
    args = parser.parse_args()
    output = args.output_directory.resolve()
    if not output.is_relative_to(ROOT / "build") or output == ROOT / "build":
        raise ValueError("new output under build required")
    output.mkdir()
    def forbidden(*args, **kwargs):
        raise RuntimeError("model download forbidden in reuse oracle")
    ModelDownloader.get = forbidden
    ModelDownloader.ensure = forbidden
    spec = ModelDownloader.registry[ModelID.PPOCR_V5_DET_MOBILE]
    model = Path(spec.save_dir) / spec.files[0]
    digest = hashlib.sha256(model.read_bytes()).hexdigest()
    if digest != spec.sha256[0]:
        raise ValueError("cached detector hash mismatch")
    dll = Path(ort.__file__).parent / "capi/onnxruntime.dll"
    binary = args.binary.resolve(strict=True)
    options = ort.SessionOptions()
    options.intra_op_num_threads = 4
    options.inter_op_num_threads = 1
    session = ort.InferenceSession(str(model), sess_options=options, providers=["CPUExecutionProvider"])
    post = DBPostProcessor(unclip_ratio=2.0, use_dilation=False)
    report = {"upstream_commit": "8d4a04c413074fb1457b8e506d4cc005cc6d32c3", "license": "Apache-2.0",
              "detector": {"path": str(model), "sha256": digest, "original_cache_absent": True},
              "runtime_info": ort.get_build_info(), "cases": []}
    if args.candidate == "pure-onnx-crop":
        report["upstream_commit"] = "59a6c2c33c72e4dc8e7e5500f544d6674b0e6643"
        report["license"] = "Apache-2.0 declared in Cargo.toml; checkout has no LICENSE file"
    report["native_guards"] = verify_guards(binary, dll, output, model)
    y, x = np.indices((180, 320))
    rgb = np.stack(((x * 3 + y * 7) % 256, (x * 11 + y * 2) % 256, ((x // 7 + y // 5) % 2) * 255), axis=2).astype(np.uint8)
    quads = [
        ("axis-integer", [[20, 20], [220, 20], [220, 70], [20, 70]]),
        ("axis-fractional", [[20.4, 20.3], [220.6, 20.3], [220.6, 70.8], [20.4, 70.8]]),
        ("perspective", [[21.2, 18.6], [233.7, 29.1], [211.4, 90.8], [13.5, 72.2]]),
        ("vertical", [[30, 10], [70, 12], [72, 165], [28, 164]]),
    ]
    for name, quad in quads:
        case = output / name
        case.mkdir()
        (case / "image.rgb").write_bytes(rgb.tobytes())
        expected = crop_quad(rgb, np.array(quad, dtype=np.float32))
        request = {"width": 320, "height": 180, "rgb_file": "image.rgb", "quads": [quad]}
        if args.candidate == "pure-onnx-crop": request["candidate"] = args.candidate
        actual = run_native(binary, dll, case, request)
        item = actual["crops"][0]
        native = np.fromfile(case / "native" / item["file"], dtype=np.uint8).reshape(item["height"], item["width"], 3)
        Image.fromarray(expected).save(case / "python.png")
        Image.fromarray(native).save(case / "native.png")
        report["cases"].append({"case": name, "stage": "perspective_pixels", **difference(expected, native)})
        if args.recognizer:
            from importlib.util import module_from_spec, spec_from_file_location
            oracle_spec = spec_from_file_location("native_ocr_reference", Path(__file__).with_name("verify_native_ocr.py"))
            oracle = module_from_spec(oracle_spec)
            oracle_spec.loader.exec_module(oracle)
            for route, lang in (("paddle-ja", "ja"), ("paddle-en", "en")):
                h, w = expected.shape[:2]
                blocks = [{"block_id": "stable-quad-id", "xyxy": [0, 0, w, h], "lines": [[0, 0, w, h]], "source_lang": lang}]
                reference, models = oracle.paddle_reference(route, expected, blocks)
                native_h, native_w = native.shape[:2]
                crop_case = case / route
                crop_case.mkdir()
                (crop_case / "image.rgb").write_bytes(native.tobytes())
                native_blocks = [{"block_id": "stable-quad-id", "xyxy": [0, 0, native_w, native_h],
                                  "lines": [[0, 0, native_w, native_h]], "source_lang": lang}]
                request = {"engine": route, "width": native_w, "height": native_h,
                           "rgb_file": "image.rgb", "blocks": native_blocks}
                (crop_case / "request.json").write_text(json.dumps(request), encoding="utf-8")
                subprocess.run([str(args.recognizer.resolve(strict=True)), str(dll), str(models), str(crop_case / "request.json"),
                                str(crop_case / "native")], capture_output=True, check=True, timeout=135)
                recognized = json.loads((crop_case / "native/result.json").read_text(encoding="utf-8"))["blocks"][0]
                line = recognized["lines"][0]
                native_tensor = np.fromfile(crop_case / "native" / line["preprocessing_file"], dtype=np.float32).reshape(3, 48, line["target_width"])
                native_logits = np.fromfile(crop_case / "native" / line["logits_file"], dtype=np.float32).reshape(line["logits_shape"])
                ref = reference["blocks"][0]
                report["cases"].append({"case": name, "stage": "recognition_after_reused_crop", "route": route,
                                        "preprocessing": difference(ref["lines"][0]["preprocessing"], native_tensor),
                                        "logits": difference(ref["lines"][0]["logits"], native_logits),
                                        "text_exact": ref["text"] == recognized["text"],
                                        "python_text": ref["text"], "native_text": recognized["text"]})
    if args.candidate == "pure-onnx-crop":
        report["adoption"] = "blocked: crop-only candidate; no DB or production adoption"
        (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
        print(json.dumps(report, indent=2))
        return
    image = Image.new("RGB", (320, 180), "white")
    draw = ImageDraw.Draw(image)
    draw.text((10, 25), "日本語 OCR", fill="black", font=ImageFont.truetype("C:/Windows/Fonts/msgothic.ttc", 32))
    draw.text((12, 90), "Native reuse test", fill="black", font=ImageFont.truetype("C:/Windows/Fonts/arial.ttf", 24))
    rgb = np.asarray(image)
    case = output / "real-model"
    case.mkdir()
    (case / "image.rgb").write_bytes(rgb.tobytes())
    actual = run_native(binary, dll, case, {"width": 320, "height": 180, "rgb_file": "image.rgb", "model": str(model)})
    shape = actual["det_input_shape"]
    native_input = np.fromfile(case / "native/det-input.f32", dtype=np.float32).reshape(1, 3, *shape)
    expected_input = det_preprocess(rgb)
    report["cases"].append({"case": "real-model", "stage": "detector_preprocessing", **difference(expected_input, native_input)})
    expected_map = session.run(None, {session.get_inputs()[0].name: expected_input})[0]
    native_map = np.fromfile(case / "native/det-output.f32", dtype=np.float32).reshape(1, 1, *actual["probability_shape"])
    report["cases"].append({"case": "real-model", "stage": "detector_output_after_different_preprocessing", **difference(expected_map, native_map)})
    same_input_map = session.run(None, {session.get_inputs()[0].name: native_input})[0]
    report["cases"].append({"case": "real-model", "stage": "detector_output_same_native_input", **difference(same_input_map, native_map)})
    maps = [("real-source-map", expected_map[0, 0])]
    for name in ("rectangle", "hole", "two-regions", "boundary"):
        prob = np.zeros((96, 160), dtype=np.float32)
        prob[18:44, 24:111] = 0.9
        if name == "hole": prob[23:39, 32:100] = 0.1
        if name == "two-regions": prob[60:81, 15:125] = 0.8
        if name == "boundary": prob[:21, :25] = 0.95
        maps.append((name, prob))
    for name, prob in maps:
        case = output / name
        case.mkdir()
        (case / "image.rgb").write_bytes(rgb.tobytes())
        prob.tofile(case / "map.f32")
        expected_boxes, expected_scores = post(prob[None, None], (180, 320))
        actual = run_native(binary, dll, case, {"width": 320, "height": 180, "rgb_file": "image.rgb",
                                             "probability_file": "map.f32", "probability_shape": list(prob.shape)})
        native_boxes = np.array(actual["boxes"], dtype=np.float32).reshape(-1, 4, 2)
        native_scores = np.array(actual["scores"], dtype=np.float64)
        item = {"case": name, "stage": "DB_same_probability_map",
                "quads": difference(expected_boxes, native_boxes),
                "scores": difference(np.asarray(expected_scores), native_scores),
                "python_boxes": expected_boxes.tolist(), "native_boxes": native_boxes.tolist(),
                "python_scores": expected_scores, "native_scores": native_scores.tolist()}
        report["cases"].append(item)
    report["adoption"] = "blocked: compare stage evidence; no production geometry replaced"
    (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
