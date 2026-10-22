import sqlite3

import msgpack
import pytest

from tools.audit_python_project import canonical, compare, digest, differences, read_project


def tables(path='old.png', image_id='1'):
    packed = lambda value: msgpack.packb(value, use_bin_type=True)
    return {
        'project_manifest': [(1, packed({'original_image_files': [path], 'displayed_images': [path],
                                        'unique_images': {image_id: {'hash': digest(b'image'), 'name': 'page.png'}},
                                        'owner_unknown': {'preserve': b'opaque'}}))],
        'page_state': [(path, packed({'image_file_ref': int(image_id), 'image_data_ref': None,
                                     'image_history_refs': [int(image_id)], 'in_memory_history_refs': [],
                                     'image_state': {'unknown': {'text': 'private owner text'}}, 'patches': []}))],
        'blobs': [(digest(b'image'), 'image', '.png', 5, b'image')],
    }


def write(path, data):
    with sqlite3.connect(path) as db:
        db.execute('CREATE TABLE project_manifest(id INTEGER, manifest_blob BLOB)')
        db.execute('CREATE TABLE page_state(page_path TEXT, row_blob BLOB)')
        db.execute('CREATE TABLE blobs(hash TEXT, kind TEXT, ext TEXT, size INTEGER, data BLOB)')
        for name, rows in data.items():
            marks = ','.join('?' for _ in rows[0])
            db.executemany(f'INSERT INTO {name} VALUES ({marks})', rows)


def test_extraction_path_and_asset_ids_normalize_but_unknown_values_do_not():
    left = canonical(tables())
    right = canonical(tables('materialized/new.png', '42'))
    assert left == right
    del right['manifest']['owner_unknown']
    changes = list(differences(left, right))
    assert len(changes) == 1
    assert changes[0]['change'] == 'removed'
    right = canonical(tables())
    right['pages'][0]['image_history_refs'].append('new revision')
    assert list(differences(left, right))[0]['path'] == ['pages', '0', 'image_history_refs', '1']


def test_readonly_comparison_reports_asset_loss_without_logging_owner_values(tmp_path):
    old, new = tmp_path / 'old.mxpr', tmp_path / 'new.mxpr'
    write(old, tables())
    changed = tables('new.png', '2')
    row = msgpack.unpackb(changed['page_state'][0][1])
    row['image_state']['unknown']['text'] = 'other private owner text'
    changed['page_state'][0] = ('new.png', msgpack.packb(row))
    changed['blobs'] = [(digest(b'other'), 'image', '.png', 5, b'other')]
    write(new, changed)
    before_bytes = old.read_bytes()
    report = compare(old, new)
    assert report['semantic_leaf_difference_count'] == 1
    assert report['original_blob_rows_preserved'] is False
    assert report['missing_referenced_blobs_after'] == [digest(b'image')]
    assert report['removed_blobs_referenced_in_original'] == [digest(b'image')]
    assert 'private owner text' not in str(report)
    assert old.read_bytes() == before_bytes
    with pytest.raises(sqlite3.OperationalError):
        read_project(tmp_path / 'missing.mxpr')
    assert not (tmp_path / 'missing.mxpr').exists()


def test_summarized_page_set_normalizes_after_remapping_but_retains_membership():
    def project(paths):
        result = tables(paths[0])
        manifest = msgpack.unpackb(result['project_manifest'][0][1])
        manifest['original_image_files'] = paths
        manifest['loaded_images'] = list(paths)
        manifest['summarized_story_pages'] = sorted(paths)
        result['project_manifest'] = [(1, msgpack.packb(manifest))]
        result['page_state'].append((paths[1], result['page_state'][0][1]))
        return result

    before = canonical(project(['z/first.png', 'a/second.png']))
    after = canonical(project(['a/first.png', 'z/second.png']))
    assert before == after
    after['manifest']['summarized_story_pages'].pop()
    changes = list(differences(before, after))
    assert len(changes) == 1
    assert changes[0]['path'] == ['manifest', 'summarized_story_pages', '1']
    after = canonical(project(['a/first.png', 'z/second.png']))
    after['manifest']['loaded_images'].reverse()
    assert all(change['path'][1] == 'loaded_images' for change in differences(before, after))
    assert list(differences(before, after))
