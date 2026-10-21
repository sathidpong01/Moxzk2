"""Independent source-codec oracle for native paired source/translation editing.

Prepare only from an existing ignored synthetic clean fixture; run the native
--self-test-content separately, then verify its saved data and real source export.
No native executable, processing model, or provider is invoked by this helper.
"""
import argparse
import copy
import json
from pathlib import Path
import sqlite3
import sys
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, snapshot, unpack
from verify_native_editor_clean import build_directory, qt_app


def fixture_state(source):
    source = source.resolve()
    build_directory(source.parent)
    metadata = json.loads((source.parent / "fixture.json").read_text(encoding="utf-8"))
    assert metadata["source_sha256"] == digest(source), "synthetic fixture changed"
    assert metadata["seeded_regions"] == 4 and metadata["seeded_manual_items"] == 1
    assert metadata["seeded_patches"] == 1
    data = snapshot(source)
    assert len(data["page_state"]) == 1 and "owner_unknown" in data
    key, payload = data["page_state"][0]
    row = unpack(payload)
    blocks = row["image_state"]["blk_list"]
    items = row["image_state"]["viewer_state"]["text_items_state"]
    assert len(blocks) == 4 and len(items) == 1 and len(row["patches"]) == 1
    assert isinstance(row["owner_unknown"], msgpack.ExtType)
    assert items[0]["font_family"] == "Tahoma" and items[0]["bold"]
    assert items[0]["object_id"] == blocks[0]["data"]["object_id"]
    return metadata, data, key, row


def prepare(source, output):
    metadata, _, key, row = fixture_state(source)
    assert "synthetic.png" in metadata["image"], "only synthetic fixture preparation is supported"
    source_hash = digest(source)
    output = build_directory(output, new=True)
    destination = output / "source.mxpr"
    with sqlite3.connect(source.resolve().as_uri()+"?mode=ro", uri=True) as original:
        with sqlite3.connect(destination) as target:
            original.backup(target)
            block = row["image_state"]["blk_list"][0]["data"]
            block["story_generated_translation"] = "AI baseline untouched"
            block["story_previous_translation"] = "previous baseline"
            target.execute("UPDATE page_state SET row_blob=? WHERE page_path=?",
                           (msgpack.packb(row, use_bin_type=True), key))
    assert digest(source) == source_hash, "seed source changed"
    metadata.update(source=str(destination), source_sha256=digest(destination),
                    seed_source=str(source.resolve()), seed_source_sha256=source_hash)
    (output / "fixture.json").write_text(json.dumps(metadata, indent=2)+"\n", encoding="utf-8")
    _, actual, _, saved = fixture_state(destination)
    expected = snapshot(source)
    for table in expected:
        if table != "page_state":
            assert actual[table] == expected[table], table
    assert saved == row
    return metadata


def replay(original, actions):
    """Replay only content edits and bounded undo; reject unexpected mutations."""
    expected = copy.deepcopy(original)
    undo, redo = [], []
    linked_edits, orphan_edits, source_only_edits, paired_edits = 0, 0, 0, 0
    for action in actions:
        kind = action["action"]
        if kind == "undo":
            assert undo, "undo without a recorded content edit"
            redo.append(expected)
            expected = undo.pop()
        elif kind == "redo":
            assert redo, "redo without a recorded undo"
            undo.append(expected)
            expected = redo.pop()
        elif kind in ("edit", "edit_region_text"):
            before = copy.deepcopy(expected)
            blocks = expected["image_state"]["blk_list"]
            items = expected["image_state"]["viewer_state"]["text_items_state"]
            if kind == "edit":
                assert not action["fields"], "content fixture must not change geometry/style metadata"
                matched = [item for item in items if item["object_id"] == action["id"]]
                assert len(matched) == 1
                item = matched[0]
                matches = [block["data"] for block in blocks
                           if block["data"]["object_id"] == action["id"]]
                assert len(matches) == 1
                block = matches[0]
                if "plain_text" in action:
                    from PySide6.QtGui import QTextDocument
                    document = QTextDocument()
                    document.setHtml(action["text"])
                    assert document.toPlainText() == action["plain_text"], "HTML/plain action mismatch"
                    item["text"] = action["text"]
                    item["selection_outlines"] = [
                        {"type": "selection_outline_info", "data": dict(outline, color={"type": "qcolor", "data": outline["color"]})}
                        for outline in action["selection_outlines"]]
                    block["translation"] = action["plain_text"]
                else:
                    assert action["text"] == item["text"], "source-only action rewrote rendered HTML"
                    assert "source_text" in action
                    source_only_edits += 1
                linked_edits += 1
            else:
                index = action["index"]
                assert isinstance(index, int) and 0 <= index < len(blocks)
                block = blocks[index]["data"]
                assert block.get("object_id") == action["expected_object_id"]
                assert not any(item["object_id"] == block["object_id"] for item in items)
                if "translation" in action:
                    block["translation"] = action["translation"]
                orphan_edits += 1
            if "source_text" in action:
                block["text"] = action["source_text"]
                if "plain_text" in action or "translation" in action:
                    paired_edits += 1
            if before != expected:
                undo.append(before)
                redo.clear()
        else:
            assert kind in ("save", "export_image", "export_zip", "page"), f"unexpected content-test action: {kind}"
    assert linked_edits and orphan_edits and source_only_edits and paired_edits
    return expected, len(undo), len(redo)


