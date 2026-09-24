"""Read a comic page with the configured Ollama vision model for OCR review."""

from __future__ import annotations

import json
from dataclasses import dataclass

import imkit as imk
import numpy as np

from modules.translation.llm.ollama_provider import (
    OllamaConfig,
    OllamaProviderError,
    create_client,
    map_error,
    show_model,
)


@dataclass(frozen=True)
class OCRReview:
    readings: dict[int, str]
    unmatched: list[str]


def _parse_review(content: str, keys: list[str], *, selected_block: bool) -> dict:
    text = (content or "").strip()
    if text.startswith("```"):
        lines = text.splitlines()
        if len(lines) >= 3 and lines[-1].strip() == "```":
            text = "\n".join(lines[1:-1]).strip()
    parsed = json.loads(text)
    if not isinstance(parsed, dict):
        raise ValueError("OCR response is not an object")
    if "blocks" in parsed and isinstance(parsed["blocks"], dict):
        parsed = {**parsed["blocks"], "unmatched": parsed.get("unmatched")}
    if selected_block and "unmatched" not in parsed:
        parsed["unmatched"] = []
    if set(parsed) != set(keys) | {"unmatched"}:
        raise ValueError("OCR response has missing or extra fields")
    if not all(isinstance(parsed[key], str) for key in keys):
        raise ValueError("OCR response contains invalid block text")
    if not isinstance(parsed["unmatched"], list) or not all(
        isinstance(value, str) for value in parsed["unmatched"]
    ):
        raise ValueError("OCR response contains invalid unmatched text")
    return parsed


def read_with_ollama(
    image: np.ndarray,
    blocks: list[tuple[int, tuple[int, int, int, int], str]],
    source_language: str,
    settings: dict,
    *,
    selected_block: bool = False,
) -> OCRReview:
    """Return suggestions only; callers decide which source texts to replace."""
    config = OllamaConfig.from_mapping(settings)
    if not config.model:
        raise OllamaProviderError("Select an Ollama model in Settings > LLMs.")
    if "vision" not in show_model(config).get("capabilities", []):
        raise OllamaProviderError("The selected Ollama model cannot read images.")
    if image is None or image.size == 0:
        raise ValueError("No page image is available for OCR review.")

    keys = [f"block_{index}" for index, _, _ in blocks]
    schema = {
        "type": "object",
        "properties": {
            **{key: {"type": "string"} for key in keys},
            "unmatched": {"type": "array", "items": {"type": "string"}},
        },
        "required": [*keys, "unmatched"],
        "additionalProperties": False,
    }
    input_blocks = {
        f"block_{index}": {"box_xyxy": list(coords), "ocr_text": text}
        for index, coords, text in blocks
    }
    prompt = (
        f"Read the original {source_language} text in this comic image. "
        "Transcribe independently from the pixels; the supplied OCR may be wrong. "
        "Do not translate or improve wording. Keep punctuation and line order. "
        "For each numbered box, return the text actually visible there. "
        "Use an empty string if unreadable; do not guess. "
        + (
            "Return an empty unmatched list for this single selected crop. "
            if selected_block else
            "List any other visible dialogue or narration omitted by the numbered boxes in unmatched. "
        )
        + f"Image width={image.shape[1]}, height={image.shape[0]}. "
        + "Boxes: " + json.dumps(input_blocks, ensure_ascii=False)
    )
    system_prompt = (
        "You are a comic OCR reader. Reply with exactly one JSON object, without markdown. "
        f"The required keys are {', '.join([*keys, 'unmatched'])}. "
        "Each block key contains only the text visible in that box, or an empty string. "
        "unmatched is an array of other visible text, or an empty array. Do not translate."
    )
    try:
        encoded = imk.encode_image(image, "png")
        client = create_client(config)
        invalid_response = None
        for attempt in range(2):
            response = client.chat(
                model=config.model,
                messages=[
                    {"role": "system", "content": system_prompt},
                    {"role": "user", "content": prompt, "images": [encoded]},
                ],
                format=schema,
                stream=False,
                think=False,
                options={
                    "temperature": 0,
                    "num_ctx": config.num_ctx,
                    "num_predict": config.num_predict,
                },
                keep_alive=config.keep_alive,
            )
            message = response.get("message", {}) if isinstance(response, dict) else response.message
            content = message.get("content", "") if isinstance(message, dict) else message.content
            try:
                parsed = _parse_review(content, keys, selected_block=selected_block)
                break
            except (json.JSONDecodeError, ValueError, TypeError, AttributeError) as exc:
                invalid_response = exc
                if attempt == 0:
                    prompt += "\nReturn every required key in one JSON object. No markdown or explanation."
        else:
            raise OllamaProviderError(
                "Ollama could not return a complete OCR reading. Try checking one selected text box "
                "or increasing Maximum Output Tokens in Settings > LLMs."
            ) from invalid_response
    except OllamaProviderError:
        raise
    except Exception as exc:
        raise map_error(exc) from exc

    return OCRReview(
        readings={index: parsed[f"block_{index}"].strip() for index, _, _ in blocks},
        unmatched=[value.strip() for value in parsed["unmatched"] if value.strip()],
    )
