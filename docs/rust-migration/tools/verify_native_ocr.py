"""Offline development oracle for native Manga and retained Paddle rectangle-line OCR."""
import argparse
import hashlib
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def compare(expected: list[dict], actual: dict, output: Path) -> dict:
    import numpy as np
    if len(actual["blocks"]) != len(expected):
        raise AssertionError("block count mismatch")
    for reference, native in zip(expected, actual["blocks"]):
        for key in ("block_id", "xyxy", "valid_crop", "text", "token_ids", "ended"):
            if reference[key] != native[key]:
                raise AssertionError(f"{key} mismatch for block {reference['block_id']}")
        if reference["valid_crop"]:
            data = np.fromfile(output / native["preprocessing_file"], dtype="<f4")
            if not np.array_equal(data, reference["preprocessing"].reshape(-1)):
                raise AssertionError(f"preprocessing mismatch for block {reference['block_id']}")
    return {"blocks": len(expected), "valid_crops": sum(b["valid_crop"] for b in expected),
            "exact_preprocessing_tokens_text_geometry_ids": True,
            "text_sha256": hashlib.sha256(json.dumps([b["text"] for b in expected], ensure_ascii=False).encode()).hexdigest()}


def local_engine():
    import numpy as np
    from modules.utils.download import ModelDownloader, ModelID
    from modules.ocr.manga_ocr.mobile import onnx_engine as mobile
    spec = ModelDownloader.registry[ModelID.MANGA_OCR_MOBILE_ONNX]
    directory = Path(spec.save_dir)
    artifacts = {}
    for name, expected in zip(spec.files, spec.sha256):
        path = directory / name
        if not path.is_file():
            raise FileNotFoundError(f"missing preexisting Manga artifact: {name}")
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        if digest != expected:
            raise AssertionError(f"Manga artifact hash mismatch: {name}")
        artifacts[name] = {"sha256": digest, "bytes": path.stat().st_size}
    # Construct the unchanged implementation without any ModelDownloader.get call.
    def prohibited(*args, **kwargs):
        raise AssertionError("development oracle prohibits downloader calls")
    ModelDownloader.get = prohibited
    ModelDownloader.ensure = prohibited
    model = mobile.MangaOCRMobileONNX.__new__(mobile.MangaOCRMobileONNX)
    model.encoder = mobile._create_session(str(directory / "encoder.onnx"))
    model.decoder_init = mobile._create_session(str(directory / "decoder_init.onnx"))
    model.decoder_step = mobile._create_session(str(directory / "decoder_step.onnx"))
    model.vocab = model._load_vocab(str(directory / "vocab.txt"))
    model.vocab_size = len(model.vocab)
    model.encoder_input = model.encoder.get_inputs()[0].name
    model.decoder_init_inputs = [v.name for v in model.decoder_init.get_inputs()]
    model.decoder_step_inputs = [v.name for v in model.decoder_step.get_inputs()]
    model.image_buffer = np.empty((1, 3, 224, 224), dtype=np.float32)
    model.token_buffer = np.empty((1, 1), dtype=np.int64)
    model.position_buffer = np.empty((1, 1), dtype=np.int64)
    model.self_k_cache = np.zeros((4, 1, 4, 256, 64), dtype=np.float32)
    model.self_v_cache = np.zeros_like(model.self_k_cache)
    return model, directory, artifacts


def python_blocks(model, rgb, blocks):
    import numpy as np
    expected = []
    for block in blocks:
        x1, y1, x2, y2 = block["xyxy"]
        valid = 0 <= x1 < x2 <= rgb.shape[1] and 0 <= y1 < y2 <= rgb.shape[0]
        result = {**block, "valid_crop": valid, "text": "", "token_ids": [], "ended": False}
        if valid:
            trace = []
            original = np.argmax
            def observed(*args, **kwargs):
                value = original(*args, **kwargs)
                trace.append(int(value))
                return value
            try:
                np.argmax = observed
                result["text"] = model.process_single(rgb[y1:y2, x1:x2])
            finally:
                np.argmax = original
            result["token_ids"] = [2] + [v for v in trace if v != 3]
            result["ended"] = trace[-1] == 3
            result["preprocessing"] = model.image_buffer.copy()
        expected.append(result)
    return expected


