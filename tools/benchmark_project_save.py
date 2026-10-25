"""Offline generated-project save profile; never opens an owner's project."""
import argparse
import json
import os
from pathlib import Path
import sys
import time
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import imkit as imk
import numpy as np
from PySide6.QtGui import QPainterPath
from app.projects.session import ProjectSession
from app.projects import project_state_v2 as store
from modules.utils.textblock import TextBlock


def measure(shim, destination):
    timings = {'serialization_ms': 0, 'read_ms': 0, 'hash_ms': 0, 'sqlite_ms': 0,
               'serialized_bytes': 0, 'read_bytes': 0, 'sql_statements': 0,
               'page_writes': 0, 'serialization_calls': 0}

    def timed(name, function, size=None):
        def wrapped(*args, **kwargs):
            started = time.perf_counter()
            result = function(*args, **kwargs)
            timings[name] += (time.perf_counter() - started) * 1000
            if name == 'serialization_ms':
                timings['serialization_calls'] += 1
            if size:
                timings[size] += len(result)
            return result
        return wrapped

    connection, lock = store._get_cached_connection(str(destination))

    class Connection:
        def execute(self, *args, **kwargs):
            timings['sql_statements'] += 1
            if args[0].startswith('INSERT OR REPLACE INTO page_state'):
                timings['page_writes'] += 1
            return timed('sqlite_ms', connection.execute)(*args, **kwargs)

        def __enter__(self):
            connection.__enter__()
            return self

        def __exit__(self, *args):
            return timed('sqlite_ms', connection.__exit__)(*args)

    with patch.object(store, '_get_cached_connection', return_value=(Connection(), lock)), \
         patch.object(store.msgpack, 'packb', timed('serialization_ms', store.msgpack.packb, 'serialized_bytes')), \
         patch.object(store, '_read_file_bytes', timed('read_ms', store._read_file_bytes, 'read_bytes')), \
         patch.object(store, '_sha256_bytes', timed('hash_ms', store._sha256_bytes)):
        started = time.perf_counter()
        store.save_state_to_proj_file_v2(shim, str(destination))
        timings['total_ms'] = (time.perf_counter() - started) * 1000
    return timings


def verify_saved_pages(shim, destination):
    connection, _ = store._get_cached_connection(str(destination))
    rows = dict(connection.execute('SELECT page_path, row_blob FROM page_state'))
    assert set(rows) == set(shim.image_files)
    for path in shim.image_files:
        payload = store.msgpack.unpackb(rows[path], object_hook=store.ProjectDecoder().decode,
                                       strict_map_key=True)
        saved = payload['image_state']
        expected = shim.image_states[path]
        assert [(block.text, block.translation, block.object_id) for block in saved['blk_list']] == [
            (block.text, block.translation, block.object_id) for block in expected['blk_list']]
        assert saved['viewer_state']['text_items_state'] == expected['viewer_state']['text_items_state']
        assert saved['brush_strokes'][0]['path'] == expected['brush_strokes'][0]['path']


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--repeats', type=int, default=5)
    args = parser.parse_args()
    if args.repeats < 1:
        parser.error('--repeats must be at least 1')
    args.output.mkdir(parents=True, exist_ok=False)
    results = []
    try:
        for count in (10, 100, 300):
            directory = args.output / str(count)
            directory.mkdir()
            session = ProjectSession()
            for i in range(count):
                path = directory / f'page-{i:04}.png'
                imk.write_image(str(path), np.full((32, 32, 3), i % 256, dtype=np.uint8))
                session.add_page(str(path))
            shim = session.to_moxzk_shim()
            for page_number, state in enumerate(shim.image_states.values()):
                state['blk_list'] = [TextBlock(text_bbox=np.array([0, 0, 24, 24]),
                    text='source ' * 15, translation='ข้อความทดสอบ ' * 15,
                    object_id=f'{page_number}-{index}') for index in range(40)]
                state['viewer_state'] = {'text_items_state': [
                    {'text': f'<p><b>{block.translation}</b></p>', 'object_id': block.object_id,
                     'position': [0, 0], 'width': 24, 'font_size': 12}
                    for block in state['blk_list']]}
                stroke = QPainterPath()
                stroke.moveTo(0, 0)
                stroke.lineTo(24, 24)
                state['brush_strokes'] = [dict(path=stroke, pen='#ff000000', width=3, kind='repair')]
            destination = directory / 'project.mxpr'
            scenarios = [('first', 0)] + [(label, repeat) for repeat in range(1, args.repeats + 1)
                for label in ('unchanged', 'one-page-edit')]
            for label, repeat in scenarios:
                if label == 'one-page-edit':
                    edited = shim.image_states[shim.image_files[0]]
                    edited['blk_list'][0].translation += ' edited'
                    edited['viewer_state']['text_items_state'][0]['text'] = (
                        f"<p><b>{edited['blk_list'][0].translation}</b></p>")
                started = time.perf_counter()
                snapshot = store.snapshot_project_state(shim)
                snapshot_ms = (time.perf_counter() - started) * 1000
                timing = measure(snapshot, destination)
                verify_saved_pages(shim, destination)
                results.append({'pages': count, 'scenario': label, 'repeat': repeat,
                                'snapshot_ms': snapshot_ms, 'verified': True, 'errors': 0,
                                **timing})
        (args.output / 'results.json').write_text(json.dumps(results, indent=2), encoding='utf-8')
        (args.output / 'scope.json').write_text(json.dumps({
            'python': sys.version, 'logical_cpus': os.cpu_count(), 'repeats': args.repeats,
            'scope': 'Generated 32x32 images with 40 TextBlocks and rich text plus Repair per page; no Qt UI/input latency or inference',
            'timing': 'Snapshot separately; instrumented worker times include wrapper overhead; verification runs after timer',
            'conditions': 'Warm unchanged/edit scenarios alternate; first save is one observation per size; other foreground applications may contend',
            'comparison': 'Current full writer only; not a before/after or owner-project benchmark',
        }, indent=2), encoding='utf-8')
        print(json.dumps(results, indent=2))
    finally:
        store.close_cached_connection()


if __name__ == '__main__':
    main()
