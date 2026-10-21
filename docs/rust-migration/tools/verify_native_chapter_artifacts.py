"""Independent retained compositor check of actual chapter saves and ZIP artifacts.

Uses a supplied development SQLite conversion of the saved v3; never launches
native executables, model workers, or providers. Qt paints only into images.
"""
import argparse
from contextlib import closing
import hashlib
import io
import json
import os
from pathlib import Path
import sqlite3
import sys
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))


def digest(path):
    with Path(path).open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def unpack(payload):
    return msgpack.unpackb(payload, raw=False, strict_map_key=False)


def build_path(path):
    path = Path(path).resolve(strict=True)
    if not path.is_relative_to((ROOT / "build").resolve()):
        raise ValueError("Chapter oracle inputs/output must be inside build/")
    return path


def check_manual(manual, rows, html_plain):
    ordinal, identity, expected = manual["ordinal"], manual["object_id"], manual["plain_text"]
    if not isinstance(ordinal, int) or not 0 <= ordinal < len(rows) or not identity or not expected:
        raise ValueError("Invalid manual edit marker")
    state = rows[ordinal]["image_state"]
    items = [item for item in state.get("viewer_state", {}).get("text_items_state", [])
             if item.get("object_id") == identity]
    blocks = [entry["data"] for entry in state.get("blk_list", [])
              if entry.get("type") == "textblock" and entry["data"].get("object_id") == identity]
    if len(items) != 1 or len(blocks) != 1:
        raise ValueError("Manual rendered/canonical identity missing or duplicated")
    block = blocks[0]
    if html_plain(items[0]["text"]) != expected or block.get("translation") != expected:
        raise ValueError("Manual rendered/canonical translation differs")
    if block.get("story_generated_translation") == expected:
        raise ValueError("Manual edit was incorrectly marked as the current AI draft")
    return dict(ordinal=ordinal, object_id=identity, rendered_and_canonical_exact=True,
                manual_provenance_protected=True)


def is_edited(final_pixels, original_bytes):
    with Image.open(io.BytesIO(original_bytes)) as image:
        original = np.asarray(image.convert("RGB"))
    if final_pixels.shape != original.shape:
        raise ValueError("Final composition dimensions differ from original")
    return not np.array_equal(final_pixels, original)


def check_canonical_text(layer, row):
    stored = [entry["data"] for entry in row["image_state"].get("blk_list", [])
              if entry.get("type") == "textblock"]
    public = layer["text_blocks"]
    if len(public) != len(stored):
        raise ValueError("Saved/converted canonical block count differs")
    for saved, block in zip(public, stored):
        if (saved["id"] != block.get("object_id")
                or saved["source_text"] != block.get("source_text", block.get("text", ""))
                or saved["translation"] != block.get("translation", "")
                or any(saved.get(field) != block.get(field) for field in (
                    "story_generated_translation", "story_previous_translation"))):
            raise ValueError("Saved/converted canonical text or provenance differs")


def check_archive(path, ordinals, keys, rendered_paths, proof, namer, compare_encoded):
    expected = [namer(position + 1, keys[ordinal]) for position, ordinal in enumerate(ordinals)]
    if not expected or len({name.casefold() for name in expected}) != len(expected):
        raise ValueError("Empty or ambiguous expected export names")
    proof.mkdir(exist_ok=False)
    with zipfile.ZipFile(path) as archive:
        if archive.testzip() is not None or archive.namelist() != expected:
            raise ValueError("Actual ZIP differs from independently computed edited selection/order")
        if any(entry.compress_type != zipfile.ZIP_STORED for entry in archive.infolist()):
            raise ValueError("Actual ZIP storage policy differs")
        for ordinal, name in zip(ordinals, expected):
            if "/" in name or "\\" in name or Path(name).suffix.lower() not in (".png", ".jpg", ".jpeg", ".webp"):
                raise ValueError("Invalid raster ZIP name")
            member = proof / ("native-" + name)
            with member.open("xb") as stream:
                stream.write(archive.read(name))
            with Image.open(rendered_paths[ordinal]) as image:
                raw = np.asarray(image.convert("RGB"))
            compare_encoded(member, proof / ("reference-" + name), raw, Path(name).suffix[1:])
    return dict(ordinals=ordinals, names=expected, stored=True, independent_encoded_pixels_exact=True)


