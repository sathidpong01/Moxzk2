"""Read original comic pixels without trusting model-generated coordinates."""

from __future__ import annotations

import json
import re
from dataclasses import dataclass
from types import SimpleNamespace

import imkit as imk
import numpy as np

from modules.translation.llm.ollama_provider import (
    OllamaConfig, OllamaProviderError, create_client, map_error, show_model,
)


_OCR_TOKENS = re.compile(r"[^\W\u3040-\u30ff\u3400-\u9fff]+|[^\s]")


def same_ocr_text(left: str, right: str) -> bool:
    """Ignore CJK layout whitespace while keeping word boundaries and punctuation."""
    return _OCR_TOKENS.findall(left) == _OCR_TOKENS.findall(right)


@dataclass(frozen=True)
class MissingText:
    text: str
    box_xyxy: tuple[int, int, int, int] | None = None


@dataclass(frozen=True)
class OCRReview:
    readings: dict[int, str]
    unmatched: list[MissingText]
    warnings: tuple[str, ...] = ()


def detect_missing_boxes(image, existing_boxes, *, gpu_enabled=False):
    """Find candidate locations on original pixels, without changing page blocks."""
    from modules.detection.factory import DetectionEngineFactory

    # Snapshot the only setting the detection factory needs, outside the UI worker.
    settings = SimpleNamespace(is_gpu_enabled=lambda: gpu_enabled)
    detector = DetectionEngineFactory.create_engine(settings)
    height, width = image.shape[:2]

    def overlaps(a, b):
        intersection = max(0, min(a[2], b[2]) - max(a[0], b[0])) * max(
            0, min(a[3], b[3]) - max(a[1], b[1]))
        smaller = min((a[2] - a[0]) * (a[3] - a[1]), (b[2] - b[0]) * (b[3] - b[1]))
        return smaller > 0 and intersection / smaller >= 0.5

    candidates = []
    for block in detector.detect(image):
        coords = block.xyxy
        if len(coords) != 4 or not np.isfinite(coords).all():
            continue
        x1, y1, x2, y2 = (int(v) for v in coords)
        box = (max(0, x1), max(0, y1), min(width, x2), min(height, y2))
        if box[0] >= box[2] or box[1] >= box[3]:
            continue
        if not any(overlaps(box, other) for other in [*existing_boxes, *candidates]):
            candidates.append(box)
    return candidates


def _json_fields(content):
    """Recover only fully decoded top-level values if generation stops mid-object."""
    text = (content or "").strip()
    if text.startswith("```"):
        text = text.split("\n", 1)[-1].removesuffix("```").strip()
    try:
        parsed = json.loads(text)
    except json.JSONDecodeError:
        if not text.startswith("{"):
            raise
        decoder = json.JSONDecoder()
        parsed = {}
        remaining = text[1:].lstrip()
        while remaining:
            try:
                key, end = decoder.raw_decode(remaining)
                remaining = remaining[end:].lstrip()
                if not isinstance(key, str) or not remaining.startswith(":"):
                    break
                remaining = remaining[1:].lstrip()
                value, end = decoder.raw_decode(remaining)
                tail = remaining[end:].lstrip()
                if tail and tail[0] not in ",}":
                    break
                parsed[key] = value
                if not tail.startswith(","):
                    break
                remaining = tail[1:].lstrip()
            except json.JSONDecodeError:
                break
        if not parsed:
            raise ValueError("OCR response has no complete fields")
    if not isinstance(parsed, dict):
        raise ValueError("OCR response is not an object")
    return parsed


def _parse_review(content, keys, *, selected_block, image_size, missing_boxes=None):
    parsed = _json_fields(content)
    if isinstance(parsed.get("blocks"), dict):
        parsed = {**parsed, **parsed["blocks"]}
    result = {key: parsed[key] for key in keys if isinstance(parsed.get(key), str)}
    missing = []
    for key, box in (missing_boxes or {}).items():
        text = parsed.get(key)
        if isinstance(text, str):
            result[key] = text
            if text.strip():
                missing.append(MissingText(text.strip(), box))
    # Legacy responses may propose coordinates, but these are never authoritative.
    unmatched = parsed.get("unmatched", [])
    if not selected_block and isinstance(unmatched, list):
        for entry in unmatched:
            text = entry.get("text") if isinstance(entry, dict) else entry
            if isinstance(text, str) and text.strip():
                missing.append(MissingText(text.strip()))
    result["unmatched"] = missing
    result["unmatched_complete"] = selected_block or isinstance(parsed.get("unmatched"), list)
    return result


