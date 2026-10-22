from __future__ import annotations

import json
import sys
import time
from pathlib import Path

_MODULE_STARTED = time.perf_counter()

from PIL import Image


def _crop_with_minimum(image: Image.Image, box: list[int]) -> Image.Image:
    x1, y1, x2, y2 = box[:4]
    x1, y1 = max(0, int(x1)), max(0, int(y1))
    x2, y2 = min(image.width, int(x2)), min(image.height, int(y2))
    crop = image.crop((x1, y1, x2, y2))
    width, height = max(50, crop.width), max(50, crop.height)
    if (width, height) == crop.size:
        return crop
    padded = Image.new("RGB", (width, height), "white")
    padded.paste(crop, ((width - crop.width) // 2, (height - crop.height) // 2))
    return padded


def _reading_order_text(result: dict) -> str:
    lines = result.get("lines") or []
    if not lines:
        return (result.get("text") or "").strip()
    try:
        ordered = sorted(
            lines,
            key=lambda line: (
                min(line["bounding_rect"][f"y{i}"] for i in range(1, 5)),
                min(line["bounding_rect"][f"x{i}"] for i in range(1, 5)),
            ),
        )
        texts = []
        for line in ordered:
            value = line["text"]
            rect = line["bounding_rect"]
            if value.isascii() and rect["x1"] > rect["x2"] and rect["y1"] > rect["y4"]:
                value = value[::-1]
            texts.append(value)
        return "\n".join(texts).strip()
    except (KeyError, TypeError, ValueError):
        return (result.get("text") or "").strip()


def _write_response(path: Path, response: dict):
    temporary = path.with_suffix(".tmp")
    temporary.write_text(json.dumps(response, ensure_ascii=False), encoding="utf-8")
    temporary.replace(path)


def _process(request_path: Path, response_path: Path, engine=None):
    request = json.loads(request_path.read_text(encoding="utf-8"))
    import_started = time.perf_counter()
    import oneocr

    imported = time.perf_counter()
    oneocr.CONFIG_DIR = request["runtime_dir"]
    image = Image.open(request["image_path"]).convert("RGB")
    image_loaded = time.perf_counter()
    if engine is None:
        engine = oneocr.OcrEngine()
    native_loaded = time.perf_counter()
    texts = []
    for box in request["boxes"]:
        result = engine.recognize_pil(_crop_with_minimum(image, box))
        if result.get("error"):
            raise RuntimeError(str(result["error"]))
        texts.append(_reading_order_text(result))
    recognized = time.perf_counter()
    response = {"texts": texts}
    if request.get("profile"):
        response["timings"] = {
            "module_started": _MODULE_STARTED,
            "worker_imports_s": import_started - _MODULE_STARTED,
            "oneocr_import_s": imported - import_started,
            "image_decode_s": image_loaded - imported,
            "native_load_s": native_loaded - image_loaded,
            "recognition_s": recognized - native_loaded,
        }
    _write_response(response_path, response)
    return engine


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    if args == ["--serve"]:
        engine = None
        for line in sys.stdin:
            request_path, response_path = map(Path, json.loads(line))
            try:
                engine = _process(request_path, response_path, engine)
            except Exception as exc:
                _write_response(response_path, {"error": str(exc)})
        return 0
    request_path, response_path = map(Path, args[:2])
    try:
        _process(request_path, response_path)
    except Exception as exc:
        _write_response(response_path, {"error": str(exc)})
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
