"""Development-only strict page compositor oracle against ImageSaveRenderer."""
import argparse
import json
import subprocess
import sys
import hashlib
import sqlite3
import msgpack
import io
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
import imkit as imk
import numpy as np
from PIL import Image
from PySide6.QtGui import QColor
from PySide6.QtWidgets import QApplication
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text_item import OutlineInfo, OutlineType
from app.projects.parsers import ProjectDecoder
from verify_native_storage import schema, pack


def fixtures():
    base = dict(text="น้ำ English test", font_family="Tahoma", font_size=21,
                text_color="#123456", position=[17, 23], width=173,
                alignment=4, line_spacing=1.35, selection_outlines=[])
    html = '<p style="text-align:right;line-height:135%;font-family:Tahoma;font-size:19pt;color:#278849">น้ำ <span style="font-weight:700;color:#a02349;text-decoration:underline">English</span></p><p style="font-family:Tahoma;font-size:13pt">next 😀</p>'
    yield "plain", [base]
    yield "rich", [dict(base, text=html)]
    yield "outline", [dict(base, text=html, selection_outlines=[dict(start=0, end=8, color="#ffcc88", width=2.5, type="selection")])]
    yield "transform", [dict(base, rotation=27, scale=1.17, transform_origin=[63, 29])]
    yield "clip", [dict(base, position=[-39, 126], rotation=-11)]
    yield "order", [dict(base, position=[13, 18], z_value=5), dict(base, text="OVER", text_color="#e03583", position=[17, 21], z_value=2), dict(base, text="LAST", position=[20, 25], z_value=5)]
    yield "rtl", [dict(base, text="English العربية น้ำ", direction=1, alignment=2)]
    yield "tiny", [dict(base, font_size=1, width=29, bold=True, italic=True, underline=True)]


