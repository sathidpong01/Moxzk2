"""Synthetic actual-source clean-patch codec/cache/undo/save/compositor proof; no inference."""
import argparse
import copy
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
from types import SimpleNamespace

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, run, snapshot, unpack
from app.ui.commands.inpaint import PatchInsertCommand


def verify(binary, qt_binary, output):
    output = output.resolve()
    assert output != ROOT / "build" and output.is_relative_to(ROOT / "build"), "new directory under ignored build required"
    output.mkdir(parents=True, exist_ok=False)
    os.environ.setdefault("QT_QPA_PLATFORM", "windows" if os.name == "nt" else "offscreen")
    from PySide6.QtWidgets import QApplication
    application = QApplication.instance() or QApplication([])
    pages = []
    for number in range(2):
        path = output / f"source-{number}.png"
        Image.new("RGB", (32, 24), "white").save(path)
        pages.append(path.resolve())
    source = output / "source.mxpr"
    subprocess.run([str(qt_binary.resolve()), "--import", str(source.resolve()), "Auto", "Thai", *map(str, pages)], check=True)
    reference = PatchInsertCommand(
        SimpleNamespace(temp_dir=str(output.resolve()), image_viewer=SimpleNamespace(_scene=None)),
        [dict(bbox=[3, 4, 2, 3], image=np.full((3, 2, 3), [34, 78, 123], dtype=np.uint8))],
        "synthetic.png", display=False,
    )
    prop = reference.properties_list[0]
    png = Path(prop["png_path"])
    png_bytes = png.read_bytes()
    png_hash = hashlib.sha256(png_bytes).hexdigest()
    assert prop["hash"] == hashlib.sha256(png_bytes + b"[3, 4, 2, 3]").hexdigest()
    old_path = output / "manual.png"
    Image.new("RGB", (2, 2), (0, 255, 0)).save(old_path)
    old_bytes = old_path.read_bytes()
    old_hash = hashlib.sha256(old_bytes).hexdigest()
    old_patch = dict(bbox=[0, 0, 2, 2], png_hash=old_hash, hash="manual", future=msgpack.ExtType(22, b"preserve"))
    with sqlite3.connect(source) as conn:
        rows = conn.execute("SELECT page_path,row_blob FROM page_state ORDER BY rowid").fetchall()
        for key, payload in rows:
            row = unpack(payload)
            row["patches"] = [old_patch]
            row["future"] = dict(payload=msgpack.ExtType(21, b"unknown"))
            row["image_state"]["blk_list"] = [dict(type="textblock", data=dict(object_id="manual", text="owner source", translation="owner translation", future=b"owner"))]
            conn.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (msgpack.packb(row, use_bin_type=True), key))
        conn.execute("INSERT INTO blobs VALUES(?, 'patch', '.png', ?, ?)", (old_hash, len(old_bytes), old_bytes))
        conn.execute("CREATE TABLE future_table (identity TEXT, data BLOB)")
        conn.execute("INSERT INTO future_table VALUES('owner', ?)", (b"preserve",))
    original = snapshot(source)
    original_digest = digest(source)
    action = dict(action="apply_clean_patches", patches=[dict(bbox=[3, 4, 2, 3], png_file=str(png.resolve()))] * 2)
    action_file = output / "actions.json"
    undone = output / "undone.mxpr"
    run(binary, source, undone, 0, [action, dict(action="navigate", ordinal=1), action, dict(action="undo"), dict(action="undo")], action_file)
    assert snapshot(undone) == original, "Exact undo must include omission of undo-only new blobs"
    applied = output / "applied.mxpr"
    result = run(binary, source, applied, 0, [action, dict(action="navigate", ordinal=1), action, dict(action="undo"), dict(action="undo"), dict(action="redo"), dict(action="redo"), action], action_file)
    status = json.loads(result.stdout)
    assert status["history"]["undo"] == 2 and status["history"]["bytes"] < 2048
    actual = snapshot(applied)
    for table in original:
        if table not in ("page_state", "blobs"):
            assert actual[table] == original[table], table
    for key, payload in actual["page_state"]:
        expected = copy.deepcopy(unpack(dict(original["page_state"])[key]))
        expected["patches"].append(dict(bbox=[3, 4, 2, 3], png_hash=png_hash, hash=prop["hash"]))
        assert unpack(payload) == expected, key
        assert "png_path" not in unpack(payload)["patches"][-1]
    assert actual["blobs"] == original["blobs"] + [(png_hash, "patch", ".png", len(png_bytes), png_bytes)]
    # Save a reopened document once more: no session staging or temporary paths may be needed.
    reopened = output / "reopened.mxpr"
    run(binary, applied, reopened, 0, [], action_file)
    assert snapshot(reopened) == actual
    for ordinal in range(2):
        rendered = output / f"render-{ordinal}"
        subprocess.run([str(qt_binary.resolve()), "--project-page", str(reopened.resolve()), str(ordinal), str(rendered.resolve())], check=True)
        expected_image = Image.new("RGB", (32, 24), "white")
        expected_image.paste(Image.open(old_path).convert("RGB"), (0, 0))
        expected_image.paste(Image.open(png).convert("RGB"), (3, 4))
        assert np.array_equal(np.asarray(Image.open(rendered / "page.png").convert("RGB")), np.asarray(expected_image))
    invalid = output / "invalid.mxpr"
    bad_action = dict(action="apply_clean_patches", patches=[dict(bbox=[3, 4, 99, 3], png_file=str(png.resolve()))])
    run(binary, source, invalid, 0, [action, bad_action], action_file, fail=True)
    assert not invalid.exists()
    assert digest(source) == original_digest
    report = dict(passed=True, pages=2, source_command_cache_hash_exact=True, source_png_codec=True, exact_undo=True, history_steps=2, history_bytes=status["history"]["bytes"], deduplicated_blob=True, unknown_data_preserved=True, save_reopen_exact=True, compositor_exact_pages=2, malformed_batch_rejected=True, source_unchanged=True)
    (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report))
    assert application is not None


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--qt-binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    verify(args.binary, args.qt_binary, args.output)
