"""Prepare synthetic mxpr, then independently verify real native UI clean output.

Preparation runs only the supplied native Qt import CLI; verification runs the
retained Python pipeline with a hash-checked local ONNX model, never a downloader.
The native app itself must be run separately by the operator.
"""
import argparse
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
from types import SimpleNamespace
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, snapshot, unpack


def build_directory(path, new=False):
    path = path.resolve()
    assert path != ROOT / "build" and path.is_relative_to(ROOT / "build"), "outputs must be under ignored build/"
    if new:
        path.mkdir(parents=True, exist_ok=False)
    return path


def qt_app():
    os.environ.setdefault("QT_QPA_PLATFORM", "windows" if os.name == "nt" else "offscreen")
    from PySide6.QtWidgets import QApplication
    from PySide6.QtGui import QFontDatabase
    application = QApplication.instance() or QApplication([])
    assert QFontDatabase.hasFamily("Tahoma"), "fixture requires the retained Windows Tahoma font"
    return application


def prepare(output, qt_binary):
    from app.projects.parsers import ProjectEncoder
    from modules.utils.textblock import TextBlock
    from verify_native_pipeline_masks import fixtures
    application = qt_app()
    output = build_directory(output, new=True)
    image = np.full((400, 500, 3), 255, np.uint8)
    blocks = []
    cases = {name: (rgb, data) for name, rgb, data, *_ in fixtures() if name in ("bubble", "nonuniform-reject")}
    for index, (name, dx, dy) in enumerate((("bubble", 25, 35), ("nonuniform-reject", 345, 255))):
        rgb, data = cases[name]
        rgb = rgb.copy()
        if name == "nonuniform-reject":
            yy, xx = np.indices(rgb.shape[:2])
            background = rgb[:, :, 0] > 200
            noisy = np.stack(((xx*17+yy*23)%180+60, (xx*31+yy*7)%180+60, (xx*11+yy*29)%180+60), axis=2).astype(np.uint8)
            rgb[background] = noisy[background]
        image[dy:dy+rgb.shape[0], dx:dx+rgb.shape[1]] = rgb
        b = data[0]
        offset = np.array([dx, dy, dx, dy], np.int32)
        block = TextBlock(text_bbox=np.array(b["xyxy"], np.int32)+offset,
                          bubble_bbox=(np.array(b["bubble_xyxy"], np.int32)+offset).tolist(),
                          text_class=b["text_class"], text="synthetic source", translation="คำแปล",
                          object_id=f"{index+1:032x}", font_color=b["font_color"], source_lang="Japanese", target_lang="Thai")
        block.owner_unknown = {"preserve": b"manual-region"}
        blocks.append(block)
    for index, (source, translation, y) in enumerate((("punctuation source", "...!?", 40), ("", "คำแปล", 145))):
        image[y:y+28, 205:225] = 0
        blocks.append(TextBlock(text_bbox=np.array([200, y-3, 230, y+32], np.int32), text_class="text_free",
                                text=source, translation=translation, object_id=f"{index+3:032x}",
                                source_lang="Japanese", target_lang="Thai", font_color=(0, 0, 0)))
    png = output / "synthetic.png"
    from modules.utils.image_utils import generate_mask
    from pipeline.inpainting import InpaintingHandler
    _, residual, fast_count = InpaintingHandler(None)._apply_fast_bubble_cleanup(image, generate_mask(image, blocks[:2], 5), blocks[:2])
    assert fast_count == 1 and np.any(residual), "fixture must exercise both fast cleanup and residual model inference"
    Image.fromarray(image).save(png)
    source = output / "source.mxpr"
    subprocess.run([str(qt_binary.resolve()), "--import", str(source), "Japanese", "Thai", str(png)],
                   check=True, timeout=180, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    old_stream = io.BytesIO()
    Image.new("RGB", (3, 3), (70, 110, 140)).save(old_stream, format="PNG")
    old_bytes = old_stream.getvalue()
    old_hash = hashlib.sha256(old_bytes).hexdigest()
    item = dict(text='<p><span style="font-family:Tahoma; font-size:18pt; font-weight:700;">คำแปลเดิม</span></p>',
                object_id=blocks[0].object_id, font_family="Tahoma", font_size=18.0,
                text_color="#ff17253a", alignment=4, line_spacing=1.2, emotion="normal", font_manual=True,
                outline_color=None, outline_width=1.0, outline=False, bold=True, italic=False, underline=False,
                direction=0, position=(45.0, 58.0), rotation=4.0, scale=1.0, z_value=3.0,
                transform_origin=(25.0, 15.0), width=100.0, height=None, vertical=False,
                layout_overflow=False, selection_outlines=[], owner_unknown={"retain": "manual-style"})
    with sqlite3.connect(source) as connection:
        key, payload = connection.execute("SELECT page_path,row_blob FROM page_state").fetchone()
        row = unpack(payload)
        row["patches"] = [dict(bbox=[57, 66, 3, 3], png_hash=old_hash, hash="owner-patch", owner_unknown=b"retain")]
        row["owner_unknown"] = msgpack.ExtType(21, b"preserve-page")
        row["image_state"]["blk_list"] = blocks
        row["image_state"]["viewer_state"]["text_items_state"] = [item]
        row["image_state"]["owner_unknown"] = {"retain": b"image-state"}
        payload = msgpack.packb(row, default=ProjectEncoder().encode, use_bin_type=True, strict_types=True)
        connection.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (payload, key))
        connection.execute("INSERT INTO blobs VALUES(?, 'patch', '.png', ?, ?)", (old_hash, len(old_bytes), old_bytes))
        connection.execute("CREATE TABLE owner_unknown(identity TEXT, payload BLOB)")
        connection.execute("INSERT INTO owner_unknown VALUES('fixture', ?)", (b"retain-table",))
    report = dict(source_sha256=digest(source), eligible_ids=[b.object_id for b in blocks[:2]],
                  source=str(source), image=str(png), seeded_regions=4, seeded_manual_items=1, seeded_patches=1)
    (output / "fixture.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    assert application is not None
    return report


def source_clean(image, blocks, engine_name, model, output):
    import imkit as imk
    from modules.utils.download import ModelDownloader, ModelID
    def forbidden(*args, **kwargs):
        raise AssertionError("editor clean oracle prohibits model downloads")
    ModelDownloader.get = ModelDownloader.ensure = ModelDownloader.file_path_map = forbidden
    spec = ModelDownloader.registry[ModelID.LAMA_ONNX if engine_name == "lama" else ModelID.AOT_ONNX]
    assert model.is_file() and digest(model) == spec.sha256[0], "missing/unpinned local cleaner"
    from modules.inpainting.lama import LaMa
    from modules.inpainting.aot import AOT, _make_aot_session_options
    from modules.inpainting.schema import Config
    from modules.utils.onnx import make_session
    from modules.utils.image_utils import generate_mask
    from pipeline.inpainting import InpaintingHandler
    from pipeline.inpainting_boxes import merge_overlapping_padded_boxes
    engine = (LaMa if engine_name == "lama" else AOT).__new__(LaMa if engine_name == "lama" else AOT)
    engine.backend, engine.device = "onnx", "cpu"
    kwargs = dict(providers=["CPUExecutionProvider"])
    if engine_name == "aot":
        kwargs["sess_options"] = _make_aot_session_options()
    engine.session = make_session(str(model.resolve()), **kwargs)
    handler = InpaintingHandler.__new__(InpaintingHandler)
    handler.main_page, handler.inpainter_cache = None, engine
    mask = generate_mask(image, blocks, 5)
    assert np.any(mask), "fixture generated no eligible cleaning mask"
    Image.fromarray(mask).save(output / "source-mask.png")
    observed = dict(route="FastFill", inference_bounds=[], full_pixels=0, estimated_patch_cost=0)
    original_fast, original_full, original_patches = handler._apply_fast_bubble_cleanup, handler._inpaint_full_image, handler._inpaint_by_patches
    def fast(*params):
        rgb, residual, count = original_fast(*params)
        observed["cleaned_blocks"] = count
        contours, _ = imk.find_contours(residual)
        if np.any(residual) and not contours:
            observed["route"] = "NoContours"
        if contours:
            boxes = merge_overlapping_padded_boxes([imk.bounding_rect(c) for c in contours], rgb.shape)
            height, width = rgb.shape[:2]
            scale = min(1.0, 960 / max(width, height))
            observed["full_pixels"] = max(1, round(width*scale))*max(1, round(height*scale))
            observed["estimated_patch_cost"] = sum(max(128, int(np.ceil((x2-x1)/8.0)*8))*max(128, int(np.ceil((y2-y1)/8.0)*8)) for x1,y1,x2,y2 in boxes)+(len(boxes)-1)*50000
        return rgb, residual, count
    def full(rgb, residual, config):
        observed.update(route="Full", inference_bounds=[[0, 0, rgb.shape[1], rgb.shape[0]]])
        return original_full(rgb, residual, config)
    def patches(rgb, residual, config):
        contours, _ = imk.find_contours(residual)
        bounds = merge_overlapping_padded_boxes([imk.bounding_rect(c) for c in contours], rgb.shape)
        observed.update(route="Patches", inference_bounds=[list(b) for b in bounds])
        return original_patches(rgb, residual, config)
    handler._apply_fast_bubble_cleanup, handler._inpaint_full_image, handler._inpaint_by_patches = fast, full, patches
    cleaned = imk.convert_scale_abs(handler.inpaint_image(image.copy(), mask.copy(), Config(hd_strategy="Resize", hd_strategy_resize_limit=960), blocks))
    Image.fromarray(cleaned).save(output / "source-clean.png")
    return cleaned, handler._get_regular_patches(mask, cleaned), observed


def verify(source, output, engine, model):
    from app.projects.parsers import ProjectDecoder
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    from app.ui.commands.inpaint import PatchInsertCommand
    from modules.utils.translator_utils import is_renderable_translation
    from verify_native_export import reference_page, source_namer, compare_encoded
    from PySide6.QtGui import QTextDocument
    application = qt_app()
    output = build_directory(output)
    proof = output / "independent-clean"
    proof.mkdir(exist_ok=False)
    source_hash = digest(source)
    before, after = snapshot(source), snapshot(output / "edited.mxpr")
    assert before.keys() == after.keys(), "saved table set changed"
    for name in before:
        if name not in ("page_state", "blobs"):
            assert before[name] == after[name], name
    assert len(before["page_state"]) == len(after["page_state"]) == 1
    key, payload = before["page_state"][0]
    assert after["page_state"][0][0] == key
    original, edited = unpack(payload), unpack(after["page_state"][0][1])
    old_blocks = original["image_state"]["blk_list"]
    old_items = original["image_state"]["viewer_state"]["text_items_state"]
    new_blocks = edited["image_state"]["blk_list"]
    new_items = edited["image_state"]["viewer_state"]["text_items_state"]
    assert len(new_blocks) == len(old_blocks)+1 and new_blocks[:-1] == old_blocks
    assert len(new_items) == len(old_items)+1 and new_items[:-1] == old_items, "manual HTML/styles changed"
    decoded = msgpack.unpackb(after["page_state"][0][1], raw=False, object_hook=ProjectDecoder().decode)
    blocks = decoded["image_state"]["blk_list"]
    manual = blocks[-1]
    assert not manual.text.strip() and manual.translation == "ทดสอบ IME"
    text = QTextDocument()
    text.setHtml(new_items[-1]["text"])
    assert text.toPlainText() == manual.translation and new_items[-1]["object_id"] == manual.object_id
    assert len({b.object_id for b in blocks}) == len(blocks)
    eligible = [b for b in blocks if b.text.strip() and is_renderable_translation(b.translation)]
    original_eligible = [b["data"]["object_id"] for b in old_blocks if b["data"]["text"].strip() and is_renderable_translation(b["data"]["translation"])]
    assert [b.object_id for b in eligible] == original_eligible and manual.object_id not in original_eligible
    assert len(eligible) == 2 and len(old_blocks) == 4, "expected eligible and ineligible fixture regions"
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    outcomes = [a["outcome"] for a in result["actions"] if a["action"] == "clean_completed"]
    assert [a["status"] for a in outcomes] == ["cancelled", "stale", "applied"]
    assert [a["count"] for a in outcomes[:2]] == [0, 0]
    assert result["history"]["undo"] == 3 and result["history"]["redo"] == 0, "Add text + IME edit + one clean expected"
    assert result["save_reopen_pixel_equal"] and result["export_equal"]
    # Use the source's history selection/patch/repair compositor, excluding only rendered text.
    with sqlite3.connect(source.resolve().as_uri()+"?mode=ro", uri=True) as connection:
        memory = sqlite3.connect(":memory:")
        connection.backup(memory)
    underlay_row = copy.deepcopy(original)
    underlay_row["image_state"]["viewer_state"]["text_items_state"] = []
    memory.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (msgpack.packb(underlay_row, use_bin_type=True), key))
    manifest = unpack(before["project_manifest"][0][1])
    try:
        underlay, _ = reference_page(memory, manifest, 0, proof)
    finally:
        memory.close()
    Image.fromarray(underlay).save(proof / "source-underlay.png")
    cleaned, patches, stats = source_clean(underlay, eligible, engine, model, proof)
    assert np.any(cleaned != underlay), "source clean had no effective pixel change"
    actual_stats = [a["stats"] for a in result["actions"] if a["action"] == "clean_stats"]
    assert actual_stats == [stats], "source clean route/cost/inference bounds differ"
    command = PatchInsertCommand(SimpleNamespace(temp_dir=str(proof), image_viewer=SimpleNamespace(_scene=None)), patches, "synthetic.png", display=False)
    expected_patches, expected_blobs, source_png_bytes_equal = [], {}, []
    native_patches = edited["patches"][len(original["patches"]):]
    assert len(native_patches) == len(command.properties_list)
    saved_blobs = {blob[0]: blob for blob in after["blobs"]}
    for prop, native_patch in zip(command.properties_list, native_patches):
        png = Path(prop["png_path"]).read_bytes()
        assert prop["hash"] == hashlib.sha256(png+str(prop["bbox"]).encode("utf-8")).hexdigest()
        native_png = saved_blobs[native_patch["png_hash"]][-1]
        assert np.array_equal(np.array(Image.open(io.BytesIO(native_png)).convert("RGB")), np.array(Image.open(io.BytesIO(png)).convert("RGB"))), "source clean patch pixels differ"
        png_hash = hashlib.sha256(native_png).hexdigest()
        cache_hash = hashlib.sha256(native_png+str(prop["bbox"]).encode("utf-8")).hexdigest()
        expected_patches.append(dict(bbox=prop["bbox"], hash=cache_hash, png_hash=png_hash))
        expected_blobs[png_hash] = (png_hash, "patch", ".png", len(native_png), native_png)
        source_png_bytes_equal.append(native_png == png)
    assert len(expected_patches) == outcomes[-1]["count"] > 0
    assert edited["patches"] == original["patches"]+expected_patches, "source output patch bounds/hash/order differs"
    old_blobs = {b[0]: b for b in before["blobs"]}
    assert {b[0]: b for b in after["blobs"]} == dict(old_blobs, **expected_blobs), "unexpected blob edits"
    unrelated = copy.deepcopy(edited)
    unrelated["patches"] = original["patches"]
    unrelated["image_state"]["blk_list"] = old_blocks
    unrelated["image_state"]["viewer_state"]["text_items_state"] = old_items
    assert unrelated == original, "unrelated/unknown state changed"
    session = ProjectSession()
    try:
        session.open(str(output / "edited.mxpr"))
        assert [b.object_id for b in session.pages[0].blk_list] == [b.object_id for b in blocks]
    finally:
        close_cached_connection()
    with sqlite3.connect((output / "edited.mxpr").resolve().as_uri()+"?mode=ro", uri=True) as connection:
        raw, _ = reference_page(connection, unpack(after["project_manifest"][0][1]), 0, proof)
    assert np.array_equal(raw, np.array(Image.open(output / "edited.png").convert("RGB"))), "source full compositor/export differs"
    with zipfile.ZipFile(output / "selected.zip") as archive:
        name = source_namer()(1, key)
        assert archive.namelist() == [name] and archive.testzip() is None
        assert archive.infolist()[0].compress_type == zipfile.ZIP_STORED
        member = proof / name
        member.write_bytes(archive.read(name))
        compare_encoded(member, proof / ("reference-"+name), raw, Path(name).suffix[1:])
    assert digest(source) == source_hash
    fixture_report = source.parent / "fixture.json"
    if fixture_report.is_file():
        assert json.loads(fixture_report.read_text(encoding="utf-8"))["source_sha256"] == source_hash
    report = dict(passed=True, engine=engine, source_model_sha256=digest(model), actual_ui_outcomes=[a["status"] for a in outcomes],
                  source_eligibility_exact=True, source_underlay_excludes_rendered_text=True, source_clean_stats=stats,
                  source_patch_pixels_bounds_exact=True, saved_png_blob_and_source_cache_hash_formula_exact=True,
                  source_png_bytes_equal_per_patch=source_png_bytes_equal, old_manual_regions_styles_unknown_exact=True,
                  only_manual_item_and_clean_patches_added=True, python_session_reopen=True,
                  full_compositor_and_selected_zip_exact=True, source_unchanged=True,
                  native_hidden_undo_redo_checks_completed=True, physical_ime="not tested")
    (output / "independent-data.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    assert application is not None
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", type=Path, metavar="NEW_DIRECTORY")
    parser.add_argument("--qt-binary", type=Path)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--engine", choices=("lama", "aot"), default="lama")
    parser.add_argument("--model", type=Path, help="existing pinned ONNX; defaults to the native app's local cache path")
    args = parser.parse_args()
    if args.prepare:
        assert args.qt_binary, "--prepare requires --qt-binary"
        report = prepare(args.prepare, args.qt_binary)
    else:
        assert args.source and args.output, "verification requires --source and --output"
        model = args.model or Path(os.environ["LOCALAPPDATA"]) / "Moxzk/models/inpainting" / ("lama-manga-dynamic.onnx" if args.engine == "lama" else "aot.onnx")
        report = verify(args.source, args.output, args.engine, model)
    print(json.dumps(report, indent=2))