def verify(output, project, manifest_path):
    output, project, manifest_path = map(build_path, (output, project, manifest_path))
    proof = output / "independent-chapter-artifacts"
    if proof.exists():
        raise FileExistsError(proof)
    chapter = json.loads(manifest_path.read_text(encoding="utf-8"))
    assets = chapter["assets"]
    if (not assets or len(assets) != len(chapter["images"])
            or [a["ordinal"] for a in assets] != list(range(len(assets)))
            or [a["path"] for a in assets] != chapter["images"]):
        raise ValueError("Prepared chapter order changed")
    owner = Path(chapter["owner_source"]).resolve(strict=True)
    if digest(owner) != chapter["owner_sha256"]:
        raise ValueError("Owner source changed")
    files = [project, manifest_path, owner, output / "edited.mxpr", output / "edited.png",
             output / "manual-edit.json", output / "all-edited.zip", output / "selected.zip"]
    files += [Path(asset["path"]) for asset in assets]
    before = {str(path): digest(path) for path in files}
    for asset in assets:
        if digest(asset["path"]) != asset["sha256"]:
            raise ValueError("Prepared original asset changed")
    manual = json.loads((output / "manual-edit.json").read_text(encoding="utf-8"))
    with closing(sqlite3.connect(project.as_uri() + "?mode=ro", uri=True)) as connection:
        connection.execute("PRAGMA query_only=ON")
        if connection.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
            raise ValueError("Invalid supplied SQLite oracle copy")
        manifest = unpack(connection.execute("SELECT manifest_blob FROM project_manifest WHERE id=1").fetchone()[0])
        keys = manifest["original_image_files"]
        if len(keys) != len(assets) or len(set(keys)) != len(keys):
            raise ValueError("Converted page order/count differs")
        rows = [unpack(connection.execute("SELECT row_blob FROM page_state WHERE page_path=?", (key,)).fetchone()[0])
                for key in keys]
        with zipfile.ZipFile(output / "edited.mxpr") as archive:
            if archive.testzip() is not None:
                raise ValueError("Corrupted v3 artifact")
            saved = json.loads(archive.read("moxzk.json"))
            if saved["format_version"] != "3.0" or len(saved["page_order"]) != len(assets):
                raise ValueError("Invalid saved v3 chapter")
            for ordinal, (asset, row, page_id) in enumerate(zip(assets, rows, saved["page_order"])):
                page = json.loads(archive.read(f"pages/{page_id}.json"))
                original_hash = manifest["unique_images"][str(row["image_file_ref"])]["hash"]
                if (page["ordinal"] != ordinal or page["source_image_blob"] != asset["sha256"]
                        or original_hash != asset["sha256"]
                        or Path(keys[ordinal]).name != Path(asset["path"]).name
                        or hashlib.sha256(archive.read("blobs/" + asset["sha256"])).hexdigest() != asset["sha256"]):
                    raise ValueError("Saved/converted original image binding/order differs")
                blob = connection.execute("SELECT data FROM blobs WHERE hash=?", (original_hash,)).fetchone()[0]
                if hashlib.sha256(blob).hexdigest() != asset["sha256"]:
                    raise ValueError("Converted original blob bytes differ")
                check_canonical_text(json.loads(archive.read(f"pages/{page_id}_text.json")), row)
        # Lazy Qt imports keep archive/safety unit tests free of GUI/runtime initialization.
        os.environ.setdefault("QT_QPA_PLATFORM", "windows" if sys.platform == "win32" else "offscreen")
        from PySide6.QtGui import QTextDocument
        from PySide6.QtWidgets import QApplication
        from verify_native_export import reference_page, source_namer, compare_encoded
        application = QApplication.instance() or QApplication([])
        def html_plain(html):
            document = QTextDocument()
            document.setHtml(html)
            return document.toPlainText()
        manual_report = check_manual(manual, rows, html_plain)
        proof.mkdir(exist_ok=False)
        rendered_paths, edited = [], []
        for ordinal, asset in enumerate(assets):
            page_proof = proof / f"page-{ordinal:03d}"
            page_proof.mkdir()
            raw, key = reference_page(connection, manifest, ordinal, page_proof)
            if key != keys[ordinal]:
                raise ValueError("Reference compositor page order changed")
            rendered = page_proof / "python-compositor.png"
            Image.fromarray(raw).save(rendered)
            rendered_paths.append(rendered)
            if is_edited(raw, Path(asset["path"]).read_bytes()):
                edited.append(ordinal)
            if ordinal == 0:
                with Image.open(output / "edited.png") as actual:
                    if not np.array_equal(raw, np.asarray(actual.convert("RGB"))):
                        raise ValueError("Actual page0 PNG differs from retained compositor")
        if manual["ordinal"] not in edited:
            raise ValueError("Manual edited page missing from independently edited pages")
        all_export = check_archive(output / "all-edited.zip", edited, keys, rendered_paths,
                                   proof / "all-edited", source_namer(), compare_encoded)
        selected = check_archive(output / "selected.zip", [manual["ordinal"]], keys, rendered_paths,
                                 proof / "selected", source_namer(), compare_encoded)
        if application is None:
            raise RuntimeError("Qt image oracle unavailable")
    after = {str(path): digest(path) for path in files}
    if before != after:
        raise ValueError("Chapter oracle changed an input artifact")
    report = dict(status="PASS", scope="saved new chapter actual edited raster artifacts",
                  pages_composed=len(assets), independent_edited_ordinals=edited,
                  all_edited_zip=all_export, selected_zip=selected, manual=manual_report,
                  page0_png_exact=True, original_asset_order_bytes_exact=True,
                  input_hashes_unchanged=True, before_sha256=before, after_sha256=after,
                  v3_decode_adapter="supplied native-converted SQLite; not independent v3 parser",
                  all_page_lossless_native_compositor="SEPARATE ROOT CHECK",
                  story_checkpoint_coverage="NOT CHECKED", OCR_translation_quality="NOT CHECKED",
                  owner_project_preservation="SEPARATE LANE", live_model_calls=0)
    with (proof / "report.json").open("x", encoding="utf-8") as stream:
        json.dump(report, stream, ensure_ascii=False, indent=2)
        stream.write("\n")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--manifest", type=Path, required=True)
    arguments = parser.parse_args()
    print(json.dumps(verify(arguments.output, arguments.project, arguments.manifest), indent=2))
