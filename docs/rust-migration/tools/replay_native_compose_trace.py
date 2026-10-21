"""Cold-process replay of captured native compositor bytes; diagnostic only.

Run this script in its own Python process. It loads the supplied native DLL
through ctypes without importing PySide or calling any model/provider.
"""
import argparse
import ctypes
import hashlib
import json
import math
import os
from pathlib import Path
import sys

import numpy as np

ROOT = Path(__file__).resolve().parents[3]
TRACE_FILES = ("request.json", "assets.rgba", "output.rgba", "metadata.json")


def digest(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def under_build(path, exists=True):
    path = Path(path).resolve(strict=exists)
    build = (ROOT / "build").resolve()
    if path == build or not path.is_relative_to(build):
        raise ValueError("Compose trace paths must resolve inside build/")
    return path


def json_value(raw):
    def invalid_constant(value):
        raise ValueError(f"Nonfinite JSON constant: {value}")
    def finite_float(value):
        number = float(value)
        if not math.isfinite(number):
            raise ValueError("Nonfinite JSON number")
        return number
    return json.loads(raw, parse_constant=invalid_constant, parse_float=finite_float)


def integer(value, minimum, maximum, name):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        raise ValueError(f"Invalid {name}")
    if int(value) != value or not minimum <= value <= maximum:
        raise ValueError(f"Out of range {name}")
    return int(value)


def validate_request(raw, asset_size, output_size):
    if not 0 < len(raw) <= 8 * 1024 * 1024:
        raise ValueError("Request exceeds native JSON limit")
    request = json_value(raw)
    if not isinstance(request, dict):
        raise ValueError("Request must be a JSON object")
    width = integer(request.get("width"), 1, 16384, "width")
    height = integer(request.get("height"), 1, 16384, "height")
    length = width * height * 4
    if width * height > 64_000_000 or not length <= asset_size <= 512 * 1024 * 1024 or output_size != length:
        raise ValueError("Invalid native pixel/asset/output lengths")
    items = request.get("text_items_state")
    if not isinstance(items, list) or len(items) > 4096 or any(not isinstance(item, dict) for item in items):
        raise ValueError("Invalid native text item list")
    patches = request.get("patches", [])
    if not isinstance(patches, list) or len(patches) > 4096:
        raise ValueError("Invalid native patch list")
    for patch in patches:
        if not isinstance(patch, dict):
            raise ValueError("Invalid patch object")
        pw = integer(patch.get("width"), 1, 16384, "patch width")
        ph = integer(patch.get("height"), 1, 16384, "patch height")
        offset = integer(patch.get("offset"), length, asset_size, "patch offset")
        if offset + pw * ph * 4 > asset_size:
            raise ValueError("Patch exceeds packed assets")
        position = patch.get("position")
        if (not isinstance(position, list) or len(position) != 2
                or any(isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v)
                       or abs(v) > 1_000_000 for v in position)):
            raise ValueError("Invalid patch position")
    strokes = request.get("brush_strokes", [])
    if not isinstance(strokes, list) or len(strokes) > 4096:
        raise ValueError("Invalid native brush list")
    return request, width, height


def differences(hot_bytes, cold_bytes, width, height):
    expected_length = width * height * 4
    if len(hot_bytes) != expected_length or len(cold_bytes) != expected_length:
        raise ValueError("Comparison RGBA lengths differ")
    hot = np.frombuffer(hot_bytes, dtype=np.uint8).reshape(height, width, 4)
    cold = np.frombuffer(cold_bytes, dtype=np.uint8).reshape(height, width, 4)
    delta = np.abs(hot.astype(np.int16) - cold.astype(np.int16))
    rgb_mask = np.any(delta[:, :, :3] != 0, axis=2)
    points = np.argwhere(rgb_mask)
    bbox = None
    if len(points):
        low, high = points.min(axis=0), points.max(axis=0) + 1
        bbox = [int(low[1]), int(low[0]), int(high[1]), int(high[0])]
    return dict(raw_rgba_exact=hot_bytes == cold_bytes,
                different_rgba_pixels=int(np.any(delta != 0, axis=2).sum()),
                different_rgb_pixels=int(rgb_mask.sum()), maximum_rgb_error=int(delta[:, :, :3].max()),
                different_alpha_pixels=int(np.count_nonzero(delta[:, :, 3])),
                maximum_rgba_error=int(delta.max()), rgb_bbox_xyxy_exclusive=bbox)


