"""Independent automatic source-memory fixture and saved-checkpoint oracle.

Only ignored synthetic fixtures and a credential-free loopback Custom provider
are supported. All canonical translations are protected manual text, so every
HTTP request must be source-only memory extraction. --verify-only launches no
native app. Transient widget behavior is asserted by the native self-test.
Legacy Python and SQLite inspect temporary SQLite copies of v3 saves; native
save/reopen evidence still refers to the unchanged canonical output.
"""
import argparse
import copy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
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
from verify_native_editor_correction import owner_inputs_unchanged
from verify_native_editor_story_memory import (
    GROUPS, checkpoint, fixture as story_fixture, source_text,
    inspect_request as inspect_story_request,
)


def prepare(source, output):
    metadata, before, manifest = story_fixture(source)
    source_hash = digest(source)
    output = build_directory(output, new=True)
    destination = output / 'source.mxpr'
    rows = []
    for number, key in enumerate(manifest['original_image_files'], 1):
        row = unpack(dict(before['page_state'])[key])
        for index, block in enumerate(row['image_state']['blk_list']):
            block['data']['translation'] = f'Protected manual translation page {number} block {index}'
            block['data'].pop('story_generated_translation', None)
        row['image_state'].pop('story_facts', None)
        rows.append((msgpack.packb(row, use_bin_type=True), key))
    manifest.update(auto_story_memory_enabled=False, auto_story_memory='', summarized_story_pages=[])
    with sqlite3.connect(source.resolve().as_uri() + '?mode=ro', uri=True) as original, sqlite3.connect(destination) as target:
        original.backup(target)
        target.executemany('UPDATE page_state SET row_blob=? WHERE page_path=?', rows)
        target.execute('UPDATE project_manifest SET manifest_blob=?', (msgpack.packb(manifest, use_bin_type=True),))
    assert digest(source) == source_hash
    after = snapshot(destination)
    assert before.keys() == after.keys()
    for table in before:
        if table not in ('page_state', 'project_manifest'):
            assert before[table] == after[table], table
    for key, payload in after['page_state']:
        old = unpack(dict(before['page_state'])[key])
        new = unpack(payload)
        expected = copy.deepcopy(old)
        for old_block, new_block in zip(expected['image_state']['blk_list'], new['image_state']['blk_list']):
            old_block['data']['translation'] = new_block['data']['translation']
            old_block['data'].pop('story_generated_translation', None)
        expected['image_state'].pop('story_facts', None)
        assert new == expected, 'fixture changed rendered text, images or unrelated fields'
    metadata.update(source=str(destination), source_sha256=digest(destination),
                    seed_source=str(source.resolve()), seed_source_sha256=source_hash,
                    story_incremental_fixture=True, protected_manual_blocks=40)
    (output / 'fixture.json').write_text(json.dumps(metadata, indent=2) + '\n', encoding='utf-8')
    fixture(destination)
    return metadata


def fixture(source):
    build_directory(source.parent)
    metadata = json.loads((source.parent / 'fixture.json').read_text(encoding='utf-8'))
    assert metadata['story_incremental_fixture'] and digest(source) == metadata['source_sha256']
    before = snapshot(source)
    manifest = unpack(before['project_manifest'][0][1])
    assert len(before['page_state']) == len(manifest['original_image_files']) == 10
    assert manifest['auto_story_memory_enabled'] is False
    assert manifest['auto_story_memory'] == '' and manifest['summarized_story_pages'] == []
    for number, key in enumerate(manifest['original_image_files'], 1):
        state = unpack(dict(before['page_state'])[key])['image_state']
        assert 'story_facts' not in state
        assert [b['data']['text'] for b in state['blk_list']] == [source_text(number) if number != 2 else '', '', '', '']
        assert all(b['data']['translation'].strip() and 'story_generated_translation' not in b['data'] for b in state['blk_list'])
    return metadata, before, manifest


