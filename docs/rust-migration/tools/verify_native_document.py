"""Development-only native field delta/undo/save-copy proof; source is read-only."""
import argparse
import copy
from contextlib import closing
import hashlib
import importlib.util
import json
from pathlib import Path
import sqlite3
import stat
import subprocess
import sys
import shutil
import tempfile
import zipfile
import msgpack

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def cleanup_sqlite_copy(temp_dir):
    if temp_dir is None:
        return
    candidate = Path(temp_dir)
    target = candidate.resolve(strict=True)
    attributes = candidate.lstat()
    if (not candidate.is_absolute() or target.parent != Path(tempfile.gettempdir()).resolve()
            or not target.name.startswith("moxzk-v3-oracle-") or target == Path(target.anchor)
            or not stat.S_ISDIR(attributes.st_mode) or candidate.is_symlink()
            or getattr(attributes, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
        raise ValueError(f"Refusing to remove non-oracle temporary directory: {temp_dir}")
    shutil.rmtree(target)

def to_sqlite(path):
    if not zipfile.is_zipfile(path):
        return path, None
    with zipfile.ZipFile(path) as z:
        assert z.testzip() is None, f"{path.name}: corrupted zip archive"
        manifest_data = json.loads(z.read("moxzk.json").decode("utf-8"))
        assert manifest_data.get("format_version") == "3.0", f"{path.name}: missing or invalid format_version in moxzk.json"
    temp_dir = tempfile.mkdtemp(prefix="moxzk-v3-oracle-")
    try:
        temp_v2 = Path(temp_dir) / f"{path.stem}-converted.mxpr"
        spike_exe = ROOT / "rust" / "spikes" / "storage" / "target" / "release" / "moxzk-storage-spike.exe"
        completed = subprocess.run([str(spike_exe), "copy", str(path.resolve()), str(temp_v2.resolve())], capture_output=True, text=True, encoding="utf-8")
        assert completed.returncode == 0, f"moxzk-storage-spike conversion failed: {completed.stderr}"
    except Exception as conversion_error:
        try:
            cleanup_sqlite_copy(temp_dir)
        except Exception as cleanup_error:
            raise conversion_error from cleanup_error
        raise
    return temp_v2, temp_dir

def snapshot(path):
    sqlite_path, temp_dir = to_sqlite(path)
    try:
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + "?mode=ro", uri=True)) as conn:
            return {name: conn.execute('SELECT * FROM "' + name.replace('"', '""') + '" ORDER BY rowid').fetchall()
                    for (name,) in conn.execute("SELECT name FROM sqlite_master WHERE type='table'")}
    finally:
        cleanup_sqlite_copy(temp_dir)

def unpack(data):
    return msgpack.unpackb(data, raw=False, strict_map_key=False)

def run(binary, source, output, ordinal, actions, action_file, fail=False):
    action_file.write_text(json.dumps(actions), encoding="utf-8")
    result = subprocess.run([str(binary.resolve()), str(source.resolve()), str(output.resolve()), str(ordinal), str(action_file.resolve())], capture_output=True, text=True, encoding="utf-8", timeout=180)
    assert (result.returncode != 0) == fail, result.stderr
    return result

