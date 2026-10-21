"""Strict development oracle for selected edited raster/ZIP export. Owner input is read-only."""
import argparse
import ast
import hashlib
import io
import json
import os
from pathlib import Path
import re
import sqlite3
import shutil
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
import imkit as imk
import msgpack
import numpy as np
from PIL import Image, JpegImagePlugin
from PySide6.QtWidgets import QApplication
from app.projects.parsers import ProjectDecoder
from app.ui.canvas.save_renderer import ImageSaveRenderer
from verify_native_storage import schema, pack


def native(binary, *args, fail=False, clean_plugins=False):
    env = os.environ.copy()
    if clean_plugins:
        env.pop("QT_PLUGIN_PATH", None)
    result = subprocess.run([str(binary.resolve()), *map(str, args)], capture_output=True,
                            text=True, encoding="utf-8", timeout=180, env=env)
    assert (result.returncode != 0) == fail, result.stderr
    return result


def source_namer():
    tree = ast.parse((ROOT / "app/controllers/projects.py").read_text(encoding="utf-8"))
    function = next(node for node in ast.walk(tree) if isinstance(node, ast.FunctionDef) and node.name == "_build_export_page_name")
    function.decorator_list = []
    namespace = {"os":os, "re":re}
    exec(compile(ast.Module(body=[function], type_ignores=[]), "retained-name-oracle", "exec"), namespace)
    return namespace[function.name]


def reference_page(connection, manifest, ordinal, output):
    key = manifest["original_image_files"][ordinal]
    row = msgpack.unpackb(connection.execute("SELECT row_blob FROM page_state WHERE page_path=?", (key,)).fetchone()[0], raw=False, strict_map_key=False)
    history = row.get("image_history_refs", [])
    selected = manifest.get("current_history_index", {}).get(key, 0)
    reference = history[selected] if isinstance(selected,int) and 0 <= selected < len(history) else row["image_file_ref"]
    meta = manifest["unique_images"][str(reference)]
    digest = meta["hash"] if isinstance(meta,dict) else meta
    path = output / "reference-baseline.webp"
    path.write_bytes(connection.execute("SELECT data FROM blobs WHERE hash=?", (digest,)).fetchone()[0])
    renderer = ImageSaveRenderer(imk.read_image(str(path)))
    patches = []
    for index, patch in enumerate(row.get("patches", [])):
        path = output / f"reference-patch-{index}.png"
        path.write_bytes(connection.execute("SELECT data FROM blobs WHERE hash=?", (patch["png_hash"],)).fetchone()[0])
        patches.append({"bbox":patch["bbox"], "image":imk.read_image(str(path))})
    renderer.apply_patches(patches)
    state = dict(row["image_state"].get("viewer_state", {}))
    state["brush_strokes"] = row["image_state"].get("brush_strokes", [])
    renderer.add_state_to_image(json.loads(json.dumps(state), object_hook=ProjectDecoder().decode))
    return renderer.render_to_image(), key


def compare_encoded(native_path, reference_path, raw, extension):
    imk.write_image(str(reference_path), raw)
    expected = Image.open(reference_path)
    actual = Image.open(native_path)
    expected_pixels = np.array(expected.convert("RGB"))
    actual_pixels = np.array(actual.convert("RGB"))
    assert actual.size == expected.size and np.array_equal(actual_pixels, expected_pixels), f"decoded policy differs: {extension}"
    result = dict(extension=extension, decoded_pixel_exact=True,
                  byte_exact=native_path.read_bytes() == reference_path.read_bytes())
    if extension in ("jpg", "jpeg"):
        assert actual.quantization == expected.quantization, "JPEG quantization differs from Pillow default75"
        assert JpegImagePlugin.get_sampling(actual) == JpegImagePlugin.get_sampling(expected) == 2, "JPEG is not default420"
        result.update(quality=75, sampling="420", quantization_exact=True)
    if extension == "webp":
        result.update(quality=80, lossless=False)
    return result


