"""Independent source-only native Story rebuild GUI and saved-project oracle.

Prepare from the synthetic translation fixture, then run the hidden native
--self-test-story-memory flow against a loopback Custom provider. Never use an
owner project, credential, external endpoint, or live model.
Legacy Python and SQLite inspect temporary SQLite copies of v3 saves; native
save/reopen evidence still refers to the unchanged canonical output.
"""
import argparse
import copy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import re
from contextlib import closing
import sqlite3
import subprocess
import sys
import threading
import time
import traceback
import zipfile

import msgpack
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
from verify_native_document import digest, snapshot, unpack, to_sqlite, cleanup_sqlite_copy
from verify_native_editor_clean import build_directory, qt_app
from verify_native_editor_content import fixture_state

GROUPS = ([1, 3, 4, 5], [6, 7, 8, 9], [10])


def source_text(number):
    return f'SOURCE page {number}: A owns a red bicycle.'


def checkpoint(pages):
    last = pages[-1]['page']
    return dict(
        facts=[dict(page=page['page'], statement='A owns a red bicycle.', quote=page['source']) for page in pages],
        scene=f'Scene through page {last}',
        uncertain=[f'Unresolved reference through page {last}'],
    )


def prepare(source, output):
    metadata, before, key, original_row = fixture_state(source)
    assert metadata['translation_fixture'], 'only the existing synthetic translation fixture is supported'
    original_hash = digest(source)
    output = build_directory(output, new=True)
    destination = output / 'source.mxpr'
    manifest = unpack(before['project_manifest'][0][1])
    keys = [key] + [str(Path(key).with_name(f'story-page-{number:02}.png')) for number in range(2, 11)]
    assert len(set(keys)) == 10
    blob_hashes = {row[0] for row in before['blobs']}
    references = [original_row.get('image_file_ref'), original_row.get('image_data_ref'),
                  *original_row.get('image_history_refs', []), *original_row.get('in_memory_history_refs', [])]
    for reference in references:
        if reference is not None:
            image = manifest['unique_images'][str(reference)]
            assert (image['hash'] if isinstance(image, dict) else image) in blob_hashes
    assert all(patch['png_hash'] in blob_hashes for patch in original_row.get('patches', []))
    next_image_id = max(int(image_id) for image_id in manifest['unique_images']) + 1
    rows = []
    for number, page_key in enumerate(keys, 1):
        row = copy.deepcopy(original_row)
        if number > 1:
            # The source loader materializes one path per image ID, even when blobs are shared.
            # Each page needs independent reference identities to avoid merging its page state.
            image_ids = {}

            def remap(reference):
                nonlocal next_image_id
                if reference is None:
                    return None
                if reference not in image_ids:
                    image_ids[reference] = next_image_id
                    manifest['unique_images'][str(next_image_id)] = copy.deepcopy(manifest['unique_images'][str(reference)])
                    next_image_id += 1
                return image_ids[reference]

            for field in ('image_file_ref', 'image_data_ref'):
                if field in row:
                    row[field] = remap(row[field])
            for field in ('image_history_refs', 'in_memory_history_refs'):
                if field in row:
                    row[field] = [remap(reference) for reference in row[field]]
        state = row['image_state']
        state.pop('story_facts', None)
        ids = {}
        for block_index, block in enumerate(state['blk_list']):
            data = block['data']
            old_id = data['object_id']
            ids[old_id] = f'story-page-{number:02}-block-{block_index}'
            data['object_id'] = ids[old_id]
            data['text'] = source_text(number) if block_index == 0 and number != 2 else ''
        for item_index, item in enumerate(state['viewer_state']['text_items_state']):
            item['object_id'] = ids.get(item['object_id'], f'story-page-{number:02}-item-{item_index}')
        rows.append((page_key, msgpack.packb(row, use_bin_type=True)))
    manifest.update(original_image_files=keys, current_image_index=0,
                    auto_story_memory='', summarized_story_pages=[])
    # Additional pages have distinct image IDs while reusing the immutable raster/history blobs.
    current = manifest.get('current_history_index', {})
    manifest['current_history_index'] = {page_key: current.get(key, 0) for page_key in keys}
    with sqlite3.connect(source.resolve().as_uri() + '?mode=ro', uri=True) as original, sqlite3.connect(destination) as target:
        original.backup(target)
        target.execute('DELETE FROM page_state')
        target.executemany('INSERT INTO page_state(page_path,row_blob) VALUES(?,?)', rows)
        target.execute('UPDATE project_manifest SET manifest_blob=?', (msgpack.packb(manifest, use_bin_type=True),))
    assert digest(source) == original_hash
    verify_fixture_session(destination)
    metadata.update(source=str(destination), source_sha256=digest(destination),
                    seed_source=str(source.resolve()), seed_source_sha256=original_hash,
                    story_memory_fixture=True, story_page_count=10, story_source_page_count=9)
    (output / 'fixture.json').write_text(json.dumps(metadata, indent=2) + '\n', encoding='utf-8')
    return metadata


