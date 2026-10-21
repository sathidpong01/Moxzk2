"""Development-only OneOCR parity oracle. Local artifacts only; never downloads."""
from __future__ import annotations

import argparse
import hashlib
import json
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

from modules.ocr.oneocr_worker import _crop_with_minimum, _reading_order_text


def synthetic_images():
    samples = (
        ("english-color", "Translation test 123", "arial.ttf", (160, 30, 80)),
        ("thai", "ทดสอบภาษาไทย สวัสดี", "tahoma.ttf", (20, 50, 150)),
        ("japanese", "日本語のテスト 漫画", "msgothic.ttc", (0, 0, 0)),
        ("korean", "한국어 번역 테스트", "malgun.ttf", (0, 0, 0)),
    )
    for name, text, font_name, fill in samples:
        image = Image.new("RGB", (800, 160), "white")
        font = ImageFont.truetype(str(Path("C:/Windows/Fonts") / font_name), 38)
        ImageDraw.Draw(image).text((30, 40), text, font=font, fill=fill)
        yield name, image, [[0, 0, 800, 160], [5, 5, 20, 25], [-4, -3, 0, 0]]


def compare_results(expected: list[dict], native: dict) -> dict:
    texts = [_reading_order_text(item) for item in expected]
    if texts != native.get("texts"):
        raise AssertionError("native OneOCR reading-order text differs from Python")
    crops = native.get("crops")
    if not isinstance(crops, list) or len(crops) != len(expected):
        raise AssertionError("native OneOCR crop count differs")
    line_count = 0
    for reference, actual in zip(expected, crops, strict=True):
        reference_lines = [{"text": line["text"], "bounding_rect": line["bounding_rect"]}
                           for line in reference["lines"]]
        if reference_lines != actual.get("lines"):
            raise AssertionError("native OneOCR line text/order/rectangle differs")
        line_count += len(reference_lines)
    return {"crops": len(expected), "lines": line_count,
            "text_sha256": hashlib.sha256(json.dumps(texts, ensure_ascii=False).encode()).hexdigest(),
            "exact_texts_and_rectangles": True}


def run_case(binary: Path, runtime: Path, root: Path, name: str, image: Image.Image, boxes: list) -> dict:
    import oneocr
    case = root / name
    case.mkdir()
    image = image.convert("RGB")
    (case / "image.rgb").write_bytes(image.tobytes())
    request = {"width": image.width, "height": image.height, "rgb_file": "image.rgb", "boxes": boxes}
    request_path = case / "request.json"
    request_path.write_text(json.dumps(request), encoding="utf-8")
    oneocr.CONFIG_DIR = str(runtime)
    engine = oneocr.OcrEngine()
    expected = []
    try:
        for box in boxes:
            result = engine.recognize_pil(_crop_with_minimum(image, box))
            if result.get("error"):
                raise RuntimeError(result["error"])
            expected.append(result)
    finally:
        del engine
    (case / "python-result.json").write_text(json.dumps(expected, ensure_ascii=False, indent=2), encoding="utf-8")
    completed = subprocess.run([str(binary), str(runtime), str(request_path), str(case / "native")],
                               capture_output=True, text=True, timeout=135, check=False)
    if completed.returncode:
        raise RuntimeError(f"native OneOCR failed ({completed.returncode}): {completed.stderr.strip()}")
    actual = json.loads((case / "native/result.json").read_text(encoding="utf-8"))
    summary = compare_results(expected, actual)
    summary.update(case=name, inference_ms=actual["inference_ms"],
                   rgb_sha256=hashlib.sha256(image.tobytes()).hexdigest())
    return summary


