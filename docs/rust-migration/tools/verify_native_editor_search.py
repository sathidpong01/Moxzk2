"""Synthetic two-page native search/replace and independent source-codec oracle.

Prepare from the existing translation fixture, then run --self-test-search and
check its saved project and compositor exports. No processing model is invoked.
Legacy Python and SQLite inspect temporary SQLite copies of v3 saves; native
save/reopen evidence still refers to the unchanged canonical output.
"""
import argparse
import copy
import json
import os
from pathlib import Path
import re
from contextlib import closing
import sqlite3
import subprocess
import sys
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, snapshot, unpack, to_sqlite, cleanup_sqlite_copy
from verify_native_editor_clean import build_directory, qt_app
from verify_native_editor_content import fixture_state

TEXT = "Hello Hello 😀 Hello"
SECOND_TEXT = "HELLO hello"
SECOND_KEY = "imported/000001/search-second.png"


def utf16_position(text, offset):
    return len(text[:offset].encode("utf-16-le")) // 2


def rich_fixture_html():
    from PySide6.QtGui import QTextDocument
    document = QTextDocument()
    document.setHtml(
        '<html><body style="font-family:Tahoma; font-size:18pt; font-weight:400; '
        'font-style:normal; color:#17253a;">'
        '<p><span style="font-weight:700;">Hello</span> '
        '<span style="font-style:italic;">Hello</span> 😀 Hello</p></body></html>'
    )
    assert document.toPlainText() == TEXT
    return document.toHtml()


def prepare(source, output):
    application = qt_app()
    metadata, before, key, row = fixture_state(source)
    assert metadata["translation_fixture"]
    source_hash = digest(source)
    output = build_directory(output, new=True)
    destination = output / "source.mxpr"
    blocks = row["image_state"]["blk_list"]
    for block, text in zip(blocks[:2], (TEXT, SECOND_TEXT)):
        block["data"].update(text=text, translation=text)
    item = row["image_state"]["viewer_state"]["text_items_state"][0]
    item["text"] = rich_fixture_html()
    item["selection_outlines"] = [
        {"type": "selection_outline_info", "data": {
            "start": start, "end": end,
            "color": {"type": "qcolor", "data": "#ffabcdef"},
            "width": 1.5, "type": "selection",
        }} for start, end in [(6, 11), (15, 20)]
    ]
    second = copy.deepcopy(row)
    for block in second["image_state"]["blk_list"]:
        identity = block["data"].get("object_id")
        if identity:
            block["data"]["object_id"] = "page-1-" + identity
    for second_item in second["image_state"]["viewer_state"]["text_items_state"]:
        second_item["object_id"] = "page-1-" + second_item["object_id"]
    manifest = unpack(before["project_manifest"][0][1])
    assert manifest["original_image_files"] == [key]
    manifest["original_image_files"].append(SECOND_KEY)
    manifest["current_history_index"][SECOND_KEY] = manifest["current_history_index"].get(key, 0)
    with sqlite3.connect(source.resolve().as_uri() + "?mode=ro", uri=True) as original, sqlite3.connect(destination) as target:
        original.backup(target)
        target.execute("UPDATE page_state SET row_blob=? WHERE page_path=?", (msgpack.packb(row, use_bin_type=True), key))
        target.execute("INSERT INTO page_state(page_path,row_blob) VALUES (?,?)", (SECOND_KEY, msgpack.packb(second, use_bin_type=True)))
        target.execute("UPDATE project_manifest SET manifest_blob=?", (msgpack.packb(manifest, use_bin_type=True),))
    assert digest(source) == source_hash
    metadata.update(source=str(destination), source_sha256=digest(destination),
                    seed_source=str(source.resolve()), seed_source_sha256=source_hash,
                    search_fixture=True, search_pages=2, search_occurrences=10,
                    case_sensitive_regex_occurrences=6)
    (output / "fixture.json").write_text(json.dumps(metadata, indent=2) + "\n", encoding="utf-8")
    prepared = snapshot(destination)
    for table in before:
        if table not in ("project_manifest", "page_state"):
            assert prepared[table] == before[table], table
    assert [unpack(blob) for _, blob in prepared["page_state"]] == [row, second]
    assert application is not None
    return metadata


