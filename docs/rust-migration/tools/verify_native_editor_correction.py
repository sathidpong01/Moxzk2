"""Independent Remember correction fixture, loopback provider, and saved-data oracle.

Prepare only from the ignored synthetic translation fixture. No live provider or
owner data is supported. --verify-only reads an existing native proof without
launching the native app. GUI assertions remain the native self-test's evidence.
Legacy Python and SQLite inspect temporary SQLite copies of v3 saves; native
save/reopen evidence still refers to the unchanged canonical output.
"""
import argparse
import copy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import html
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
from verify_native_editor_content import fixture_state

SOURCES = ['Hello there.', 'See you tomorrow.', 'Empty baseline dialogue.']
INITIAL = ['คำแปลก่อนแก้', 'คำแปลเดิม', 'คำแปลที่ไม่มี AI']
CORRECTED = ['คำแปลที่แก้แล้ว', 'คำแปลเดิมที่แก้แล้ว']
BASELINE = 'AI baseline greeting'
REVIEWED_NOTE = 'Use the reviewed correction consistently.'
REVIEWED_GLOSSARY = 'hero -> champion # reviewed correction'
SUGGESTIONS = {
    'fixture-note': dict(kind='note', text='Apply the corrected greeting only in a matching situation.'),
    'fixture-glossary': dict(kind='glossary', text='tomorrow -> พรุ่งนี้ # fixture term'),
}
OWNER_INPUT_HASHES = {
    'image tester/Kiwi bubble tea.mxpr': '446eb8ca04813ab656646ceb25a2ef78f2b4e5ef8f97d73dba253598ad027285',
}


def owner_inputs_unchanged():
    for relative, expected in OWNER_INPUT_HASHES.items():
        assert digest(ROOT / relative) == expected, (relative, 'owner input changed')


def prepare(source, output):
    metadata, before, key, row = fixture_state(source)
    assert metadata['translation_fixture']
    source_hash = digest(source)
    output = build_directory(output, new=True)
    destination = output / 'source.mxpr'
    state = row['image_state']
    template = state['viewer_state']['text_items_state'][0]
    items = []
    for index in range(3):
        block = state['blk_list'][index]['data']
        block.update(object_id=f'block-{index}', text=SOURCES[index], translation=INITIAL[index])
        if index == 1:
            block.pop('story_generated_translation', None)
        else:
            block['story_generated_translation'] = BASELINE if index == 0 else ''
        item = copy.deepcopy(template)
        item.update(object_id=block['object_id'],
                    text='<p><span style="font-family:Tahoma; font-size:18pt; font-weight:700;">'
                         + html.escape(INITIAL[index]) + '</span></p>',
                    position={'type': 'tuple', 'data': [45.0, 58.0 + 90 * index]}, width=220.0)
        items.append(item)
    state['viewer_state']['text_items_state'] = items
    with sqlite3.connect(source.resolve().as_uri() + '?mode=ro', uri=True) as original, sqlite3.connect(destination) as target:
        original.backup(target)
        target.execute('UPDATE page_state SET row_blob=? WHERE page_path=?',
                       (msgpack.packb(row, use_bin_type=True), key))
    assert digest(source) == source_hash
    after = snapshot(destination)
    assert after.keys() == before.keys()
    for table in before:
        if table != 'page_state':
            assert after[table] == before[table], table
    assert unpack(after['page_state'][0][1]) == row
    metadata.update(source=str(destination), source_sha256=digest(destination),
                    seed_source=str(source.resolve()), seed_source_sha256=source_hash,
                    correction_fixture=True, correction_linked_items=3, seeded_manual_items=3,
                    eligible_ids=['block-0', 'block-1'])
    (output / 'fixture.json').write_text(json.dumps(metadata, indent=2) + '\n', encoding='utf-8')
    return metadata


def fixture(source):
    build_directory(source.parent)
    metadata = json.loads((source.parent / 'fixture.json').read_text(encoding='utf-8'))
    assert metadata['correction_fixture'] and digest(source) == metadata['source_sha256']
    before = snapshot(source)
    assert len(before['page_state']) == 1
    key, payload = before['page_state'][0]
    row = unpack(payload)
    state = row['image_state']
    blocks = [b['data'] for b in state['blk_list']]
    assert [b['text'] for b in blocks[:3]] == SOURCES
    assert [b['translation'] for b in blocks[:3]] == INITIAL
    assert blocks[0]['story_generated_translation'] == BASELINE
    assert 'story_generated_translation' not in blocks[1]
    assert blocks[2]['story_generated_translation'] == ''
    assert [item['object_id'] for item in state['viewer_state']['text_items_state']] == ['block-0', 'block-1', 'block-2']
    return metadata, before, key, row


