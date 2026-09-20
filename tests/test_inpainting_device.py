import unittest
from types import SimpleNamespace
from unittest.mock import patch

from pipeline.inpainting import InpaintingHandler


class InpaintingDeviceTests(unittest.TestCase):
    def test_switching_gpu_recreates_cached_inpainter(self):
        class Settings:
            use_gpu = False

            def get_tool_selection(self, tool):
                return "AOT"

            def is_gpu_enabled(self):
                return self.use_gpu

        settings = Settings()
        handler = InpaintingHandler(SimpleNamespace(settings_page=settings))
        created = []

        def fake_inpainter(device, **kwargs):
            model = SimpleNamespace(device=device)
            created.append(model)
            return model

        with (
            patch("pipeline.inpainting.get_inpainter_backend", return_value="onnx"),
            patch("pipeline.inpainting.resolve_device", side_effect=lambda gpu, backend: "cuda" if gpu else "cpu"),
            patch.dict("pipeline.inpainting.inpaint_map", {"AOT": fake_inpainter}),
        ):
            self.assertEqual(handler._ensure_inpainter().device, "cpu")
            settings.use_gpu = True
            self.assertEqual(handler._ensure_inpainter().device, "cuda")

        self.assertEqual(len(created), 2)


if __name__ == "__main__":
    unittest.main()
