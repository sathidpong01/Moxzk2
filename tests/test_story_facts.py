from copy import deepcopy
from types import SimpleNamespace
from unittest.mock import Mock, patch
import unittest
import msgpack

from app.projects.parsers import ProjectEncoder, ProjectDecoder
from modules.utils.textblock import TextBlock
from modules.translation.story_facts import checkpoint, memory_text, memory_context, review_page, mark_generated, rebuild_checkpoints


class StoryFactsTests(unittest.TestCase):
    def test_model_context_uses_source_instead_of_guessed_subject(self):
        archive = ('Source-backed observations:\n'
                   '[Page 25] Inui was his boyfriend for three years | Source: HE WAS MY BOYFRIEND FOR THREE YEARS\n'
                   'Current scene:\nAn unresolved speaker')
        context = memory_context(archive, [TextBlock(text='boyfriend')])
        self.assertIn('[Page 25] Source: HE WAS MY BOYFRIEND FOR THREE YEARS', context)
        self.assertNotIn('Inui', context)
        self.assertIn('Inui', archive)

    def make_pages(self, count=5):
        paths = [f"p{i}" for i in range(count)]
        states = {p: {"blk_list": [TextBlock(text=f"Source {i}", translation="ผิดค่ะ")]} for i, p in enumerate(paths)}
        def extract(pages, notes):
            return {"facts": [{"page": p['page'], "quote": p['source'], "statement": p['source']} for p in pages],
                    "scene": "current", "uncertain": []}
        return paths, states, SimpleNamespace(extract_story_facts=Mock(side_effect=extract))

    def test_four_page_checkpoint_keeps_all_sources_and_earlier_facts(self):
        paths, states, engine = self.make_pages()
        checkpoint(engine, paths[:3], states)
        engine.extract_story_facts.assert_not_called()
        checkpoint(engine, paths[:4], states)
        arguments = engine.extract_story_facts.call_args.args[0]
        self.assertEqual(len(arguments), 4)
        self.assertNotIn("ค่ะ", str(arguments))
        old = deepcopy(states['p0']['story_facts'])
        checkpoint(engine, paths, states, flush=True)
        self.assertEqual(states['p0']['story_facts'], old)
        self.assertIn("Source 0", memory_text(paths, states))
        self.assertIn("Source 4", memory_text(paths, states))

    def test_invalid_evidence_does_not_commit_group(self):
        paths, states, engine = self.make_pages(4)
        engine.extract_story_facts.side_effect = None
        engine.extract_story_facts.return_value = {"facts": [{"page": 1, "quote": "invented", "statement": "male"}], "scene": "", "uncertain": []}
        with self.assertRaises(ValueError):
            checkpoint(engine, paths, states)
        self.assertTrue(all('story_facts' not in s for s in states.values()))
        self.assertEqual(states['p0']['blk_list'][0].translation, "ผิดค่ะ")

    def test_edited_source_invalidates_old_fact_and_is_reprocessed(self):
        paths, states, engine = self.make_pages(4)
        checkpoint(engine, paths, states)
        states['p0']['blk_list'][0].text = "Changed"
        self.assertNotIn("Source 0", memory_text(paths, states))
        checkpoint(engine, paths, states, flush=True)
        self.assertIn("Changed", memory_text(paths, states))
        self.assertEqual(engine.extract_story_facts.call_args.args[0], [{'page': 1, 'source': 'Changed'}])

    def test_rebuild_failure_and_cancellation_leave_existing_records(self):
        paths, states, engine = self.make_pages(5)
        checkpoint(engine, paths, states, flush=True)
        old = deepcopy([s['story_facts'] for s in states.values()])
        engine.extract_story_facts.side_effect = RuntimeError("offline")
        with self.assertRaises(RuntimeError):
            rebuild_checkpoints(engine, paths, states)
        self.assertEqual([s['story_facts'] for s in states.values()], old)
        with self.assertRaises(InterruptedError):
            rebuild_checkpoints(engine, paths, states, is_cancelled=lambda: True)

    def test_review_returns_corrections_without_mutating_or_overwriting_manual_edits(self):
        blocks = [TextBlock(text="Hello", translation="ค่ะ"), TextBlock(text="Hello", translation="ค่ะ")]
        mark_generated(blocks)
        blocks[1].translation = "ฉันแก้เอง"
        def translate(selected, image, context):
            self.assertEqual(len(selected), 1)
            self.assertIsNone(image)
            self.assertIn("confirmed male", context)
            selected[0].translation = "ครับ"
        engine = SimpleNamespace(img_as_llm_input=True, translate=translate)
        self.assertEqual(review_page(engine, blocks, "confirmed male"), [(0, "ครับ", "normal")])
        self.assertEqual([b.translation for b in blocks], ["ค่ะ", "ฉันแก้เอง"])
        self.assertTrue(engine.img_as_llm_input)

    def test_failed_review_preserves_drafts_and_image_setting(self):
        block = TextBlock(text="Hello", translation="ค่ะ")
        mark_generated([block])
        engine = SimpleNamespace(img_as_llm_input=True, translate=Mock(side_effect=RuntimeError("offline")))
        with self.assertRaises(RuntimeError):
            review_page(engine, [block], "male")
        self.assertEqual(block.translation, "ค่ะ")
        self.assertTrue(engine.img_as_llm_input)

    def test_project_encoding_preserves_evidence_and_draft_ownership(self):
        paths, states, engine = self.make_pages(4)
        checkpoint(engine, paths, states)
        mark_generated(states['p0']['blk_list'])
        encoded = msgpack.packb(states, default=ProjectEncoder().encode, use_bin_type=True)
        decoded = msgpack.unpackb(encoded, object_hook=ProjectDecoder().decode, raw=False)
        self.assertEqual(decoded['p0']['story_facts'], states['p0']['story_facts'])
        self.assertEqual(decoded['p0']['blk_list'][0].story_generated_translation, "ผิดค่ะ")

    def test_review_updates_render_state_preserving_manual_style_and_text(self):
        import numpy as np
        from pipeline.batch_processor import BatchProcessor
        blocks = [TextBlock(np.array([0, 0, 100, 100]), text="Hello", translation="ค่ะ"),
                  TextBlock(np.array([0, 100, 100, 200]), text="Hello", translation="ค่ะ")]
        for i, block in enumerate(blocks):
            block.object_id = str(i)
        mark_generated(blocks)
        blocks[1].translation = "แก้เอง"
        items = [{"text": b.translation, "font_family": "Tahoma", "font_size": 18,
                  "position": (7, 9), "rotation": 12, "underline": True,
                  "width": 100, "height": 20, "object_id": b.object_id} for i, b in enumerate(blocks)]
        main = SimpleNamespace(image_files=['p'], image_states={'p': {
            'blk_list': blocks, 'source_lang': 'English', 'target_lang': 'Thai',
            'viewer_state': {'text_items_state': items}}}, auto_story_memory="",
            current_worker=None, summarized_story_pages=set(), story_memory_updated=Mock(),
            story_memory_failed=Mock(), story_memory_review_progress=Mock(), render_state_ready=Mock(),
            settings_page=SimpleNamespace(get_llm_settings=lambda: {'auto_story_memory_enabled': True}))
        engine = SimpleNamespace(img_as_llm_input=False,
            extract_story_facts=lambda pages, notes: {'facts': [], 'scene': 'confirmed male', 'uncertain': []})
        def translate(selected, image, context):
            self.assertEqual(len(selected), 1)
            selected[0].translation = "ครับ"
        engine.translate = translate
        processor = BatchProcessor(main, None, None, None, None)
        with patch('pipeline.batch_processor.Translator', return_value=SimpleNamespace(engine=engine)), \
             patch('pipeline.batch_processor.pyside_word_wrap', return_value=('ครับ', 16, 80, 24)):
            processor.review_memory_translations()
        self.assertEqual(blocks[0].translation, 'ครับ')
        self.assertEqual(blocks[0].story_previous_translation, 'ค่ะ')
        self.assertEqual(blocks[1].translation, 'แก้เอง')
        self.assertEqual(items[0]['text'], 'ครับ')
        self.assertEqual(items[0]['position'], (7, 9))
        self.assertTrue(items[0]['underline'])
        self.assertEqual(items[0]['rotation'], 12)
        self.assertEqual(items[0]['object_id'], blocks[0].object_id)
        main.render_state_ready.emit.assert_called_once_with('p')


if __name__ == '__main__':
    unittest.main()