def inspect_request(body, manifest):
    from modules.translation.correction_rules import correction_prompt
    from modules.translation.project_context import matching_glossary, parse_glossary, user_translation_context

    assert set(body) == {'model', 'messages', 'temperature', 'max_completion_tokens'}
    assert body['model'] in {*SUGGESTIONS, 'fixture-fail'}
    assert body['temperature'] == float(np.float32(0.2)) and body['max_completion_tokens'] == 700
    assert len(body['messages']) == 2
    texts = []
    for message, role in zip(body['messages'], ('system', 'user')):
        assert set(message) == {'role', 'content'} and message['role'] == role
        assert isinstance(message['content'], list) and len(message['content']) == 1
        part = message['content'][0]
        assert set(part) == {'type', 'text'} and part['type'] == 'text', 'images must never reach correction provider'
        texts.append(part['text'])
    assert texts[0] == 'Draft one conditional comic translation guideline for user review. Return JSON with kind and text.'
    prefix, raw = texts[1].rsplit('\n', 1)
    evidence = json.loads(raw)
    assert set(evidence) == {'source', 'previous_translation', 'corrected_translation', 'context'}
    index = SOURCES.index(evidence['source'])
    assert index in (0, 1)
    assert evidence['previous_translation'] == (BASELINE if index == 0 else INITIAL[1])
    assert evidence['corrected_translation'] == CORRECTED[index]
    expected_prefix = correction_prompt(evidence['source'], evidence['previous_translation'],
                                        evidence['corrected_translation'], evidence['context'], 'Thai').rsplit('\n', 1)[0]
    assert prefix == expected_prefix, 'correction policy prompt changed'
    contexts = []
    for note in ('', '\n\n' + REVIEWED_NOTE):
        for glossary in ('', '\n' + REVIEWED_GLOSSARY):
            terms = matching_glossary(parse_glossary(manifest['project_glossary'] + glossary), evidence['source'])
            user = user_translation_context('', manifest['project_memory'] + note, manifest['llm_extra_context'])
            contexts.append('\n\n'.join(part for part in (terms, user) if part))
    assert evidence['context'] in contexts, 'selected source/context mismatch or unrelated hidden state reached provider'
    return evidence