def inspect_request(body, notes):
    from modules.translation.story_facts import extraction_prompt

    pages = inspect_story_request(body)
    assert body['model'] in ('fixture', 'fixture-later-fail', 'fixture-cancel-later')
    assert body['temperature'] == float(np.float32(0.2)) and body['max_completion_tokens'] == 1600
    assert [p['page'] for p in pages] in GROUPS[:2], 'pending tail must not be flushed'
    system = body['messages'][0]['content'][0]['text']
    assert system == 'Return JSON with facts [{page, statement, quote}], scene (string), uncertain (string array).'
    prompt = body['messages'][1]['content'][0]['text']
    prefix, raw = prompt.rsplit('\n', 1)
    assert json.loads(raw) == pages
    assert prefix == extraction_prompt(pages, 'Thai', notes).rsplit('\n', 1)[0], 'source policy/current notes mismatch'
    return pages


def run_native(binary, source, output):
    owner_inputs_unchanged()
    _, _, manifest = fixture(source)
    notes = manifest['project_memory']
    output = build_directory(output)
    assert not output.exists()
    requests, trace, failures = [], [], []
    lock = threading.Lock()

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_args):
            pass

        def do_POST(self):
            entry = {'path': self.path}
            try:
                assert self.path == '/v1/chat/completions'
                assert self.headers.get('Authorization') in (None, 'Bearer', 'Bearer '), 'fixture must never receive credentials'
                length = int(self.headers.get('Content-Length', '0'))
                assert 0 < length <= 65536
                body = json.loads(self.rfile.read(length))
                with lock:
                    requests.append(body)
                    entry['request_index'] = len(requests) - 1
                    trace.append(entry)
                pages = inspect_request(body, notes)
                entry.update(model=body['model'], pages=pages)
                later = pages[0]['page'] == 6
                if body['model'] == 'fixture-cancel-later' and later:
                    (output / 'incremental-cancel-request.ready').write_text('ready', encoding='utf-8')
                if body['model'] == 'fixture' and later:
                    (output / 'incremental-stale-request.ready').write_text('ready', encoding='utf-8')
                time.sleep(0.8 if body['model'] == 'fixture-cancel-later' and later else 0.2)
                status = 500 if body['model'] == 'fixture-later-fail' and later else 200
                content = json.dumps(checkpoint(pages), ensure_ascii=False)
                response = ({'error': 'synthetic later checkpoint failure'} if status == 500 else
                            {'choices': [{'finish_reason': 'stop', 'message': {'content': content}}]})
                entry.update(status=status, response=response)
            except Exception:
                failure = traceback.format_exc()
                with lock:
                    failures.append(failure)
                entry['error'] = failure
                status, response = 500, {'error': 'oracle rejected request'}
            payload = json.dumps(response, ensure_ascii=False).encode('utf-8')
            self.send_response(status)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(payload)))
            self.send_header('Connection', 'close')
            self.end_headers()
            try:
                self.wfile.write(payload)
                entry['response_written'] = True
            except ConnectionError:
                entry['response_written'] = False

    server = ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    server.daemon_threads = False
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    environment = os.environ.copy()
    environment['PATH'] = str(binary.resolve().parent) + ';' + environment.get('SystemRoot', 'C:/Windows') + '/System32;' + environment.get('SystemRoot', 'C:/Windows')
    environment['QT_PLUGIN_PATH'] = str(binary.resolve().parent)
    environment['QT_QPA_PLATFORM_PLUGIN_PATH'] = str(binary.resolve().parent / 'platforms')
    environment['QT_QPA_PLATFORM'] = 'windows'
    environment['MOXZK_TRANSLATION_TEST_PORT'] = str(server.server_port)
    try:
        completed = subprocess.run([str(binary.resolve()), '--self-test-story-incremental', str(source.resolve()), str(output.resolve())],
                                   env=environment, capture_output=True, text=True, encoding='utf-8', errors='replace',
                                   timeout=180, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=2)
    assert output.exists(), 'native app did not create proof directory'
    for name, value in [('native-stdout.txt', completed.stdout), ('native-stderr.txt', completed.stderr)]:
        (output / name).write_text(value, encoding='utf-8')
    for name, value in [('fixture-requests.json', requests), ('fixture-trace.json', trace)]:
        (output / name).write_text(json.dumps(value, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    assert not failures, failures
    assert completed.returncode == 0, completed.stderr
    owner_inputs_unchanged()
    return output


def verify_copy(path, before, original_manifest, groups, enabled):
    from app.projects.parsers import ProjectDecoder
    from app.projects.project_state_v2 import close_cached_connection
    from app.projects.session import ProjectSession
    from modules.translation.story_facts import digest as source_digest, memory_text, source_lines

    sqlite_path, temp_dir = to_sqlite(path)
    try:
        after = snapshot(sqlite_path)
        assert before.keys() == after.keys()
        keys = original_manifest['original_image_files']
        records, states = {}, {}
        for group in groups:
            result = checkpoint([dict(page=n, source=source_text(n)) for n in group])
            for number in group:
                records[keys[number - 1]] = dict(version=1, digest=source_digest(source_text(number)),
                    facts=[dict(statement='A owns a red bicycle.', quote=source_text(number))],
                    scene=result['scene'] if number == group[-1] else '',
                    uncertain=result['uncertain'] if number == group[-1] else [])
        for table, original_rows in before.items():
            if table == 'project_manifest':
                continue
            if table != 'page_state':
                assert after[table] == original_rows, (path.name, table, 'unrelated table/blob changed')
                continue
            assert [row[0] for row in after[table]] == [row[0] for row in original_rows]
            for (key, old_payload), (_, new_payload) in zip(original_rows, after[table]):
                expected = unpack(old_payload)
                if key in records:
                    expected['image_state']['story_facts'] = records[key]
                assert unpack(new_payload) == expected, (path.name, key, 'non-memory data/provenance changed')
                states[key] = msgpack.unpackb(new_payload, raw=False, object_hook=ProjectDecoder().decode)['image_state']
                if key in records:
                    assert records[key]['digest'] == source_digest(source_lines(states[key]['blk_list']))
        expected_memory = memory_text(keys, states)
        expected_manifest = copy.deepcopy(original_manifest)
        expected_manifest.update(auto_story_memory_enabled=enabled, auto_story_memory=expected_memory,
                                 summarized_story_pages=[key for key in keys if key in records])
        assert len(before['project_manifest']) == len(after['project_manifest']) == 1
        old_row, new_row = before['project_manifest'][0], after['project_manifest'][0]
        assert old_row[:1] + old_row[2:] == new_row[:1] + new_row[2:]
        assert unpack(new_row[1]) == expected_manifest, (path.name, 'unexpected manifest changes')
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            assert len(session.pages) == 10 and len(set(session.page_paths)) == 10
            assert session.story_memory == expected_memory
            assert session.auto_story_memory_enabled is enabled
            for key, page in zip(keys, session.pages):
                assert page.get('story_facts') == records.get(key)
                old_blocks = unpack(dict(before['page_state'])[key])['image_state']['blk_list']
                assert [block.text for block in page.blk_list] == [b['data']['text'] for b in old_blocks]
                assert [block.translation for block in page.blk_list] == [b['data']['translation'] for b in old_blocks]
                assert all(block.story_generated_translation is None for block in page.blk_list)
            assert memory_text(session.page_paths, {p.file_path: p for p in session.pages}) == expected_memory
        finally:
            close_cached_connection()
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + '?mode=ro', uri=True)) as database:
            assert database.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
    finally:
        cleanup_sqlite_copy(temp_dir)
    return expected_manifest