def cases():
    import numpy as np
    from PIL import Image, ImageDraw, ImageFont
    font = ImageFont.truetype("C:/Windows/Fonts/msgothic.ttc", 34)
    for name, size, text in [("japanese-wide", (377, 91), "こんにちは、世界！"),
                             ("japanese-tall", (93, 379), "日本語"),
                             ("ascii-colored", (319, 97), "Ab12 Test"),
                             ("blank-small", (1, 2), "")]:
        image = Image.new("RGB", size, "white")
        if name == "japanese-tall":
            for index, char in enumerate(text):
                ImageDraw.Draw(image).text((15, 10 + 45 * index), char, font=font, fill=(13, 55, 127))
        elif text:
            ImageDraw.Draw(image).text((5, 8), text, font=font, fill=(13, 55, 127))
        rgb = np.asarray(image)
        width, height = size
        blocks = [{"block_id": f"{name}-main", "xyxy": [0, 0, width, height]},
                  {"block_id": f"{name}-invalid", "xyxy": [-1, 0, width, height]}]
        yield name, rgb, blocks
    # Independent contrast pattern exercises two-pass interpolation and channel ordering.
    y, x = np.indices((173, 281))
    rgb = np.stack([(x % 2) * 255, (y % 2) * 255, ((x + y) % 3) * 127], axis=-1).astype(np.uint8)
    yield "contrast", rgb, [{"block_id": "contrast", "xyxy": [2, 3, 279, 171]}]


def compare_paddle(expected, actual, output):
    import numpy as np
    if actual["engine"] != expected["engine"] or len(actual["blocks"]) != len(expected["blocks"]):
        raise AssertionError("Paddle route/block count mismatch")
    for reference, native in zip(expected["blocks"], actual["blocks"]):
        for key in ("block_id", "xyxy", "text", "texts", "skipped_small_texts"):
            if reference[key] != native[key]:
                raise AssertionError(f"Paddle {key} mismatch")
        if len(reference["lines"]) != len(native["lines"]):
            raise AssertionError("Paddle valid line count mismatch")
        for ref_line, native_line in zip(reference["lines"], native["lines"]):
            for key in ("line_index", "line", "clipped_xyxy", "rotated", "target_width", "text", "confidence", "logits_shape"):
                if ref_line[key] != native_line[key]:
                    raise AssertionError(f"Paddle line {key} mismatch: {ref_line[key]!r} != {native_line[key]!r}")
            for key, file_key in (("preprocessing", "preprocessing_file"), ("logits", "logits_file")):
                native_data = np.fromfile(output / native_line[file_key], dtype="<f4")
                if not np.array_equal(native_data, ref_line[key].reshape(-1)):
                    delta = np.max(np.abs(native_data - ref_line[key].reshape(-1)))
                    raise AssertionError(f"Paddle {key} mismatch; max_abs={delta}")
    return {"blocks": len(expected["blocks"]), "valid_lines": sum(len(b["lines"]) for b in expected["blocks"]),
            "exact_preprocessing_logits_text_confidence_geometry_ids": True,
            "text_sha256": hashlib.sha256(json.dumps([b["text"] for b in expected["blocks"]], ensure_ascii=False).encode()).hexdigest()}


