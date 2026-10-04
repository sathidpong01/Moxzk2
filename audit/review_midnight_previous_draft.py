"""Real UI review of the page-06 mistake left by the first full-run review."""
from pathlib import Path
import json
import time
import logging
import argparse
import sqlite3
import msgpack
import ollama
from PySide6.QtCore import QCoreApplication, QEvent
from run_midnight_translation import OUT, MODEL, initialize_app, activate, restore_block, block_record, dump
from app.projects.project_state import save_state_to_proj_file
from app.projects.parsers import ProjectDecoder


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--all-drafts', action='store_true')
    args = parser.parse_args()
    logging.basicConfig(filename=OUT / "previous_draft_review.log", level=logging.INFO)
    app, owner = initialize_app()
    calls, failures = [], []
    original = ollama.Client.chat
    directory = OUT / ('all_drafts_review' if args.all_drafts else 'previous_draft_review')
    try:
        facts = json.loads((OUT/'memory_source_review_final'/'facts.json').read_text(encoding='utf-8'))
        for path in owner.image_files:
            record = OUT/'memory_source_review_final'/(Path(path).stem+'.initial.json')
            if record.exists():
                blocks = [restore_block(b) for b in json.loads(record.read_text(encoding='utf-8'))['blocks']]
                if not args.all_drafts:
                    for block in blocks:
                        block.story_generated_translation = None
                owner.image_states[path]['blk_list'] = blocks
            if Path(path).name in facts:
                owner.image_states[path]['story_facts'] = facts[Path(path).name]
        path = next(p for p in owner.image_files if Path(p).name == 'Midnight-06.jpg')
        activate(owner, path)
        from modules.translation.story_facts import mark_generated, normalized
        mark_generated(owner.blk_list)
        owner.blk_list[0].translation = 'ข้อความที่ฉันแก้เอง'

        def synchronous(work, on_result=None, on_error=None, on_finish=None, *args, **kwargs):
            try:
                result = work(*args, **kwargs)
                if on_result:
                    on_result(result)
            except Exception as exc:
                failures.append(str(exc))
                if on_error:
                    on_error((type(exc), exc, ''))
            finally:
                if on_finish:
                    on_finish()
        owner.run_threaded = synchronous
        if args.all_drafts:
            owner.get_selected_page_paths = lambda: list(owner.image_files)
        owner.text_ctrl.render_text()
        owner.image_ctrl.save_current_image_state()
        before = [block_record(b).copy() for b in owner.blk_list]
        owner.settings_page.ui.llms_page.auto_story_memory_enabled.setChecked(True)
        owner.settings_page.ui.image_checkbox.setChecked(False)

        def chat(client, *args, **kwargs):
            assert kwargs['model'] == MODEL and kwargs.get('think') is False
            assert not any(m.get('images') for m in kwargs['messages'])
            started = time.perf_counter()
            response = original(client, *args, **kwargs)
            calls.append({'seconds': time.perf_counter()-started,
                          'messages': kwargs['messages'], 'content': response.message.content})
            dump(directory/'requests.json', calls)
            return response
        ollama.Client.chat = chat
        owner.threadpool.waitForDone()
        print(f"Review gate: loading={owner.loading.isVisible()}, batch={owner._batch_active}, queue={owner.task_runner_ctrl.is_processing_queue}", flush=True)
        print("Auto memory enabled:", owner.settings_page.get_llm_settings()["auto_story_memory_enabled"], "blocks:", sum(len(s.get("blk_list", [])) for s in owner.image_states.values()), flush=True)
        owner.review_previous_translations()
        print(f"Review returned: {len(calls)} calls, status={owner.context_panel.story_memory_status.text()}", flush=True)
        blocks = owner.image_states[path]['blk_list']
        after = [block_record(b) for b in blocks]
        dump(directory/'all_pages.json', {Path(p).name: [block_record(b) for b in s.get('blk_list', [])] for p, s in owner.image_states.items()})
        dump(directory/'debug.json', {'before': before, 'after': after, 'failures': failures,
             'items': [str(item.get('text')) for item in owner.image_states[path]['viewer_state']['text_items_state']]})
        assert normalized(blocks[0].translation) == normalized('ข้อความที่ฉันแก้เอง')
        assert all('คะ' not in blocks[i].translation and 'ค่ะ' not in blocks[i].translation for i in (4, 5)), 'Female particles survived review'
        owner.image_ctrl.save_current_image_state()
        items = owner.image_states[path]['viewer_state']['text_items_state']
        from PySide6.QtGui import QTextDocument
        def plain_text(item):
            document = QTextDocument()
            if str(item['text']).lstrip().startswith('<'):
                document.setHtml(item['text'])
            else:
                document.setPlainText(item['text'])
            return document.toPlainText()
        assert any(normalized('ข้อความที่ฉันแก้เอง') == normalized(plain_text(item)) for item in items)
        assert all('คะ' not in item['text'] and 'ค่ะ' not in item['text'] for item in items)
        project_path = directory/'reviewed.mxpr'
        project_path.parent.mkdir(parents=True, exist_ok=True)
        save_state_to_proj_file(owner, str(project_path))
        with sqlite3.connect(project_path) as connection:
            rows = connection.execute('SELECT row_blob FROM page_state').fetchall()
            states = [msgpack.unpackb(row[0], raw=False, object_hook=ProjectDecoder().decode)['image_state'] for row in rows]
        saved = next(s for s in states if any(normalized(getattr(b,'translation','')) == normalized('ข้อความที่ฉันแก้เอง') for b in s.get('blk_list', [])))
        assert saved.get('story_facts') and any(getattr(b,'story_previous_translation',None) for b in saved['blk_list'])
        dump(directory/'result.json', {'before': before, 'after': after, 'failures': failures,
             'manual_text_preserved': True, 'render_state_updated': True, 'project_roundtrip_checked': True})
        print('Page 06 particles corrected; manual text, rendering and saved project verified.', flush=True)
        if failures:
            raise RuntimeError(str(failures))
    finally:
        ollama.Client.chat = original
        owner.project_ctrl.shutdown_autosave(clear_recovery=False)
        owner.shutdown()
        owner.image_ctrl.cleanup()
        owner.threadpool.waitForDone()
        owner.deleteLater()
        QCoreApplication.sendPostedEvents(None, QEvent.Type.DeferredDelete)
        app.quit()
        print("Probe shutdown finished", flush=True)


if __name__ == '__main__':
    main()