def verify(source, output):
    from verify_native_export import reference_page, source_namer, compare_encoded

    application = qt_app()
    owner_inputs_unchanged()
    metadata, before, manifest = fixture(source)
    copies = {
        'incremental-seed.mxpr': ([], False),
        'incremental-first.mxpr': (GROUPS[:1], True),
        'incremental-later-failed.mxpr': (GROUPS[:1], True),
        'incremental-cancelled.mxpr': (GROUPS[:1], True),
        'edited.mxpr': (GROUPS[:2], True),
    }
    verified = {}
    for name, (groups, enabled) in copies.items():
        verified[name] = verify_copy(output / name, before, manifest, groups, enabled)
    requests = json.loads((output / 'fixture-requests.json').read_text(encoding='utf-8'))
    assert [body['model'] for body in requests] == [
        'fixture', 'fixture-later-fail', 'fixture-later-fail',
        'fixture-cancel-later', 'fixture-cancel-later', 'fixture', 'fixture',
    ], 'unexpected HTTP: disabled, waiting, single-block, current-digest and pending-tail operations must stay local'
    pages = [inspect_request(body, manifest['project_memory']) for body in requests]
    assert [[p['page'] for p in group] for group in pages] == [
        GROUPS[0], GROUPS[0], GROUPS[1], GROUPS[0], GROUPS[1], GROUPS[1], GROUPS[1],
    ]
    for model in ('fixture-later-fail', 'fixture-cancel-later'):
        groups = [[p['page'] for p in group] for request, group in zip(requests, pages) if request['model'] == model]
        assert groups == list(GROUPS[:2]), (model, groups)
    trace = json.loads((output / 'fixture-trace.json').read_text(encoding='utf-8'))
    assert len(trace) == len(requests) and all('error' not in entry for entry in trace)
    assert sorted(entry['request_index'] for entry in trace) == list(range(len(requests)))
    for entry in trace:
        request = requests[entry['request_index']]
        group = inspect_request(request, manifest['project_memory'])
        assert entry['pages'] == group and entry['model'] == request['model']
        failing = request['model'] == 'fixture-later-fail' and group[0]['page'] == 6
        assert entry['status'] == (500 if failing else 200)
        if not failing:
            assert json.loads(entry['response']['choices'][0]['message']['content']) == checkpoint(group)
    result = json.loads((output / 'result.json').read_text(encoding='utf-8'))
    outcomes = [a['outcome'] for a in result['actions'] if a['action'] == 'story_checkpoint_completed']
    assert [o['status'] for o in outcomes] == ['applied', 'applied', 'failed', 'applied', 'cancelled', 'stale', 'applied']
    assert all(o['count'] == 4 for o in outcomes if o['status'] == 'applied')
    stats = [a for a in result['actions'] if a['action'] == 'translation_stats']
    assert stats and all(a['request_count'] == 0 for a in stats), 'protected translations caused provider I/O'
    proof = output / 'independent-story-incremental'
    proof.mkdir(exist_ok=True)
    edited_sqlite, temp_edited_dir = to_sqlite(output / 'edited.mxpr')
    try:
        with closing(sqlite3.connect(edited_sqlite.resolve().as_uri() + '?mode=ro', uri=True)) as database:
            pixels, key = reference_page(database, verified['edited.mxpr'], 0, proof)
    finally:
        cleanup_sqlite_copy(temp_edited_dir)
    assert np.array_equal(pixels, np.array(Image.open(output / 'edited.png').convert('RGB')))
    with zipfile.ZipFile(output / 'selected.zip') as archive:
        name = source_namer()(1, key)
        assert archive.namelist() == [name] and archive.testzip() is None
        native = proof / name
        native.write_bytes(archive.read(name))
        compare_encoded(native, proof / ('reference-' + name), pixels, Path(name).suffix[1:])
    assert digest(source) == metadata['source_sha256']
    assert digest(Path(metadata['seed_source'])) == metadata['seed_source_sha256']
    owner_inputs_unchanged()
    report = dict(passed=True, saved_copies=list(copies), final_checkpoint_pages=8, pending_tail_page=10,
                  source_only_HTTP_requests=len(requests), translation_HTTP_requests=0,
                  checkpoint_records_digests_and_memory_exact=True, manual_translations_and_provenance_exact=True,
                  non_memory_fields_tables_and_blobs_exact=True, partial_failure_and_cancel_retain_first_group=True,
                  persisted_toggle_false_then_true=True, python_session_reopen_all_copies=True,
                  source_compositor_PNG_selected_ZIP_exact=True, sqlite_integrity_all_copies=True,
                  source_seed_owner_input_SHA256_unchanged=True, live_model_calls=0,
                  transient_GUI_assertions='native self-test evidence only', physical_input='not tested')
    (output / 'independent-story-incremental.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    assert application is not None
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--prepare', action='store_true')
    mode.add_argument('--verify-only', action='store_true')
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--binary', type=Path)
    args = parser.parse_args()
    if not args.prepare and not args.verify_only and args.binary is None:
        parser.error('--binary is required unless --prepare or --verify-only is used')
    report = prepare(args.source, args.output) if args.prepare else verify(args.source, args.output) if args.verify_only else verify(args.source, run_native(args.binary, args.source, args.output))
    print(json.dumps(report, indent=2))