def run_native(binary, source, output):
    output = build_directory(output)
    assert not output.exists(), "proof directory must be new"
    metadata = json.loads((source.parent / "fixture.json").read_text(encoding="utf-8"))
    assert metadata["search_fixture"] and digest(source) == metadata["source_sha256"]
    environment = os.environ.copy()
    stage = binary.resolve().parent
    windows = environment.get("SystemRoot", "C:/Windows")
    environment["PATH"] = str(stage) + ";" + windows + "/System32;" + windows
    environment["QT_PLUGIN_PATH"] = str(stage)
    environment["QT_QPA_PLATFORM_PLUGIN_PATH"] = str(stage / "platforms")
    environment["QT_QPA_PLATFORM"] = "windows"
    completed = subprocess.run(
        [str(binary.resolve()), "--self-test-search", str(source.resolve()), str(output.resolve())],
        env=environment, capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=180, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    output.mkdir(parents=True, exist_ok=True)
    (output / "native-stdout.txt").write_text(completed.stdout, encoding="utf-8")
    (output / "native-stderr.txt").write_text(completed.stderr, encoding="utf-8")
    assert completed.returncode == 0, completed.stderr
    return output


def expected_lettering(item):
    """Apply Python matches at Qt UTF-16 positions, including the post-emoji hit."""
    from PySide6.QtCore import Qt
    from PySide6.QtGui import QColor, QTextCursor, QTextDocument
    from PySide6.QtWidgets import QGraphicsTextItem
    rendered = QGraphicsTextItem()
    option = rendered.document().defaultTextOption()
    option.setTextDirection(Qt.LayoutDirection(item["direction"]))
    rendered.document().setDefaultTextOption(option)
    rendered.setHtml(item["text"])
    rendered.setDefaultTextColor(QColor(item["text_color"]))
    document = QTextDocument()
    document.setHtml(rendered.toHtml())
    plain = document.toPlainText()
    assert plain == TEXT
    matches = list(re.finditer(r"(H)(ello)", plain))
    assert len(matches) == 3
    for match in reversed(matches):
        start = utf16_position(plain, match.start())
        end = utf16_position(plain, match.end())
        cursor = QTextCursor(document)
        cursor.setPosition(start)
        cursor.movePosition(QTextCursor.MoveOperation.NextCharacter, QTextCursor.MoveMode.KeepAnchor)
        char_format = cursor.charFormat()
        cursor.setPosition(start)
        cursor.setPosition(end, QTextCursor.MoveMode.KeepAnchor)
        cursor.insertText(match.group(1) + "i", char_format)
    assert document.toPlainText() == "Hi Hi 😀 Hi"
    return document.toHtml()


def assert_rich_formats(html, text):
    from PySide6.QtGui import QFont, QTextCursor, QTextDocument
    document = QTextDocument()
    document.setHtml(html)
    assert document.toPlainText() == text
    words = list(re.finditer("Hello|Hi", text))
    assert len(words) == 3
    formats = []
    for word in words:
        cursor = QTextCursor(document)
        cursor.setPosition(utf16_position(text, word.start()))
        cursor.movePosition(QTextCursor.MoveOperation.NextCharacter, QTextCursor.MoveMode.KeepAnchor)
        formats.append(cursor.charFormat())
    assert formats[0].fontWeight() == QFont.Weight.Bold and not formats[0].fontItalic()
    assert formats[1].fontItalic() and formats[1].fontWeight() == QFont.Weight.Normal
    assert formats[2].fontWeight() == QFont.Weight.Normal and not formats[2].fontItalic()


def verify_cases(output):
    from app.controllers.search_replace import (
        SearchOptions, compile_search_pattern, _vscode_regex_replacement_to_python,
        _apply_preserve_case,
    )
    from PySide6.QtGui import QColor, QTextCursor, QTextDocument
    from PySide6.QtWidgets import QGraphicsTextItem
    checks = json.loads((output / "search-cases.json").read_text(encoding="utf-8"))
    assert checks["passed"] and checks["count"] == len(checks["cases"])
    compared = 0
    for case in checks["cases"]:
        request = case["request"]
        if case["name"] == "bounded_regex_execution":
            assert case["error"] and "execution" in case["message"]
            continue  # Python re has no execution bound; do not run the catastrophic expression.
        if case["name"] == "canonical_content_mismatch":
            assert case["error"] and "differ beyond whitespace" in case["message"]
            continue
        try:
            pattern = compile_search_pattern(SearchOptions(
                query=request.get("query", ""), replace=request.get("replacement", ""),
                regex=request.get("regex", False), match_case=request.get("match_case", False),
                whole_word=request.get("whole_word", False), preserve_case=request.get("preserve_case", False)))
            if request.get("regex") and "replacement" in request:
                pattern.sub(_vscode_regex_replacement_to_python(request["replacement"]), "")
        except (re.error, IndexError, ValueError):
            if request.get("op") != "plain":
                assert case["error"], case["name"]
                continue
        assert not case["error"], case["name"]
        result = case["result"]
        document = None
        if "item" in request:
            rendered = QGraphicsTextItem()
            rendered.setHtml(request["item"]["text"])
            rendered.setDefaultTextColor(QColor(request["item"]["text_color"]))
            document = QTextDocument()
            document.setHtml(rendered.toHtml())
            actual = document.toPlainText()
            text = request.get("canonical_text", actual)
        else:
            text = actual = request["text"]
        assert result["plain_text"] == text, case["name"]
        if request.get("op") == "plain":
            compared += 1
            continue
        matches = [match for match in pattern.finditer(text) if match.start() != match.end()]
        spans = [(utf16_position(text, match.start()), utf16_position(text, match.end()), match.group()) for match in matches]
        assert [(m["start_utf16"], m["end_utf16"], m["matched"]) for m in result["matches"]] == spans, case["name"]
        if "replacement" in request:
            chosen = matches if "nth" not in request else matches[request["nth"]:request["nth"]+1]
            changed = text
            for match in reversed(chosen):
                replacement = request["replacement"]
                if request.get("regex"):
                    replacement = match.expand(_vscode_regex_replacement_to_python(replacement))
                if request.get("preserve_case"):
                    replacement = _apply_preserve_case(match.group(), replacement)
                changed = changed[:match.start()] + replacement + changed[match.end():]
                if document is not None:
                    left, right = match.start(), match.end()
                    if "canonical_text" in request:
                        positions = [i for i, char in enumerate(actual) if not char.isspace()]
                        first = sum(not char.isspace() for char in text[:left])
                        last = sum(not char.isspace() for char in text[:right])
                        left, right = positions[first], positions[last-1]+1
                    cursor = QTextCursor(document)
                    cursor.setPosition(utf16_position(actual, left))
                    cursor.movePosition(QTextCursor.MoveOperation.NextCharacter, QTextCursor.MoveMode.KeepAnchor)
                    char_format = cursor.charFormat()
                    cursor.setPosition(utf16_position(actual, left))
                    cursor.setPosition(utf16_position(actual, right), QTextCursor.MoveMode.KeepAnchor)
                    cursor.insertText(replacement, char_format)
            assert result["count"] == len(chosen), case["name"]
            assert result["text"] == (document.toPlainText() if document else changed), case["name"]
            if document is not None:
                assert result["html"] == document.toHtml(), case["name"]
        compared += 1
    return dict(native_cases=checks["count"], source_pattern_or_Qt_comparisons=compared,
                regex_execution_limit_visible=True)


def verify(source, output):
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection
    from verify_native_export import reference_page, source_namer, compare_encoded
    application = qt_app()
    case_report = verify_cases(output)
    metadata = json.loads((source.parent / "fixture.json").read_text(encoding="utf-8"))
    assert metadata["search_fixture"] and metadata["search_occurrences"] == 10
    before = snapshot(source)
    after = snapshot(output / "edited.mxpr")
    assert before.keys() == after.keys()
    for table in before:
        if table != "page_state":
            assert before[table] == after[table], table
    before_rows, after_rows = dict(before["page_state"]), dict(after["page_state"])
    assert len(before_rows) == 2 and before_rows.keys() == after_rows.keys()
    for field in ("text", "translation"):
        occurrences = sum(
            len(re.findall("Hello", block["data"].get(field, ""), re.IGNORECASE))
            for payload in before_rows.values()
            for block in unpack(payload)["image_state"]["blk_list"]
        )
        assert occurrences == 10, (field, occurrences)
    for key, payload in before_rows.items():
        original = unpack(payload)
        expected = copy.deepcopy(original)
        assert len(expected["image_state"]["blk_list"]) == 4
        expected["image_state"]["blk_list"][0]["data"]["translation"] = "Hi Hi 😀 Hi"
        item = expected["image_state"]["viewer_state"]["text_items_state"][0]
        assert_rich_formats(item["text"], TEXT)
        item["text"] = expected_lettering(item)
        for outline, (start, end) in zip(item["selection_outlines"], [(3, 5), (9, 11)]):
            outline["data"].update(start=start, end=end)
        actual = unpack(after_rows[key])
        assert actual == expected, (key, "unexpected canonical, rich HTML, outlines, style, baseline or unknown data")
        assert_rich_formats(actual["image_state"]["viewer_state"]["text_items_state"][0]["text"], "Hi Hi 😀 Hi")
    result = json.loads((output / "result.json").read_text(encoding="utf-8"))
    assert result["history"]["undo"] == 1 and result["history"]["redo"] == 0
    sqlite_path, temp_dir = to_sqlite(output / 'edited.mxpr')
    try:
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            assert len(session.pages) == 2
            for page in session.pages:
                assert len(page.blk_list) == 4
                assert page.blk_list[0].text == TEXT and page.blk_list[0].translation == "Hi Hi 😀 Hi"
                assert page.blk_list[1].text == SECOND_TEXT and page.blk_list[1].translation == SECOND_TEXT
        finally:
            close_cached_connection()
        proof = output / "independent-search"
        proof.mkdir(exist_ok=False)
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + "?mode=ro", uri=True)) as connection:
            assert connection.execute("PRAGMA integrity_check").fetchall() == [("ok",)]
            pixels, key = reference_page(connection, unpack(after["project_manifest"][0][1]), 0, proof)
    finally:
        cleanup_sqlite_copy(temp_dir)
    assert np.array_equal(pixels, np.array(Image.open(output / "edited.png").convert("RGB")))
    with zipfile.ZipFile(output / "selected.zip") as archive:
        name = source_namer()(1, key)
        assert archive.namelist() == [name] and archive.testzip() is None
        native = proof / name
        native.write_bytes(archive.read(name))
        compare_encoded(native, proof / ("reference-" + name), pixels, Path(name).suffix[1:])
    assert digest(source) == metadata["source_sha256"]
    assert digest(Path(metadata["seed_source"])) == metadata["seed_source_sha256"]
    report = dict(passed=True, pages=2, canonical_case_insensitive_occurrences=10,
                  regex_case_sensitive_replacements=6, rich_UTF16_HTML_and_partial_outlines_exact=True,
                  source_manual_legacy_AI_baselines_unknown_geometry_style_exact=True,
                  one_cross_page_undo_command=True, python_session_reopen_integrity=True,
                  source_compositor_PNG_selected_ZIP_exact=True, source_and_seed_unchanged=True,
                  live_model_calls=0, physical_IME="not tested")
    report.update(case_report)
    (output / "independent-data.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    assert application is not None
    return report


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--prepare", action="store_true")
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--binary", type=Path)
    args = parser.parse_args()
    if args.prepare and args.verify_only:
        parser.error("choose --prepare or --verify-only")
    if not args.prepare and not args.verify_only and not args.binary:
        parser.error("--binary is required to run the native fixture")
    if args.prepare:
        report = prepare(args.source, args.output)
    else:
        proof_directory = args.output if args.verify_only else run_native(args.binary, args.source, args.output)
        report = verify(args.source, proof_directory)
    print(json.dumps(report, indent=2))
