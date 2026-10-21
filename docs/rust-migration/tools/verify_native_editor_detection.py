"""Independent saved-data/source-codec check of the hidden native detection flow."""
import argparse
import copy
from contextlib import closing, contextmanager
import hashlib
import json
import os
import sqlite3
from pathlib import Path
import sys
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import snapshot, unpack, to_sqlite, cleanup_sqlite_copy
from app.projects.parsers import ProjectDecoder
from app.projects.session import ProjectSession
from app.projects.project_state_v2 import close_cached_connection
from modules.utils.textblock import TextBlock
from verify_native_export import compare_encoded, source_namer, reference_page


@contextmanager
def sqlite_copy(path):
    sqlite_path, temp_dir = to_sqlite(path)
    try:
        yield sqlite_path
    finally:
        cleanup_sqlite_copy(temp_dir)


def local_oneocr_engine():
    from modules.ocr.oneocr_engine import WindowsOneOCREngine
    from modules.ocr.oneocr_runtime import (
        REQUIRED_FILES, active_runtime_dir, discover_snipping_tool, runtime_root,
    )
    runtime = active_runtime_dir()
    assert runtime is not None, "OneOCR oracle requires an existing local cache"
    runtime = runtime.resolve(strict=True)
    assert runtime.parent == runtime_root().resolve(), "OneOCR cache escapes its runtime root"
    package, version, _ = discover_snipping_tool()
    assert runtime.name == version, "OneOCR cache version differs from signed installed package"
    for name in REQUIRED_FILES:
        with (runtime / name).open("rb") as cached, (package / name).open("rb") as installed:
            assert hashlib.file_digest(cached, "sha256").digest() == hashlib.file_digest(installed, "sha256").digest(), f"OneOCR cache differs from signed package: {name}"
    engine = WindowsOneOCREngine()
    engine.runtime_dir = runtime
    return engine