def verify_fixture_session(source):
    """Catch page identity collapse in the retained loader before launching the native GUI."""
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection

    session = ProjectSession()
    try:
        session.open(str(source))
        assert len(session.pages) == 10, 'retained loader collapsed cloned fixture pages'
        assert len(session.page_paths) == len(set(session.page_paths)) == 10, 'retained loader reused a materialized page path'
        for number, page in enumerate(session.pages, 1):
            assert [block.text for block in page.blk_list] == [source_text(number) if number != 2 else '', '', '', ''], (number, 'retained loader merged or reordered fixture source text')
            assert page.get('story_facts') is None
        assert session.story_memory == ''
    finally:
        close_cached_connection()


def fixture(source):
    build_directory(source.parent)
    metadata = json.loads((source.parent / 'fixture.json').read_text(encoding='utf-8'))
    assert metadata['story_memory_fixture'] and digest(source) == metadata['source_sha256']
    before = snapshot(source)
    manifest = unpack(before['project_manifest'][0][1])
    assert len(manifest['original_image_files']) == len(before['page_state']) == 10
    assert manifest['auto_story_memory'] == '' and manifest['summarized_story_pages'] == []
    for number, page_key in enumerate(manifest['original_image_files'], 1):
        state = unpack(dict(before['page_state'])[page_key])['image_state']
        assert 'story_facts' not in state
        texts = [block['data']['text'] for block in state['blk_list']]
        assert texts == [source_text(number) if number != 2 else '', '', '', '']
    return metadata, before, manifest


def inspect_request(body):
    assert set(body) == {'model', 'messages', 'temperature', 'max_completion_tokens'}
    assert body['model'].startswith('fixture')
    assert body['temperature'] in (0.0, float(np.float32(0.2))) and body['max_completion_tokens'] == 1600
    assert len(body['messages']) == 2
    texts = []
    for message, role in zip(body['messages'], ('system', 'user')):
        assert set(message) == {'role', 'content'} and message['role'] == role
        parts = message['content']
        assert isinstance(parts, list) and len(parts) == 1
        assert set(parts[0]) == {'type', 'text'} and parts[0]['type'] == 'text'
        texts.append(parts[0]['text'])
    system, prompt = texts
    assert 'facts [{page, statement, quote}]' in system
    assert 'Use EXACTLY these keys and shapes:' in prompt
    assert 'Use ONLY the supplied SOURCE words as evidence' in prompt
    assert 'exact nonempty SOURCE quote' in prompt and 'At most 12 short facts' in prompt
    matches = list(re.finditer(r'(?:^|\n)(\[\{)', prompt))
    assert len(matches) == 1, 'expected one explicit source-page array'
    start = matches[0].start(1)
    pages, end = json.JSONDecoder().raw_decode(prompt[start:])
    suffix = prompt[start + end:]
    assert not suffix or suffix.startswith('\nYour response was rejected.'), suffix
    assert [page['page'] for page in pages] in GROUPS
    for page in pages:
        assert set(page) == {'page', 'source'}
        assert type(page['page']) is int and page['source'] == source_text(page['page'])
    # The serialized source array must contain neither prior translations nor ownership/style fields.
    assert not any(word in json.dumps(pages) for word in ('translation', 'story_generated', 'object_id', 'image'))
    return pages