def run_native(binary, source, output):
    owner_inputs_unchanged()
    _, before, _, _ = fixture(source)
    manifest = unpack(before['project_manifest'][0][1])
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
                entry['evidence'] = inspect_request(body, manifest)
                entry['model'] = body['model']
                time.sleep(0.2)
                content = '{broken' if body['model'] == 'fixture-fail' else json.dumps(SUGGESTIONS[body['model']], ensure_ascii=False)
                status = 200
                response = {'choices': [{'finish_reason': 'stop', 'message': {'content': content}}]}
                entry['response'] = content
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
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    environment = os.environ.copy()
    environment['PATH'] = str(binary.resolve().parent) + ';' + environment.get('SystemRoot', 'C:/Windows') + '/System32;' + environment.get('SystemRoot', 'C:/Windows')
    environment['QT_PLUGIN_PATH'] = str(binary.resolve().parent)
    environment['QT_QPA_PLATFORM_PLUGIN_PATH'] = str(binary.resolve().parent / 'platforms')
    environment['QT_QPA_PLATFORM'] = 'windows'
    environment['MOXZK_TRANSLATION_TEST_PORT'] = str(server.server_port)
    try:
        completed = subprocess.run([str(binary.resolve()), '--self-test-correction', str(source.resolve()), str(output.resolve())],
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


def verify(source, output):
    from PySide6.QtGui import QTextDocument
    from app.projects.project_state_v2 import close_cached_connection
    from app.projects.session import ProjectSession
    from verify_native_export import reference_page, source_namer, compare_encoded

    application = qt_app()
    owner_inputs_unchanged()
    metadata, before, key, original = fixture(source)
    after = snapshot(output / 'edited.mxpr')
    assert snapshot(output / 'correction-checkpoint.mxpr') == after, 'save/reopen checkpoint differs'
    assert before.keys() == after.keys()
    manifest = unpack(before['project_manifest'][0][1])
    expected_manifest = copy.deepcopy(manifest)
    expected_manifest['project_memory'] += '\n\n' + REVIEWED_NOTE
    expected_manifest['project_glossary'] += '\n' + REVIEWED_GLOSSARY
    expected = copy.deepcopy(original)
    actual = unpack(after['page_state'][0][1])
    for index in (0, 1):
        expected['image_state']['blk_list'][index]['data']['translation'] = CORRECTED[index]
        old_item = expected['image_state']['viewer_state']['text_items_state'][index]
        new_item = actual['image_state']['viewer_state']['text_items_state'][index]
        document = QTextDocument()
        document.setHtml(new_item['text'])
        assert document.toPlainText() == CORRECTED[index]
        old_item['text'] = new_item['text']
    for table, rows in before.items():
        if table == 'project_manifest':
            assert len(rows) == len(after[table]) == 1
            old_row, new_row = rows[0], after[table][0]
            assert old_row[:1] + old_row[2:] == new_row[:1] + new_row[2:]
            assert unpack(new_row[1]) == expected_manifest, 'unexpected story metadata change'
        elif table == 'page_state':
            assert len(after[table]) == 1 and after[table][0][0] == key
            assert actual == expected, 'manual/provenance/image/unknown page fields changed unexpectedly'
        else:
            assert after[table] == rows, (table, 'unrelated table/blob changed')
    result = json.loads((output / 'result.json').read_text(encoding='utf-8'))
    outcomes = [action['outcome']['status'] for action in result['actions'] if action['action'] == 'correction_completed']
    assert outcomes == ['applied', 'failed', 'cancelled', 'stale'] + ['applied'] * 6
    requests = json.loads((output / 'fixture-requests.json').read_text(encoding='utf-8'))
    assert len(requests) in (9, 10), 'cancelled worker may stop before reaching HTTP'
    evidence = [inspect_request(body, manifest) for body in requests]
    assert {body['model'] for body in requests} >= set(SUGGESTIONS)
    assert sum(body['model'] == 'fixture-fail' for body in requests) == 1
    assert sum(body['model'] == 'fixture-glossary' for body in requests) == 1
    assert {item['source'] for item in evidence} == set(SOURCES[:2])
    trace = json.loads((output / 'fixture-trace.json').read_text(encoding='utf-8'))
    assert len(trace) == len(requests) and all('error' not in entry for entry in trace)
    assert sorted(entry['request_index'] for entry in trace) == list(range(len(requests)))
    for entry in trace:
        request = requests[entry['request_index']]
        assert entry['evidence'] == inspect_request(request, manifest)
        assert entry['model'] == request['model']
        assert entry['response'] == ('{broken' if request['model'] == 'fixture-fail'
                                     else json.dumps(SUGGESTIONS[request['model']], ensure_ascii=False))
    sqlite_path, temp_dir = to_sqlite(output / 'edited.mxpr')
    try:
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            assert len(session.pages) == 1
            assert session.project_memory == expected_manifest['project_memory']
            assert session.project_glossary == expected_manifest['project_glossary']
            blocks = session.pages[0].blk_list
            assert [b.text for b in blocks] == [b['data']['text'] for b in original['image_state']['blk_list']]
            assert [b.translation for b in blocks] == CORRECTED + [b['data']['translation'] for b in original['image_state']['blk_list'][2:]]
            assert blocks[0].story_generated_translation == BASELINE
            assert blocks[1].story_generated_translation is None and blocks[2].story_generated_translation == ''
        finally:
            close_cached_connection()
        proof = output / 'independent-correction'
        proof.mkdir(exist_ok=True)
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + '?mode=ro', uri=True)) as database:
            assert database.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
            pixels, page_key = reference_page(database, expected_manifest, 0, proof)
    finally:
        cleanup_sqlite_copy(temp_dir)
    assert np.array_equal(pixels, np.array(Image.open(output / 'edited.png').convert('RGB')))
    with zipfile.ZipFile(output / 'selected.zip') as archive:
        name = source_namer()(1, page_key)
        assert archive.namelist() == [name] and archive.testzip() is None
        native = proof / name
        native.write_bytes(archive.read(name))
        compare_encoded(native, proof / ('reference-' + name), pixels, Path(name).suffix[1:])
    assert digest(source) == metadata['source_sha256']
    assert digest(Path(metadata['seed_source'])) == metadata['seed_source_sha256']
    owner_inputs_unchanged()
    report = dict(passed=True, metadata_exact=True, manual_translations_exact=True,
                  AI_and_legacy_provenance_exact=True, unrelated_tables_blobs_fields_exact=True,
                  python_session_reopen=True, sqlite_integrity=True, source_and_seed_unchanged=True,
                  source_before_after_context_prompts_exact=True, text_only_loopback_requests=len(requests),
                  completion_statuses=outcomes, live_model_calls=0,
                  source_compositor_PNG_selected_ZIP_exact=True,
                  owner_input_SHA256_unchanged=True,
                  transient_GUI_assertions='native self-test evidence only', physical_input='not tested')
    (output / 'independent-correction.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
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
