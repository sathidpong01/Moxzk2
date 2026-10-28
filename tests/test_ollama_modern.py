"""Modern Ollama contracts, using synthetic replies and a loopback HTTP server only."""

import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from types import SimpleNamespace
from unittest.mock import Mock, patch

import pytest

from modules.translation.llm.ollama import INVALID_RESPONSE_ATTEMPTS, OllamaTranslation
from modules.translation.llm.ollama_provider import (
    OllamaCancelled, OllamaConfig, OllamaProviderError, create_client, show_model,
)
from tests.test_ollama_translation import FakeClient, FakeSettings


def engine_with_client(client, metadata=None):
    with patch("modules.translation.llm.ollama.create_client", return_value=client), patch(
        "modules.translation.llm.ollama.show_model", return_value=metadata or {}
    ):
        engine = OllamaTranslation()
        engine.initialize(FakeSettings(), "English", "Thai", "Ollama")
    return engine


@pytest.fixture
def http_server():
    entered, disconnected = threading.Event(), threading.Event()
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            requests.append((self.path, body))
            if self.path == "/api/show":
                result = {"capabilities": ["completion", "thinking", "vision"],
                          "thinking": {"values": [False, True], "default": False},
                          "model_info": {"gemma4.context_length": 262144}}
            elif body["messages"][0]["content"] == "wait":
                entered.set()
                self.connection.settimeout(5)
                if self.connection.recv(1) == b"":
                    disconnected.set()
                return
            else:
                result = {"message": {"role": "assistant", "content": '{"block_0":"สำเร็จ"}'},
                          "done": True, "prompt_eval_cached_count": 7, "prompt_eval_count": 12}
                if body["messages"][0]["content"] == "missing-cache":
                    result.pop("prompt_eval_cached_count")
                elif body["messages"][0]["content"] == "zero-cache":
                    result["prompt_eval_cached_count"] = 0
            encoded = json.dumps(result).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(encoded)))
            self.end_headers()
            self.wfile.write(encoded)

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    server.daemon_threads = True
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    yield f"http://127.0.0.1:{server.server_port}", entered, disconnected, requests
    server.shutdown()
    server.server_close()
    thread.join(2)


def test_actual_show_preserves_metadata_missing_from_installed_sdk(http_server):
    host, _, _, _ = http_server
    metadata = show_model(OllamaConfig(mode="remote", host=host, model="gemma4:31b-cloud"))
    assert metadata["thinking"] == {"values": [False, True], "default": False}
    assert metadata["context_length"] == 262144
    assert "vision" in metadata["capabilities"]


def test_missing_metadata_stays_unknown():
    with patch("modules.translation.llm.ollama_provider.create_client", return_value=FakeShowClient()):
        metadata = show_model(OllamaConfig(model="old-model"))
    assert metadata["thinking"] is None
    assert metadata["context_length"] is None


class FakeShowClient:
    def show(self, model):
        return {}


@pytest.mark.parametrize("mode,model,is_cloud", [
    ("local", "gemma4:31b-cloud", True), ("cloud", "gemma4:31b", True),
    ("local", "local-model:latest", False), ("remote", "local-model:latest", False),
])
def test_cloud_schema_is_in_prompt_and_context_budget_remains_conservative(mode, model, is_cloud):
    client = FakeClient('{"block_0":"สำเร็จ"}')
    engine = engine_with_client(client, {"context_length": 262144})
    engine.config = OllamaConfig(mode=mode, model=model, num_ctx=8192)
    engine._perform_translation('Translate this:\n{"block_0":"hello"}', "system", None)
    request = client.request
    assert engine.config.is_cloud is is_cloud
    assert engine.config.num_ctx == 8192
    assert ("num_ctx" not in request["options"]) is is_cloud
    assert ("output schema" in request["messages"][0]["content"]) is is_cloud
    assert ("close its quote, then write a colon" in request["messages"][0]["content"]) is is_cloud
    if is_cloud:
        assert "format" not in request
    else:
        assert request["format"]["required"] == ["block_0"]
    assert request["think"] is False


def test_missing_key_delimiter_is_rejected_without_guessing_or_partial_application(caplog):
    malformed = '{"block_0":"safe", "block_1 "-translated words"}'
    client = FakeClient(malformed)
    client.chat = Mock(wraps=client.chat)
    engine = engine_with_client(client)
    blocks = [SimpleNamespace(text="first", translation="manual first"),
              SimpleNamespace(text="second", translation="manual second")]
    with pytest.raises(OllamaProviderError, match="invalid translation response"):
        engine.translate(blocks, None, "")
    assert [block.translation for block in blocks] == ["manual first", "manual second"]
    assert client.chat.call_count == INVALID_RESPONSE_ATTEMPTS
    assert caplog.text.count("category=invalid_json") == INVALID_RESPONSE_ATTEMPTS


