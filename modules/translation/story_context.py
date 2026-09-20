"""Build bounded cross-page context for sequential comic translation."""

from __future__ import annotations

from typing import Any, Iterable

from ..utils.translator_utils import has_translatable_content


def _blocks(state: dict[str, Any]) -> list[Any]:
    return list((state or {}).get("blk_list") or [])


def _meaningful_blocks(
    state: dict[str, Any], *, skip_empty: bool, skip_sfx_only: bool
) -> list[Any]:
    blocks = [
        block
        for block in _blocks(state)
        if has_translatable_content(getattr(block, "text", ""))
    ]
    if not blocks and skip_empty:
        return []

    # The bundled detector exposes text_bubble/text_free, not a dedicated SFX
    # class. Treat a text-free-only page as *likely* SFX only when the user has
    # explicitly enabled that filter; mixed and bubble pages remain context.
    if skip_sfx_only and blocks and all(
        getattr(block, "text_class", "") == "text_free" for block in blocks
    ):
        return []
    return blocks


def _format_page(page_number: int, blocks: Iterable[Any], include_translation: bool) -> str:
    source_lines: list[str] = []
    translated_lines: list[str] = []
    for block in blocks:
        source = str(getattr(block, "text", "") or "").strip()
        if source:
            source_lines.append(source)
        translation = str(getattr(block, "translation", "") or "").strip()
        if include_translation and translation:
            translated_lines.append(translation)

    parts = [f"[Page {page_number}]", "Source:", "\n".join(source_lines)]
    if translated_lines:
        parts.extend(("Translation:", "\n".join(translated_lines)))
    return "\n".join(parts)


def build_story_continuity_context(
    current_path: str,
    ordered_paths: list[str],
    image_states: dict[str, dict[str, Any]],
    settings: dict[str, Any],
    *,
    max_chars: int,
) -> str:
    """Return previous meaningful pages and next-page previews within a cap."""
    if not settings.get("continuity_enabled", True):
        return ""
    try:
        current_index = ordered_paths.index(current_path)
    except ValueError:
        return ""

    previous_count = max(0, int(settings.get("previous_context_pages", 3)))
    next_count = max(0, int(settings.get("next_preview_pages", 1)))
    skip_empty = bool(settings.get("skip_empty_context_pages", True))
    skip_sfx = bool(settings.get("skip_sfx_only_context_pages", True))

    previous: list[str] = []
    for index in range(current_index - 1, -1, -1) if previous_count else ():
        blocks = _meaningful_blocks(
            image_states.get(ordered_paths[index], {}),
            skip_empty=skip_empty,
            skip_sfx_only=skip_sfx,
        )
        if not blocks:
            continue
        previous.append(_format_page(index + 1, blocks, include_translation=True))
        if len(previous) >= previous_count:
            break
    previous.reverse()

    following: list[str] = []
    for index in range(current_index + 1, len(ordered_paths)) if next_count else ():
        blocks = _meaningful_blocks(
            image_states.get(ordered_paths[index], {}),
            skip_empty=skip_empty,
            skip_sfx_only=skip_sfx,
        )
        if not blocks:
            continue
        following.append(_format_page(index + 1, blocks, include_translation=False))
        if len(following) >= next_count:
            break

    sections: list[str] = []
    if previous:
        sections.append(
            "Previous story context (for continuity only; do not output it):\n"
            + "\n\n".join(previous)
        )
    if following:
        sections.append(
            "Upcoming source preview (for continuity only; do not output it):\n"
            + "\n\n".join(following)
        )
    if not sections:
        return ""

    # Prefer the nearest pages when the configured history is larger than the
    # model budget. Removing complete older page sections avoids partial JSON or
    # sentences in the prompt.
    while sections and len("\n\n".join(sections)) > max_chars and len(previous) > 1:
        previous.pop(0)
        sections[0] = (
            "Previous story context (for continuity only; do not output it):\n"
            + "\n\n".join(previous)
        )
    result = "\n\n".join(sections)
    if len(result) <= max_chars:
        return result
    # A single nearby page can itself exceed the allowance. Keep its most
    # recent complete lines and clearly mark that the beginning was omitted.
    lines = result.splitlines()
    kept: list[str] = []
    size = len("[Earlier context omitted]\n")
    for line in reversed(lines):
        if size + len(line) + 1 > max_chars:
            break
        kept.append(line)
        size += len(line) + 1
    return "[Earlier context omitted]\n" + "\n".join(reversed(kept))


def combine_context(manual_context: str, story_context: str) -> str:
    parts = []
    if story_context.strip():
        parts.append(story_context.strip())
    if manual_context.strip():
        parts.append(
            "User translation rules (highest priority):\n" + manual_context.strip()
        )
    return "\n\n".join(parts)
