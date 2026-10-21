"""Read-only saved chapter Story oracle using the retained Python source policy.

Input must already be converted SQLite. This tool launches no converter, GUI or
provider. Optional requests are the chapter driver's provider-requests.json.
"""
import argparse
import json
from pathlib import Path
import sys
from types import SimpleNamespace

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from verify_native_document import digest, snapshot, unpack
from modules.translation import story_facts


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inspect_saved(project):
    with project.open('rb') as stream:
        require(stream.read(16) == b'SQLite format 3\x00',
                'Unsupported project schema: supply an already converted SQLite project')
    tables = snapshot(project)
    require('project_manifest' in tables and 'page_state' in tables, 'Missing project tables')
    require(len(tables['project_manifest']) == 1, 'Expected one project manifest')
    manifest = unpack(tables['project_manifest'][0][1])
    keys = manifest.get('original_image_files')
    require(isinstance(keys, list) and keys and all(isinstance(k, str) for k in keys)
            and len(set(keys)) == len(keys), 'Invalid project page order')
    rows = tables['page_state']
    require(all(len(row) == 2 for row in rows), 'Unsupported page_state columns')
    require(len(rows) == len(keys) and set(dict(rows)) == set(keys), 'Page identities differ')
    page_rows = dict(rows)
    states, sources, records = {}, [], {}
    for number, key in enumerate(keys, 1):
        row = unpack(page_rows[key])
        require(isinstance(row, dict) and isinstance(row.get('image_state'), dict), 'Invalid page state')
        state = row['image_state']
        blocks = state.get('blk_list')
        require(isinstance(blocks, list), 'Unsupported source block list')
        adapted = []
        for block in blocks:
            require(isinstance(block, dict) and block.get('type') == 'textblock'
                    and isinstance(block.get('data'), dict), 'Unsupported source block schema')
            text = block['data'].get('text', '')
            require(isinstance(text, str), 'Unsupported source text type')
            adapted.append(SimpleNamespace(text=text))
        source = story_facts.source_lines(adapted)
        record = state.get('story_facts')
        if source:
            require(isinstance(record, dict) and set(record) == {
                'version', 'digest', 'facts', 'scene', 'uncertain'}, 'Unsupported or missing Story record schema')
            require(type(record['version']) is int and record['version'] == story_facts.VERSION
                    and record['digest'] == story_facts.digest(source), 'Missing or stale Story record')
            require(isinstance(record['facts'], list) and all(isinstance(f, dict)
                    and set(f) == {'statement', 'quote'} for f in record['facts']),
                    'Unsupported saved fact schema')
            story_facts.validate_extraction(dict(
                facts=[dict(page=number, **fact) for fact in record['facts']],
                scene=record['scene'], uncertain=record['uncertain']),
                [dict(page=number, source=source)])
            sources.append(dict(page=number, source=source))
            records[number] = record
        else:
            require(record is None, 'Empty-source page has unsupported Story record')
        states[key] = dict(state, blk_list=adapted)
        if record is None:
            states[key].pop('story_facts', None)
    expected_order = [keys[p['page'] - 1] for p in sources]
    require(manifest.get('auto_story_memory_enabled') is True, 'Automatic Story memory is not enabled')
    require(manifest.get('summarized_story_pages') == expected_order, 'Summarized page order differs')
    require(manifest.get('auto_story_memory') == story_facts.memory_text(keys, states),
            'Saved automatic memory differs from independent Python policy')
    return keys, sources, records


def inspect_requests(path, sources, records):
    entries = json.loads(path.read_text(encoding='utf-8'))
    require(isinstance(entries, list), 'Unsupported provider log schema')
    groups, cursor, attempts = [], 0, 0
    for entry in entries:
        require(isinstance(entry, dict) and entry.get('purpose') in ('translation', 'story'),
                'Unsupported provider entry schema')
        if entry['purpose'] != 'story':
            continue
        attempts += 1
        body = entry.get('request')
        require(isinstance(body, dict) and isinstance(body.get('messages'), list)
                and body['messages'] and all(isinstance(m, dict) and not m.get('images')
                                             for m in body['messages']), 'Missing or non-source-only recorded request')
        content = body['messages'][-1]['content']
        if isinstance(content, list):
            require(all(isinstance(p, dict) and p.get('type') == 'text'
                        and isinstance(p.get('text'), str) for p in content), 'Unsupported prompt parts')
            content = '\n'.join(p['text'] for p in content)
        require(isinstance(content, str), 'Unsupported request content')
        pages = json.loads(content.rsplit('\n', 1)[-1])
        expected = sources[cursor:cursor + story_facts.INTERVAL]
        require(pages == expected and pages, 'Checkpoint group/source/order differs from saved chapter')
        if entry.get('status') != 200:
            continue
        response = entry.get('response')
        require(isinstance(response, dict), 'Missing recorded response')
        if 'message' in response:
            require(response.get('done') is True and response.get('done_reason') == 'stop',
                    'Incomplete Ollama response')
            raw = response['message']['content']
        else:
            choices = response.get('choices')
            require(isinstance(choices, list) and len(choices) == 1
                    and choices[0].get('finish_reason') == 'stop', 'Unsupported Custom response')
            raw = choices[0]['message']['content']
        result = story_facts.validate_extraction(json.loads(raw), pages)
        expected_records = {p['page']: dict(version=1, digest=story_facts.digest(p['source']),
                           facts=[], scene='', uncertain=[]) for p in pages}
        for fact in result['facts']:
            expected_records[fact['page']]['facts'].append(dict(statement=fact['statement'], quote=fact['quote']))
        expected_records[pages[-1]['page']].update(scene=result['scene'], uncertain=result['uncertain'])
        require(all(records[n] == record for n, record in expected_records.items()),
                'Saved checkpoint differs from actual provider response')
        groups.append([p['page'] for p in pages])
        cursor += len(pages)
    require(cursor == len(sources), 'Provider log does not cover every meaningful source page')
    return dict(status='PASS', attempts=attempts, groups=groups,
                final_group_size=len(groups[-1]) if groups else 0,
                meaningful_remainder=len(sources) % story_facts.INTERVAL)


def verify(project, output, requests=None):
    project = project.resolve(strict=True)
    output = output.resolve()
    require(output != ROOT / 'build' and output.is_relative_to(ROOT / 'build'), 'Output must be below build/')
    if output.exists():
        raise FileExistsError(output)
    inputs = [project] + ([requests.resolve(strict=True)] if requests else [])
    before = {str(path): digest(path) for path in inputs}
    try:
        keys, sources, records = inspect_saved(project)
        provider = inspect_requests(inputs[1], sources, records) if requests else dict(status='NOT RUN')
        report = dict(status='PASS', project=str(project), physical_pages=len(keys),
                      meaningful_source_pages=len(sources),
                      meaningful_remainder=len(sources) % story_facts.INTERVAL,
                      provider_checkpoints=provider, before_sha256=before,
                      limitations=['No translation semantic-quality or original-owner preservation claim.',
                                   'Provider log verification requires a fresh chapter, with no pre-existing checkpoints.'])
    finally:
        after = {str(path): digest(path) for path in inputs}
        require(before == after, 'Read-only oracle input changed')
    report.update(after_sha256=after, inputs_unchanged=True)
    output.mkdir(parents=True, exist_ok=False)
    with (output / 'independent-story.json').open('x', encoding='utf-8') as stream:
        json.dump(report, stream, ensure_ascii=False, indent=2)
        stream.write('\n')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--project', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--requests', type=Path)
    arguments = parser.parse_args()
    print(json.dumps(verify(arguments.project, arguments.output, arguments.requests), indent=2))
