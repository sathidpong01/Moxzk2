"""Read a SQLite mxpr without importing the application or reconstructing Qt types.

Planning tool only. Emits structural metadata, never comic text or embedded paths.
Requires msgpack; does not modify, extract, or copy the input project.
"""

import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import sqlite3

import msgpack


def unpack(payload):
    return msgpack.unpackb(payload, raw=False, strict_map_key=False)


def walk(value):
    yield value
    if isinstance(value, dict):
        for item in value.values():
            yield from walk(item)
    elif isinstance(value, (list, tuple)):
        for item in value:
            yield from walk(item)


def audit(path):
    before = hashlib.sha256(path.read_bytes()).hexdigest()
    conn = sqlite3.connect(path.as_uri() + '?mode=ro', uri=True)
    conn.execute('PRAGMA query_only=ON')
    try:
        conn.execute('BEGIN')
        tables = [row[0] for row in conn.execute(
            "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name"
        )]
        table_counts = {
            name: conn.execute('SELECT count(*) FROM "' + name.replace('"', '""') + '"').fetchone()[0]
            for name in tables
        }
        manifest = unpack(conn.execute(
            'SELECT manifest_blob FROM project_manifest WHERE id=1'
        ).fetchone()[0])
        stored_rows = {key: unpack(blob) for key, blob in conn.execute(
            'SELECT page_path, row_blob FROM page_state'
        )}
        all_tags = Counter()
        block_fields, text_fields = set(), set()
        pages = []
        source_languages, target_languages = Counter(), Counter()
        references = set()
        identities = Counter()
        for index, key in enumerate(manifest.get('original_image_files', []), 1):
            row = stored_rows[key]
            state = row.get('image_state', {})
            blocks = [b.get('data', {}) for b in state.get('blk_list', []) if isinstance(b, dict)]
            viewer = state.get('viewer_state', {})
            items = viewer.get('text_items_state', [])
            for block in blocks:
                block_fields.update(block)
            for item in items:
                text_fields.update(item)
                if item.get('object_id'):
                    identities[(index, str(item['object_id']))] += 1
            for value in walk(row):
                if isinstance(value, dict) and isinstance(value.get('type'), str):
                    all_tags[value['type']] += 1
            source_languages[str(state.get('source_lang', ''))] += 1
            target_languages[str(state.get('target_lang', ''))] += 1
            for patch in row.get('patches', []):
                if patch.get('png_hash'):
                    references.add(patch['png_hash'])
            pages.append({
                'page_ordinal': index,
                'blocks': len(blocks),
                'source_text_nonempty': sum(bool(b.get('text')) for b in blocks),
                'translation_nonempty': sum(bool(b.get('translation')) for b in blocks),
                'text_items': len(items),
                'positioned_text_items': sum('position' in item for item in items),
                'rectangles': len(viewer.get('rectangles', [])),
                'patches': len(row.get('patches', [])),
                'brush_strokes': len(state.get('brush_strokes', [])),
                'history_image_refs': len(row.get('image_history_refs', [])),
                'skipped': bool(state.get('skip', False)),
                'ai_draft_provenance_present': sum('story_generated_translation' in b for b in blocks),
            })
        for value in manifest.get('unique_images', {}).values():
            if isinstance(value, dict) and value.get('hash'):
                references.add(value['hash'])
        blob_ids, invalid_blobs = set(), 0
        for key, size, data in conn.execute('SELECT hash, size, data FROM blobs'):
            blob_ids.add(key)
            invalid_blobs += int(len(data) != size or hashlib.sha256(data).hexdigest() != key)
        result = {
            'input_file_name': path.name,
            'input_sha256': before,
            'input_bytes': path.stat().st_size,
            'container': 'SQLite',
            'project_format_version': conn.execute(
                "SELECT value FROM meta WHERE key='project_format_version'"
            ).fetchone()[0],
            'sqlite_quick_check': conn.execute('PRAGMA quick_check').fetchone()[0],
            'tables': table_counts,
            'manifest_keys': sorted(manifest),
            'webtoon_mode': bool(manifest.get('webtoon_mode', False)),
            'source_languages': dict(source_languages),
            'target_languages': dict(target_languages),
            'tag_counts': dict(sorted(all_tags.items())),
            'block_fields': sorted(block_fields),
            'text_item_fields': sorted(text_fields),
            'blob_groups': [dict(zip(('kind', 'extension', 'count', 'bytes'), row)) for row in conn.execute(
                'SELECT kind, ext, count(*), sum(size) FROM blobs GROUP BY kind, ext ORDER BY kind, ext'
            )],
            'invalid_blob_hash_or_size_count': invalid_blobs,
            'missing_referenced_blob_count': len(references - blob_ids),
            'duplicate_text_identity_within_page_count': sum(n - 1 for n in identities.values() if n > 1),
            'totals': {key: sum(page[key] for page in pages) for key in (
                'blocks', 'source_text_nonempty', 'translation_nonempty', 'text_items',
                'positioned_text_items', 'rectangles', 'patches', 'brush_strokes',
                'history_image_refs', 'ai_draft_provenance_present'
            )},
            'pages': pages,
            'verification_level': 'read-only structure and blob integrity; no GUI, rendering, or Rust roundtrip',
            'analysis_dependency': {'msgpack': msgpack.__version__, 'sqlite': sqlite3.sqlite_version},
        }
    finally:
        conn.close()
    result['input_unchanged_after_read'] = hashlib.sha256(path.read_bytes()).hexdigest() == before
    if not result['input_unchanged_after_read']:
        raise RuntimeError('Input changed during read; do not use this audit as a stable fixture')
    return result


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('project', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    report = audit(args.project.resolve())
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print(json.dumps({key: report[key] for key in (
        'input_file_name', 'input_bytes', 'project_format_version', 'sqlite_quick_check',
        'webtoon_mode', 'blob_groups', 'totals', 'source_languages', 'target_languages',
        'invalid_blob_hash_or_size_count', 'missing_referenced_blob_count', 'input_unchanged_after_read'
    )}, ensure_ascii=False))
