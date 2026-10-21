"""Exact native regular clean-page oracle; supplied local model only, synthetic pixels only.

Run once per engine with --binary clean_oracle.exe --ort-dll EXISTING_DLL
--model EXISTING_ONNX --engine lama|aot --output NEW_DIRECTORY.
No downloader or model constructors are called. The actual retained engine's
__call__/forward and InpaintingHandler.inpaint_image/_get_regular_patches execute.
"""
import argparse
import gc
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from types import SimpleNamespace

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def fixtures():
    config = dict(hd_strategy="Original", hd_strategy_resize_limit=960,
                  hd_strategy_crop_margin=24, hd_strategy_crop_trigger_size=512)
    for name, width, height, rectangles, changes in [
        ("empty", 41, 29, [], {}),
        ("below-contour-threshold", 41, 29, [(5, 6, 9, 10, 127)], {}),
        ("full-small", 85, 93, [(20, 21, 45, 47, 255)], {}),
        ("soft-mask-full", 85, 93, [(20, 21, 45, 47, 255), (19, 20, 20, 48, 128)], {}),
        ("cost-tie-full", 128, 128, [(64, 64, 65, 65, 255)], {}),
        ("one-patch", 400, 300, [(55, 70, 73, 92, 255)], {}),
        ("ordered-two-patches", 500, 400, [(17, 23, 35, 50, 255), (430, 310, 455, 339, 255)], {}),
        ("touching-merge", 400, 300, [(55, 70, 73, 92, 255), (137, 70, 155, 92, 255)], {}),
        ("holes-and-edges", 300, 200, [(0, 0, 12, 20, 255), (80, 70, 140, 120, 255), (90, 80, 130, 110, 0)], {}),
        ("resize-full", 257, 193, [(20, 25, 220, 160, 255)], dict(hd_strategy="Resize", hd_strategy_resize_limit=128)),
        ("crop-fallback-cost", 400, 300, [(40, 50, 80, 90, 255)], dict(hd_strategy="Crop", hd_strategy_crop_trigger_size=48)),
    ]:
        y, x = np.indices((height, width))
        rgb = np.stack(((x * 3 + y * 5) % 256, (x + y * 7) % 256,
                        (x * 11 + y) % 256), axis=2).astype(np.uint8)
        mask = np.zeros((height, width), np.uint8)
        for x1, y1, x2, y2, value in rectangles:
            mask[y1:y2, x1:x2] = value
        yield name, rgb, mask, [], dict(config, **changes)
    from verify_native_pipeline_masks import fixtures as mask_fixtures
    from modules.utils.image_utils import generate_mask
    for name, image, blocks, padding, _, _ in mask_fixtures():
        if name not in ("bubble", "nonuniform-reject"):
            continue
        mask = generate_mask(image, [SimpleNamespace(**b) for b in blocks], padding)
        yield "fast-" + name, image, mask, blocks, config
        if name == "bubble":
            rgb = np.full((300, 400, 3), 240, np.uint8)
            rgb[:image.shape[0], :image.shape[1]] = image
            residual = np.zeros(rgb.shape[:2], np.uint8)
            residual[:mask.shape[0], :mask.shape[1]] = mask
            residual[230:250, 310:330] = 255
            rgb[230:250, 310:330] = 0
            yield "fast-plus-residual", rgb, residual, blocks, config


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run(args):
    args.output = args.output.resolve()
    assert args.output != ROOT / "build" and args.output.is_relative_to(ROOT / "build"), "new directory under ignored build required"
    from modules.utils.download import ModelDownloader, ModelID
    def forbidden(*args, **kwargs):
        raise AssertionError("development clean oracle prohibits model downloads")
    ModelDownloader.get = ModelDownloader.ensure = ModelDownloader.file_path_map = forbidden
    spec = ModelDownloader.registry[ModelID.LAMA_ONNX if args.engine == "lama" else ModelID.AOT_ONNX]
    assert sha(args.model) == spec.sha256[0], "unverified retained cleaner model"
    assert sha(args.ort_dll) == "a473c05fb61d5ad61f91b3df8139494af5011e0951213905f9bf3e99ecb53ff4", "unverified native runtime"
    import imkit as imk
    import onnxruntime as ort
    from modules.inpainting.lama import LaMa
    from modules.inpainting.aot import AOT, _make_aot_session_options
    from modules.inpainting.schema import Config
    from modules.utils.onnx import make_session
    from pipeline.inpainting import InpaintingHandler
    from pipeline.inpainting_boxes import merge_overlapping_padded_boxes

    args.output.mkdir(parents=True, exist_ok=False)
    model_class = LaMa if args.engine == "lama" else AOT
    engine = model_class.__new__(model_class)
    engine.backend = "onnx"
    engine.device = "cpu"
    kwargs = dict(providers=["CPUExecutionProvider"])
    if args.engine == "aot":
        kwargs["sess_options"] = _make_aot_session_options()
    engine.session = make_session(str(args.model.resolve()), **kwargs)
    assert not getattr(engine, "force_full_image_inpainting", False)
    expected = []
    names = []
    for name, image, mask, blocks, config in fixtures():
        names.append(name)
        d = args.output / name
        d.mkdir()
        Image.fromarray(image).save(d / "image.png")
        Image.fromarray(mask).save(d / "mask.png")
        (d / "input.json").write_text(json.dumps(dict(blocks=blocks, config=config)), encoding="utf-8")
        handler = InpaintingHandler.__new__(InpaintingHandler)
        handler.main_page = None
        handler.inpainter_cache = engine
        observed = dict(route="Empty" if not np.any(mask) else "FastFill", inference_bounds=[],
                        full_pixels=0, estimated_patch_cost=0)
        original_fast = handler._apply_fast_bubble_cleanup
        original_full = handler._inpaint_full_image
        original_patches = handler._inpaint_by_patches

        def fast(*params):
            rgb, residual, count = original_fast(*params)
            observed["cleaned_blocks"] = count
            Image.fromarray(rgb).save(d / "python-fast.png")
            Image.fromarray(residual).save(d / "python-residual.png")
            contours, _ = imk.find_contours(residual)
            if np.any(residual) and not contours:
                observed["route"] = "NoContours"
            if contours:
                boxes = merge_overlapping_padded_boxes([imk.bounding_rect(c) for c in contours], rgb.shape)
                height, width = rgb.shape[:2]
                limit = (config["hd_strategy_resize_limit"] if config["hd_strategy"] == "Resize"
                         else max(width, height) if config["hd_strategy"] == "Original" else 1024)
                scale = min(1.0, limit / max(width, height))
                observed["full_pixels"] = max(1, round(width * scale)) * max(1, round(height * scale))
                observed["estimated_patch_cost"] = sum(max(128, int(np.ceil((x2 - x1) / 8.0) * 8)) *
                    max(128, int(np.ceil((y2 - y1) / 8.0) * 8)) for x1, y1, x2, y2 in boxes) + (len(boxes) - 1) * 50000
            return rgb, residual, count

        def full(rgb, residual, cfg):
            observed.update(route="Full", inference_bounds=[[0, 0, rgb.shape[1], rgb.shape[0]]])
            return original_full(rgb, residual, cfg)

        def patches(rgb, residual, cfg):
            contours, _ = imk.find_contours(residual)
            bounds = merge_overlapping_padded_boxes([imk.bounding_rect(c) for c in contours], rgb.shape)
            observed.update(route="Patches", inference_bounds=[list(b) for b in bounds])
            return original_patches(rgb, residual, cfg)

        handler._apply_fast_bubble_cleanup = fast
        handler._inpaint_full_image = full
        handler._inpaint_by_patches = patches
        cleaned = imk.convert_scale_abs(handler.inpaint_image(
            image.copy(), mask.copy(), Config(**config), [SimpleNamespace(**b) for b in blocks]))
        Image.fromarray(cleaned).save(d / "python-clean.png")
        result_patches = handler._get_regular_patches(mask, cleaned)
        observed["patches"] = [p["bbox"] for p in result_patches]
        for i, patch in enumerate(result_patches):
            Image.fromarray(patch["image"]).save(d / f"python-patch-{i}.png")
        observed.setdefault("cleaned_blocks", 0)
        (d / "python-stats.json").write_text(json.dumps(observed, indent=2), encoding="utf-8")
        expected.append(observed)
    engine.session = None
    del handler, engine
    gc.collect()
    (args.output / "cases.json").write_text(json.dumps(names), encoding="utf-8")
    process = subprocess.run([str(args.binary.resolve()), str(args.ort_dll.resolve()),
                              str(args.model.resolve()), args.engine, str(args.output.resolve())],
                             capture_output=True, timeout=1800, check=False,
                             creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    (args.output / "native-stdout.txt").write_bytes(process.stdout)
    (args.output / "native-stderr.txt").write_bytes(process.stderr)
    process.check_returncode()
    rows = []
    for name, wanted in zip(names, expected):
        d = args.output / name
        actual = json.loads((d / "native-stats.json").read_text())
        bounds = json.loads((d / "native-patches.json").read_text())
        clean_diff = int(np.count_nonzero(np.array(Image.open(d / "python-clean.png")) != np.array(Image.open(d / "native-clean.png"))))
        patch_diffs = [int(np.count_nonzero(np.array(Image.open(d / f"python-patch-{i}.png")) != np.array(Image.open(d / f"native-patch-{i}.png")))) for i in range(len(wanted["patches"]))] if bounds == wanted["patches"] else None
        stats_exact = all(actual[key] == wanted[key] for key in ("route", "cleaned_blocks", "inference_bounds", "full_pixels", "estimated_patch_cost"))
        passed = stats_exact and bounds == wanted["patches"] and clean_diff == 0 and patch_diffs is not None and not any(patch_diffs)
        rows.append(dict(case=name, stats_exact=stats_exact, bounds_exact=bounds == wanted["patches"], clean_different_bytes=clean_diff, patch_different_bytes=patch_diffs, passed=passed))
    report = dict(engine=args.engine, binary_sha256=sha(args.binary), model_sha256=sha(args.model),
                  dll_sha256=sha(args.ort_dll), runtime_info=ort.get_build_info(), cases=rows,
                  passed=all(row["passed"] for row in rows))
    (args.output / "comparison.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))
    assert report["passed"], "exact retained clean-page parity failed"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--ort-dll", type=Path, required=True)
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--engine", choices=["lama", "aot"], required=True)
    parser.add_argument("--output", type=Path, required=True)
    run(parser.parse_args())
