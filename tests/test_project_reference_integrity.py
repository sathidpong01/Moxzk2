from types import SimpleNamespace
import sqlite3

import imkit as imk
import numpy as np
import pytest

from app.projects import project_state_v2 as store
from app.projects.parsers import ProjectDecoder
from app.projects.session import ProjectSession
from modules.utils.textblock import TextBlock


def make_host(tmp_path, labels='ABCDE', identical=False):
    session = ProjectSession()
    for index, label in enumerate(labels):
        directory = tmp_path / label
        directory.mkdir()
        path = directory / 'same.png'
        imk.write_image(str(path), np.full((8, 8, 3), 20 if identical else 20 + 40 * index, np.uint8))
        session.add_page(str(path))
    host = session.to_moxzk_shim()
    for path, label in zip(host.image_files, labels):
        block = TextBlock(text_bbox=np.array([0, 0, 8, 8]), text=f'source-{label}',
                          translation=f'translation-{label}', object_id=f'block-{label}')
        host.image_states[path].update(blk_list=[block], unknown_fixture=label,
            viewer_state={'text_items_state': [{'text': block.translation, 'object_id': block.object_id}]})
    return host


def load_host(target, temp_dir):
    host = SimpleNamespace(image_data={}, image_history={}, in_memory_history={}, temp_dir=str(temp_dir))
    store.load_state_from_proj_file_v2(host, str(target))
    return host


def decode(value):
    return store.msgpack.unpackb(value, object_hook=ProjectDecoder().decode, strict_map_key=True)


def test_writer_rejects_duplicate_active_paths_and_preserves_committed_data(tmp_path):
    host = make_host(tmp_path, 'AB')
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        conn, _ = store._get_cached_connection(target)
        before = list(conn.iterdump())
        host.image_files.append(host.image_files[0])
        with pytest.raises(ValueError, match='Duplicate page path'):
            store.save_state_to_proj_file_v2(host, target)
        assert not conn.in_transaction
        assert list(conn.iterdump()) == before
    finally:
        store.close_cached_connection(target)


@pytest.mark.parametrize('index', [-1, 5])
def test_writer_rejects_invalid_history_cursor_before_commit(tmp_path, index):
    host = make_host(tmp_path, 'A')
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        conn, _ = store._get_cached_connection(target)
        before = list(conn.iterdump())
        host.current_history_index[host.image_files[0]] = index
        with pytest.raises(ValueError, match='Invalid image history index'):
            store.save_state_to_proj_file_v2(host, target)
        assert list(conn.iterdump()) == before
        assert not conn.in_transaction
    finally:
        store.close_cached_connection(target)


def test_optional_image_data_ref_and_orphan_metadata_remain_valid(tmp_path):
    host = make_host(tmp_path, 'A')
    host.in_memory_history.clear()
    host.image_states['retained-metadata'] = {'unknown_fixture': {'keep': True}}
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        with sqlite3.connect(target) as conn:
            rows = {path: decode(blob) for path, blob in conn.execute('SELECT page_path,row_blob FROM page_state')}
        assert rows[host.image_files[0]]['image_data_ref'] is None
        orphan = rows['retained-metadata']
        assert orphan['image_file_ref'] is None
        assert orphan['image_state']['unknown_fixture'] == {'keep': True}
    finally:
        store.close_cached_connection(target)


def test_missing_referenced_blob_rolls_back_the_whole_save(tmp_path, monkeypatch):
    host = make_host(tmp_path, 'AB')
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        conn, lock = store._get_cached_connection(target)
        before = list(conn.iterdump())

        class MissingBlobConnection:
            def __enter__(self):
                conn.__enter__()
                return self

            def __exit__(self, *args):
                return conn.__exit__(*args)

            def execute(self, sql, *args):
                if sql == 'SELECT hash FROM blobs':
                    conn.execute('DELETE FROM blobs')
                return conn.execute(sql, *args)

        monkeypatch.setattr(store, '_get_cached_connection', lambda path: (MissingBlobConnection(), lock))
        host.image_states[host.image_files[0]]['blk_list'][0].translation = 'new text'
        with pytest.raises(ValueError, match='missing blob'):
            store.save_state_to_proj_file_v2(host, target)
        assert not conn.in_transaction
        assert list(conn.iterdump()) == before
    finally:
        store.close_cached_connection(target)


