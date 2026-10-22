"""Read-only v2 data comparison; optional production save probe writes only to build/."""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import shutil
import sqlite3
import sys
from types import SimpleNamespace
import zipfile

import msgpack

ROOT = Path(__file__).resolve().parents[1]


def digest(value):
    if not isinstance(value, bytes):
        value = msgpack.packb(value, use_bin_type=True)
    return hashlib.sha256(value).hexdigest()


def file_hash(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def read_project(path):
    # mode=ro also rejects missing inputs instead of creating an empty database.
    with sqlite3.connect(Path(path).resolve().as_uri() + '?mode=ro', uri=True) as db:
        tables = {}
        for (name,) in db.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"):
            quoted = '"' + name.replace('"', '""') + '"'
            tables[name] = db.execute(f'SELECT * FROM {quoted}').fetchall()
        integrity = db.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
    return tables, integrity


def unpack(blob):
    return msgpack.unpackb(blob, raw=False, strict_map_key=False)


def blob_inventory(tables):
    blobs = {row[0]: row for row in tables['blobs']}
    references = set()

    def visit(value):
        if isinstance(value, str):
            if len(value) == 64 and all(c in '0123456789abcdef' for c in value):
                references.add(value)
        elif isinstance(value, dict):
            for key, item in value.items():
                visit(key)
                visit(item)
        elif isinstance(value, (list, tuple)):
            for item in value:
                visit(item)

    explicit_refs = set()
    for table in ('project_manifest', 'page_state', 'project_state', 'batch_report'):
        for row in tables.get(table, []):
            if row[1]:
                payload = unpack(row[1])
                visit(payload)
                if table == 'project_manifest':
                    explicit_refs.update(meta.get('hash') if isinstance(meta, dict) else meta
                                         for meta in payload.get('unique_images', {}).values())
                elif table == 'page_state':
                    explicit_refs.update(patch['png_hash'] for patch in payload.get('patches', [])
                                         if patch.get('png_hash'))
    # Other 64-character values include text fingerprints, not missing image blobs.
    return blobs, (references & blobs.keys()) | (explicit_refs - {None, ''})


def canonical(tables):
    manifest = unpack(tables['project_manifest'][0][1])
    pages = dict(tables['page_state'])
    paths = manifest['original_image_files']
    path_ids = {path: f'$page/{i}' for i, path in enumerate(paths)}
    images = manifest['unique_images']

    def normalize(value):
        if isinstance(value, dict):
            return {path_ids.get(k, k): normalize(v) for k, v in value.items()}
        if isinstance(value, list):
            return [normalize(v) for v in value]
        return path_ids.get(value, value) if isinstance(value, str) else value

    def image(ref):
        if ref is None:
            return None
        metadata = images[str(ref)]
        return metadata['hash'] if isinstance(metadata, dict) else metadata

    normalized_pages = []
    for path in paths:
        row = unpack(pages[path])
        for key in ('image_file_ref', 'image_data_ref'):
            if key in row:
                row[key] = image(row[key])
        for key in ('image_history_refs', 'in_memory_history_refs'):
            if key in row:
                row[key] = [image(ref) for ref in row[key]]
        normalized_pages.append(normalize(row))
    manifest = normalize(manifest)
    # IDs and extraction directories change on open; asset hash/name pairs do not.
    manifest['unique_images'] = sorted((normalize(v) for v in images.values()), key=digest)
    manifest['displayed_images'] = sorted(manifest.get('displayed_images', []))
    if 'summarized_story_pages' in manifest:
        manifest['summarized_story_pages'] = sorted(manifest['summarized_story_pages'])
    orphan_rows = {digest(path): unpack(blob) for path, blob in pages.items() if path not in path_ids}
    return {'manifest': manifest, 'pages': normalized_pages, 'orphan_page_rows': orphan_rows}


def differences(before, after, path=()):
    """Keep unknown fields and list order; expose hashes rather than owner values."""
    if type(before) is type(after) and isinstance(before, dict):
        for key in sorted(before.keys() | after.keys(), key=str):
            if key not in before or key not in after:
                yield {'path': list(path + (str(key),)), 'change': 'added' if key in after else 'removed',
                       'before': digest(before[key]) if key in before else None,
                       'after': digest(after[key]) if key in after else None}
            else:
                yield from differences(before[key], after[key], path + (str(key),))
    elif type(before) is type(after) and isinstance(before, list):
        for i in range(max(len(before), len(after))):
            if i >= len(before) or i >= len(after):
                yield {'path': list(path + (str(i),)), 'change': 'added' if i >= len(before) else 'removed',
                       'before': digest(before[i]) if i < len(before) else None,
                       'after': digest(after[i]) if i < len(after) else None}
            else:
                yield from differences(before[i], after[i], path + (str(i),))
    elif before != after:
        yield {'path': list(path), 'change': 'changed', 'before': digest(before), 'after': digest(after)}


def compare(before_path, after_path):
    before, before_ok = read_project(before_path)
    after, after_ok = read_project(after_path)
    table_counts = {}
    for name in sorted(before.keys() | after.keys()):
        left = Counter(digest(list(row)) for row in before.get(name, []))
        right = Counter(digest(list(row)) for row in after.get(name, []))
        table_counts[name] = {'before': sum(left.values()), 'after': sum(right.values()),
                              'removed_rows': sum((left - right).values()),
                              'added_rows': sum((right - left).values())}
    changes = list(differences(canonical(before), canonical(after)))
    # Dictionary keys can contain owner text; report only structural known keys.
    safe = set('manifest pages orphan_page_rows image_state viewer_state source_lang target_lang brush_strokes blk_list skip export_group_name story_facts image_file_ref image_data_ref image_history_refs in_memory_history_refs patches type data text translation source_text translated_text object_id text_items transform scale center zoom rotation position x y width height bbox manually_edited manual_edit translation_manually_edited font_size line_spacing current_image_index original_image_files current_history_index displayed_images loaded_images llm_extra_context project_glossary project_memory auto_story_memory_enabled auto_story_memory summarized_story_pages llm_story_continuity webtoon_mode webtoon_view_state unique_images'.split())
    for change in changes:
        change['path'] = [key if key in safe or key.isdecimal() or key.startswith('$page/')
                          else 'key-sha256:' + digest(key) for key in change['path']]
    old_blobs, old_refs = blob_inventory(before)
    new_blobs, new_refs = blob_inventory(after)
    removed = old_blobs.keys() - new_blobs.keys()
    return {'before_sha256': file_hash(before_path), 'after_sha256': file_hash(after_path),
            'sqlite_integrity_ok': before_ok and after_ok, 'tables': table_counts,
            'semantic_leaf_difference_count': len(changes), 'semantic_differences': changes,
            'removed_blob_hashes': sorted(removed),
            'removed_blobs_referenced_in_original': sorted(removed & old_refs),
            'removed_blob_bytes': sum(old_blobs[key][3] for key in removed),
            'removed_blob_kinds': dict(Counter(old_blobs[key][1] for key in removed)),
            'missing_referenced_blobs_after': sorted(new_refs - new_blobs.keys()),
            'invalid_blob_content_hashes_after': sorted(key for key, row in new_blobs.items()
                                                       if digest(row[4]) != key),
            'original_blob_rows_preserved': table_counts['blobs']['removed_rows'] == 0}


def production_probe(source, output):
    """Load only a copy, then use the actual Qt decoder, snapshot, and writer."""
    sys.path.insert(0, str(ROOT))
    from app.projects.session import ProjectSession
    from app.projects import project_state_v2 as store

    output.mkdir(exist_ok=False)
    loaded, direct, frozen = (output / name for name in ('input.mxpr', 'direct.mxpr', 'snapshot.mxpr'))
    for path in (loaded, direct, frozen):
        shutil.copyfile(source, path)
    tables, _ = read_project(loaded)
    manifest = unpack(tables['project_manifest'][0][1])
    host = ProjectSession().to_moxzk_shim()
    host.temp_dir = str(output / 'materialized')
    report = SimpleNamespace(_latest_batch_report=None)
    report.restore_latest_batch_report = lambda value: setattr(report, '_latest_batch_report', value)
    host.batch_report_ctrl = report
    try:
        store.load_state_from_proj_file_v2(host, str(loaded))
        settings = {key: manifest.get(key, default) for key, default in (
            ('project_glossary', ''), ('project_memory', ''), ('auto_story_memory_enabled', False))}
        settings['extra_context'] = manifest.get('llm_extra_context', '')
        settings.update(manifest.get('llm_story_continuity', {}))
        host.settings_page.get_llm_settings = lambda: settings
        frozen_host = store.snapshot_project_state(host)
        store.save_state_to_proj_file_v2(host, str(direct))
        store.save_state_to_proj_file_v2(frozen_host, str(frozen))
    finally:
        for path in (loaded, direct, frozen):
            store.close_cached_connection(str(path))
    return {'input_copy_unchanged': file_hash(source) == file_hash(loaded),
            'source_to_direct': compare(source, direct), 'direct_to_snapshot': compare(direct, frozen)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--compare', type=Path, action='append', default=[])
    parser.add_argument('--zip', type=Path)
    parser.add_argument('--production-probe', action='store_true')
    parser.add_argument('--baseline', type=Path, help='Prior production probe direct output; requires --production-probe')
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if args.baseline and not args.production_probe:
        parser.error('--baseline requires --production-probe')
    output = args.output.resolve()
    if not output.is_relative_to((ROOT / 'build').resolve()):
        parser.error('--output must be below repository build/')
    output.mkdir(parents=True, exist_ok=False)
    before_hash = file_hash(args.source)
    result = {'source_sha256': before_hash, 'comparisons': {
        str(path): compare(args.source, path) for path in args.compare}}
    if args.production_probe:
        result['production_probe'] = production_probe(args.source, output / 'probe')
        if args.baseline:
            result['baseline_to_new_direct'] = compare(args.baseline, output / 'probe' / 'direct.mxpr')
    if args.zip:
        with zipfile.ZipFile(args.zip) as archive:
            result['zip'] = {'sha256': file_hash(args.zip), 'crc_ok': archive.testzip() is None,
                             'members': [{'name_sha256': digest(info.filename), 'bytes': info.file_size,
                                          'data_sha256': digest(archive.read(info))}
                                         for info in archive.infolist()]}
    result['source_unchanged'] = before_hash == file_hash(args.source)
    (output / 'audit.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
    print(json.dumps({'source_unchanged': result['source_unchanged'], 'report': str(output / 'audit.json')}))
    return 0 if result['source_unchanged'] else 1


if __name__ == '__main__':
    raise SystemExit(main())
