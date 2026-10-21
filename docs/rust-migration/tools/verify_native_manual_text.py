"""Synthetic development oracle for native manual text/TextBlock commands."""
import argparse
import copy
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import run, snapshot, unpack
from app.projects.parsers import ProjectEncoder, ProjectDecoder
from app.projects.session import ProjectSession
from app.projects.project_state_v2 import close_cached_connection
from modules.utils.textblock import TextBlock


def verify(binary, qt_binary, output):
    output.mkdir(parents=True, exist_ok=False)
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    source_image = output / "source.png"
    Image.new("RGB", (128, 96), "white").save(source_image)
    source = output / "source.mxpr"
    subprocess.run([str(qt_binary.resolve()), "--import", str(source.resolve()), "Auto", "Thai", str(source_image.resolve())], check=True)
    encoder = ProjectEncoder()
    def pack(value):
        return msgpack.packb(value, default=encoder.encode, use_bin_type=True)
    with sqlite3.connect(source) as conn:
        key, blob = conn.execute("SELECT page_path,row_blob FROM page_state ORDER BY rowid LIMIT 1").fetchone()
        row = unpack(blob)
        orphan = encoder.encode(TextBlock(text_bbox=np.array([0, 0, 10, 10], dtype=np.int32), text="OCR without rendered text", object_id="orphan"))
        # Run through the real encoder to retain the binary ndarray/tuple tags.
        row["image_state"]["blk_list"] = [orphan]
        row["unknown"] = msgpack.ExtType(11, b"unknown page extension")
        conn.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (pack(row), key))
        conn.execute("CREATE TABLE unknown_extension(key TEXT PRIMARY KEY,value BLOB)")
        conn.execute("INSERT INTO unknown_extension VALUES('keep',?)", (b"unchanged",))
    original = snapshot(source)
    item = dict(object_id="manual-stable-id", text="<p>ก่อน</p>", position={"type":"tuple","data":[20,20]}, width=80,
                font_family="Tahoma", font_size=18, unknown=msgpack.ExtType(12, b"item extension"))
    block = TextBlock(text_bbox=np.array([20, 20, 100, 70], dtype=np.int32), translation="ก่อน", object_id=item["object_id"], source_lang="Auto", target_lang="Thai")
    block.unknown = b"block extension"
    item_file, block_file = output / "item.msgpack", output / "block.msgpack"
    item_file.write_bytes(pack(item)); block_file.write_bytes(pack(block))
    add = dict(action="add_manual_text", item_msgpack=str(item_file.resolve()), block_msgpack=str(block_file.resolve()))
    edit = dict(action="edit_text", object_id=item["object_id"], fields={"width": 75, "bold": True}, html="<p><b>แก้แล้ว</b></p>", plain_text="แก้แล้ว")
    remove = dict(action="remove_text", object_id=item["object_id"])
    action_file = output / "actions.json"
    undone = output / "undone.mxpr"
    run(binary, source, undone, 0, [add, edit, remove, {"action":"undo"}, {"action":"undo"}, {"action":"undo"}], action_file)
    assert snapshot(undone) == original
    edited = output / "edited.mxpr"
    run(binary, source, edited, 0, [add, edit, remove, {"action":"undo"}, {"action":"redo"}, {"action":"undo"}], action_file)
    actual = snapshot(edited)
    for table in original:
        if table != "page_state": assert actual[table] == original[table], table
    expected = copy.deepcopy(unpack(dict(original["page_state"])[key]))
    expected_item = unpack(item_file.read_bytes()); expected_item.update(text=edit["html"], selection_outlines=[], width=75.0, bold=True)
    expected_block = unpack(block_file.read_bytes()); expected_block["data"]["translation"] = edit["plain_text"]
    expected["image_state"]["viewer_state"]["text_items_state"].append(expected_item)
    expected["image_state"]["blk_list"].append(expected_block)
    assert unpack(dict(actual["page_state"])[key]) == expected
    decoded = msgpack.unpackb(dict(actual["page_state"])[key], raw=False, object_hook=ProjectDecoder().decode)
    assert np.array_equal(decoded["image_state"]["blk_list"][1].xyxy, [20,20,100,70])
    assert decoded["image_state"]["blk_list"][1].translation == "แก้แล้ว"
    session = ProjectSession()
    try:
        session.open(str(edited))
        assert len(session.pages[0].blk_list) == 2
        assert session.pages[0].blk_list[0].text == "OCR without rendered text"
        assert session.pages[0].blk_list[1].story_generated_translation is None
        session.save(str(output / "python-saved.mxpr"))
    finally:
        close_cached_connection()
    run(binary, edited, output / "native-reopen.mxpr", 0, [], action_file)
    assert snapshot(output / "native-reopen.mxpr") == actual
    failed = output / "failed.mxpr"
    run(binary, source, failed, 0, [add, add], action_file, fail=True)
    assert not failed.exists()
    assert snapshot(source) == original
    report = dict(insert_content_remove_undo_redo=True, native_save_reopen_exact=True, python_codec_session_reopen=True,
                  tagged_int32_geometry_exact=True, orphan_ocr_preserved=True, unknown_tables_fields_assets_preserved=True,
                  duplicate_add_no_publish=True, source_unchanged=True)
    (output / "report.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--qt-binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(verify(args.binary, args.qt_binary, args.output)))