def run_native(binary, source, output):
    fixture(source)
    verify_fixture_session(source)
    output = build_directory(output)
    assert not output.exists()
    requests, failures = [], []
    lock = threading.Lock()

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_args):
            pass

        def do_POST(self):
            try:
                assert self.path == '/v1/chat/completions'
                assert self.headers.get('Authorization') in (None, 'Bearer', 'Bearer '), 'fixture must never receive credentials'
                length = int(self.headers.get('Content-Length', '0'))
                assert 0 < length <= 65536
                body = json.loads(self.rfile.read(length))
                with lock:
                    requests.append(body)
                pages = inspect_request(body)
                time.sleep(0.2)
                status = 500 if body['model'] == 'fixture-later-fail' and pages[0]['page'] == 6 else 200
                result = checkpoint(pages)
                if body['model'] == 'fixture-invalid':
                    result['facts'][0]['quote'] = 'UNVERIFIED QUOTE absent from every source page'
                response = {'choices': [{'finish_reason': 'stop', 'message': {'content': json.dumps(result, ensure_ascii=False)}}]}
                if status != 200:
                    response = {'error': 'synthetic later checkpoint failure'}
            except Exception as error:
                with lock:
                    failures.append(traceback.format_exc())
                status, response = 500, {'error': 'oracle rejected request'}
            payload = json.dumps(response, ensure_ascii=False).encode('utf-8')
            self.send_response(status)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(payload)))
            self.send_header('Connection', 'close')
            self.end_headers()
            try:
                self.wfile.write(payload)
            except ConnectionError:
                pass

    server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    environment = os.environ.copy()
    environment['PATH'] = str(binary.resolve().parent) + ';' + environment.get('SystemRoot', 'C:/Windows') + '/System32;' + environment.get('SystemRoot', 'C:/Windows')
    environment['QT_PLUGIN_PATH'] = str(binary.resolve().parent)
    environment['QT_QPA_PLATFORM_PLUGIN_PATH'] = str(binary.resolve().parent / 'platforms')
    environment['QT_QPA_PLATFORM'] = 'windows'
    environment['MOXZK_TRANSLATION_TEST_PORT'] = str(server.server_port)
    try:
        completed = subprocess.run([str(binary.resolve()), '--self-test-story-memory', str(source.resolve()), str(output.resolve())],
                                   env=environment, capture_output=True, text=True, encoding='utf-8', errors='replace',
                                   timeout=180, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)
    assert output.exists(), 'native app did not create proof directory'
    (output / 'native-stdout.txt').write_text(completed.stdout, encoding='utf-8')
    (output / 'native-stderr.txt').write_text(completed.stderr, encoding='utf-8')
    (output / 'fixture-requests.json').write_text(json.dumps(requests, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    assert not failures, failures
    assert completed.returncode == 0, completed.stderr
    return output


def verify(source, output):
    from app.projects.parsers import ProjectDecoder
    from app.projects.project_state_v2 import close_cached_connection
    from app.projects.session import ProjectSession
    from modules.translation.story_facts import digest as source_digest, memory_text
    from verify_native_export import reference_page, source_namer, compare_encoded

    application = qt_app()
    metadata, before, original_manifest = fixture(source)
    after = snapshot(output / 'edited.mxpr')
    assert before.keys() == after.keys()
    expected_records = {}
    keys = original_manifest['original_image_files']
    for group in GROUPS:
        result = checkpoint([{'page': number, 'source': source_text(number)} for number in group])
        for number in group:
            expected_records[keys[number - 1]] = dict(version=1, digest=source_digest(source_text(number)),
                facts=[dict(statement='A owns a red bicycle.', quote=source_text(number))],
                scene=result['scene'] if number == group[-1] else '',
                uncertain=result['uncertain'] if number == group[-1] else [])
    states = {}
    for table, original in before.items():
        if table == 'project_manifest':
            continue
        if table != 'page_state':
            assert after[table] == original, (table, 'unrelated table changed')
            continue
        assert [row[0] for row in after[table]] == [row[0] for row in original]
        for (key, old_payload), (_, actual_payload) in zip(original, after[table]):
            expected = unpack(old_payload)
            if key in expected_records:
                expected['image_state']['story_facts'] = expected_records[key]
            assert unpack(actual_payload) == expected, (key, 'non-memory page data changed')
            decoded = msgpack.unpackb(actual_payload, raw=False, object_hook=ProjectDecoder().decode)
            states[key] = decoded['image_state']
    expected_memory = memory_text(keys, states)
    expected_manifest = copy.deepcopy(original_manifest)
    expected_manifest.update(auto_story_memory=expected_memory, summarized_story_pages=[key for key in keys if key in expected_records])
    assert len(after['project_manifest']) == len(before['project_manifest']) == 1
    old_manifest_row, new_manifest_row = before['project_manifest'][0], after['project_manifest'][0]
    assert old_manifest_row[:1] + old_manifest_row[2:] == new_manifest_row[:1] + new_manifest_row[2:]
    assert unpack(new_manifest_row[1]) == expected_manifest, 'manifest changed beyond automatic memory/checkpoint identities'
    result = json.loads((output / 'result.json').read_text(encoding='utf-8'))
    outcomes = [action.get('outcome', action) for action in result['actions'] if action['action'] == 'story_completed']
    assert [outcome['status'] for outcome in outcomes] == ['applied', 'failed', 'failed', 'cancelled', 'stale']
    assert result['history']['undo'] == 1 and result['history']['redo'] == 1
    requests = json.loads((output / 'fixture-requests.json').read_text(encoding='utf-8'))
    assert len([request for request in requests if request['model'] == 'fixture-invalid']) == 3
    later = [inspect_request(request) for request in requests if request['model'] == 'fixture-later-fail']
    assert [[page['page'] for page in pages] for pages in later] == list(GROUPS[:2])
    sqlite_path, temp_dir = to_sqlite(output / 'edited.mxpr')
    try:
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            assert len(session.pages) == 10 and session.story_memory == expected_memory
            for number, page in enumerate(session.pages, 1):
                assert page.get('story_facts') == expected_records.get(keys[number - 1])
                assert [block.translation for block in page.blk_list] == [block['data']['translation'] for block in unpack(dict(before['page_state'])[keys[number - 1]])['image_state']['blk_list']]
            assert memory_text(session.page_paths, {page.file_path: page for page in session.pages}) == expected_memory
        finally:
            close_cached_connection()
        proof = output / 'independent-story-memory'
        proof.mkdir(exist_ok=False)
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + '?mode=ro', uri=True)) as database:
            assert database.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
            pixels, key = reference_page(database, expected_manifest, 0, proof)
    finally:
        cleanup_sqlite_copy(temp_dir)
    assert np.array_equal(pixels, np.array(Image.open(output / 'edited.png').convert('RGB')))
    with zipfile.ZipFile(output / 'selected.zip') as archive:
        name = source_namer()(1, key)
        assert archive.namelist() == [name] and archive.testzip() is None
        native = proof / name
        native.write_bytes(archive.read(name))
        compare_encoded(native, proof / ('reference-' + name), pixels, Path(name).suffix[1:])
    assert digest(source) == metadata['source_sha256']
    assert digest(Path(metadata['seed_source'])) == metadata['seed_source_sha256']
    report = dict(passed=True, source_pages=9, checkpoints=[4, 4, 1], source_only_requests=True,
                  python_memory_and_records_exact=True, all_non_memory_project_data_exact=True,
                  failed_cancelled_stale_atomicity=True, one_command_rebuild_clear_undo_redo=True,
                  python_session_reopen=True, source_compositor_PNG_selected_ZIP_exact=True,
                  source_and_seed_unchanged=True, live_model_calls=0, physical_input='not tested')
    (output / 'independent-story-memory.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    assert application is not None
    return report


def run(binary, source, output):
    return verify(source, run_native(binary, source, output))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--prepare', action='store_true')
    parser.add_argument('--verify-only', action='store_true')
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--binary', type=Path)
    args = parser.parse_args()
    report = prepare(args.source, args.output) if args.prepare else verify(args.source, args.output) if args.verify_only else run(args.binary, args.source, args.output)
    print(json.dumps(report, indent=2))
