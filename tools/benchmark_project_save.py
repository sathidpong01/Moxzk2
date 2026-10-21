"""Offline generated-project save profile; never opens an owner's project."""
import argparse
import json
from pathlib import Path
import sys
import time
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import imkit as imk
import numpy as np
from app.projects.session import ProjectSession
from app.projects import project_state_v2 as store


def measure(shim, destination):
    timings = {'serialization_ms': 0, 'read_ms': 0, 'hash_ms': 0, 'sqlite_ms': 0,
               'serialized_bytes': 0, 'read_bytes': 0, 'sql_statements': 0}

    def timed(name, function, size=None):
        def wrapped(*args, **kwargs):
            started = time.perf_counter()
            result = function(*args, **kwargs)
            timings[name] += (time.perf_counter() - started) * 1000
            if size:
                timings[size] += len(result)
            return result
        return wrapped

    connection, lock = store._get_cached_connection(str(destination))

    class Connection:
        def execute(self, *args, **kwargs):
            timings['sql_statements'] += 1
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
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
            for state in shim.image_states.values():
                state['profile_text'] = [{'source': 'source ' * 15, 'translation': 'ข้อความทดสอบ ' * 15}
                                         for _ in range(40)]
            destination = directory / 'project.mxpr'
            for label in ('first', 'unchanged-1', 'unchanged-2', 'one-page-edit'):
                if label == 'one-page-edit':
                    shim.image_states[shim.image_files[0]]['profile_text'][0]['translation'] += ' edited'
                started = time.perf_counter()
                snapshot = store.snapshot_project_state(shim)
                snapshot_ms = (time.perf_counter() - started) * 1000
                results.append({'pages': count, 'scenario': label, 'snapshot_ms': snapshot_ms,
                                **measure(snapshot, destination)})
        (args.output / 'results.json').write_text(json.dumps(results, indent=2), encoding='utf-8')
        print(json.dumps(results, indent=2))
    finally:
        store.close_cached_connection()


if __name__ == '__main__':
    main()