def preserved_prefix_style(original_html, edited_html):
    from PySide6.QtGui import QTextCursor, QTextDocument
    original, edited = QTextDocument(), QTextDocument()
    original.setHtml(original_html)
    edited.setHtml(edited_html)
    prefix = original.toPlainText()
    assert edited.toPlainText() == prefix + " combined แปล <tag>& 😀"
    for position in range(1, len(prefix)+1):
        old_cursor, new_cursor = QTextCursor(original), QTextCursor(edited)
        old_cursor.setPosition(position)
        new_cursor.setPosition(position)
        old_format, new_format = old_cursor.charFormat(), new_cursor.charFormat()
        for property_name in ("family", "pointSizeF", "weight", "italic", "underline", "strikeOut"):
            assert getattr(old_format.font(), property_name)() == getattr(new_format.font(), property_name)(), property_name
        assert old_format.foreground() == new_format.foreground(), "existing HTML color changed"


def verify(source, output):
    from app.projects.parsers import ProjectDecoder
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    from verify_native_export import reference_page, source_namer, compare_encoded
    from PySide6.QtGui import QTextDocument
    application = qt_app()
    output = build_directory(output)
    metadata, before, key, original = fixture_state(source)
    source_hash = digest(source)
    proof = output / "independent-content"
    proof.mkdir(exist_ok=False)
    after = snapshot(output / "edited.mxpr")
    assert before.keys() == after.keys(), "table set changed"
    for table in before:
        if table != "page_state":
            assert after[table] == before[table], f"unrelated table/blob changed: {table}"
    assert len(after["page_state"]) == 1 and after["page_state"][0][0] == key
    actual = unpack(after["page_state"][0][1])
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    assert result["content_test"] is True, "requires completed native content self-test"
    expected, undo_count, redo_count = replay(original, result["actions"])
    assert actual == expected, "saved content differs from independent action replay"
    assert result["history"]["undo"] == undo_count and result["history"]["redo"] == redo_count
    assert undo_count == 3 and redo_count == 0, "expected three bounded content commands"
    assert sum(a["action"] == "undo" for a in result["actions"]) == 3
    assert sum(a["action"] == "redo" for a in result["actions"]) == 3
    assert result["save_reopen_pixel_equal"] and result["export_equal"]
    first = actual["image_state"]["blk_list"][0]["data"]
    assert first["story_generated_translation"] == "AI baseline untouched"
    assert first["story_previous_translation"] == "previous baseline"
    assert first["text"] == "ต้นฉบับ combined 😀"
    assert any(b["data"]["text"] == "ต้นฉบับ orphan 😀" and b["data"]["translation"] == "คำแปล orphan <tag>& 😀"
               for b in actual["image_state"]["blk_list"][1:])
    preserved_prefix_style(original["image_state"]["viewer_state"]["text_items_state"][0]["text"],
                           actual["image_state"]["viewer_state"]["text_items_state"][0]["text"])
    document = QTextDocument()
    document.setHtml(original["image_state"]["viewer_state"]["text_items_state"][0]["text"])
    assert document.toPlainText() != original["image_state"]["blk_list"][0]["data"]["translation"]
    decoded = msgpack.unpackb(after["page_state"][0][1], raw=False, object_hook=ProjectDecoder().decode)
    blocks = decoded["image_state"]["blk_list"]
    assert len(blocks) == 4 and len(decoded["image_state"]["viewer_state"]["text_items_state"]) == 1
    session = ProjectSession()
    try:
        session.open(str(output / "edited.mxpr"))
        reopened = session.pages[0].blk_list
        assert [(b.object_id, b.text, b.translation, b.story_generated_translation, b.story_previous_translation) for b in reopened] == [
            (b.object_id, b.text, b.translation, b.story_generated_translation, b.story_previous_translation) for b in blocks]
    finally:
        close_cached_connection()
    with sqlite3.connect((output / "edited.mxpr").resolve().as_uri()+"?mode=ro", uri=True) as connection:
        assert connection.execute("PRAGMA integrity_check").fetchall() == [("ok",)]
        raw, _ = reference_page(connection, unpack(after["project_manifest"][0][1]), 0, proof)
    with Image.open(output / "edited.png") as image:
        assert np.array_equal(raw, np.array(image.convert("RGB"))), "Python full compositor/export pixels differ"
    with zipfile.ZipFile(output / "selected.zip") as archive:
        name = source_namer()(1, key)
        assert archive.namelist() == [name] and archive.testzip() is None
        assert archive.infolist()[0].compress_type == zipfile.ZIP_STORED
        member = proof / name
        member.write_bytes(archive.read(name))
        compare_encoded(member, proof / ("reference-"+name), raw, Path(name).suffix[1:])
    assert digest(source) == source_hash
    assert digest(Path(metadata["seed_source"])) == metadata["seed_source_sha256"]
    report = dict(passed=True, canonical_text_and_manual_translation_exact=True,
                  paired_edits_one_undo=True, source_only_differing_translation_preserved=True,
                  region_only_without_rendered_creation=True, ai_story_baselines_exact=True,
                  unrelated_metadata_styles_outlines_tables_blobs_exact=True,
                  retained_rendered_prefix_qtextdocument_font_style_exact=True,
                  python_decoder_and_session_reopen=True, sqlite_integrity=True,
                  full_source_compositor_png_selected_zip_exact=True,
                  native_source_preedit_pending_checks_completed=True,
                  source_and_seed_unchanged=True, physical_ime="not tested")
    (output / "independent-data.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    assert application is not None
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", action="store_true")
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(prepare(args.source, args.output) if args.prepare else verify(args.source, args.output), indent=2))
