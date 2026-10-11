"""Draft a scoped project guideline from a user-confirmed translation correction."""
from __future__ import annotations

import json

from .project_context import parse_glossary


def correction_prompt(source: str, before: str, after: str, context: str, target_lang: str) -> str:
    return (
        f"Suggest ONE short guideline in {target_lang} based on this corrected comic translation. "
        'Return exactly {"kind":"note" or "glossary","text":"editable suggestion"}. '
        "Use kind glossary only for a clear recurring name or term present in SOURCE, "
        "with exactly one line: source -> translation # optional note. Otherwise use kind note. "
        "For a note, state the speaker/listener, situation or story period ONLY when supported by the context. "
        "Do not invent names, gender, personality or relationships. Do not assign a pronoun to all of a character's speech. "
        "If the scope is unknown, save a conditional correction example with the source and corrected wording; "
        "say to apply it only in a matching situation, not as a universal replacement. "
        "Keep uncertainty explicit. A one-scene correction is not a permanent story fact. "
        "Use at most 1000 characters. The user will review and edit the suggestion before saving.\n"
        + json.dumps({"source": source, "previous_translation": before, "corrected_translation": after,
                      "context": context}, ensure_ascii=False)
    )


def validate_suggestion(kind: str, text: str) -> tuple[str, str]:
    text = text.strip()
    if kind not in {"note", "glossary"} or not text or len(text) > 1000:
        raise ValueError("Enter one story note or glossary entry (at most 1000 characters).")
    if kind == "glossary" and len(parse_glossary(text)) != 1:
        raise ValueError("Enter exactly one glossary entry: source -> translation # optional note.")
    return kind, text


def decode_suggestion(response: str) -> tuple[str, str]:
    try:
        data, _ = json.JSONDecoder().raw_decode(response[response.index("{"):])
        if not isinstance(data, dict) or set(data) != {"kind", "text"}:
            raise ValueError
        if not isinstance(data["kind"], str) or not isinstance(data["text"], str):
            raise ValueError
    except (ValueError, KeyError, TypeError) as exc:
        raise ValueError("The AI response did not contain a valid correction guideline.") from exc
    return validate_suggestion(data["kind"], data["text"])
