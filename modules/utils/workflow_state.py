"""Readiness of page operations from saved content, independent of Qt widgets."""
from dataclasses import dataclass
import hashlib
import json

from modules.utils.translator_utils import has_translatable_content, is_renderable_translation


def translation_input(block, target_lang):
    return hashlib.sha256(json.dumps(
        [block.text or "", target_lang], ensure_ascii=False).encode("utf-8")).hexdigest()


def remember_translation_input(block, target_lang):
    # Legacy translations are valid until an explicit source edit or retranslation.
    if block.translation and not getattr(block, "translation_input", ""):
        block.translation_input = translation_input(block, target_lang)


def needs_translation(block, target_lang):
    if not has_translatable_content(block.text):
        return False
    recorded = getattr(block, "translation_input", "")
    return (not is_renderable_translation(block.translation)
            or bool(recorded and recorded != translation_input(block, target_lang)))


@dataclass(frozen=True)
class ActionAvailability:
    enabled: bool
    reason: str
    count: int = 0


def evaluate_actions(state, *, rendered_ids=None, busy=False, has_image=True):
    blocks = state.get("blk_list", [])
    if rendered_ids is None:
        from modules.utils.textblock_matching import find_text_block_for_rendered_item
        rendered_ids = set()
        for item in state.get("viewer_state", {}).get("text_items_state", []):
            block = next((block for block in blocks if item.get("object_id")
                          and block.object_id == item["object_id"]), None)
            if block is None:
                block = find_text_block_for_rendered_item(blocks, *item.get("position", (0, 0)),
                    item.get("rotation", 0), item.get("text", ""), unique=True)
            if block is not None:
                rendered_ids.add(block.object_id or id(block))
    target = state.get("target_lang", "Thai")
    readable = [block for block in blocks if has_translatable_content(block.text)]
    missing = sum(is_renderable_translation(block.translation)
                  and (getattr(block, "object_id", "") or id(block)) not in rendered_ids for block in blocks)
    to_translate = sum(needs_translation(block, target) or (
        is_renderable_translation(block.translation) and (block.object_id or id(block)) not in rendered_ids)
        for block in blocks)
    unread = sum(not (block.text or "").strip() for block in blocks)
    mask = any(stroke.get("kind", "mask") != "repair" for stroke in state.get("brush_strokes", []))
    actions = {
        "detect": (not blocks, "Text regions already exist.", 1),
        "ocr": (bool(unread), "All text regions already have source text.", unread),
        "translate": (bool(to_translate), "All source text is translated and displayed.", to_translate),
        "retranslate": (bool(readable), "No source text to translate.", len(readable)),
        "segment": (bool(blocks) and not mask, "Create text regions first, or use the current mask.", len(blocks)),
        "clean": (mask, "Draw or generate a mask first.", int(mask)),
        "render": (bool(missing), "No missing translation boxes to create.", missing),
    }
    return {name: ActionAvailability(bool(ready and has_image and not busy),
                "An operation is running." if busy else "Open an image first." if not has_image else reason,
                count)
            for name, (ready, reason, count) in actions.items()}
