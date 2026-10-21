"""Independent native manual story context persistence and translation oracle.

Uses the existing synthetic translation fixture and a loopback provider only.
The native --self-test-story flow applies story fields, undoes and redoes the
change, saves story-only.mxpr, reopens it, then runs the translation self-test.
No real provider, credentials, or owner project may be used.
Legacy Python and SQLite inspect temporary SQLite copies of v3 saves; native
save/reopen evidence still refers to the unchanged canonical output.
"""
import argparse
import json
from pathlib import Path
from contextlib import closing
import sqlite3

from verify_native_document import snapshot, unpack, to_sqlite, cleanup_sqlite_copy
from verify_native_editor_clean import qt_app
from verify_native_editor_content import fixture_state
from verify_native_editor_translation import run_native, verify as verify_translation


STORY_EXPECTED = {
    'llm_extra_context': 'Use concise Thai dialogue. Preserve speaker voice.',
    'project_glossary': 'hello -> สวัสดี # updated greeting',
    'project_memory': 'This is a synthetic greeting scene. Source-only confirmed note.',
}


def verify(source, output):
    from app.projects.session import ProjectSession
    from app.projects.project_state_v2 import close_cached_connection

    application = qt_app()
    metadata, before, _, _ = fixture_state(source)
    assert metadata['translation_fixture']
    story_copy = output / 'story-only.mxpr'
    after = snapshot(story_copy)
    assert before.keys() == after.keys()
    for table, original_rows in before.items():
        if table != 'project_manifest':
            assert after[table] == original_rows, (table, 'story-only save changed original data')
            continue
        assert len(original_rows) == len(after[table]) == 1
        original_row, actual_row = original_rows[0], after[table][0]
        assert original_row[:1] + original_row[2:] == actual_row[:1] + actual_row[2:]
        expected = unpack(original_row[1])
        expected.update(STORY_EXPECTED)
        assert unpack(actual_row[1]) == expected, 'story-only save changed other manifest values'
    sqlite_path, temp_dir = to_sqlite(story_copy)
    try:
        with closing(sqlite3.connect(sqlite_path.resolve().as_uri() + '?mode=ro', uri=True)) as database:
            assert database.execute('PRAGMA integrity_check').fetchall() == [('ok',)]
        session = ProjectSession()
        try:
            session.open(str(sqlite_path))
            # ProjectSession exposes glossary/memory; translation rules are stored
            # in the manifest and loaded separately by the source UI settings.
            for field in ('project_glossary', 'project_memory'):
                assert getattr(session, field) == STORY_EXPECTED[field], (field, 'Python session reopen mismatch')
        finally:
            close_cached_connection()
    finally:
        cleanup_sqlite_copy(temp_dir)
    requests = json.loads((output / 'fixture-requests.json').read_text(encoding='utf-8'))
    assert requests
    for body in requests:
        content = body['messages'][-1]['content']
        assert isinstance(content, list) and len(content) == 1 and content[0]['type'] == 'text'
        for value in (STORY_EXPECTED['llm_extra_context'], STORY_EXPECTED['project_memory'],
                      'hello → สวัสดี (updated greeting)'):
            assert value in content[0]['text'], 'saved story context did not reach loopback provider'
    report = verify_translation(source, output, story_expected=STORY_EXPECTED)
    report.update(
        manual_story_fields_only_exact=True,
        story_only_all_page_and_non_manifest_tables_exact=True,
        independent_story_copy_python_session_reopen=True,
        saved_story_context_reaches_loopback_provider=True,
        story_copy_integrity=True,
        live_model_calls=0,
    )
    (output / 'independent-story.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    assert application is not None
    return report


def run(binary, source, output):
    return verify(source, run_native(binary, source, output, flag='--self-test-story'))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--binary', type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(run(args.binary, args.source, args.output), indent=2))