def verify(binary, source, output, qt_binary=None):
    output.mkdir(parents=True, exist_ok=False)
    before_hash = digest(source)
    original = snapshot(source)
    manifest = unpack(original["project_manifest"][0][1])
    page_map = dict(original["page_state"])
    choices = []
    for ordinal, key in enumerate(manifest["original_image_files"]):
        row = unpack(page_map[key])
        items = row["image_state"].get("viewer_state", {}).get("text_items_state", [])
        if items and all(isinstance(x.get("object_id"), str) and x["object_id"] for x in items) and len({x["object_id"] for x in items}) == len(items):
            choices.append((ordinal, key, row, items[0]))
    assert choices, "No stable owner text object"
    ordinal, key, row, item = choices[0]
    object_id = item["object_id"]
    point = item.get("position", {"data": [0, 0]})
    point = point["data"] if isinstance(point, dict) else point
    fields = dict(position=[float(point[0]) + 13, float(point[1]) + 9], rotation=7.0, scale=0.95, width=250.0)
    edit = dict(action="edit", object_id=object_id, fields=fields)
    action_file = output / "actions.json"
    undone = output / "undo.mxpr"
    run(binary, source, undone, ordinal, [edit, dict(action="undo")], action_file)
    assert snapshot(undone) == original, "Undo changed persisted project values"
    edited = output / "edited.mxpr"
    result = run(binary, source, edited, ordinal, [edit, dict(action="undo"), dict(action="redo")], action_file)
    actual = snapshot(edited)
    expected_row = copy.deepcopy(row)
    expected_item = expected_row["image_state"]["viewer_state"]["text_items_state"][0]
    expected_item.update(fields)
    expected_item["position"] = {"type": "tuple", "data": fields["position"]}
    for table, entries in original.items():
        if table != "page_state":
            assert actual[table] == entries, f"Changed {table}"
    for page_key, payload in actual["page_state"]:
        assert unpack(payload) == (expected_row if page_key == key else unpack(page_map[page_key]))
    edited_hash = digest(edited)
    run(binary, source, edited, ordinal, [edit], action_file, fail=True)
    assert digest(edited) == edited_hash
    failures = [
        [dict(action="edit", object_id="missing", fields=fields)],
        [dict(action="edit", object_id=object_id, fields={"position": [0], "rotation": 2})],
        [dict(action="edit", object_id=object_id, fields={"scale": 0})],
        [dict(action="edit", object_id=object_id, fields={"translation": "refused"})],
        [edit, dict(action="undo"), edit, dict(action="redo")],
    ]
    for index, actions in enumerate(failures):
        destination = output / f"failure-{index}.mxpr"
        run(binary, source, destination, ordinal, actions, action_file, fail=True)
        assert not destination.exists()
    run(binary, source, output / "missing-parent" / "copy.mxpr", ordinal, [edit], action_file, fail=True)
    reopened = output / "reopened.mxpr"
    run(binary, edited, reopened, ordinal, [], action_file)
    assert snapshot(reopened) == actual
    continued = output / "continued.mxpr"
    continued_actions = [dict(action="edit", object_id=object_id, fields={"width": 1000 + i}) for i in range(300)]
    continued_result = run(binary, source, continued, ordinal, continued_actions, action_file)
    assert json.loads(continued_result.stdout)["history"] == dict(undo=256, redo=0, bytes=json.loads(continued_result.stdout)["history"]["bytes"], evicted=44, dirty_pages=1)
    assert unpack(dict(snapshot(continued)["page_state"])[key])["image_state"]["viewer_state"]["text_items_state"][0]["width"] == 1299.0
    evicted_undo = output / "continued-undo.mxpr"
    run(binary, source, evicted_undo, ordinal, continued_actions + [dict(action="undo")] * 256, action_file)
    assert unpack(dict(snapshot(evicted_undo)["page_state"])[key])["image_state"]["viewer_state"]["text_items_state"][0]["width"] == 1043.0
    multipage_exact = False
    multipage_ordinals = []
    if len(choices) >= 2:
        second_ordinal, second_key, second_row, second_item = choices[1]
        second_edit = dict(action="edit", object_id=second_item["object_id"], fields=dict(rotation=-11.0, width=240.0))
        multi = output / "multipage.mxpr"
        multi_actions = [edit, dict(action="navigate", ordinal=second_ordinal), second_edit,
                         dict(action="navigate", ordinal=ordinal), dict(action="undo"), dict(action="redo"),
                         dict(action="navigate", ordinal=ordinal)]
        multi_result = run(binary, source, multi, ordinal, multi_actions, action_file)
        assert json.loads(multi_result.stdout)["history"]["dirty_pages"] == 2
        expected_second = copy.deepcopy(second_row)
        expected_second["image_state"]["viewer_state"]["text_items_state"][0].update(second_edit["fields"])
        multi_snapshot = snapshot(multi)
        for table, entries in original.items():
            if table != "page_state":
                assert multi_snapshot[table] == entries
        for page_key, payload in multi_snapshot["page_state"]:
            expected = expected_row if page_key == key else expected_second if page_key == second_key else unpack(page_map[page_key])
            assert unpack(payload) == expected
            if page_key not in (key, second_key):
                assert payload == page_map[page_key]
        multi_reopen = output / "multipage-reopened.mxpr"
        run(binary, multi, multi_reopen, second_ordinal, [], action_file)
        assert snapshot(multi_reopen) == multi_snapshot
        multipage_exact = True
        multipage_ordinals = [ordinal, second_ordinal]
    from app.projects.parsers import ProjectDecoder
    decoded = json.loads(json.dumps(expected_item), object_hook=ProjectDecoder().decode)
    assert decoded["position"] == tuple(fields["position"])
    assert decoded["rotation"] == 7.0 and decoded["scale"] == 0.95 and decoded["width"] == 250.0
    # A synthetic plain-text item in an ignored owner copy exercises visible styles.
    plain = output / "plain-fixture.mxpr"
    shutil.copyfile(edited, plain)
    plain_row = copy.deepcopy(expected_row)
    plain_item = plain_row["image_state"]["viewer_state"]["text_items_state"][0]
    plain_item["text"] = "Synthetic style / ภาษาไทย"
    plain_item["future_document_field"] = {"preserved": [1, True, "unknown"]}
    def replace_row(path, value):
        with sqlite3.connect(path) as connection:
            connection.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (msgpack.packb(value, use_bin_type=True), key))
    replace_row(plain, plain_row)
    style_fields = dict(font_family="Tahoma", font_size=27, text_color="#ff153555", bold=True, italic=True, underline=True, line_spacing=1.5)
    style_edit = dict(action="edit", object_id=object_id, fields=style_fields)
    styled = output / "styled.mxpr"
    run(binary, plain, styled, ordinal, [style_edit, dict(action="undo"), dict(action="redo")], action_file)
    styled_row = unpack(dict(snapshot(styled)["page_state"])[key])
    expected_plain = copy.deepcopy(plain_row)
    expected_plain_item = expected_plain["image_state"]["viewer_state"]["text_items_state"][0]
    expected_plain_item.update(style_fields)
    expected_plain_item["text_color"] = {"type": "qcolor", "data": style_fields["text_color"]}
    assert styled_row == expected_plain
    if any(tag in item.get("text", "").lower() for tag in ("<html", "<span", "<p", "<div")):
        rejected = output / "rich-style-refused.mxpr"
        run(binary, source, rejected, ordinal, [style_edit], action_file, fail=True)
        assert not rejected.exists()
    for name in ["missing-id", "duplicate-id", "history-byte-limit"]:
        malformed = output / f"{name}.mxpr"
        shutil.copyfile(plain, malformed)
        bad_row = copy.deepcopy(plain_row)
        bad_items = bad_row["image_state"]["viewer_state"]["text_items_state"]
        if name == "missing-id":
            bad_items[0].pop("object_id")
        elif name == "duplicate-id":
            bad_items.append(copy.deepcopy(bad_items[0]))
        else:
            bad_items[0]["font_family"] = "x" * 1048576
        replace_row(malformed, bad_row)
        failed = output / f"{name}-rejected.mxpr"
        run(binary, malformed, failed, ordinal, [style_edit], action_file, fail=True)
        assert not failed.exists()
    pixel_exact = None
    if qt_binary:
        spec = importlib.util.spec_from_file_location("native_page_oracle", Path(__file__).with_name("verify_native_page_text.py"))
        oracle = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(oracle)
        oracle.owner_pages(qt_binary, edited, output / "render", [ordinal], full=True)
        pixels = json.loads((output / "render/comparison.json").read_text())
        pixel_exact = all(page["pixel_exact"] for page in pixels["pages"])
        assert pixel_exact
        oracle.owner_pages(qt_binary, styled, output / "style-render", [ordinal], full=True)
        if multipage_exact:
            oracle.owner_pages(qt_binary, output / "multipage.mxpr", output / "multipage-render", multipage_ordinals, full=True)
    assert digest(source) == before_hash
    report = dict(passed=True, source_unchanged=True, source_sha256=before_hash, native_binary_sha256=digest(binary),
                  page_ordinal_zero_based=ordinal, edited_fields=list(fields), undo_project_exact=True, redo_page_exact=True,
                  all_unknown_tables_assets_blocks_history_preserved=True, malformed_edits_atomic=True,
                  failure_count=len(failures) + 2, undo_limit=256, history_byte_limit=1048576,
                  native_reopen_exact=True, python_codec_reopen=True, edited_copy_pixel_exact=pixel_exact,
                  plain_style_fields=list(style_fields), plain_style_unknown_fields_preserved=True,
                  duplicate_missing_ids_and_byte_history_limit_rejected=True,
                  live_api_calls=0, revision=json.loads(result.stdout)["revision"])
    report.update(multipage_dirty_navigation_undo_save_reopen_exact=multipage_exact,
                  multipage_ordinals=multipage_ordinals, editing_continues_after_300_actions=True,
                  oldest_undo_evicted=44)
    (output / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))
    return report

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--qt-binary", type=Path)
    args = parser.parse_args()
    verify(args.binary, args.project, args.output, args.qt_binary)
