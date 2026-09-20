import unittest
from unittest.mock import Mock, patch

from modules.utils import onnx


class OnnxFallbackTests(unittest.TestCase):
    def test_directml_session_uses_required_options(self):
        session = Mock()
        session.get_providers.return_value = ["DmlExecutionProvider", "CPUExecutionProvider"]
        with patch.object(onnx.ort, "InferenceSession", return_value=session) as create:
            self.assertIs(onnx.make_session("model.onnx", providers=["DmlExecutionProvider", "CPUExecutionProvider"]), session)

        options = create.call_args.kwargs["sess_options"]
        self.assertFalse(options.enable_mem_pattern)
        self.assertEqual(options.execution_mode, onnx.ort.ExecutionMode.ORT_SEQUENTIAL)

    def test_failed_gpu_session_retries_on_cpu(self):
        cpu_session = Mock()
        with patch.object(onnx.ort, "InferenceSession", side_effect=[RuntimeError("GPU unavailable"), cpu_session]) as create:
            self.assertIs(onnx.make_session("model.onnx", providers=["CUDAExecutionProvider", "CPUExecutionProvider"]), cpu_session)

        self.assertEqual(create.call_args.kwargs["providers"], ["CPUExecutionProvider"])


if __name__ == "__main__":
    unittest.main()
