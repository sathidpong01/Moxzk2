"""Source-engine detector orchestration/block oracle; cached models only, no downloads."""
from __future__ import annotations
import argparse
import gc
import hashlib
import json
import math
from pathlib import Path
import subprocess
import sys
import traceback

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from modules.detection.rtdetr_v2_onnx import RTDetrV2ONNXDetection, _make_rtdetr_session_options
from modules.detection.utils.slicer import ImageSlicer
from modules.utils.download import ModelDownloader, ModelID
from modules.utils.paths import get_user_data_dir


def sha(path):
    with Path(path).open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def neutral(blocks):
    return [dict(xyxy=np.asarray(b.xyxy).tolist(),
                 bubble_xyxy=None if b.bubble_xyxy is None else np.asarray(b.bubble_xyxy).tolist(),
                 text_class=b.text_class, font_color=list(b.font_color) if b.font_color else None,
                 text=b.text, translation=b.translation) for b in blocks]


def ranges(image, slicer):
    if not slicer.should_slice(image):
        return [[0, image.shape[0]]]
    _, height, effective, _ = slicer.calculate_slice_params(image)
    return [[start, end] for i in range(math.ceil(image.shape[0] / effective))
            for _, start, end in [slicer.get_slice(image, i, effective, height)]]


def run_native(args, case, image, fixture):
    Image.fromarray(image).save(case / "image.png")
    box_path = "-"
    if fixture is not None:
        box_path = case / "boxes.json"
        box_path.write_text(json.dumps(fixture), encoding="utf-8")
    process = subprocess.run([str(args.binary), str(case / "image.png"), str(box_path),
                              str(args.ort_dll), str(args.model)], capture_output=True, text=True, timeout=180)
    (case / "stdout.txt").write_text(process.stdout, encoding="utf-8")
    (case / "stderr.txt").write_text(process.stderr, encoding="utf-8")
    if process.returncode:
        raise RuntimeError(f"native exit {process.returncode}: {process.stderr}")
    return json.loads(process.stdout)


def geometry_cases():
    rng = np.random.default_rng(23417)
    for i in range(48):
        width, height = 101 + i % 5, 67 + i % 7
        image = rng.integers(0, 256, (height, width, 3), dtype=np.uint8)
        boxes = []
        for _ in range(12):
            x1, x2 = sorted(rng.integers(-15, width+15, 2).tolist())
            y1, y2 = sorted(rng.integers(-15, height+15, 2).tolist())
            boxes.append([x1, y1, x2, y2])
        boxes += [[2, 2, 32, 22], [4, 4, 15, 15], [2, 2, 32, 22], [60, 20, 80, 40]]
        yield f"geometry-{i:02}", image, {"texts": boxes, "bubbles": [[0,0,width,height], [10,10,50,50]]}
    for i, background in enumerate(([255,255,255], [15,20,25], [100,120,140], [0,0,0])):
        image = np.empty((63,97,3), np.uint8); image[:] = background
        image[12:50, 25:75] = [200,30,50] if i != 1 else [255,255,255]
        image[20:45, 40:65] = [40,10,20]
        yield f"foreground-{i}", image, {"texts":[[0,0,97,63]], "bubbles":[]}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--ort-dll", type=Path, required=True)
    parser.add_argument("--model", type=Path)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--geometry-only", action="store_true")
    args = parser.parse_args()
    args.binary = args.binary.resolve(); args.ort_dll = args.ort_dll.resolve()
    args.model = (args.model or Path(get_user_data_dir()) / "models/detection/detector-v4-s_int8.onnx").resolve()
    if not args.binary.is_file() or not args.ort_dll.is_file() or not args.model.is_file():
        raise FileNotFoundError("existing native binary/runtime/model required")
    expected_hash = ModelDownloader.registry[ModelID.RTDETR_INT8_ONNX].sha256[0]
    if sha(args.model) != expected_hash:
        raise ValueError("cached model differs from retained registry pin")
    args.output_directory.mkdir()
    report = {"scope":"source detector slice/box/block/color parity; heuristic lines excluded",
              "binary_sha256":sha(args.binary), "model_sha256":sha(args.model),
              "ort_dll_sha256":sha(args.ort_dll), "cases":[], "passed":False}
    slicer = ImageSlicer()
    engine = RTDetrV2ONNXDetection()
    try:
        for name, image, fixture in geometry_cases():
            case = args.output_directory / name; case.mkdir()
            texts = np.asarray(fixture["texts"]); bubbles = np.asarray(fixture["bubbles"])
            expected = {"blocks":neutral(engine.create_text_blocks(image,texts,bubbles)),
                        "slice_ranges":ranges(image,slicer),
                        "raw_slices":[{"merged_texts":slicer.merge_overlapping_boxes(texts,image_height=image.shape[0])[0].tolist(),
                                       "merged_bubbles":slicer.merge_overlapping_boxes(bubbles,image_height=image.shape[0])[0].tolist()}]}
            actual = run_native(args,case,image,fixture)
            (case/"expected.json").write_text(json.dumps(expected), encoding="utf-8")
            row={"case":name,"passed":expected==actual}; report["cases"].append(row)
            if not row["passed"]: raise AssertionError(f"exact geometry/color differs: {name}")
        if not args.geometry_only:
            import onnxruntime as ort
            for width,height in [(101,353),(101,354),(103,821),(49,197)]:
                name=f"model-{width}x{height}"; case=args.output_directory/name; case.mkdir()
                source=Image.new("RGB",(width,height),"white"); draw=ImageDraw.Draw(source)
                for top in range(15,height-30,75):
                    draw.ellipse((3,top,width-4,top+60),outline="black",width=2)
                    draw.text((12,top+18),"HELLO!",fill="black")
                image=np.asarray(source).copy()
                engine.session=ort.InferenceSession(str(args.model),sess_options=_make_rtdetr_session_options(),providers=["CPUExecutionProvider"])
                raw = []
                single = engine._detect_single_image
                def capture(page):
                    bubbles,texts=single(page)
                    raw.append({"bubble_boxes":bubbles.tolist(),"text_boxes":texts.tolist()})
                    return bubbles,texts
                engine._detect_single_image=capture
                blocks=engine.detect(image)
                del engine._detect_single_image
                engine.session=None; gc.collect()
                expected={"blocks":neutral(blocks),"slice_ranges":ranges(image,slicer),
                          "raw_slices":raw[1:] if slicer.should_slice(image) else raw}
                (case/"expected.json").write_text(json.dumps(expected),encoding="utf-8")
                actual=run_native(args,case,image,None)
                row={"case":name,"passed":expected==actual,"source_model_calls":len(raw),"block_count":len(blocks)}
                report["cases"].append(row)
                if not row["passed"]: raise AssertionError(f"exact actual detector differs: {name}")
        report["passed"]=all(row["passed"] for row in report["cases"])
    except Exception:
        report["failure"]=traceback.format_exc()
        raise
    finally:
        (args.output_directory/"report.json").write_text(json.dumps(report,indent=2),encoding="utf-8")
    print(json.dumps({"passed":report["passed"],"cases":len(report["cases"])}))


if __name__ == "__main__": main()