def verify(output, expected_path, ocr=False, ocr_engine="manga"):
    os.environ.setdefault("QT_QPA_PLATFORM", "windows" if os.name == "nt" else "offscreen")
    from PySide6.QtWidgets import QApplication
    from PySide6.QtGui import QFontDatabase
    app = QApplication.instance() or QApplication([])
    assert QFontDatabase.families(), "Reference Qt has no fonts; use the native Windows platform for this Windows fixture"
    source = output / "imported.mxpr"
    before_hash = hashlib.sha256(source.read_bytes()).hexdigest()
    before, after = snapshot(source), snapshot(output / "edited.mxpr")
    assert before.keys() == after.keys()
    for name in before:
        if name != "page_state":
            assert before[name] == after[name], name
    assert len(before["page_state"]) == len(after["page_state"]) == 1
    assert before["page_state"][0][0] == after["page_state"][0][0]
    original, edited = [unpack(data["page_state"][0][1]) for data in (before, after)]
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    completions = [a["outcome"] for a in result["actions"] if a["action"] == "detection_completed"]
    expected = json.loads(expected_path.read_text(encoding="utf-8"))["blocks"]
    if ocr:
        assert [c["status"] for c in completions] == ["applied"]
        assert [c["count"] for c in completions] == [len(expected)]
        recognized = [a["outcome"] for a in result["actions"] if a["action"] == "ocr_completed"]
        assert [c["status"] for c in recognized[:3]] == ["cancelled", "stale", "applied"]
        assert [c["count"] for c in recognized[:2]] == [0, 0]
        assert 0 < recognized[2]["count"] <= len(expected) + 1
        assert all(c["status"] == "applied" and c["count"] == 0 for c in recognized[3:])
    else:
        assert [c["status"] for c in completions] == ["applied", "applied", "cancelled", "stale"]
        assert [c["count"] for c in completions] == [len(expected), 0, 0, 0]
    decoded = msgpack.unpackb(after["page_state"][0][1], raw=False, object_hook=ProjectDecoder().decode)
    blocks = decoded["image_state"]["blk_list"]
    assert len(blocks) == len(expected) + 1
    ids = [block.object_id for block in blocks]
    assert len(set(ids)) == len(ids) and all(len(i) == 32 and int(i, 16) >= 0 for i in ids)
    for block, reference in zip(blocks, expected):
        assert isinstance(block, TextBlock)
        assert block.xyxy.dtype == np.int32 and block.xyxy.tolist() == reference["xyxy"]
        assert block.bubble_xyxy == reference["bubble_xyxy"]
        assert block.text_class == reference["text_class"]
        assert list(block.font_color) == reference["font_color"]
        assert block.translation == ""
        if not ocr:
            assert block.text == ""
        if not ocr or ocr_engine == "manga":
            assert block.texts == [] and block.skipped_small_texts == []
        assert block.story_generated_translation is None and block.story_previous_translation is None
        assert block.source_lang == original["image_state"]["source_lang"] and block.target_lang == original["image_state"]["target_lang"]
    items = decoded["image_state"]["viewer_state"]["text_items_state"]
    assert len(items) == 1 and items[0]["object_id"] == ids[-1]
    assert QFontDatabase.hasFamily(items[0]["font_family"]), "Reference is missing the saved font family"
    content=next((a for a in result["actions"] if a["action"]=="edit" and "plain_text" in a),None)
    expected_manual=content["plain_text"] if content else ""
    if content:
        assert expected_manual == "ทดสอบ IME"
        from PySide6.QtGui import QTextDocument
        text=QTextDocument()
        text.setHtml(items[0]["text"])
        assert text.toPlainText()==expected_manual
    assert blocks[-1].text_class == "" and blocks[-1].translation == expected_manual
    if ocr and ocr_engine == "oneocr":
        assert all(block.texts == block.text.splitlines() for block in blocks), "OneOCR line metadata differs from source text"
        assert all(block.skipped_small_texts == [] for block in blocks), "OneOCR changed fresh-block skipped metadata"
    unrelated = copy.deepcopy(edited)
    unrelated["image_state"]["blk_list"] = []
    unrelated["image_state"]["viewer_state"]["text_items_state"] = []
    assert unrelated == original, "unrelated saved page state changed"
    with sqlite_copy(output / "edited.mxpr") as sqlite_path:
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            assert len(session.pages[0].blk_list) == len(blocks)
            assert [b.object_id for b in session.pages[0].blk_list] == ids
        finally:
            close_cached_connection()
    fixture = Path(next(a for a in result["actions"] if a["action"] == "import")["images"][0])
    if ocr:
        with Image.open(fixture) as image:
            rgb = np.asarray(image.convert("RGB"))
        candidates = copy.deepcopy(blocks)
        for block in candidates:
            block.text = ""
            if ocr_engine == "oneocr":
                block.texts = []
                block.skipped_small_texts = []
        if ocr_engine == "manga":
            from verify_native_ocr import local_engine
            from modules.ocr.manga_ocr.mobile.onnx_engine import MangaOCRMobileONNXEngine
            model, _, _ = local_engine()
            engine = MangaOCRMobileONNXEngine()
            engine.model = model
        elif ocr_engine == "oneocr":
            engine = local_oneocr_engine()
        else:
            import onnxruntime as ort
            from modules.utils.download import ModelDownloader, ModelID
            from modules.ocr.ppocr.engine import PPOCRv5Engine, _make_ppocr_session_options
            from modules.ocr.ppocr.postprocessing import CTCLabelDecoder
            def forbidden(*args, **kwargs):
                raise AssertionError("development oracle prohibits model downloads")
            ModelDownloader.get = ModelDownloader.ensure = ModelDownloader.file_path_map = forbidden
            def artifacts(model_id):
                spec = ModelDownloader.registry[model_id]
                paths = [Path(spec.save_dir) / name for name in spec.files]
                for path, digest in zip(paths, spec.sha256):
                    assert path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == digest, "missing/unpinned cached Paddle artifact"
                return paths
            paths = artifacts(ModelID.PPOCR_V5_REC_EN_MOBILE)
            detector = artifacts(ModelID.PPOCR_V5_DET_MOBILE)[0]
            engine = PPOCRv5Engine()
            engine.rec_sess = ort.InferenceSession(str(next(p for p in paths if p.suffix == ".onnx")), sess_options=_make_ppocr_session_options(4), providers=["CPUExecutionProvider"])
            engine.decoder = CTCLabelDecoder(dict_path=str(next(p for p in paths if p.suffix == ".txt")))
            options = ort.SessionOptions()
            options.log_severity_level = 3
            engine.det_sess = ort.InferenceSession(str(detector), sess_options=options, providers=["CPUExecutionProvider"])
        reference = engine.process_image(rgb, candidates)
        assert [b.text for b in blocks] == [b.text for b in reference], "actual source OCR differs"
        assert [b.texts for b in blocks] == [b.texts for b in reference]
        assert [b.skipped_small_texts for b in blocks] == [b.skipped_small_texts for b in reference]
        admissions = [a["indices"] for a in result["actions"] if a["action"] == "ocr_started"]
        assert admissions[:3] == [list(range(len(expected))), list(range(len(expected))), list(range(len(blocks)))]
        pending = [i for i, b in enumerate(blocks) if not b.text.strip()]
        assert admissions[3:] == ([pending] if pending else []), "repeat OCR included existing source text"
    with sqlite_copy(output / "edited.mxpr") as sqlite_path:
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri()+"?mode=ro",uri=True)) as connection:
            raw,_=reference_page(connection,unpack(after["project_manifest"][0][1]),0,output)
    with Image.open(output / "edited.png") as exported:
        assert np.array_equal(raw,np.asarray(exported.convert("RGB"))), "saved source compositor differs or transient overlays leaked into export"
    with zipfile.ZipFile(output / "selected.zip") as archive:
        name=source_namer()(1,str(fixture))
        assert archive.namelist() == [name] and archive.testzip() is None
        assert archive.infolist()[0].compress_type == zipfile.ZIP_STORED
        member=output / ("independent-zip-"+name)
        member.write_bytes(archive.read(name))
        compare_encoded(member,output / ("independent-reference-"+name),raw,Path(name).suffix[1:])
    assert hashlib.sha256(source.read_bytes()).hexdigest() == before_hash
    report = dict(four_actual_ui_job_outcomes=True, independent_detector_geometry_and_colour_exact=True,
                  source_codec_int32_and_stable_ids=True, manual_item_retained_after_stale=True,
                  unknown_page_fields_and_tables_assets_exact=True, python_session_reopen=True,
                  overlays_absent_from_export=True, one_selected_zip_image_exact=True,
                  imported_source_unchanged=True)
    report["reference_environment"] = dict(platform=app.platformName(),font_families=len(QFontDatabase.families()),saved_font=items[0]["font_family"])
    if ocr:
        report["source_ocr_engine_exact"] = True
        report["ocr_engine"] = ocr_engine
    (output / "independent-data.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--expected", type=Path, required=True)
    parser.add_argument("--ocr", action="store_true", help="also verify source OCR, cancellation and stale-result flow")
    parser.add_argument("--ocr-engine", choices=("manga", "paddle-en", "oneocr"), default="manga")
    args = parser.parse_args()
    print(json.dumps(verify(args.output, args.expected, args.ocr, args.ocr_engine)))
