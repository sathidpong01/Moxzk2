from modules.utils.textblock import TextBlock
from modules.utils.common_utils import is_close


def find_text_block_for_rendered_item(
    blocks: list[TextBlock],
    x: float,
    y: float,
    rotation: float,
    rendered_text: str = "",
    *, unique: bool = False,
) -> TextBlock | None:
    """Match a rendered item to its OCR block after layout repositioning."""
    rotated = [
        block
        for block in blocks
        if getattr(block, "xyxy", None) is not None
        and is_close(getattr(block, "angle", 0), rotation, 1)
    ]

    # Preserve the old fast path for items that still start at the OCR box origin.
    origins = [block for block in rotated
               if is_close(block.xyxy[0], x, 5) and is_close(block.xyxy[1], y, 5)]
    if origins:
        return origins[0] if not unique or len(origins) == 1 else None

    def distance_to_box(block: TextBlock) -> float:
        x1, y1, x2, y2 = [float(value) for value in block.xyxy]
        dx = max(x1 - x, 0.0, x - x2)
        dy = max(y1 - y, 0.0, y - y2)
        return dx * dx + dy * dy

    # Wrapped text differs only by whitespace, making it a strong association
    # even when the item was vertically centred or manually repositioned.
    normalized_rendered = "".join((rendered_text or "").split())
    if normalized_rendered:
        text_matches = [
            block
            for block in rotated
            if "".join((getattr(block, "translation", "") or "").split())
            == normalized_rendered
        ]
        if text_matches:
            return min(text_matches, key=distance_to_box) if not unique or len(text_matches) == 1 else None

    # Thai horizontal layout centres the item vertically inside its OCR block.
    # Its x anchor is unchanged, so accept y anywhere inside that block.
    anchored = [
        block
        for block in rotated
        if is_close(block.xyxy[0], x, 5)
        and float(block.xyxy[1]) - 5 <= y <= float(block.xyxy[3]) + 5
    ]
    return min(anchored, key=distance_to_box) if anchored and (not unique or len(anchored) == 1) else None
