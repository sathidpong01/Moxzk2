"""Source-backed memory checkpoints and retrospective translation review.

Records live in page state, so existing project serialization preserves them.
Facts from earlier checkpoints are never rewritten by a later scene summary.
"""
from __future__ import annotations

from copy import deepcopy
from modules.utils.document_state import PROJECT_STATE_LOCK
import hashlib
import json
import re

INTERVAL = 4
VERSION = 1
SCHEMA = {
    "type": "object", "properties": {
        "facts": {"type": "array", "items": {"type": "object", "properties": {
            "page": {"type": "integer"}, "statement": {"type": "string"},
            "quote": {"type": "string"}}, "required": ["page", "statement", "quote"],
            "additionalProperties": False}},
        "scene": {"type": "string"}, "uncertain": {"type": "array", "items": {"type": "string"}},
    }, "required": ["facts", "scene", "uncertain"], "additionalProperties": False,
}


def source_lines(blocks):
    return "\n".join(str(getattr(b, "text", "") or "").strip() for b in blocks
                     if str(getattr(b, "text", "") or "").strip())


def normalized(text):
    return "".join(str(text or "").split())


def digest(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def extraction_prompt(pages, target_lang, notes):
    return (
        f"Extract evidence for future comic translation in {target_lang}. Return exactly one JSON object, no markdown.\n"
        'Use EXACTLY these keys and shapes: {"facts":[{"page":1,"statement":"fact in the target language","quote":"exact SOURCE words"}],"scene":"brief scene in the target language","uncertain":["unresolved reference"]}. '
        "Do not output characters, relationships, evidence, source, or fact as alternative keys. "
        "Use ONLY the supplied SOURCE words as evidence, never infer gender from a translated particle. "
        "Each fact must cite its page number and an exact nonempty SOURCE quote supporting it. "
        "Quotes must be contiguous excerpts: do not join distant sentences or insert ellipses, "
        "and do not correct OCR characters inside a quote (1 is not I). "
        "Keep names (including uncertain OCR spellings), explicit gender, ages, jobs, ownership, "
        "relationship status, durations, dates and reasons. Attribute speakers only when the words "
        "identify them; otherwise put the uncertainty in uncertain. Do not resolve an unclear alias or diagnose personality. "
        "If a quote only says I/he/she and does not identify that person's name, use 'unidentified speaker/person' in the statement, not a guessed character name. "
        "Ignore cover credits, ratings, isolated sound effects and noise. "
        "Do not invent facts to fill the schema: facts may be empty. At most 12 short facts. "
        "scene is a brief current-scene description; uncertain lists unresolved references. "
        "Do not retell every action. Preserve 3 years separately from 3 months, and personal "
        "property separately from shared property. Later explicit source evidence overrides earlier guesses.\n"
        + ("User story notes: " + notes + "\n" if notes else "")
        + json.dumps(pages, ensure_ascii=False)
    )


def validate_extraction(result, pages, *, discard_unverified=False):
    if not isinstance(result, dict) or set(result) != {"facts", "scene", "uncertain"} or not isinstance(result.get("facts"), list):
        raise ValueError("Invalid story fact response")
    sources = {p["page"]: p["source"] for p in pages}
    facts = []
    if len(result["facts"]) > 12:
        raise ValueError("Too many story facts")
    for fact in result["facts"]:
        if not isinstance(fact, dict):
            raise ValueError("Invalid story fact")
        page, quote, statement = fact.get("page"), fact.get("quote"), fact.get("statement")
        if type(page) is not int or page not in sources or not isinstance(quote, str) or not quote.strip():
            raise ValueError("Story fact has no source evidence")
        if normalized(quote).casefold() not in normalized(sources[page]).casefold():
            if discard_unverified:
                continue
            raise ValueError("Story fact quote is absent from source")
        if not isinstance(statement, str) or not statement.strip() or len(statement) > 500:
            raise ValueError("Invalid story fact statement")
        facts.append({"page": page, "statement": statement.strip(), "quote": quote.strip()})
    scene, uncertain = result.get("scene"), result.get("uncertain")
    if not isinstance(scene, str) or len(scene) > 1000 or not isinstance(uncertain, list):
        raise ValueError("Invalid story scene")
    if len(uncertain) > 12 or any(not isinstance(x, str) or len(x) > 300 for x in uncertain):
        raise ValueError("Invalid unresolved story references")
    return {"facts": facts, "scene": scene, "uncertain": uncertain}


def memory_text(paths, states):
    facts, unresolved, latest = [], [], None
    for number, path in enumerate(paths, 1):
        state = states.get(path, {})
        record = state.get("story_facts", {})
        if record.get("version") != VERSION or record.get("digest") != digest(source_lines(state.get("blk_list", []))):
            continue
        for fact in record.get("facts", []):
            facts.append(f"[Page {number}] {fact['statement']} | Source: {' '.join(fact['quote'].split())}")
        unresolved.extend(f"[Page {number}] {item}" for item in record.get("uncertain", []))
        if record.get("scene") or record.get("uncertain"):
            latest = record
    if not facts and latest is None:
        return ""
    parts = ["Source-backed observations (AI interpretations; source quotes and later explicit evidence override earlier assumptions):", *facts]
    if latest:
        parts += ["Current scene:", latest.get("scene", "")]
    if unresolved:
        parts += ["Earlier unresolved references (check later evidence before treating them as still unresolved):", *unresolved]
    return "\n".join(parts)


def memory_context(memory, blocks, max_chars=6000):
    """Bound a request while retaining the complete evidence in project state."""
    # The observation labels are AI interpretations, not additional evidence.
    # Pass original quotes to the translator so an incorrect subject assignment
    # in a label cannot become an authoritative fact on a later page.
    lines = []
    for line in memory.splitlines():
        if line.startswith('[Page ') and ' | Source: ' in line:
            prefix = line[:line.index(']') + 1]
            line = prefix + ' Source: ' + line.split(' | Source: ', 1)[1]
        lines.append(line)
    memory = '\n'.join(lines)
    if len(memory) <= max_chars:
        return memory
    words = set(re.findall(r"[A-Za-z]{3,}", source_lines(blocks).casefold()))
    words -= {"the", "and", "that", "this", "you", "your", "with", "have", "for", "but", "was", "not", "just"}
    lines = memory.splitlines()
    facts = [line for line in lines if line.startswith("[Page ")]
    other = [line for line in lines if not line.startswith("[Page ")]
    selected = "\n".join(other)[:1200] + "\n[Relevant source facts; complete evidence is retained in the project]\n"
    def priority(index_line):
        index, line = index_line
        lower = line.casefold()
        identity = bool(re.search(r"\b(male|female|guys|men|women|boyfriend|girlfriend|years|months|name)\b", lower))
        return (sum(word in lower for word in words) + 4 * identity, index)
    chosen = []
    for index, line in sorted(enumerate(facts), key=priority, reverse=True):
        if len(selected) + sum(len(x[1]) + 1 for x in chosen) + len(line) + 1 <= max_chars:
            chosen.append((index, line))
    return selected + "\n".join(line for _, line in sorted(chosen))


def checkpoint(engine, paths, states, notes="", *, flush=False, on_checkpoint=None, is_cancelled=None):
    pending = []
    for number, path in enumerate(paths, 1):
        state = states.get(path, {})
        source = source_lines(state.get("blk_list", []))
        if not source:
            continue
        record = state.get("story_facts", {})
        if record.get("version") != VERSION or record.get("digest") != digest(source):
            pending.append((path, {"page": number, "source": source}))
    if not pending or (not flush and len(pending) < INTERVAL):
        return None
    # Only complete groups are committed; a failed request leaves that group
    # pending. Existing facts and saved dialogue are not mutated on failure.
    while pending and (flush or len(pending) >= INTERVAL):
        if is_cancelled and is_cancelled():
            raise InterruptedError("Story memory update cancelled")
        group, pending = pending[:INTERVAL], pending[INTERVAL:]
        pages = [page for _, page in group]
        result = validate_extraction(engine.extract_story_facts(pages, notes), pages)
        if is_cancelled and is_cancelled():
            raise InterruptedError("Story memory update cancelled")
        records = {path: {"version": VERSION, "digest": digest(page["source"]),
                          "facts": [], "scene": "", "uncertain": []} for path, page in group}
        lookup = {page["page"]: path for path, page in group}
        for fact in result["facts"]:
            records[lookup[fact["page"]]]["facts"].append({"statement": fact["statement"], "quote": fact["quote"]})
        records[group[-1][0]].update(scene=result["scene"], uncertain=result["uncertain"])
        with PROJECT_STATE_LOCK:
            if is_cancelled and is_cancelled():
                raise InterruptedError("Story memory update cancelled")
            if any(digest(source_lines(states.get(path, {}).get('blk_list', []))) != record['digest']
                   for path, record in records.items()):
                raise InterruptedError("Story sources changed during extraction")
            for path, record in records.items():
                states[path]["story_facts"] = record
        if on_checkpoint:
            on_checkpoint(memory_text(paths, states))
    return memory_text(paths, states)


def mark_generated(blocks):
    for block in blocks:
        block.story_generated_translation = str(getattr(block, "translation", "") or "")


def rebuild_checkpoints(engine, paths, states, notes="", on_progress=None, is_cancelled=None):
    working = {path: {key: value for key, value in state.items() if key != "story_facts"}
               for path, state in states.items()}
    meaningful = [i for i, path in enumerate(paths) if source_lines(working.get(path, {}).get("blk_list", []))]
    for start in range(0, len(meaningful), INTERVAL):
        if is_cancelled and is_cancelled():
            raise InterruptedError("Story memory rebuild cancelled")
        end = min(start + INTERVAL, len(meaningful))
        checkpoint(engine, paths[:meaningful[end - 1] + 1], working, notes, flush=True,
                   is_cancelled=is_cancelled)
        if on_progress:
            on_progress(end, len(meaningful))
    records = {p: state['story_facts'] for p, state in working.items() if state.get('story_facts')}
    return memory_text(paths, working), records


def review_page(engine, blocks, memory, context=""):
    eligible = [i for i, b in enumerate(blocks)
                if getattr(b, "story_generated_translation", None) is not None
                and normalized(b.translation) == normalized(b.story_generated_translation)
                and str(getattr(b, "text", "") or "").strip()]
    if not eligible:
        return []
    copies = deepcopy(blocks)
    draft = json.dumps([{"source": b.text, "draft": b.translation} for b in blocks], ensure_ascii=False)
    instructions = (
        "Review these earlier translations using the source-backed story evidence below. "
        "Keep a draft exactly unchanged when already correct. Correct wrong gender particles, "
        "pronouns, speaker/listener roles, negation, names or relationship facts only when source "
        "evidence supports the correction. Do not restyle or invent information. "
        "Uncertain evidence is not a confirmed identity. Return translations for requested blocks only.\n"
        "For Thai, a female particle in the draft is not evidence of a female speaker. "
        "If later source establishes that the same scene's speakers are men, correct คะ/ค่ะ. "
        "If speaker gender remains unresolved, use natural neutral phrasing without gendered particles "
        "rather than retaining a guessed gender. Confirmed user story notes override these defaults.\n"
        + memory + "\n" + context + "\nCurrent page draft (reference):\n" + draft
    )
    old_image = engine.img_as_llm_input
    try:
        engine.img_as_llm_input = False
        engine.translate([copies[i] for i in eligible], None, instructions)
    finally:
        engine.img_as_llm_input = old_image
    return [(i, copies[i].translation, getattr(copies[i], "emotion", "normal"))
            for i in eligible if normalized(copies[i].translation) != normalized(blocks[i].translation)]


def nearby_review_sources(paths, states, current_path, max_chars=7000):
    index = paths.index(current_path)
    pages = []
    size = 0
    for i in range(max(0, index - 2), min(len(paths), index + 9)):
        source = source_lines(states.get(paths[i], {}).get('blk_list', []))
        if not source:
            continue
        if size + len(source) > max_chars:
            break
        pages.append({'page': i + 1, 'source': source})
        size += len(source)
    return "Nearby SOURCE pages (including later evidence; no previous translations):\n" + json.dumps(pages, ensure_ascii=False)
