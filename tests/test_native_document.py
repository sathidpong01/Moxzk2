"""Run the native geometry/undo proof against a synthetic persisted project."""
import importlib.util
from pathlib import Path
import sqlite3
import msgpack
import pytest

ROOT = Path(__file__).resolve().parents[1]
BINARY = ROOT / "rust/spikes/document/target/release/moxzk-document-spike.exe"

@pytest.mark.skipif(not BINARY.is_file(), reason="Build native document spike first")
def test_native_document_edits_undo_atomic_failures_and_unknown_values(tmp_path):
    for name in ["verify_native_storage", "verify_native_document"]:
        spec = importlib.util.spec_from_file_location(name, ROOT / f"docs/rust-migration/tools/{name}.py")
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        if name == "verify_native_storage":
            storage = module
        else:
            document = module
    source = tmp_path / "source.mxpr"
    # No assets needed for the persisted editing contract.
    manifest = {"original_image_files": ["synthetic-page", "second-page"], "unique_images": {}, "webtoon_mode": False}
    row = {"image_state": {"viewer_state": {"text_items_state": [dict(object_id="synthetic-object", text="Plain synthetic", position={"type": "tuple", "data": [10, 20]}, rotation=0, scale=1, width=100)]}, "blk_list": []},
           "image_file_ref": None, "image_data_ref": None, "image_history_refs": [], "in_memory_history_refs": [], "patches": [], "future_field": {"bytes": b"opaque"}}
    with sqlite3.connect(source) as connection:
        storage.schema(connection)
        connection.execute("INSERT INTO project_manifest VALUES(1,?)", (storage.pack(manifest),))
        connection.execute("INSERT INTO page_state VALUES(?,?)", ("synthetic-page", storage.pack(row)))
        connection.execute("INSERT INTO page_state VALUES(?,?)", ("second-page", storage.pack(row)))
        connection.execute("INSERT INTO future_extension VALUES(2,?)", (b"unknown table bytes",))
    report = document.verify(BINARY, source, tmp_path / "proof")
    assert report["passed"] and report["source_unchanged"]
    assert report["multipage_dirty_navigation_undo_save_reopen_exact"]
