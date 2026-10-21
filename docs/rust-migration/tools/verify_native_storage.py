"""Development-only native mxpr roundtrip oracle. Never writes the source file."""
from __future__ import annotations

import argparse
import copy
import hashlib
import json
from pathlib import Path
import sqlite3
import subprocess
import sys
import zipfile

import msgpack

ROOT = Path(__file__).resolve().parents[3]


def sha(path):
    with path.open('rb') as stream:
        digest = hashlib.file_digest(stream, 'sha256')
    return digest.hexdigest()


def unpack(payload):
    return msgpack.unpackb(payload, raw=False, strict_map_key=False)


def pack(value):
    return msgpack.packb(value, use_bin_type=True)


def native(binary, *args, fail=False):
    result = subprocess.run([str(binary), *map(str, args)], capture_output=True, text=True,
                            encoding='utf-8', timeout=180)
    if fail:
        assert result.returncode != 0, 'Expected native error'
        return result
    if result.returncode:
        raise RuntimeError(f'Native {args[0]} failed: {result.stderr.strip()}')
    return json.loads(result.stdout) if args[0] == 'inspect' else None


def snapshot(path):
    with sqlite3.connect(path.resolve().as_uri() + '?mode=ro', uri=True) as conn:
        tables = [r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table'")]
        return {name: conn.execute('SELECT * FROM "' + name.replace('"', '""') + '" ORDER BY rowid').fetchall()
                for name in tables}


def schema(conn):
    conn.executescript('''
      CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
      CREATE TABLE project_manifest(id INTEGER PRIMARY KEY, manifest_blob BLOB NOT NULL);
      CREATE TABLE page_state(page_path TEXT PRIMARY KEY, row_blob BLOB NOT NULL);
      CREATE TABLE project_state(id INTEGER PRIMARY KEY, state_blob BLOB NOT NULL);
      CREATE TABLE blobs(hash TEXT PRIMARY KEY,kind TEXT,ext TEXT,size INTEGER,data BLOB);
      CREATE TABLE source_fingerprints(path TEXT PRIMARY KEY,size INTEGER,mtime_ns INTEGER,hash TEXT);
      CREATE TABLE batch_report(id INTEGER PRIMARY KEY,report_blob BLOB);
      CREATE TABLE future_extension(id INTEGER PRIMARY KEY,payload BLOB);
    ''')
    conn.execute("INSERT INTO meta VALUES('project_format_version','2')")
    conn.execute('INSERT INTO future_extension VALUES(1,?)', (b'unknown\0payload',))


def synthetic_state():
    # All current neutral tags plus opaque future binary/ext values must survive.
    tags = [
        {'type': 'qcolor', 'data': '#ff112233'},
        {'type': 'qpainterpath', 'data': 'M 1 2 L 3 4 C 5 6 7 8 9 10'},
        {'type': 'alignmentflag', 'data': 1},
        {'type': 'layoutflag', 'data': 0},
        {'type': 'tuple', 'data': [10.0, 20.0]},
        {'type': 'numpy.ndarray', 'shape': [1, 4], 'dtype': 'int32', 'data': bytes(range(16))},
        {'type': 'numpy.scalar', 'data': 7, 'dtype': 'int32'},
        {'type': 'datetime', 'data': '2026-10-12T12:00:00'},
        {'type': 'selection_outline_info', 'data': {'start': 0, 'end': 3,
          'color': {'type': 'qcolor', 'data': '#ff112233'}, 'width': 2.0, 'type': 'selection'}},
        {'type': 'future_tag', 'data': {'binary': b'\x00\xff', 'ext': msgpack.ExtType(42, b'abc')}}]
    state = {'source_lang': 'English', 'target_lang': 'Thai', 'skip': False,
             'blk_list': [{'type': 'textblock', 'data': {'text': 'hello', 'translation': 'สวัสดี',
                          'xyxy': [1, 2, 3, 4], 'future_owner': 'manual'}}],
             'viewer_state': {'text_items_state': [{'object_id': 'stable-001', 'text': 'สวัสดี',
                               'position': tags[4], 'font_family': 'Tahoma', 'font_size': 18.0,
                               'rotation': 12.0, 'unknown_style': tags}]},
             'brush_strokes': []}
    return state


def fixtures(directory):
    page = 'C:/source/หน้า 01.webp'
    image, patch = b'original image bytes\0', b'patch image bytes\xff'
    image_hash, patch_hash = hashlib.sha256(image).hexdigest(), hashlib.sha256(patch).hexdigest()
    state = synthetic_state()
    manifest = {'original_image_files': [page], 'unique_images': {'0': {'hash': image_hash, 'name': 'หน้า 01.webp'}},
                'current_image_index': 0, 'webtoon_mode': False, 'project_memory': 'owner memory',
                'future_metadata': {'keep': b'opaque'}, 'original_ids': ['stable-001']}
    row = {'image_state': state, 'image_file_ref': 0, 'image_data_ref': 0,
           'image_history_refs': [0], 'in_memory_history_refs': [0],
           'patches': [{'bbox': [1, 2, 3, 4], 'png_hash': patch_hash, 'hash': 'patch-id', 'unknown_patch': 9}]}
    current = directory / 'synthetic-current.mxpr'
    with sqlite3.connect(current) as conn:
        schema(conn)
        conn.execute('INSERT INTO project_manifest VALUES(1,?)', (pack(manifest),))
        conn.execute('INSERT INTO page_state VALUES(?,?)', (page, pack(row)))
        for digest, kind, ext, payload in [(image_hash, 'image', '.webp', image), (patch_hash, 'patch', '.png', patch)]:
            conn.execute('INSERT INTO blobs VALUES(?,?,?,?,?)', (digest, kind, ext, len(payload), payload))
        conn.execute('INSERT INTO batch_report VALUES(1,?)', (pack({'future_report': state['viewer_state']}),))
    interim_state = copy.deepcopy(manifest)
    interim_state.update(image_states={page: state, 'C:/orphan.webp': {'future_page': True}},
                         image_files_references={page: 0}, image_data_references={page: 0},
                         image_history_references={page: [0]}, in_memory_history_references={page: [0]},
                         image_patches={page: row['patches']})
    interim = directory / 'synthetic-interim.mxpr'
    with sqlite3.connect(interim) as conn:
        schema(conn)
        conn.execute('INSERT INTO project_state VALUES(1,?)', (pack(interim_state),))
        for digest, kind, ext, payload in [(image_hash, 'image', '.webp', image), (patch_hash, 'patch', '.png', patch)]:
            conn.execute('INSERT INTO blobs VALUES(?,?,?,?,?)', (digest, kind, ext, len(payload), payload))
    zip_state = copy.deepcopy(interim_state)
    zip_state['unique_images'] = {'0': 'หน้า 01.webp'}
    zip_state['image_patches'][page] = [{'bbox': [1, 2, 3, 4], 'png_path': 'page/patch.png', 'hash': 'patch-id'}]
    legacy = directory / 'synthetic-legacy.mxpr'
    with zipfile.ZipFile(legacy, 'w', compression=zipfile.ZIP_DEFLATED) as archive:
        archive.writestr('state.msgpack', pack(zip_state))
        archive.writestr('unique_images/หน้า 01.webp', image)
        archive.writestr('unique_patches/page/patch.png', patch)
        archive.writestr('future-extra.bin', b'unknown archive data')
    return [current, interim, legacy]


def compare_sqlite_copy(source, destination):
    left, right = snapshot(source), snapshot(destination)
    assert left.keys() <= right.keys()
    for table, rows in left.items():
        if table in {'project_manifest', 'page_state'} and not left.get('project_manifest'):
            continue
        assert rows == right[table], f'Copy changed table {table}'


def check_project(binary, source, directory, *, python_reopen=False):
    before = sha(source)
    info = native(binary, 'inspect', source)
    destination = directory / 'native-copy.mxpr'
    native(binary, 'copy', source, destination)
    reopened = native(binary, 'inspect', destination)
    assert {k: v for k, v in info.items() if k != 'container'} == {k: v for k, v in reopened.items() if k != 'container'}
    if info['container'] == 'SQLite':
        compare_sqlite_copy(source, destination)
    else:
        saved = dict(snapshot(destination)['legacy_archive_entries'])
        with zipfile.ZipFile(source) as archive:
            assert saved == {name: archive.read(name) for name in archive.namelist()}
    data = snapshot(destination)
    manifest = unpack(data['project_manifest'][0][1])
    first = manifest['original_image_files'][0]
    row = unpack(dict(data['page_state'])[first])
    blocks = row.get('image_state', {}).get('blk_list', [])
    if blocks:
        patch = {'path': ['image_state', 'blk_list', 0, 'data', 'translation'], 'value': 'การแก้ไขด้วย Rust ทดสอบ'}
        patch_file = directory / 'patch.json'
        patch_file.write_text(json.dumps(patch, ensure_ascii=False), encoding='utf-8')
        edited = directory / 'native-edited.mxpr'
        native(binary, 'patch-page', destination, edited, 0, patch_file)
        expected_row = copy.deepcopy(row)
        expected_row['image_state']['blk_list'][0]['data']['translation'] = patch['value']
        actual = snapshot(edited)
        for table in data:
            if table != 'page_state':
                assert data[table] == actual[table], f'Edit touched unrelated table {table}'
        for key, blob in actual['page_state']:
            assert unpack(blob) == (expected_row if key == first else unpack(dict(data['page_state'])[key]))
        # Python writes an existing field; Rust reads it back and re-saves it.
        with sqlite3.connect(edited) as conn:
            expected_row['image_state']['blk_list'][0]['data']['translation'] = 'Python writes ภาษาไทย'
            conn.execute('UPDATE page_state SET row_blob=? WHERE page_path=?', (pack(expected_row), first))
        roundtrip = directory / 'python-native-roundtrip.mxpr'
        native(binary, 'copy', edited, roundtrip)
        compare_sqlite_copy(edited, roundtrip)
    if python_reopen:
        sys.path.insert(0, str(ROOT))
        from app.projects.session import ProjectSession
        from app.projects.project_state_v2 import close_cached_connection
        session = ProjectSession()
        try:
            session.open(str(destination))
            assert len(session.pages) == info['pages']
            assert sum(len(page.blk_list) for page in session.pages) == info['blocks']
            python_saved = directory / 'python-application-save.mxpr'
            session.save(str(python_saved))
            app_info = native(binary, 'inspect', python_saved)
            for field in ('pages', 'blocks', 'text_items', 'patches'):
                assert app_info[field] == info[field], f'Application save changed {field}'
            app_data = snapshot(python_saved)
            old_rows = [unpack(dict(data['page_state'])[key]) for key in manifest['original_image_files']]
            app_manifest = unpack(app_data['project_manifest'][0][1])
            new_rows = [unpack(dict(app_data['page_state'])[key]) for key in app_manifest['original_image_files']]
            for old_row, new_row in zip(old_rows, new_rows, strict=True):
                old_state, new_state = old_row['image_state'], new_row['image_state']
                assert old_state.get('viewer_state', {}) == new_state.get('viewer_state', {})
                for old_block, new_block in zip(old_state.get('blk_list', []), new_state.get('blk_list', []), strict=True):
                    for field in ('text', 'translation', 'story_generated_translation', 'object_id'):
                        assert old_block['data'].get(field) == new_block['data'].get(field)
            app_native = directory / 'python-application-native-copy.mxpr'
            native(binary, 'copy', python_saved, app_native)
            compare_sqlite_copy(python_saved, app_native)
        finally:
            close_cached_connection()
    # Existing last-good output is never replaced, even on a valid copy request.
    output_before = sha(destination)
    native(binary, 'copy', source, destination, fail=True)
    assert sha(destination) == output_before
    assert sha(source) == before, 'Source project was changed'
    return dict(info, source_name=source.name, source_sha256=before, source_unchanged=True,
                python_application_reopen=python_reopen, semantic_copy=True, native_page_edit=bool(blocks))


def corruption_checks(binary, current, directory):
    original = snapshot(current)
    cases = [('bad-hash', "UPDATE blobs SET hash='bad' WHERE rowid=(SELECT min(rowid) FROM blobs)"),
             ('bad-size', 'UPDATE blobs SET size=size+1'),
             ('missing-blob', 'DELETE FROM blobs'),
             ('bad-msgpack', "UPDATE project_manifest SET manifest_blob=x'81'"),
             ('future-version', "UPDATE meta SET value='99'")]
    for name, sql in cases:
        target = directory / f'{name}.mxpr'
        with sqlite3.connect(current) as source, sqlite3.connect(target) as dest:
            source.backup(dest)
            dest.execute(sql)
        before = sha(target)
        output = directory / f'{name}-output.mxpr'
        native(binary, 'copy', target, output, fail=True)
        assert not output.exists() and sha(target) == before
    malformed = directory / 'unsafe.zip.mxpr'
    with zipfile.ZipFile(malformed, 'w') as archive:
        archive.writestr('../escape', b'unsafe')
    native(binary, 'inspect', malformed, fail=True)
    assert snapshot(current) == original
    return len(cases) + 1


def run(binary, projects, directory):
    build = (ROOT / 'build').resolve()
    directory = directory.resolve()
    if not directory.is_relative_to(build) or directory == build:
        raise ValueError('Output must be a new subdirectory of ignored build/')
    directory.mkdir(parents=True, exist_ok=False)
    fixture_dir = directory / 'fixtures'
    fixture_dir.mkdir()
    synthetic = fixtures(fixture_dir)
    records = []
    for index, source in enumerate([*synthetic, *projects]):
        case = directory / f'case-{index:03}'
        case.mkdir()
        records.append(check_project(binary, source, case, python_reopen=source not in synthetic))
    errors = directory / 'errors'
    errors.mkdir()
    rejected = corruption_checks(binary, synthetic[0], errors)
    report = {'cases': records, 'rejected_corruption_cases': rejected,
              'scope': 'Native neutral codec, SQLite snapshot/targeted edits and synthetic ZIP/interim migration; no Rust renderer or UI'}
    (directory / 'report.json').write_text(json.dumps(report, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--binary', type=Path, required=True)
    parser.add_argument('--project', type=Path, action='append', default=[])
    parser.add_argument('--output-directory', type=Path, required=True)
    args = parser.parse_args()
    report = run(args.binary.resolve(), [path.resolve() for path in args.project], args.output_directory)
    print(json.dumps(report, ensure_ascii=False))
