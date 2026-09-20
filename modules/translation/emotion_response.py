"""Decode a translation response with optional per-block emotion metadata."""

from __future__ import annotations

import json

from modules.rendering.emotion_fonts import EMOTIONS, normalize_emotion


def emotion_instruction() -> str:
    labels = ", ".join(EMOTIONS)
    return (
        "For each block return an object with exactly two fields: "
        '"text" (the complete translation) and "emotion" (one of: '
        f"{labels}). Choose a lettering role from the original dialogue and context while "
        "translating: normal for ordinary spoken dialogue (including anger or excitement "
        "at ordinary volume); soft for whispers or clearly quiet/weak delivery; thought "
        "for inner thoughts or narration; shout only for clearly yelled or screamed speech "
        "regardless of whether the speaker is happy, angry, frightened, or in pain. "
        "Use normal when uncertain. Keep the original block keys. "
        "Do not put emotion labels in the translated text."
    )


def decode_response(response: str, count: int) -> list[tuple[str, str]]:
    """Validate all blocks before callers mutate any TextBlock."""
    decoder = json.JSONDecoder()
    candidates = []
    for index, char in enumerate(response):
        if char != "{":
            continue
        try:
            obj, _ = decoder.raw_decode(response[index:])
        except json.JSONDecodeError:
            continue
        if isinstance(obj, dict):
            candidates.append(obj)
    expected = {f"block_{index}" for index in range(count)}
    for data in reversed(candidates):
        if set(data) != expected:
            continue
        result = []
        for index in range(count):
            value = data[f"block_{index}"]
            if isinstance(value, str):
                result.append((value, "normal"))
            elif isinstance(value, dict) and isinstance(value.get("text"), str):
                result.append((value["text"], normalize_emotion(value.get("emotion"))))
            else:
                break
        else:
            return result
    raise ValueError("Translation response does not contain every text block")


def apply_response(blocks, response: str) -> None:
    values = decode_response(response, len(blocks))
    for block, (translation, emotion) in zip(blocks, values):
        block.translation = translation
        block.emotion = emotion