def test_identical_content_keeps_distinct_page_identity_on_reopen(tmp_path):
    host = make_host(tmp_path, 'AB', identical=True)
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        with sqlite3.connect(target) as conn:
            manifest = decode(conn.execute('SELECT manifest_blob FROM project_manifest').fetchone()[0])
            assert len(manifest['unique_images']) == 2
            assert conn.execute('SELECT count(*) FROM blobs').fetchone()[0] == 1
        reopened = load_host(target, tmp_path / 'loaded')
        assert len(set(reopened.image_files)) == 2
        assert [reopened.image_states[path]['blk_list'][0].translation for path in reopened.image_files] == ['translation-A', 'translation-B']
    finally:
        store.close_cached_connection(target)


def test_reader_accepts_sparse_image_refs_without_collapsing_pages(tmp_path):
    host = make_host(tmp_path, 'AB', identical=True)
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        store.close_cached_connection(target)
        with sqlite3.connect(target) as conn:
            manifest = decode(conn.execute('SELECT manifest_blob FROM project_manifest').fetchone()[0])
            remap = {int(key): 100 + int(key) * 10 for key in manifest['unique_images']}
            manifest['unique_images'] = {str(remap[int(key)]): value for key, value in manifest['unique_images'].items()}
            conn.execute('UPDATE project_manifest SET manifest_blob=?',
                         (store.msgpack.packb(manifest, default=store.ProjectEncoder().encode, use_bin_type=True),))
            for path, blob in conn.execute('SELECT page_path,row_blob FROM page_state').fetchall():
                row = decode(blob)
                for key in ('image_file_ref', 'image_data_ref'):
                    if row.get(key) is not None:
                        row[key] = remap[row[key]]
                for key in ('image_history_refs', 'in_memory_history_refs'):
                    row[key] = [remap[value] for value in row[key]]
                conn.execute('UPDATE page_state SET row_blob=? WHERE page_path=?',
                             (store.msgpack.packb(row, default=store.ProjectEncoder().encode, use_bin_type=True), path))
        reopened = load_host(target, tmp_path / 'sparse-loaded')
        assert len(set(reopened.image_files)) == 2
        assert [reopened.image_states[path]['blk_list'][0].translation for path in reopened.image_files] == ['translation-A', 'translation-B']
    finally:
        store.close_cached_connection(target)


def test_five_page_delete_reorder_history_save_as_and_recovery(tmp_path):
    host = make_host(tmp_path)
    target = str(tmp_path / 'project.mxpr')
    try:
        store.save_state_to_proj_file_v2(host, target)
        removed = host.image_files.pop(2)
        for field in ('image_states', 'image_data', 'image_history', 'in_memory_history', 'current_history_index', 'image_patches'):
            getattr(host, field).pop(removed, None)
        host.image_files[:] = [host.image_files[i] for i in [3, 0, 2, 1]]
        page_d = host.image_files[2]
        history = tmp_path / 'D-history.png'
        imk.write_image(str(history), np.full((8, 8, 3), 233, np.uint8))
        host.image_history[page_d].append(str(history))
        host.current_history_index[page_d] = 1
        host.in_memory_history[page_d] = [None, None]
        for name in ('project', 'save-as', 'recovery'):
            destination = str(tmp_path / f'{name}.mxpr')
            store.save_state_to_proj_file_v2(host, destination)
            reopened = load_host(destination, tmp_path / f'{name}-loaded')
            assert [reopened.image_states[path]['unknown_fixture'] for path in reopened.image_files] == list('EADB')
            for path in reopened.image_files:
                state = reopened.image_states[path]
                label = state['unknown_fixture']
                block = state['blk_list'][0]
                assert block.text == f'source-{label}'
                assert block.translation == f'translation-{label}'
                assert block.object_id == f'block-{label}'
                current_path = reopened.image_history[path][reopened.current_history_index[path]]
                assert store.ensure_lazy_blob_materialized(current_path)
                assert imk.read_image(current_path).mean() == (233 if label == 'D' else 20 + 40 * 'ABCDE'.index(label))
    finally:
        store.close_cached_connection()
