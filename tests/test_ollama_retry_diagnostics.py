"""Synthetic rejected responses: no owner dialogue, credentials or live requests."""

import json
from types import SimpleNamespace
from unittest.mock import Mock, patch

import pytest

from modules.translation.llm.ollama import INVALID_RESPONSE_ATTEMPTS, OllamaTranslation
from modules.translation.llm.ollama_provider import OllamaProviderError
from tests.test_ollama_translation import FakeClient, FakeSettings


@pytest.fixture
def engine():
    with patch("modules.translation.llm.ollama.create_client", return_value=FakeClient("")), patch(
        "modules.translation.llm.ollama.show_model", return_value={"capabilities": ["completion"]}
    ), patch("modules.translation.llm.ollama.automatic_fonts_enabled", return_value=False):
        value = OllamaTranslation()
        value.initialize(FakeSettings(), "English", "Thai", "Ollama")
        yield value


@pytest.mark.parametrize("content, category, returned, missing, unexpected", [
    ('{"block_0":', "invalid_json", None, None, None),
    ('{}', "missing_ids", 0, 1, 0),
    ('{"block_0":"safe","private-id":"private-value"}', "unexpected_ids", 2, 0, 1),
    ('{"private-id":"private-value"}', "missing_and_unexpected_ids", 1, 1, 1),
    ('{"block_0":42}', "value_type", 1, 0, 0),
    ('{"block_0":"แปล 日本語"}', "wrong_target_language", 1, 0, 0),
    ('', "empty_response", None, None, None),
])
def test_rejections_record_only_category_and_counts(engine, caplog, content, category,
                                                   returned, missing, unexpected):
    client = FakeClient([content, '{"block_0":"สำเร็จ"}'])
    engine.client = client
    result = engine._perform_translation('private-prompt\nTranslate this:\n{"block_0":"private-source"}',
                                         "private-system", None)
    assert json.loads(result) == {"block_0": "สำเร็จ"}
    assert f"category={category} attempt=1/{INVALID_RESPONSE_ATTEMPTS}" in caplog.text
    assert f"expected=1 returned={returned} missing={missing} unexpected={unexpected}" in caplog.text
    for private in ("private-id", "private-value", "private-prompt", "private-source", "日本語", "สำเร็จ"):
        assert private not in caplog.text


@pytest.mark.parametrize("payload", [
    {"text": "safe"},
    {"text": "safe", "emotion": "unknown"},
    {"text": "safe", "emotion": ["normal"]},
    {"text": 42, "emotion": "normal"},
    {"text": "safe", "emotion": "normal", "extra": "private-value"},
])
def test_emotion_objects_must_match_requested_contract(engine, caplog, payload):
    engine.client = FakeClient(json.dumps({"block_0": payload}))
    engine.client.chat = Mock(wraps=engine.client.chat)
    block = SimpleNamespace(text="hello", translation="manual text", emotion="soft")
    with patch("modules.translation.llm.ollama.automatic_fonts_enabled", return_value=True):
        with pytest.raises(OllamaProviderError):
            engine.translate([block], None, "")
    assert engine.client.chat.call_count == INVALID_RESPONSE_ATTEMPTS
    assert caplog.text.count("category=emotion_payload") == INVALID_RESPONSE_ATTEMPTS
    assert (block.translation, block.emotion) == ("manual text", "soft")
    assert "private-value" not in caplog.text


@pytest.mark.parametrize("payload", ["safe", {"text": "safe", "emotion": "normal"}])
def test_intentional_wrapped_and_string_emotion_compatibility(engine, caplog, payload):
    engine.client = FakeClient("```json\n" + json.dumps({"block_0": payload}) + "\n```")
    engine.client.chat = Mock(wraps=engine.client.chat)
    with caplog.at_level("INFO"), patch(
        "modules.translation.llm.ollama.automatic_fonts_enabled", return_value=True
    ):
        result = engine._perform_translation('Translate this:\n{"block_0":"source"}', "system", None)
    assert json.loads(result) == {"block_0": payload}
    assert engine.client.chat.call_count == 1
    assert "accepted: attempt=1 expected=1 returned=1" in caplog.text


def test_failed_later_real_response_keeps_all_existing_blocks(engine, caplog):
    from modules.translation.llm.ollama_provider import OllamaConfig

    engine.config = OllamaConfig(model="test-model", num_ctx=512)
    engine.client = FakeClient(['{"block_0":"safe"}'] + ['{}'] * INVALID_RESPONSE_ATTEMPTS)
    engine.client.chat = Mock(wraps=engine.client.chat)
    blocks = [SimpleNamespace(text="a" * 800, translation="manual-0", emotion="soft"),
              SimpleNamespace(text="b" * 800, translation="manual-1", emotion="thought")]
    with pytest.raises(OllamaProviderError):
        engine.translate(blocks, None, "")
    assert engine.client.chat.call_count == 1 + INVALID_RESPONSE_ATTEMPTS
    assert [(b.translation, b.emotion) for b in blocks] == [("manual-0", "soft"), ("manual-1", "thought")]


@pytest.mark.parametrize("emotion", [False, True])
@pytest.mark.parametrize("visual", [False, True])
def test_first_thai_request_includes_language_rule_without_translating_metadata(engine, emotion, visual):
    value = {"text": "สำเร็จ", "emotion": "normal"} if emotion else "สำเร็จ"
    engine.client = FakeClient(json.dumps({"block_0": value}))
    engine.client.chat = Mock(wraps=engine.client.chat)
    engine.img_as_llm_input = visual
    with patch("modules.translation.llm.ollama.automatic_fonts_enabled", return_value=emotion), patch.object(
        engine, "encode_image", return_value=("encoded-image", "image/jpeg")
    ):
        result = engine._perform_translation('Translate this:\n{"block_0":"source"}', "system", object())
    assert json.loads(result) == {"block_0": value}
    assert engine.client.chat.call_count == 1
    system = engine.client.request["messages"][0]["content"]
    assert "do not leave Japanese or Chinese source-script fragments" in system
    assert "Keep JSON keys and emotion labels exactly as required by the schema" in system


def test_other_target_does_not_receive_thai_source_script_rule(engine):
    engine.target_lang = "Japanese"
    engine.client = FakeClient('{"block_0":"日本語"}')
    result = engine._perform_translation('Translate this:\n{"block_0":"source"}', "system", None)
    assert json.loads(result) == {"block_0": "日本語"}
    assert engine.client.request["messages"][0]["content"] == "system"
