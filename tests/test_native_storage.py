"""Native storage integration uses the explicitly built development executable."""
import importlib.util
from pathlib import Path

import msgpack
import pytest

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('native_storage_oracle', ROOT / 'docs/rust-migration/tools/verify_native_storage.py')
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)
BINARY = ROOT / 'rust/spikes/storage/target/release/moxzk-storage-spike.exe'


def test_synthetic_current_tags_decode_with_original_python_codec():
    from app.projects.parsers import ProjectDecoder
    raw = oracle.synthetic_state()
    decoded = msgpack.unpackb(oracle.pack(raw), object_hook=ProjectDecoder().decode, raw=False)
    assert decoded['blk_list'][0].translation == 'สวัสดี'
    assert decoded['viewer_state']['text_items_state'][0]['object_id'] == 'stable-001'


@pytest.fixture
def native_fixtures(tmp_path):
    if not BINARY.is_file():
        pytest.skip('Build rust/spikes/storage in release mode for native integration tests')
    fixtures = tmp_path / 'fixtures'
    fixtures.mkdir()
    return oracle.fixtures(fixtures)


@pytest.mark.parametrize('index', [0, 1, 2])
def test_native_copy_edit_and_semantic_roundtrip(native_fixtures, tmp_path, index):
    directory = tmp_path / f'case-{index}'
    directory.mkdir()
    report = oracle.check_project(BINARY, native_fixtures[index], directory)
    assert report['semantic_copy'] and report['native_page_edit'] and report['source_unchanged']


def test_corruption_and_unsafe_archives_do_not_publish_outputs(native_fixtures, tmp_path):
    directory = tmp_path / 'corruption'
    directory.mkdir()
    assert oracle.corruption_checks(BINARY, native_fixtures[0], directory) == 6


@pytest.mark.parametrize('page_count', [0, 128])
def test_empty_and_chapter_page_order_preserved(native_fixtures, tmp_path, page_count):
    import sqlite3
    source = tmp_path / f'chapter-{page_count}.mxpr'
    with sqlite3.connect(native_fixtures[0]) as conn, sqlite3.connect(source) as output:
        conn.backup(output)
        manifest = oracle.unpack(output.execute('SELECT manifest_blob FROM project_manifest').fetchone()[0])
        row = output.execute('SELECT row_blob FROM page_state').fetchone()[0]
        keys = [f'C:/Unicode/หน้า {index:03}.webp' for index in range(page_count)]
        manifest['original_image_files'] = keys
        if not page_count:
            manifest['unique_images'] = {}
        output.execute('UPDATE project_manifest SET manifest_blob=?', (oracle.pack(manifest),))
        output.execute('DELETE FROM page_state')
        output.executemany('INSERT INTO page_state VALUES(?,?)', [(key, row) for key in keys])
    before = oracle.sha(source)
    dest = tmp_path / f'chapter-{page_count}-copy.mxpr'
    oracle.native(BINARY, 'copy', source, dest)
    assert oracle.native(BINARY, 'inspect', dest)['pages'] == page_count
    oracle.compare_sqlite_copy(source, dest)
    assert oracle.sha(source) == before


def test_failed_edit_does_not_publish_or_change_last_good(native_fixtures, tmp_path):
    import json
    source = native_fixtures[0]
    before = oracle.sha(source)
    patch = tmp_path / 'bad-reference.json'
    patch.write_text(json.dumps({'path': ['image_file_ref'], 'value': 999}), encoding='utf-8')
    destination = tmp_path / 'failed-edit.mxpr'
    oracle.native(BINARY, 'patch-page', source, destination, 0, patch, fail=True)
    assert not destination.exists()
    assert oracle.sha(source) == before
