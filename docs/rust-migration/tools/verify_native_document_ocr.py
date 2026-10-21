"""Development-only complete OCR-result persistence/undo proof; no inference."""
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
from modules.utils.textblock import TextBlock


def verify(binary, qt_binary, output):
    output.mkdir(parents=True, exist_ok=False)
    os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
    paths = []
    for number in range(2):
        path = output / f"page-{number}.png"
        Image.new("RGB", (100, 120), "white").save(path)
        paths.append(path.resolve())
    source = output / "source.mxpr"
    subprocess.run([str(qt_binary.resolve()), "--import", str(source.resolve()), "Auto", "Thai", *map(str, paths)], check=True)
    encoder = ProjectEncoder()
    def pack(value): return msgpack.packb(value, default=encoder.encode, use_bin_type=True)
    def block(identity, box): return TextBlock(text_bbox=np.array(box, dtype=np.int32), object_id=identity, source_lang="Japanese", target_lang="Thai")
    with sqlite3.connect(source) as conn:
        rows = conn.execute("SELECT page_path,row_blob FROM page_state ORDER BY rowid").fetchall()
        for key, payload in rows:
            row = unpack(payload)
            manual = block("manual", [5, 5, 15, 15])
            manual.translation = "owner correction"
            manual.story_generated_translation = "AI draft"
            legacy = block("", [20, 20, 30, 30])
            legacy.lines = np.array([[[20,20],[30,20],[30,30],[20,30]]], dtype=np.int32)
            legacy.direction = "vertical"
            row["image_state"]["blk_list"] = [legacy, manual, block("orphan",[40,40,50,50]), msgpack.ExtType(20,b"unknown block")]
            row["image_state"]["viewer_state"]["text_items_state"] = [dict(object_id="manual", text="<p><b>owner correction</b></p>", font_size=24, unknown=b"preserve")]
            conn.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (pack(row), key))
        conn.execute("CREATE TABLE unknown_extension(key TEXT,value BLOB)")
        conn.execute("INSERT INTO unknown_extension VALUES('preserve',?)", (b"bytes",))
    original = snapshot(source)
    keys = [key for key, _ in rows]
    skipped = [dict(text="tiny", bbox=np.array([1,2,3,4],dtype=np.int32), metadata=b"neutral")]
    skipped_file = output / "skipped.msgpack"
    skipped_file.write_bytes(pack(skipped))
    edits = [dict(index=0,expected_object_id="",text="legacy source"),
             dict(index=1,expected_object_id="manual",text="manual source",texts=["first","second"],skipped_small_texts_msgpack=str(skipped_file.resolve())),
             dict(index=2,expected_object_id="orphan",text="orphan source")]
    action = dict(action="apply_ocr",edits=edits)
    actions_file = output / "actions.json"
    undone = output / "undone.mxpr"
    run(binary,source,undone,0,[action,dict(action="navigate",ordinal=1),action,dict(action="undo"),dict(action="undo")],actions_file)
    assert snapshot(undone) == original
    applied = output / "applied.mxpr"
    result = run(binary,source,applied,0,[action,dict(action="navigate",ordinal=1),action,dict(action="undo"),dict(action="undo"),dict(action="redo"),dict(action="redo"),action],actions_file)
    assert json.loads(result.stdout)["history"]["undo"] == 2
    actual = snapshot(applied)
    for table in original:
        if table != "page_state": assert actual[table] == original[table], table
    for key,payload in actual["page_state"]:
        expected = copy.deepcopy(unpack(dict(original["page_state"])[key]))
        blocks = expected["image_state"]["blk_list"]
        for edit in edits:
            data = blocks[edit["index"]]["data"]
            data["text"] = edit["text"]
            if "texts" in edit: data["texts"] = edit["texts"]
            if "skipped_small_texts_msgpack" in edit: data["skipped_small_texts"] = unpack(pack(skipped))
        assert unpack(payload) == expected
        decoded = msgpack.unpackb(payload,raw=False,object_hook=ProjectDecoder().decode)
        saved = decoded["image_state"]["blk_list"]
        assert np.array_equal(saved[0].lines, [[[20,20],[30,20],[30,30],[20,30]]])
        assert saved[0].lines.dtype == np.int32 and saved[0].object_id == ""
        assert saved[1].translation == "owner correction" and saved[1].story_generated_translation == "AI draft"
        assert np.array_equal(saved[1].skipped_small_texts[0]["bbox"], [1,2,3,4])
    reopened = output / "reopened.mxpr"
    run(binary,applied,reopened,0,[],actions_file)
    assert snapshot(reopened) == actual
    for number, invalid in enumerate([
        [edits[0],dict(index=1,expected_object_id="wrong",text="bad")],
        [edits[0],edits[0]],
        [edits[0],dict(index=3,expected_object_id="",text="bad")],
        [edits[0],dict(index=100,expected_object_id="",text="bad")],
    ]):
        failed = output / f"failed-{number}.mxpr"
        run(binary,source,failed,0,[dict(action="apply_ocr",edits=invalid)],actions_file,fail=True)
        assert not failed.exists()
    assert snapshot(source) == original
    report = dict(multi_block_one_step=True,cross_page_undo_redo=True,no_op_history_preserved=True,
                  translation_html_style_AI_baseline_preserved=True,legacy_IDs_orphan_unknown_preserved=True,
                  python_ndarray_metadata_exact=True,native_save_reopen_exact=True,other_tables_assets_exact=True,
                  invalid_later_no_publication=True,source_unchanged=True)
    (output / "report.json").write_text(json.dumps(report,indent=2)+"\n",encoding="utf-8")
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary",required=True,type=Path)
    parser.add_argument("--qt-binary",required=True,type=Path)
    parser.add_argument("--output",required=True,type=Path)
    args = parser.parse_args()
    print(json.dumps(verify(args.binary,args.qt_binary,args.output)))
