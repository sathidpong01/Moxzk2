import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import verify_native_ocr_worker as worker


class WorkerEvidenceTests(unittest.TestCase):
    def test_reference_serializes_public_float_lines_without_changing_values(self):
        expected = worker.expected_result({'blocks': [{'lines': [{'line': [0, 1, 2, 3],
            'preprocessing': [1], 'logits': [2], 'text': 'source'}]}]}, 'paddle-en', 'runtime')
        line = expected['blocks'][0]['lines'][0]
        self.assertEqual(line['line'], [0.0, 1.0, 2.0, 3.0])
        self.assertTrue(all(type(value) is float for value in line['line']))
        self.assertEqual(line['text'], 'source')
        self.assertNotIn('logits', line)

    def test_missing_duplicate_and_escaped_profiles_are_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            inside = root / 'sessions'
            inside.mkdir()
            first, outside = inside / 'first.json', root / 'outside.json'
            for path in [first, outside]:
                path.write_text('[]', encoding='utf-8')
            for paths, count in [([], 1), ([first, first], 2), ([outside], 1)]:
                with self.assertRaises(ValueError):
                    worker.profiles(paths, inside, 'cuda', count)

    def test_cpu_only_session_cannot_prove_cuda(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            profile = root / 'session.json'
            profile.write_text(json.dumps([{'cat': 'Node', 'name': 'node_kernel_time',
                'args': {'provider': 'CPUExecutionProvider', 'node_index': 0, 'op_name': 'Conv'}}]), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'GPU execution not proved'):
                worker.profiles([profile], root, 'cuda', 1)

    def test_unknown_reference_route_rejected(self):
        with self.assertRaises(ValueError):
            worker.expected_result({}, 'other-model', 'runtime')


if __name__ == '__main__':
    unittest.main()