def test_invalid_json_retry_explains_key_delimiter_and_string_escaping():
    client = FakeClient(['{"block_0":"safe", "block_1 "-translated words"}',
                         '{"block_0":"first", "block_1":"second"}'])
    engine = engine_with_client(client)
    result = engine._perform_translation('Translate this:\n{"block_0":"one","block_1":"two"}',
                                         "system", None)
    assert json.loads(result) == {"block_0": "first", "block_1": "second"}
    retry = client.request["messages"][1]["content"]
    assert "previous response was invalid JSON" in retry
    assert "close its quote, then write a colon" in retry
    assert "escape double quotes and line breaks" in retry
    assert "Never merge a block key with translated text" in retry
    assert "translated words" not in retry


@pytest.mark.parametrize("thinking,expected", [
    (None, False), ({"values": [False, True], "default": False}, False),
    ({"values": ["minimal", "deep"], "default": "minimal"}, None),
    ({"values": [True], "default": True}, None),
])
def test_no_invented_thinking_levels(thinking, expected):
    client = FakeClient('{"block_0":"สำเร็จ"}')
    engine = engine_with_client(client, {"thinking": thinking})
    engine._perform_translation('Translate this:\n{"block_0":"hello"}', "system", None)
    assert client.request.get("think") is expected


@pytest.mark.parametrize("new_operation", [False, True])
def test_cancelled_response_cannot_retry_or_apply_even_after_new_operation(new_operation):
    engine = engine_with_client(FakeClient(""))

    def reply(**kwargs):
        engine.cancel()
        if new_operation:
            engine.begin_operation()
        return {"message": {"content": '{"block_0":"สำเร็จ"}'}}

    engine.client.chat = Mock(side_effect=reply)
    block = SimpleNamespace(text="hello", translation="manual")
    with pytest.raises(OllamaCancelled):
        engine.translate([block], None, "")
    assert block.translation == "manual"
    assert engine.client.chat.call_count == 1


def test_cancel_predicate_stops_before_any_request():
    client = FakeClient("{}")
    engine = engine_with_client(client)
    engine.begin_operation(lambda: True)
    with pytest.raises(OllamaCancelled):
        engine.extract_story_facts([{"page": 1, "source": "hello"}])
    assert client.request is None


def test_close_cancels_operation_and_closes_owned_client():
    client = FakeClient("{}")
    client.close = Mock()
    engine = engine_with_client(client)
    engine.close()
    client.close.assert_called_once()
    with pytest.raises(OllamaCancelled):
        engine.summarize_story("", "hello")


@pytest.mark.parametrize("content,expected", [("missing-cache", None), ("zero-cache", 0)])
def test_raw_optional_cache_counter_distinguishes_missing_and_zero(http_server, content, expected):
    host, _, _, _ = http_server
    config = OllamaConfig(mode="remote", host=host, model="synthetic", timeout=5)
    client = create_client(config)
    engine = engine_with_client(client)
    engine.config = config
    try:
        engine._chat(model="synthetic", messages=[{"role": "user", "content": content}], stream=False)
        assert engine.last_usage["prompt_eval_cached_count"] is expected
    finally:
        engine.close()


def test_real_sdk_cancel_disconnects_and_leaves_shared_client_usable(http_server):
    host, entered, disconnected, requests = http_server
    config = OllamaConfig(mode="remote", host=host, model="synthetic", timeout=5)
    shared = create_client(config)
    engine = engine_with_client(shared)
    engine.config = config
    errors = []

    def request():
        try:
            engine._chat(model="synthetic", messages=[{"role": "user", "content": "wait"}], stream=False)
        except Exception as exc:
            errors.append(exc)

    worker = threading.Thread(target=request, daemon=True)
    try:
        worker.start()
        assert entered.wait(3), "request never reached the loopback server"
        engine.cancel()
        worker.join(2)
        assert not worker.is_alive()
        assert disconnected.wait(2), "server did not observe HTTP disconnect"
        assert len(errors) == 1 and isinstance(errors[0], OllamaCancelled)
        assert len(requests) == 1
        # A different user of the shared sync client still has a working connection.
        assert shared.chat(model="synthetic", messages=[{"role": "user", "content": "other"}]).done
        engine.begin_operation()
        engine._chat(model="synthetic", messages=[{"role": "user", "content": "next"}], stream=False)
        assert engine.last_usage["prompt_eval_cached_count"] == 7
        assert engine.last_usage["eval_duration"] is None
    finally:
        engine.cancel()
        worker.join(2)
        shared.close()