def replay(trace, dll_path, output):
    trace, dll_path = under_build(trace), under_build(dll_path)
    output = under_build(output, exists=False)
    if output.exists():
        raise FileExistsError(output)
    if sys.platform != "win32":
        raise RuntimeError("Native compose DLL replay requires Windows")
    paths = [trace / name for name in TRACE_FILES]
    if any(not path.is_file() for path in paths) or dll_path.suffix.lower() != ".dll":
        raise ValueError("Trace files or DLL missing")
    stage = dll_path.parent
    # Bind staged DLL/runtime/plugin/config payload as well as exact trace files.
    paths += [path for path in stage.rglob("*") if path.is_file()
              and path.suffix.lower() in (".dll", ".exe", ".conf", ".json")]
    paths = sorted(set(paths))
    before = {str(path): digest(path) for path in paths}
    raw = (trace / "request.json").read_bytes()
    asset_path, hot_path = trace / "assets.rgba", trace / "output.rgba"
    request, width, height = validate_request(raw, asset_path.stat().st_size, hot_path.stat().st_size)
    original_metadata = (trace / "metadata.json").read_bytes()
    if len(original_metadata) > 1024 * 1024 or not isinstance(json_value(original_metadata), dict):
        raise ValueError("Invalid original metadata")
    packed = asset_path.read_bytes()
    hot = hot_path.read_bytes()
    output.mkdir(parents=True, exist_ok=False)
    windows = os.environ.get("SystemRoot", "C:/Windows")
    os.environ.update(QT_PLUGIN_PATH=str(stage), QT_QPA_PLATFORM_PLUGIN_PATH=str(stage / "platforms"),
                      QT_QPA_PLATFORM="windows", PATH=str(stage) + ";" + windows + "/System32;" + windows)
    report = dict(status="FAIL", scope="cold-process diagnostic replay; not release acceptance",
                  trace=str(trace), dll=str(dll_path), width=width, height=height,
                  before_sha256=before, native_status=None, live_model_calls=0)
    try:
        with os.add_dll_directory(str(stage)):
            dll = ctypes.CDLL(str(dll_path))
            compose = dll.moxzk_qt_compose
            compose.argtypes = [ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                                ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p, ctypes.c_size_t,
                                ctypes.POINTER(ctypes.c_size_t)]
            compose.restype = ctypes.c_int
            shutdown = dll.moxzk_qt_shutdown
            shutdown.argtypes = []
            shutdown.restype = None
            request_buffer = ctypes.create_string_buffer(raw)
            assets_buffer = ctypes.create_string_buffer(packed)
            pixels = ctypes.create_string_buffer(width * height * 4)
            metadata = ctypes.create_string_buffer(1024 * 1024)
            metadata_length = ctypes.c_size_t()
            try:
                status = compose(request_buffer, len(raw), assets_buffer, len(packed), pixels, len(pixels),
                                 metadata, len(metadata), ctypes.byref(metadata_length))
                report["native_status"] = status
                if metadata_length.value > len(metadata):
                    raise ValueError("Native metadata length exceeds buffer")
                cold_metadata = metadata.raw[:metadata_length.value]
                (output / "metadata-cold.json").write_bytes(cold_metadata)
                if status != 0:
                    raise RuntimeError(f"Native compose failed: {status}; see metadata-cold.json")
                cold = pixels.raw
                (output / "cold.rgba").write_bytes(cold)
                report.update(differences(hot, cold, width, height))
                report["metadata_json_equal"] = json_value(cold_metadata) == json_value(original_metadata)
                report["cold_rgba_sha256"] = hashlib.sha256(cold).hexdigest()
                report["hot_rgba_sha256"] = hashlib.sha256(hot).hexdigest()
            finally:
                shutdown()
    except Exception as error:
        report["error"] = str(error)
    finally:
        report["after_sha256"] = {str(path): digest(path) if path.exists() else None for path in paths}
        report["inputs_unchanged"] = report["after_sha256"] == before
        if (report.get("raw_rgba_exact") and report["inputs_unchanged"]
                and report["native_status"] == 0 and "error" not in report):
            report["status"] = "PASS"
        with (output / "report.json").open("x", encoding="utf-8") as stream:
            json.dump(report, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--trace", type=Path, required=True)
    parser.add_argument("--dll", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    arguments = parser.parse_args()
    result = replay(arguments.trace, arguments.dll, arguments.output)
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["status"] == "PASS" else 1)