def _candidate_image(image, candidates):
    """Show each detected crop with its stable key so image scaling cannot move it."""
    from PIL import Image, ImageDraw, ImageFont

    columns = min(3, len(candidates))
    sheet = Image.new("RGB", (columns * 320, ((len(candidates) + columns - 1) // columns) * 264), "white")
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default(size=18)
    for index, (key, (x1, y1, x2, y2)) in enumerate(candidates.items()):
        crop = Image.fromarray(image[y1:y2, x1:x2])
        scale = min(300 / crop.width, 224 / crop.height, 3)
        crop = crop.resize((max(1, round(crop.width * scale)), max(1, round(crop.height * scale))),
                           Image.Resampling.LANCZOS)
        x, y = (index % columns) * 320, (index // columns) * 264
        draw.text((x + 8, y + 4), key, fill="black", font=font)
        sheet.paste(crop, (x + 8, y + 30))
    return np.asarray(sheet)


def read_with_ollama(
    image: np.ndarray,
    blocks: list[tuple[int, tuple[int, int, int, int], str]],
    source_language: str,
    settings: dict,
    *,
    selected_block: bool = False,
    missing_boxes: list[tuple[int, int, int, int]] | None = None,
) -> OCRReview:
    """Return independently validated readings; callers decide what to accept."""
    config = OllamaConfig.from_mapping(settings)
    if not config.model:
        raise OllamaProviderError("Select an Ollama model in Settings > LLMs.")
    metadata = show_model(config)
    if "vision" not in metadata.get("capabilities", []):
        raise OllamaProviderError("The selected Ollama model cannot read images.")
    if image is None or image.size == 0:
        raise ValueError("No page image is available for OCR review.")

    keys = [f"block_{index}" for index, _, _ in blocks]
    height, width = image.shape[:2]
    candidates = {}
    if not selected_block:
        for index, box in enumerate(missing_boxes or []):
            if (len(box) == 4 and all(type(v) is int for v in box)
                    and 0 <= box[0] < box[2] <= width and 0 <= box[1] < box[3] <= height):
                candidates[f"missing_{index}"] = box
    required = [*keys, *candidates, "unmatched"]
    schema = {
        "type": "object",
        "properties": {**{key: {"type": "string"} for key in [*keys, *candidates]},
                       "unmatched": {"type": "array", "items": {"type": "string"}}},
        "required": required, "additionalProperties": False,
    }
    input_blocks = {f"block_{index}": {"box_xyxy": list(coords), "ocr_text": text}
                    for index, coords, text in blocks}
    input_blocks.update({key: {"box_xyxy": list(box), "ocr_text": ""}
                         for key, box in candidates.items()})
    prompt = (
        f"Read the original {source_language} text in this comic image. "
        "Transcribe independently from pixels; the supplied OCR may be wrong. "
        "Do not translate or improve wording. Keep punctuation and line order. "
        "For every block_ and missing_ key, return only the text visible inside its supplied box. "
        "missing_ boxes are detector candidates, not proof of text. Return an empty string "
        "for empty artwork or unreadable text; do not guess or copy text from a different box. "
        + ("Return an empty unmatched array for this selected crop. " if selected_block else
           "List other visible dialogue or narration outside ALL supplied boxes as strings in unmatched. "
           "Do not repeat text already returned for a box. ")
        + "Do not return coordinates. "
        + f"Image width={width}, height={height}. Box coordinates are original image pixels. "
        + "Boxes: " + json.dumps(input_blocks, ensure_ascii=False)
    )
    system_prompt = (
        "You are a comic OCR reader. Reply with exactly one JSON object, without markdown. "
        f"The required keys are {', '.join(required)}. "
        "Each box key contains a string, empty if no legible text is visible there. "
        "unmatched is an array of text strings with no positions. Do not translate."
    )
    readings = {}
    missing = []
    unmatched_complete = False
    limited = False
    invalid_response = None
    warnings = []
    try:
        images = [imk.encode_image(image, "png")]
        if candidates:
            images.append(imk.encode_image(_candidate_image(image, candidates), "png"))
            prompt += (" The first image is the original page. The second image contains detector crops "
                       "labelled missing_0, missing_1, etc. Read each missing_ key from its labelled crop, "
                       "not from the label itself. Return an empty string if that crop contains no text.")
        request_options = {"temperature": 0, "num_predict": config.num_predict}
        request_kwargs = {"format": schema, "think": False}
        if config.is_cloud:
            system_prompt += " Return JSON matching this schema: " + json.dumps(schema, ensure_ascii=False)
            request_kwargs.pop("format")
        else:
            request_options["num_ctx"] = config.num_ctx
        thinking = metadata.get("thinking")
        if isinstance(thinking, dict) and isinstance(thinking.get("values"), list):
            if not any(value is False for value in thinking["values"]):
                request_kwargs.pop("think", None)
        client = create_client(config)
        for attempt in range(2):
            try:
                response = client.chat(
                    model=config.model,
                    messages=[{"role": "system", "content": system_prompt},
                              {"role": "user", "content": prompt, "images": images}],
                    stream=False, **request_kwargs,
                    options=request_options,
                    keep_alive=config.keep_alive,
                )
            except Exception as exc:
                if not readings and not missing:
                    raise
                warnings.append(str(map_error(exc)))
                break
            message = response.get("message", {}) if isinstance(response, dict) else response.message
            content = message.get("content", "") if isinstance(message, dict) else message.content
            reason = response.get("done_reason") if isinstance(response, dict) else getattr(response, "done_reason", None)
            limited = limited or reason == "length"
            try:
                parsed = _parse_review(content, keys, selected_block=selected_block,
                                       image_size=(width, height), missing_boxes=candidates)
                readings.update({key: parsed[key] for key in [*keys, *candidates]
                                 if key in parsed and key not in readings})
                # A retry fills gaps; it must not overwrite completed readings.
                located_boxes = set(candidates.values())
                missing = [item for item in missing if item.box_xyxy not in located_boxes]
                missing.extend(MissingText(readings[key].strip(), box) for key, box in candidates.items()
                               if readings.get(key, "").strip())
                for item in parsed["unmatched"]:
                    if item.box_xyxy is None and item not in missing:
                        missing.append(item)
                unmatched_complete = unmatched_complete or parsed["unmatched_complete"]
            except (ValueError, TypeError, AttributeError) as exc:
                invalid_response = exc
            unresolved = [key for key in [*keys, *candidates] if key not in readings]
            if not unresolved and unmatched_complete:
                break
            prompt += ("\nPrevious response was incomplete. Return the missing keys: "
                       + ", ".join([*unresolved, *([] if unmatched_complete else ["unmatched"])])
                       + ". One JSON object only, no markdown or explanation.")
        if not readings and not missing and not unmatched_complete:
            if limited:
                raise OllamaProviderError(
                    "Ollama reached the output token limit. Check one selected box or increase Maximum Output Tokens."
                ) from invalid_response
            raise OllamaProviderError(
                "Ollama returned an invalid OCR response format. Check one selected box and try again."
            ) from invalid_response
        if any(key not in readings for key in [*keys, *candidates]) or not unmatched_complete:
            warnings.append("Some OCR readings are missing. Completed readings have been kept; check the remaining boxes again.")
        if limited:
            warnings.append("Ollama reached the output token limit. Check one selected box or increase Maximum Output Tokens.")
    except OllamaProviderError:
        raise
    except Exception as exc:
        raise map_error(exc) from exc
    if not selected_block:
        for index, (x1, y1, x2, y2), old in blocks:
            if old.strip() or readings.get(f"block_{index}", "").strip():
                continue
            x1, y1, x2, y2 = max(0, x1), max(0, y1), min(width, x2), min(height, y2)
            if x2 <= x1 or y2 <= y1:
                continue
            try:
                retry = read_with_ollama(
                    image[y1:y2, x1:x2].copy(), [(index, (0, 0, x2 - x1, y2 - y1), "")],
                    source_language, settings, selected_block=True)
                readings.update({f"block_{key}": value for key, value in retry.readings.items()})
                warnings.extend(retry.warnings)
            except OllamaProviderError as exc:
                warnings.append(str(exc))
    return OCRReview({index: readings[f"block_{index}"].strip() for index, _, _ in blocks
                      if f"block_{index}" in readings}, missing, tuple(warnings))
