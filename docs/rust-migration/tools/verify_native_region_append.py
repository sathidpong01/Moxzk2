"""Development-only additive region/undo proof on synthetic projects."""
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
    def block(identity, box): return TextBlock(text_bbox=np.array(box, dtype=np.int32), object_id=identity, source_lang="Auto", target_lang="Thai")
    with sqlite3.connect(source) as conn:
        key, payload = conn.execute("SELECT page_path,row_blob FROM page_state ORDER BY rowid LIMIT 1").fetchone()
        row = unpack(payload)
        manual = block("manual", [5, 5, 15, 15]); manual.translation = "owner text"
        row["image_state"]["blk_list"] = [block("", [20,20,30,30]), manual, msgpack.ExtType(20,b"unknown block")]
        row["image_state"]["viewer_state"]["text_items_state"] = [dict(object_id="manual", text="owner text", unknown=b"preserve")]
        conn.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (pack(row), key))
        conn.execute("CREATE TABLE unknown_extension(key TEXT,value BLOB)")
        conn.execute("INSERT INTO unknown_extension VALUES('preserve',?)", (b"bytes",))
    original = snapshot(source)
    blocks = [block("skip-manual",[5,5,15,15]),block("new-a",[40,40,50,50]),block("new-b",[60,60,70,70]),block("skip-orphan",[20,20,30,30])]
    block_file = output / "blocks.msgpack"; block_file.write_bytes(pack(blocks))
    action = dict(action="add_detected_blocks",blocks_msgpack=str(block_file.resolve()))
    actions_file = output / "actions.json"
    undone = output / "undone.mxpr"
    run(binary,source,undone,0,[action,{"action":"undo"}],actions_file)
    assert snapshot(undone) == original
    appended = output / "appended.mxpr"
    result=run(binary,source,appended,0,[action,{"action":"undo"},{"action":"redo"},action],actions_file)
    assert json.loads(result.stdout)["history"]["undo"] == 1
    actual=snapshot(appended)
    for table in original:
        if table != "page_state": assert actual[table] == original[table],table
    expected=copy.deepcopy(unpack(dict(original["page_state"])[key]))
    encoded_new=unpack(pack(blocks))
    expected["image_state"]["blk_list"].extend([encoded_new[1],encoded_new[2]])
    for page_key,payload in actual["page_state"]:
        assert unpack(payload) == (expected if page_key==key else unpack(dict(original["page_state"])[page_key]))
    decoded=msgpack.unpackb(dict(actual["page_state"])[key],raw=False,object_hook=ProjectDecoder().decode)
    for saved,box in zip(decoded["image_state"]["blk_list"][-2:],([40,40,50,50],[60,60,70,70]),strict=True):
        assert np.array_equal(saved.xyxy,box) and saved.xyxy.dtype==np.int32
        assert saved.story_generated_translation is None and saved.target_lang=="Thai"
    reopened=output / "reopened.mxpr"
    run(binary,appended,reopened,0,[],actions_file)
    assert snapshot(reopened)==actual
    invalid_file=output / "invalid.msgpack"; invalid_file.write_bytes(pack([block("good",[80,80,90,90]),None]))
    failed=output / "failed.mxpr"
    run(binary,source,failed,0,[dict(action="add_detected_blocks",blocks_msgpack=str(invalid_file.resolve()))],actions_file,fail=True)
    assert not failed.exists() and snapshot(source)==original
    report=dict(multi_insert_single_undo=True,repeated_exact_bbox_noop=True,native_reopen_exact=True,python_tagged_geometry_exact=True,
                orphan_manual_unknown_preserved=True,other_rows_tables_assets_exact=True,invalid_later_no_publication=True,source_unchanged=True)
    (output / "report.json").write_text(json.dumps(report,indent=2)+"\n",encoding="utf-8")
    return report


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--binary",required=True,type=Path)
    parser.add_argument("--qt-binary",required=True,type=Path)
    parser.add_argument("--output",required=True,type=Path)
    args=parser.parse_args()
    print(json.dumps(verify(args.binary,args.qt_binary,args.output)))
