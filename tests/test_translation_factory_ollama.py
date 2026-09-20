import unittest

from modules.translation.factory import TranslationFactory
from modules.translation.llm.ollama import OllamaTranslation


class FactorySettings:
    def get_credentials(self, _service):
        return {"save_key": True}

    def get_llm_settings(self):
        return {"image_input_enabled": False, "ollama": {"model": "model-a"}}

    def get_ollama_settings(self):
        return {
            "mode": "cloud",
            "host": "https://ollama.com",
            "model": "model-a",
            "api_key": "do-not-store-this-key",
        }


class TranslationFactoryOllamaTests(unittest.TestCase):
    def test_ollama_routes_directly_without_moxzk_session(self):
        self.assertIs(TranslationFactory._get_engine_class("Ollama"), OllamaTranslation)

    def test_cache_key_does_not_contain_raw_ollama_secret(self):
        key = TranslationFactory._create_cache_key(
            "Ollama", "English", "ภาษาไทย", FactorySettings()
        )
        self.assertNotIn("do-not-store-this-key", key)


if __name__ == "__main__":
    unittest.main()
