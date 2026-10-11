"""Project terminology and story context shared by translation workflows."""

from __future__ import annotations

from dataclasses import dataclass

from .story_context import build_story_continuity_context


@dataclass(frozen=True)
class GlossaryEntry:
    source: str
    target: str
    note: str = ""


def parse_glossary(text: str) -> list[GlossaryEntry]:
    """Parse tab-separated or source -> target # note entries."""
    entries: list[GlossaryEntry] = []
    seen: set[str] = set()
    for line_number, raw_line in enumerate(text.splitlines(), 1):
        line = raw_line.strip()
        if not line or line.startswith("#"):
            continue
        if "\t" in raw_line:
            parts = [part.strip() for part in raw_line.split("\t", 2)]
        elif "->" in raw_line:
            source, remainder = raw_line.split("->", 1)
            target, separator, note = remainder.partition(" # ")
            parts = [source.strip(), target.strip(), note.strip() if separator else ""]
        else:
            parts = []
        if len(parts) < 2 or not parts[0] or not parts[1]:
            raise ValueError(f"Glossary line {line_number}: use source -> translation # optional note.")
        key = parts[0].casefold()
        if key in seen:
            raise ValueError(f"Glossary line {line_number}: duplicate source term {parts[0]!r}.")
        seen.add(key)
        entries.append(GlossaryEntry(parts[0], parts[1], parts[2] if len(parts) > 2 else ""))
    return entries


def matching_glossary(entries: list[GlossaryEntry], source_text: str) -> str:
    source = source_text.casefold()
    matches = [entry for entry in entries if entry.source.casefold() in source]
    if not matches:
        return ""
    lines = ["Project glossary (use these translations for matching terms):"]
    for entry in matches:
        line = f"{entry.source} → {entry.target}"
        if entry.note:
            line += f" ({entry.note})"
        lines.append(line)
    return "\n".join(lines)


def user_translation_context(general_rules: str, story_notes: str, story_rules: str) -> str:
    parts = []
    if general_rules.strip():
        parts.append("General translation preferences (apply across stories; story-specific rules override these):\n"
                     + general_rules.strip())
    if story_notes.strip():
        parts.append("User story notes (preferred over automatic memory; do not translate them):\n"
                     "Apply each note only to its stated speaker, listener, situation and story period. "
                     "Uncertain notes are not confirmed facts; later relationships do not apply to earlier scenes.\n"
                     + story_notes.strip())
    if story_rules.strip():
        parts.append("User translation rules (highest priority):\n" + story_rules.strip())
    return "\n\n".join(parts)


def build_request_context(
    main_page,
    current_path: str,
    blocks: list,
    *,
    include_nearby_pages: bool = True,
    is_llm: bool = True,
) -> str:
    """Build the LLM prompt context for any page translation entry point."""
    if not is_llm:
        return ""
    settings = main_page.settings_page.get_llm_settings()
    from .story_facts import memory_text
    if any(state.get("story_facts") for state in main_page.image_states.values()):
        main_page.auto_story_memory = memory_text(main_page.image_files, main_page.image_states)
    manual = settings.get("extra_context", "")
    story = ""
    if include_nearby_pages and current_path:
        max_chars = max(
            1000,
            min(12000, int(settings.get("ollama", {}).get("num_ctx", 8192)) * 3 // 4),
        )
        story = build_story_continuity_context(
            current_path,
            main_page.image_files,
            main_page.image_states,
            settings,
            max_chars=max_chars,
        )
    terms = matching_glossary(
        parse_glossary(settings.get("project_glossary", "")),
        "\n".join(str(getattr(block, "text", "") or "") for block in blocks),
    )
    memory = settings.get("project_memory", "").strip()
    automatic_memory = getattr(main_page, "auto_story_memory", "").strip()
    from .story_facts import memory_context
    automatic_memory = memory_context(automatic_memory, blocks)
    parts = []
    if automatic_memory:
        parts.append("Automatic story memory (context only; do not translate it):\n" + automatic_memory)
    if story:
        parts.append(story)
    if terms:
        parts.append(terms)
    user_context = user_translation_context(settings.get("general_translation_rules", ""), memory, manual)
    if user_context:
        parts.append(user_context)
    return "\n\n".join(parts)