def fixture(path, names, payloads, bad_last=False):
    hashes = [hashlib.sha256(payload).hexdigest() for payload in payloads]
    manifest = {"original_image_files":names, "unique_images":{str(i):{"hash":digest} for i,digest in enumerate(hashes)},
                "current_history_index":{name:0 for name in names},"webtoon_mode":False}
    with sqlite3.connect(path) as connection:
        schema(connection)
        connection.execute("INSERT INTO project_manifest VALUES(1,?)", (pack(manifest),))
        for index, name in enumerate(names):
            items = [{"text":"a", "selection_outlines":[{"start":0,"end":100,"width":1}]}] if bad_last and index == len(names)-1 else []
            row = {"image_file_ref":index,"image_data_ref":None,"image_history_refs":[index],"in_memory_history_refs":[],
                   "patches":[],"image_state":{"viewer_state":{"text_items_state":items},"brush_strokes":[]}}
            connection.execute("INSERT INTO page_state VALUES(?,?)", (name,pack(row)))
        for digest,payload in dict(zip(hashes,payloads)).items():
            connection.execute("INSERT INTO blobs VALUES(?,?,?,?,?)", (digest,"image",".img",len(payload),payload))


def run(binary, source, output, pages):
    output.mkdir(parents=True, exist_ok=False)
    before = hashlib.sha256(source.read_bytes()).hexdigest()
    app = QApplication.instance() or QApplication([])
    report = {"selected_pages":pages, "images":[], "zip":{}}
    connection = sqlite3.connect(source.resolve().as_uri()+"?mode=ro",uri=True)
    connection.execute("PRAGMA query_only=ON")
    manifest = msgpack.unpackb(connection.execute("SELECT manifest_blob FROM project_manifest WHERE id=1").fetchone()[0],raw=False,strict_map_key=False)
    namer = source_namer()
    zip_target = output / "edited-only.zip"
    native(binary,"--export-zip",source.resolve(),zip_target.resolve(),*pages)
    with zipfile.ZipFile(zip_target) as archive:
        names = [namer(position+1,manifest["original_image_files"][ordinal]) for position,ordinal in enumerate(pages)]
        assert archive.namelist() == names, "ZIP selection/name/order differs"
        assert all(member.compress_type == zipfile.ZIP_STORED for member in archive.infolist()), "ZIP compression policy changed"
        for ordinal,name in zip(pages,names):
            page_dir = output / f"page-{ordinal}"
            page_dir.mkdir()
            raw,key = reference_page(connection,manifest,ordinal,page_dir)
            raw_path = page_dir / "qt-raw.png"
            Image.fromarray(raw).save(raw_path)
            proof = page_dir / "native-raw"
            native(binary,"--project-page",source.resolve(),ordinal,proof.resolve())
            assert np.array_equal(np.array(Image.open(proof / "page.png").convert("RGB")),raw), "shared compositor raw pixels differ"
            for extension in ("png","jpg","webp"):
                target = page_dir / f"native.{extension}"
                native(binary,"--export-image",source.resolve(),ordinal,target.resolve())
                result = compare_encoded(target,page_dir / f"python.{extension}",raw,extension)
                result["page"] = ordinal
                report["images"].append(result)
            member = page_dir / name
            member.write_bytes(archive.read(name))
            compare_encoded(member,page_dir / ("zip-python"+Path(name).suffix),raw,Path(name).suffix[1:])
            assert key == manifest["original_image_files"][ordinal]
    connection.close()
    report["zip"] = dict(names=names, order_exact=True, stored=True, edited_images_only=True)
    sentinel = output / "existing.zip"
    sentinel.write_bytes(b"owner-existing-target")
    native(binary,"--export-zip",source.resolve(),sentinel.resolve(),*pages,fail=True)
    assert sentinel.read_bytes() == b"owner-existing-target", "existing ZIP changed"
    sentinel = output / "existing.png"
    sentinel.write_bytes(b"owner-existing-image")
    native(binary,"--export-image",source.resolve(),pages[0],sentinel.resolve(),fail=True)
    assert sentinel.read_bytes() == b"owner-existing-image", "existing image changed"
    # Small generated sources exercise collision, publication failure and JPEG import independently.
    stream = io.BytesIO(); Image.new("RGB",(17,13),(12,34,56)).save(stream,format="PNG"); payload = stream.getvalue()
    collision = output / "collision.mxpr"
    fixture(collision,["C:/one/same.PNG","C:/two/same.png"],[payload,payload])
    target = output / "collision.zip"
    native(binary,"--export-zip",collision.resolve(),target.resolve(),0,1)
    with zipfile.ZipFile(target) as archive:
        assert archive.namelist() == ["same.png","same_2.png"], "name collision lost a page"
    bad = output / "bad-page.mxpr"
    fixture(bad,["good.png","bad.png"],[payload,payload],bad_last=True)
    target = output / "failed-job.zip"
    native(binary,"--export-zip",bad.resolve(),target.resolve(),0,1,fail=True)
    assert not target.exists(), "partial ZIP was published after bad page"
    target = output / "failed-page.png"
    native(binary,"--export-image",bad.resolve(),1,target.resolve(),fail=True)
    assert not target.exists(), "bad page image was published"
    jpeg_results = []
    y,x = np.indices((31,47)); rgb = np.stack((x*5%256,y*8%256,(x+y)*3%256),axis=-1).astype(np.uint8)
    for mode,subsampling in [("RGB",2),("RGB",0),("L",2),("CMYK",2)]:
        image = Image.fromarray(rgb).convert(mode); stream = io.BytesIO(); image.save(stream,format="JPEG",quality=83,subsampling=subsampling)
        data = stream.getvalue(); label = f"jpeg-{mode}-{subsampling}"; path = output / f"{label}.mxpr"
        fixture(path,[label+".jpg"],[data]); target = output / f"{label}.png"
        native(binary,"--export-image",path.resolve(),0,target.resolve())
        expected = np.array(Image.open(io.BytesIO(data)).convert("RGB")); actual = np.array(Image.open(target).convert("RGB"))
        assert np.array_equal(actual,expected), f"JPEG decoder differs: {label}"
        jpeg_results.append(dict(case=label,pixel_exact=True))
    report.update(jpeg_import=jpeg_results,collision_preserved=True,existing_targets_unchanged=True,bad_page_publishes_nothing=True)
    stage = output / "missing-encoder-stage"
    stage.mkdir()
    for name in [binary.name,"libmoxzk_qt_text.dll","Qt6Core.dll","Qt6Gui.dll","Qt6Widgets.dll","qt.conf"]:
        shutil.copy2(binary.parent / name, stage / name)
    (stage / "platforms").mkdir()
    shutil.copy2(binary.parent / "platforms/qwindows.dll",stage / "platforms/qwindows.dll")
    target = output / "missing-plugin.webp"
    result = native(stage / binary.name,"--export-image",source.resolve(),pages[0],target.resolve(),fail=True,clean_plugins=True)
    assert "encoder plugin is not staged" in result.stderr and not target.exists(), "missing encoder was not a truthful failure"
    report["missing_encoder_truthful_failure"] = True
    report["owner_source_unchanged"] = hashlib.sha256(source.read_bytes()).hexdigest() == before
    report["owner_source_sha256"] = before
    assert report["owner_source_unchanged"], "owner source changed"
    (output / "comparison.json").write_text(json.dumps(report,indent=2),encoding="utf-8")
    print(json.dumps(report,indent=2))
    assert app is not None


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary",type=Path,required=True)
    parser.add_argument("--project",type=Path,required=True)
    parser.add_argument("--output",type=Path,required=True)
    parser.add_argument("--pages",type=int,nargs="+",default=[9,17,44])
    args = parser.parse_args()
    run(args.binary,args.project,args.output,args.pages)
