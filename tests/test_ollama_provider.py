import sys
import types
import unittest
from unittest.mock import Mock, patch

from modules.translation.llm.ollama_provider import (
    OllamaConfig,
    OllamaProviderError,
    create_client,
    normalize_host,
    show_model,
    list_models,
    start_local_ollama,
)


class OllamaProviderTests(unittest.TestCase):
    def test_normalizes_native_and_openai_suffixes(self):
        self.assertEqual(normalize_host("http://localhost:11434/api/"), "http://localhost:11434")
        self.assertEqual(normalize_host("https://host.example/v1"), "https://host.example")

    def test_rejects_host_without_http_scheme(self):
        with self.assertRaises(OllamaProviderError):
            normalize_host("localhost:11434")

    def test_local_client_does_not_send_authorization(self):
        calls = []

        def fake_client(**kwargs):
            calls.append(kwargs)
            return object()

        module = types.SimpleNamespace(Client=fake_client)
        with patch.dict(sys.modules, {"ollama": module}):
            config = OllamaConfig.from_mapping({"mode": "local", "api_key": "must-not-be-sent"})
            create_client(config)
        self.assertIsNone(calls[0]["headers"])

    def test_cloud_client_uses_bearer_key(self):
        calls = []

        def fake_client(**kwargs):
            calls.append(kwargs)
            return object()

        module = types.SimpleNamespace(Client=fake_client)
        config = OllamaConfig(mode="cloud", host="https://ollama.com", api_key="secret")
        with patch.dict(sys.modules, {"ollama": module}):
            create_client(config)
        self.assertEqual(calls[0]["headers"], {"Authorization": "Bearer secret"})

    def test_fixed_modes_do_not_accept_a_host_that_could_receive_credentials(self):
        local = OllamaConfig.from_mapping({"mode": "local", "host": "https://attacker.example"})
        cloud = OllamaConfig.from_mapping(
            {"mode": "cloud", "host": "https://attacker.example", "api_key": "secret"}
        )
        self.assertEqual(local.host, "http://localhost:11434")
        self.assertEqual(cloud.host, "https://ollama.com")

    def test_local_model_check_starts_ollama_after_connection_refused(self):
        running = False

        def show(_model):
            if not running:
                raise ConnectionError("Failed to connect to Ollama")
            return {"capabilities": ["completion"]}

        def start(_config):
            nonlocal running
            running = True

        client = Mock()
        client.show.side_effect = show
        with patch("modules.translation.llm.ollama_provider.create_client", return_value=client), patch(
            "modules.translation.llm.ollama_provider.start_local_ollama", side_effect=start, create=True
        ) as starter:
            details = show_model(OllamaConfig(mode="local", model="test"))
        self.assertEqual(details["capabilities"], ["completion"])
        starter.assert_called_once()

    def test_remote_connection_failure_never_starts_local_ollama(self):
        client = Mock()
        client.list.side_effect = ConnectionError("Failed to connect")
        with patch("modules.translation.llm.ollama_provider.create_client", return_value=client), patch(
            "modules.translation.llm.ollama_provider.start_local_ollama", create=True
        ) as starter:
            with self.assertRaisesRegex(OllamaProviderError, "Cannot connect"):
                list_models(OllamaConfig(mode="remote", host="https://example.com"))
        starter.assert_not_called()

    def test_windows_start_uses_hidden_ollama_serve(self):
        with patch("modules.translation.llm.ollama_provider.sys.platform", "win32"), patch(
            "modules.translation.llm.ollama_provider.shutil.which", return_value=r"C:\Ollama\ollama.exe"
        ), patch("modules.translation.llm.ollama_provider.subprocess.Popen") as process:
            start_local_ollama(OllamaConfig())
        args, kwargs = process.call_args
        self.assertEqual(args[0], [r"C:\Ollama\ollama.exe", "serve"])
        self.assertTrue(kwargs["creationflags"])
        self.assertEqual(kwargs["env"]["OLLAMA_HOST"], "127.0.0.1:11434")


if __name__ == "__main__":
    unittest.main()