def paddle_reference(engine_name, rgb, blocks):
    import numpy as np
    from modules.utils.download import ModelDownloader, ModelID
    from modules.ocr.ppocr.engine import (PPOCRv5Engine, _make_ppocr_session_options, _crop_line,
                                        _should_rotate_line_crops, _rec_target_width)
    from modules.ocr.ppocr.preprocessing import rec_resize_norm
    from modules.ocr.ppocr.postprocessing import CTCLabelDecoder
    from modules.utils.textblock import TextBlock
    import onnxruntime as ort
    route = engine_name.removeprefix("paddle-")
    ids = {"ja": ModelID.PPOCR_V6_REC_SMALL, "ch": ModelID.PPOCR_V6_REC_SMALL,
           "en": ModelID.PPOCR_V5_REC_EN_MOBILE, "ko": ModelID.PPOCR_V5_REC_KOREAN_MOBILE,
           "latin": ModelID.PPOCR_V5_REC_LATIN_MOBILE, "ru": ModelID.PPOCR_V5_REC_ESLAV_MOBILE}
    spec = ModelDownloader.registry[ids[route]]
    paths = [Path(spec.save_dir) / name for name in spec.files]
    for path, digest in zip(paths, spec.sha256):
        if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
            raise AssertionError(f"missing/unpinned local Paddle artifact: {path.name}")
    engine = PPOCRv5Engine()
    engine.rec_sess = ort.InferenceSession(str(next(p for p in paths if p.suffix == ".onnx")),
                                         sess_options=_make_ppocr_session_options(3 if route == "latin" else 6 if route == "ko" else 4),
                                         providers=["CPUExecutionProvider"])
    engine.decoder = CTCLabelDecoder(dict_path=str(next(p for p in paths if p.suffix == ".txt")))
    engine.use_text_lines = True
    references = []
    python_blocks = []
    crops = []
    all_line_refs = []
    for block in blocks:
        python_block = TextBlock(text_bbox=np.asarray(block["xyxy"]), lines=block.get("lines"),
                                 source_lang=block.get("source_lang", ""), script=block.get("script", ""),
                                 direction=block.get("direction", ""))
        python_blocks.append(python_block)
        rotate = _should_rotate_line_crops(python_block)
        lines = python_block.lines or [block["xyxy"]]
        if python_block.direction.strip().lower() == "vertical" and not rotate:
            lines = [block["xyxy"]]
        line_refs = []
        for index, line in enumerate(lines):
            crop = _crop_line(rgb, line, rotate)
            if crop is None or crop.size == 0:
                continue
            coordinates = [int(round(float(v))) for v in line]
            clipped = [max(0, min(rgb.shape[1 if i % 2 == 0 else 0], v)) for i, v in enumerate(coordinates)]
            target = _rec_target_width(crop)
            tensor = rec_resize_norm(crop, max_wh_ratio=target / 48)
            line_ref = {"line_index": index, "line": line, "clipped_xyxy": clipped, "rotated": rotate,
                        "target_width": tensor.shape[-1], "preprocessing": tensor}
            line_refs.append(line_ref)
            all_line_refs.append(line_ref)
            crops.append(crop)
        references.append({"block_id": block["block_id"], "xyxy": block["xyxy"], "lines": line_refs})
    # Replay actual width-bucket batches for independent raw-logit evidence.
    buckets = {}
    for index, crop in enumerate(crops):
        buckets.setdefault(_rec_target_width(crop), []).append(index)
    for target, indices in buckets.items():
        tensor = np.stack([all_line_refs[i]["preprocessing"] for i in indices])
        logits = engine.rec_sess.run(None, {engine.rec_sess.get_inputs()[0].name: tensor})[0]
        if logits.shape[1] > logits.shape[2]:
            logits = np.transpose(logits, (0, 2, 1))
        texts, confidence = engine.decoder(logits, prob_threshold=0.0)
        for item, index in enumerate(indices):
            all_line_refs[index].update(logits=logits[item], logits_shape=list(logits[item].shape),
                                        text=texts[item], confidence=float(confidence[item]))
    engine.process_image(rgb, python_blocks)
    for reference, block in zip(references, python_blocks):
        reference.update(text=block.text, texts=block.texts, skipped_small_texts=block.skipped_small_texts)
    artifacts = {path.name: {"sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "bytes": path.stat().st_size}
                 for path in paths}
    return {"engine": engine_name, "blocks": references, "artifacts": artifacts}, Path(spec.save_dir).parent


def paddle_cases():
    import numpy as np
    from PIL import Image, ImageDraw, ImageFont
    samples = [("ja", "日本語テスト", "msgothic.ttc", "ja"), ("ch", "中文测试文本", "msyh.ttc", "zh"),
               ("ko", "한국어 테스트", "malgun.ttf", "ko"), ("latin", "Translation café", "arial.ttf", "fr"),
               ("ru", "Привет мир", "arial.ttf", "ru"), ("en", "Translation test", "arial.ttf", "en")]
    for route, text, font, lang in samples:
        font_path = Path("C:/Windows/Fonts") / font
        # Missing fonts are corpus errors, never silent language substitutions.
        face = ImageFont.truetype(str(font_path), 28)
        small = ImageFont.truetype(str(font_path), 12)
        image = Image.new("RGB", (350, 190), "white")
        draw = ImageDraw.Draw(image)
        draw.text((7, 10), text, font=face, fill=(17, 41, 83))
        draw.text((7, 92), text[:4], font=small, fill=(83, 17, 41))
        blocks = [{"block_id": f"{route}-lines", "xyxy": [0, 0, 350, 150],
                   "lines": [[-0.5, 0.5, 330.5, 70.5], [0, 88, 120, 112], [4, 4, 4, 8]], "source_lang": lang},
                  {"block_id": f"{route}-invalid", "xyxy": [400, 0, 420, 20],
                   "lines": [[400, 0, 420, 20]], "source_lang": lang}]
        yield f"paddle-{route}-lines", f"paddle-{route}", np.asarray(image), blocks
        # Vertical orientation uses the block aspect ratio, not each individual line.
        vertical = image.transpose(Image.Transpose.ROTATE_270)
        width, height = vertical.size
        blocks = [{"block_id": f"{route}-vertical", "xyxy": [0, 0, width, height],
                   "lines": [[0, 0, width, height]], "direction": "vertical", "source_lang": lang}]
        yield f"paddle-{route}-vertical", f"paddle-{route}", np.asarray(vertical), blocks
        y, x = np.indices((89, 511))
        contrast = np.stack([(x % 2) * 255, (y % 3) * 127, ((x + y) % 2) * 255], axis=-1).astype(np.uint8)
        blocks = [{"block_id": f"{route}-widths", "xyxy": [0, 0, 511, 89], "source_lang": lang,
                   "lines": [[0, 0, 511, 60], [0, 61, 510, 89]]}]
        yield f"paddle-{route}-widths", f"paddle-{route}", contrast, blocks


def verify_paddle(binary, dll, output, image_paths):
    import numpy as np
    import onnxruntime as ort
    from PIL import Image
    corpus = list(paddle_cases())
    for index, path in enumerate(image_paths[:1]):
        with Image.open(path) as image:
            rgb = np.asarray(image.convert("RGB").crop((0, 0, min(400, image.width), min(240, image.height))))
        h, w = rgb.shape[:2]
        for route, lang in (("ja", "ja"), ("ch", "zh"), ("ko", "ko"), ("latin", "fr"), ("ru", "ru"), ("en", "en")):
            blocks = [{"block_id": f"{route}-natural-{index}", "xyxy": [0, 0, w, h], "source_lang": lang,
                       "lines": [[0, 0, w, h]]}]
            corpus.append((f"paddle-{route}-natural-{index}", f"paddle-{route}", rgb, blocks))
    report = []
    for name, engine, rgb, blocks in corpus:
        expected, models = paddle_reference(engine, rgb, blocks)
        case = output / name
        case.mkdir()
        (case / "image.rgb").write_bytes(rgb.tobytes())
        (case / "request.json").write_text(json.dumps({"engine": engine, "width": rgb.shape[1], "height": rgb.shape[0],
                                                      "rgb_file": "image.rgb", "blocks": blocks}), encoding="utf-8")
        completed = subprocess.run([str(binary), str(dll), str(models), str(case / "request.json"), str(case / "native")],
                                   capture_output=True, text=True, timeout=135, check=False)
        if completed.returncode:
            raise AssertionError(f"native Paddle failed for {name}: {completed.stderr}")
        actual = json.loads((case / "native/result.json").read_text(encoding="utf-8"))
        if actual["runtime_info"] != ort.get_build_info():
            raise AssertionError("Paddle native runtime build mismatch")
        summary = compare_paddle(expected, actual, case / "native")
        summary.update(case=name, inference_ms=actual["inference_ms"], rgb_sha256=hashlib.sha256(rgb.tobytes()).hexdigest())
        if name.endswith("-lines"):
            summary["artifacts"] = expected["artifacts"]
        report.append(summary)
    return report


def verify_paddle_errors(binary, dll, output):
    """Exercise actual native diagnostics; do not replace inference with fake models."""
    from modules.utils.download import ModelDownloader, ModelID
    models = Path(ModelDownloader.registry[ModelID.PPOCR_V6_REC_SMALL].save_dir).parent
    report = []
    base = {"engine": "paddle-ja", "width": 320, "height": 48, "rgb_file": "image.rgb",
            "blocks": [{"block_id": "error-id", "xyxy": [0, 0, 320, 48], "lines": [[0, 0, 320, 48]]}]}
    variants = [
        ("no-lines", {"lines": None}, "DB detection/contour/unclip/reading-order", models),
        ("quad", {"lines": [[[0, 0], [320, 0], [320, 48], [0, 48]]]}, "quadrilateral perspective crop", models),
        ("too-wide", {"lines": [[0, 0, 320, 1]]}, "width exceeds 2048", models),
        ("too-many", {"lines": [[0, 0, 320, 48]] * 129}, "line count exceeds 128", models),
        # The pinned graphs emit width/8 frames; four lines fit, 24 exceed the unchanged64MiB cap.
        ("bucket-budget", {"lines": [[0, 0, 320, 48]] * 24}, "conservative output allocation guard", models),
        ("missing-artifact", {}, "missing local Paddle artifact", output / "absent-model-root"),
    ]
    for name, changes, message, root in variants:
        case = output / ("error-" + name)
        case.mkdir()
        request = {**base, "blocks": [{**base["blocks"][0], **changes}]}
        (case / "image.rgb").write_bytes(bytes([255]) * (320 * 48 * 3))
        (case / "request.json").write_text(json.dumps(request), encoding="utf-8")
        completed = subprocess.run([str(binary), str(dll), str(root), str(case / "request.json"), str(case / "native")],
                                   capture_output=True, text=True, timeout=135, check=False)
        if completed.returncode == 0 or message not in completed.stderr or (case / "native/result.json").exists():
            raise AssertionError(f"native diagnostic {name} did not fail safely: {completed.stderr}")
        report.append({"case": name, "returncode": completed.returncode,
                       "stderr": completed.stderr.strip(), "published_result": False})
    return report


def main():
    import numpy as np
    import onnxruntime as ort
    from PIL import Image
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--image", type=Path, action="append", default=[])
    parser.add_argument("--paddle", action="store_true", help="also verify all six retained Paddle rectangle-line routes")
    args = parser.parse_args()
    output = args.output_directory.resolve()
    if output == ROOT / "build" or not output.is_relative_to(ROOT / "build"):
        raise ValueError("output must be a new directory under ignored build/")
    output.mkdir()
    binary = args.binary.resolve(strict=True)
    model, models, artifacts = local_engine()
    dll = Path(ort.__file__).parent / "capi" / "onnxruntime.dll"
    report = {"artifacts": artifacts, "runtime_info": ort.get_build_info(), "cases": []}
    corpus = list(cases())
    for index, image_path in enumerate(args.image):
        with Image.open(image_path) as image:
            rgb = np.asarray(image.convert("RGB").crop((0, 0, min(400, image.width), min(600, image.height))))
        h, w = rgb.shape[:2]
        corpus.append((f"natural-{index}", rgb, [{"block_id": f"natural-{index}", "xyxy": [0, 0, w, h]}]))
    for name, rgb, blocks in corpus:
        case = output / name
        case.mkdir()
        (case / "image.rgb").write_bytes(rgb.tobytes())
        request = {"width": rgb.shape[1], "height": rgb.shape[0], "rgb_file": "image.rgb", "blocks": blocks}
        (case / "request.json").write_text(json.dumps(request), encoding="utf-8")
        expected = python_blocks(model, rgb, blocks)
        subprocess.run([str(binary), str(dll), str(models), str(case / "request.json"), str(case / "native")],
                       capture_output=True, check=True, timeout=135)
        actual = json.loads((case / "native/result.json").read_text(encoding="utf-8"))
        if actual["runtime_info"] != report["runtime_info"]:
            raise AssertionError("native runtime build mismatch")
        summary = compare(expected, actual, case / "native")
        summary.update(case=name, rgb_sha256=hashlib.sha256(rgb.tobytes()).hexdigest(), inference_ms=actual["inference_ms"])
        report["cases"].append(summary)
        (case / "python-result.json").write_text(json.dumps([{k:v for k,v in b.items() if k != "preprocessing"} for b in expected], ensure_ascii=False, indent=2), encoding="utf-8")
    if args.paddle:
        report["paddle_cases"] = verify_paddle(binary, dll, output, args.image)
        report["paddle_errors"] = verify_paddle_errors(binary, dll, output)
    (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
