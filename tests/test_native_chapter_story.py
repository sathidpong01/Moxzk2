"""Offline saved Story oracle checks; no native executable, Qt or provider."""
from contextlib import closing
import importlib.util
import json
from pathlib import Path
import sqlite3
import sys
import tempfile
from types import SimpleNamespace
import unittest

import msgpack

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'docs/rust-migration/tools'))
spec = importlib.util.spec_from_file_location('chapter_story', ROOT / 'docs/rust-migration/tools/verify_native_chapter_story.py')
oracle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(oracle)


class ChapterStory(unittest.TestCase):
    def setUp(self):
        (ROOT / 'build').mkdir(exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(dir=ROOT / 'build', prefix='chapter-story-test-')
        self.addCleanup(self.temp.cleanup)
        self.directory = Path(self.temp.name)
        self.project = self.directory / 'converted.mxpr'

    def fixture(self, texts):
        keys = [f'page-{i}' for i in range(len(texts))]
        states, rows = {}, []
        for i, (key, text) in enumerate(zip(keys, texts), 1):
            state = dict(blk_list=[dict(type='textblock', data=dict(text=text, translation='Manual preserved'))])
            if text.strip():
                state['story_facts'] = dict(version=1, digest=oracle.story_facts.digest(text.strip()),
                    facts=[dict(statement='Source observation', quote=text.strip())], scene='', uncertain=[])
            rows.append((key, msgpack.packb(dict(image_state=state), use_bin_type=True)))
            states[key] = dict(state, blk_list=[SimpleNamespace(text=text)])
        manifest = dict(original_image_files=keys, auto_story_memory_enabled=True,
                        summarized_story_pages=[key for key, text in zip(keys, texts) if text.strip()],
                        auto_story_memory=oracle.story_facts.memory_text(keys, states))
        with closing(sqlite3.connect(self.project)) as connection, connection:
            connection.execute('CREATE TABLE project_manifest(id INTEGER,manifest_blob BLOB)')
            connection.execute('CREATE TABLE page_state(page_path TEXT,row_blob BLOB)')
            connection.execute('INSERT INTO project_manifest VALUES(1,?)', (msgpack.packb(manifest),))
            connection.executemany('INSERT INTO page_state VALUES(?,?)', rows)
        return manifest

    def mutate_page(self, action):
        with closing(sqlite3.connect(self.project)) as connection, connection:
            key, payload = connection.execute('SELECT * FROM page_state LIMIT 1').fetchone()
            row = msgpack.unpackb(payload, raw=False)
            action(row)
            connection.execute('UPDATE page_state SET row_blob=? WHERE page_path=?', (msgpack.packb(row), key))

    def test_meaningful_pages_not_physical_count_and_no_overwrite(self):
        self.fixture(['first', '', 'third', 'fourth', 'fifth'])
        before = self.project.read_bytes()
        output = self.directory / 'proof'
        result = oracle.verify(self.project, output)
        self.assertEqual((result['physical_pages'], result['meaningful_source_pages'], result['meaningful_remainder']), (5, 4, 0))
        self.assertEqual(result['provider_checkpoints']['status'], 'NOT RUN')
        self.assertTrue(result['inputs_unchanged'])
        self.assertEqual(before, self.project.read_bytes())
        with self.assertRaises(FileExistsError):
            oracle.verify(self.project, output)

    def test_stale_digest_unbacked_quote_and_unknown_schema_are_rejected(self):
        self.fixture(['source'])
        for change in (lambda r: r.update(digest='stale'),
                       lambda r: r['facts'][0].update(quote='absent'),
                       lambda r: r.update(future_extension=42)):
            original = self.project.read_bytes()
            self.mutate_page(lambda row: change(row['image_state']['story_facts']))
            with self.assertRaises(ValueError):
                oracle.verify(self.project, self.directory / 'bad')
            self.assertFalse((self.directory / 'bad').exists())
            self.project.write_bytes(original)

    def test_memory_and_summarized_order_must_match(self):
        manifest = self.fixture(['first', 'second'])
        for field, value in [('auto_story_memory', 'invented'), ('summarized_story_pages', ['page-1', 'page-0'])]:
            changed = dict(manifest, **{field: value})
            with closing(sqlite3.connect(self.project)) as connection, connection:
                connection.execute('UPDATE project_manifest SET manifest_blob=?', (msgpack.packb(changed),))
            with self.assertRaises(ValueError):
                oracle.inspect_saved(self.project)

    def test_recorded_groups_and_tail_are_checked_against_saved_records(self):
        self.fixture(['one', '', 'three', 'four', 'five', 'six'])
        _, sources, _ = oracle.inspect_saved(self.project)
        entries = []
        for pages in (sources[:4], sources[4:]):
            result = dict(facts=[dict(page=p['page'], statement='Source observation', quote=p['source']) for p in pages],
                          scene='', uncertain=[])
            entries.append(dict(purpose='story', status=200,
                request=dict(messages=[dict(content='Instructions\n' + json.dumps(pages))]),
                response=dict(done=True, done_reason='stop', message=dict(content=json.dumps(result)))))
        log = self.directory / 'requests.json'
        log.write_text(json.dumps(entries), encoding='utf-8')
        result = oracle.verify(self.project, self.directory / 'proof', log)
        self.assertEqual(result['provider_checkpoints']['groups'], [[1, 3, 4, 5], [6]])
        self.assertEqual(result['provider_checkpoints']['final_group_size'], 1)
        for entry in entries:
            content = entry['response']['message']['content']
            entry['response'] = dict(choices=[dict(finish_reason='stop', message=dict(content=content))])
        log.write_text(json.dumps(entries), encoding='utf-8')
        self.assertEqual(oracle.verify(self.project, self.directory / 'custom-proof', log)
                         ['provider_checkpoints']['groups'], [[1, 3, 4, 5], [6]])
        entries[-1]['response']['choices'][0]['message']['content'] = json.dumps(dict(facts=[], scene='', uncertain=[]))
        log.write_text(json.dumps(entries), encoding='utf-8')
        with self.assertRaisesRegex(ValueError, 'actual provider response'):
            oracle.verify(self.project, self.directory / 'bad-response', log)
        entries[-1]['request']['messages'][0]['content'] = 'Instructions\n' + json.dumps(sources[:1])
        log.write_text(json.dumps(entries), encoding='utf-8')
        with self.assertRaisesRegex(ValueError, 'group/source/order'):
            oracle.verify(self.project, self.directory / 'bad', log)

    def test_refuses_non_sqlite_and_outputs_outside_build(self):
        self.project.write_bytes(b'PK fake canonical input')
        with self.assertRaisesRegex(ValueError, 'already converted SQLite'):
            oracle.verify(self.project, self.directory / 'bad')
        with self.assertRaisesRegex(ValueError, 'below build'):
            oracle.verify(self.project, ROOT / 'outside-proof')


if __name__ == '__main__':
    unittest.main()