def verify_lifecycle(binary: Path, runtime: Path, case: Path) -> dict:
    """Kill real native workers/supervisors, then require exact OCR recovery.

    psutil is a development-only process inspector; the native executable has no
    Python dependency. Forced termination is not evidence of a DLL-internal crash.
    """
    import psutil
    import time

    request = json.loads((case / "request.json").read_text(encoding="utf-8"))
    request["boxes"] = [request["boxes"][0]] * 1000
    busy_request = case / "lifecycle-request.json"
    busy_request.write_text(json.dumps(request), encoding="utf-8")
    expected = json.loads((case / "python-result.json").read_text(encoding="utf-8"))
    evidence = {}
    for mode in ("worker", "supervisor"):
        output = case / f"killed-{mode}"
        process = subprocess.Popen([str(binary), str(runtime), str(busy_request), str(output)],
                                   stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True)
        child = None
        try:
            parent = psutil.Process(process.pid)
            limit = time.monotonic() + 10
            while child is None:
                children = parent.children()
                if children:
                    child = children[0]
                elif process.poll() is not None or time.monotonic() >= limit:
                    raise AssertionError("native worker did not start")
                else:
                    time.sleep(0.01)
            # Allow native startup to begin; 1000 genuine crops keep the request busy.
            time.sleep(0.3)
            if not child.is_running() or process.poll() is not None:
                raise AssertionError("fixture exited before forced termination")
            if mode == "worker":
                child.kill()
            else:
                process.kill()
            _, stderr = process.communicate(timeout=10)
            child.wait(timeout=5)
            if process.returncode == 0 or (output / "result.json").exists():
                raise AssertionError("terminated native request published success")
            if mode == "worker" and "native OneOCR worker exited" not in stderr:
                raise AssertionError("supervisor did not report native worker failure")
        finally:
            if process.poll() is None:
                process.kill()
            process.wait(timeout=10)
            if child is not None and child.is_running():
                child.kill()
                child.wait(timeout=5)
        recovery = case / f"recovery-{mode}"
        completed = subprocess.run([str(binary), str(runtime), str(case / "request.json"), str(recovery)],
                                   capture_output=True, text=True, timeout=135, check=False)
        if completed.returncode:
            raise AssertionError(f"native recovery failed: {completed.stderr}")
        actual = json.loads((recovery / "result.json").read_text(encoding="utf-8"))
        evidence[mode] = {"failed_exit": process.returncode, "child_exited": True,
                          "published_result": False, "recovery": compare_results(expected, actual)}
    return evidence


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--runtime-directory", type=Path)
    parser.add_argument("--image", type=Path, action="append", default=[])
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--lifecycle", action="store_true",
                        help="force native worker/supervisor death and require exact OCR recovery (psutil)")
    args = parser.parse_args()
    from modules.ocr.oneocr_runtime import active_runtime_dir
    runtime = (args.runtime_directory or active_runtime_dir())
    if runtime is None:
        raise RuntimeError("OneOCR is not installed")
    runtime = runtime.resolve(strict=True)
    binary = args.binary.resolve(strict=True)
    output = args.output_directory.resolve()
    if not output.is_relative_to(ROOT / "build") or output == ROOT / "build":
        raise ValueError("oracle output must be a new directory inside ignored build/")
    output.mkdir()
    report = {"runtime_version": runtime.name,
              "artifacts": {name: hashlib.sha256((runtime / name).read_bytes()).hexdigest()
                            for name in ("oneocr.dll", "oneocr.onemodel", "onnxruntime.dll")},
              "cases": []}
    for name, image, boxes in synthetic_images():
        report["cases"].append(run_case(binary, runtime, output, name, image, boxes))
    for index, path in enumerate(args.image):
        with Image.open(path) as image:
            image = image.convert("RGB")
            # Keep real tests bounded while retaining at least one natural page OCR region.
            image = image.crop((0, 0, min(1200, image.width), min(1600, image.height)))
            report["cases"].append(run_case(binary, runtime, output, f"page-{index}", image,
                                             [[0, 0, image.width, image.height]]))
    if args.lifecycle:
        report["lifecycle"] = verify_lifecycle(binary, runtime, output / "english-color")
    (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