def run(binary, output):
    output.mkdir(parents=True, exist_ok=False)
    app = QApplication.instance() or QApplication([])
    y, x = np.indices((157, 281))
    background = np.stack((210 + x % 37, 210 + y % 41, 230 + (x+y) % 23), axis=-1).astype(np.uint8)
    Image.fromarray(background).save(output / "background.png")
    results = []
    for name, items in fixtures():
        state = {"text_items_state": items}
        state_path = output / f"{name}.json"
        state_path.write_text(json.dumps(state, ensure_ascii=False), encoding="utf-8")
        reference = json.loads(json.dumps(state))
        for item in reference["text_items_state"]:
            item["selection_outlines"] = [OutlineInfo(o["start"], o["end"], QColor(o["color"]), o["width"], OutlineType(o["type"])) for o in item["selection_outlines"]]
        renderer = ImageSaveRenderer(background)
        renderer.add_state_to_image(reference)
        expected = renderer.render_to_image()
        Image.fromarray(expected).save(output / f"{name}-qt.png")
        native_dir = output / f"{name}-native"
        subprocess.run([str(binary.resolve()), "--page", str(state_path.resolve()), str((output / "background.png").resolve()), str(native_dir.resolve())], check=True)
        actual = np.array(Image.open(native_dir / "page.png").convert("RGB"))
        differences = np.any(expected != actual, axis=2)
        count = int(differences.sum())
        Image.fromarray(np.concatenate((expected, actual), axis=1)).save(output / f"{name}-side.png")
        results.append(dict(case=name, pixel_exact=count == 0, different_rgb_pixels=count))
    (output / "comparison.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    print(json.dumps(results, indent=2))
    assert all(r["pixel_exact"] for r in results), "strict page parity failed"
    assert app is not None


def owner_pages(binary, source, output, pages, full=False):
    before = hashlib.sha256(source.read_bytes()).hexdigest()
    output.mkdir(parents=True, exist_ok=False)
    app = QApplication.instance() or QApplication([])
    connection = sqlite3.connect(source.resolve().as_uri() + "?mode=ro", uri=True)
    connection.execute("PRAGMA query_only=ON")
    manifest = msgpack.unpackb(connection.execute("SELECT manifest_blob FROM project_manifest WHERE id=1").fetchone()[0], raw=False, strict_map_key=False)
    results = []
    try:
        for ordinal in pages:
            page_dir = output / f"page-{ordinal}"
            subprocess.run([str(binary.resolve()), "--project-page" if full else "--project-text", str(source.resolve()), str(ordinal), str(page_dir.resolve())], check=True)
            key = manifest["original_image_files"][ordinal]
            row = msgpack.unpackb(connection.execute("SELECT row_blob FROM page_state WHERE page_path=?", (key,)).fetchone()[0], raw=False, strict_map_key=False)
            state = row["image_state"]["viewer_state"]
            items = state.get("text_items_state", [])
            decoder = ProjectDecoder()
            reference_state = {"text_items_state": items}
            if full:
                reference_state["brush_strokes"] = row["image_state"].get("brush_strokes", [])
            reference = json.loads(json.dumps(reference_state), object_hook=decoder.decode)
            background = np.array(Image.open(page_dir / "background.png").convert("RGB"))
            decode_difference = 0
            patches = []
            if full:
                history = row.get("image_history_refs", [])
                selected = manifest.get("current_history_index", {}).get(key, 0)
                reference_id = history[selected] if isinstance(selected, int) and 0 <= selected < len(history) and history[selected] is not None else row["image_file_ref"]
                meta = manifest["unique_images"][str(reference_id)]
                hash_value = meta["hash"] if isinstance(meta, dict) else meta
                path = page_dir / "python-current-baseline.webp"
                path.write_bytes(connection.execute("SELECT data FROM blobs WHERE hash=?", (hash_value,)).fetchone()[0])
                independent_background = imk.read_image(str(path))
                decode_difference = int(np.any(background != independent_background, axis=2).sum())
                background = independent_background
                for index, patch in enumerate(row.get("patches", [])):
                    path = page_dir / f"python-patch-{index}.png"
                    path.write_bytes(connection.execute("SELECT data FROM blobs WHERE hash=?", (patch["png_hash"],)).fetchone()[0])
                    patches.append({"bbox":patch["bbox"], "image":imk.read_image(str(path))})
            renderer = ImageSaveRenderer(background)
            if full:
                renderer.apply_patches(patches)
            renderer.add_state_to_image(reference)
            expected = renderer.render_to_image()
            actual = np.array(Image.open(page_dir / "page.png").convert("RGB"))
            count = int(np.any(expected != actual, axis=2).sum())
            Image.fromarray(expected).save(page_dir / "qt.png")
            Image.fromarray(np.concatenate((expected, actual), axis=1)).save(page_dir / "side.png")
            native_state = json.loads((page_dir / "state.json").read_text(encoding="utf-8"))
            results.append(dict(page_ordinal_zero_based=ordinal, text_items=len(items), pixel_exact=count == 0,
                                different_rgb_pixels=count, native_item_count=len(native_state["text_items_state"]),
                                patches=len(patches), repair_strokes=len(reference.get("brush_strokes", [])),
                                baseline_decode_different_rgb_pixels=decode_difference))
    finally:
        connection.close()
    after = hashlib.sha256(source.read_bytes()).hexdigest()
    report = dict(source_sha256_before=before, source_sha256_after=after, source_unchanged=before == after, pages=results,
                  scope="full persisted export raster: independently decoded selected history/original, ordered patches, repairs and text" if full else "retained text over native decoded baseline; excludes patches/repair/spanning")
    (output / "comparison.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))
    assert before == after, "source owner project changed"
    assert all(r["pixel_exact"] and r["text_items"] == r["native_item_count"] for r in results), "strict owner text parity failed"
    assert app is not None


def baseline_checks(binary, output):
    output.mkdir(parents=True, exist_ok=False)
    blobs = []
    for color in [(10,20,30), (40,50,60), (70,80,90)]:
        stream = io.BytesIO()
        Image.new("RGB", (8,8), color).save(stream, format="PNG")
        blobs.append(stream.getvalue())
    blobs.append(b"verified blob containing unreadable image bytes")
    hashes = [hashlib.sha256(blob).hexdigest() for blob in blobs]
    results = []
    for name, selected, history, expected in [("selected-history",0,[1],(40,50,60)),
            ("negative-index",-1,[1],(10,20,30)), ("invalid-index",4,[1],(10,20,30)),
            ("unreadable-history",0,[3],(10,20,30))]:
        source = output / f"{name}.mxpr"
        manifest = {"original_image_files":["page"], "unique_images":{str(i):{"hash":h} for i,h in enumerate(hashes)},
                    "current_history_index":{"page":selected}, "webtoon_mode":False}
        row = {"image_file_ref":0,"image_data_ref":2,"image_history_refs":history,"in_memory_history_refs":[],
               "patches":[],"image_state":{"viewer_state":{"text_items_state":[]},"brush_strokes":[]}}
        with sqlite3.connect(source) as connection:
            schema(connection)
            connection.execute("INSERT INTO project_manifest VALUES(1,?)", (pack(manifest),))
            connection.execute("INSERT INTO page_state VALUES(?,?)", ("page",pack(row)))
            for digest, blob in zip(hashes, blobs):
                connection.execute("INSERT INTO blobs VALUES(?,?,?,?,?)", (digest,"image",".png",len(blob),blob))
        before = hashlib.sha256(source.read_bytes()).hexdigest()
        destination = output / name
        subprocess.run([str(binary.resolve()),"--project-page",str(source.resolve()),"0",str(destination.resolve())], check=True)
        actual = np.array(Image.open(destination / "page.png").convert("RGB"))
        assert np.all(actual == np.array(expected)), f"wrong persisted baseline: {name}"
        assert hashlib.sha256(source.read_bytes()).hexdigest() == before, "read-only fixture source changed"
        results.append(dict(case=name, expected_rgb=expected, passed=True))
    (output / "comparison.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--project", type=Path)
    parser.add_argument("--pages", type=int, nargs="+", default=[0, 43, 87])
    parser.add_argument("--full", action="store_true")
    parser.add_argument("--baseline-checks", action="store_true")
    args = parser.parse_args()
    if args.baseline_checks:
        baseline_checks(args.binary, args.output)
    elif args.project:
        owner_pages(args.binary, args.project, args.output, args.pages, args.full)
    else:
        run(args.binary, args.output)

