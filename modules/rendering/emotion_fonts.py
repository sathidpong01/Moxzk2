"""Four user-editable font roles for translated text."""

from __future__ import annotations

import json
from functools import lru_cache

from PySide6.QtCore import QSettings
from PySide6.QtGui import QFontDatabase, QFontMetrics


EMOTIONS = {
    "normal": "Normal dialogue / บทพูดปกติ",
    "soft": "Soft voice / เสียงเบา",
    "thought": "Thought / narration / ความคิดและคำบรรยาย",
    "shout": "Shout / ตะโกน",
}

_PREFERRED = {
    "normal": ("Tahoma", "Leelawadee UI", "Noto Sans Thai"),
    "soft": ("Sarabun", "TH Sarabun New", "Tahoma"),
    "thought": ("Sarabun", "TH Sarabun New", "Tahoma"),
    "shout": ("Kanit", "Tahoma"),
}

_LEGACY_ROLES = {
    "narration": "thought",
    "whisper": "soft",
    "shy": "soft",
    "teasing": "normal",
    "pleading": "soft",
    "breathless": "soft",
    "excited": "normal",
    "angry": "normal",
    "sad": "soft",
    "pain": "normal",
}

_LEGACY_PRESET_SOURCES = {
    "soft": ("whisper", "breathless", "pleading", "shy", "sad"),
    "thought": ("thought", "narration"),
    "shout": ("angry", "excited", "pain"),
}


def normalize_emotion(value: object) -> str:
    key = str(value or "").strip().lower()
    return key if key in EMOTIONS else _LEGACY_ROLES.get(key, "normal")


def automatic_fonts_enabled() -> bool:
    return QSettings("Moxzk", "Moxzk").value("emotion_fonts/enabled", False, type=bool)


def set_automatic_fonts_enabled(enabled: bool) -> None:
    QSettings("Moxzk", "Moxzk").setValue("emotion_fonts/enabled", enabled)


@lru_cache(maxsize=128)
def font_has_thai(family: str) -> bool:
    if not family or family not in QFontDatabase.families():
        return False
    from PySide6.QtGui import QFont

    metrics = QFontMetrics(QFont(family))
    return all(metrics.inFontUcs4(ord(char)) for char in "ก้ามีไ")


@lru_cache(maxsize=32)
def _default_presets(base_font: str) -> dict[str, str]:
    installed = set(QFontDatabase.families())
    result = {}
    for emotion, candidates in _PREFERRED.items():
        if emotion == "normal":
            result[emotion] = base_font
            continue
        result[emotion] = next(
            (name for name in candidates if name in installed and font_has_thai(name)),
            base_font,
        )
    return result


def default_presets(base_font: str) -> dict[str, str]:
    return _default_presets(base_font).copy()


def refresh_available_fonts() -> None:
    font_has_thai.cache_clear()
    _default_presets.cache_clear()


def load_presets(base_font: str) -> dict[str, str]:
    presets = default_presets(base_font)
    raw = QSettings("Moxzk", "Moxzk").value("emotion_fonts/presets", "")
    try:
        saved = json.loads(raw) if raw else {}
    except (TypeError, ValueError):
        saved = {}
    if isinstance(saved, dict):
        version = saved.get("__version")
        if version not in (2, 3):
            # Older saves included the former hard-coded normal default even
            # when the user had not changed it. Preserve the existing base font.
            old_normal = next(
                (name for name in ("Tahoma", "Leelawadee UI", "Noto Sans Thai") if font_has_thai(name)),
                base_font,
            )
            if saved.get("normal") == old_normal:
                saved.pop("normal", None)
        if version != 3:
            for role, sources in _LEGACY_PRESET_SOURCES.items():
                if role not in saved:
                    saved[role] = next((saved[key] for key in sources if isinstance(saved.get(key), str)), presets[role])
        presets.update({key: value for key, value in saved.items() if key in EMOTIONS and isinstance(value, str)})
    return presets


def save_presets(presets: dict[str, str], base_font: str) -> None:
    defaults = default_presets(base_font)
    values = {
        key: presets[key]
        for key in EMOTIONS
        if presets.get(key) and presets[key] != defaults[key]
    }
    values["__version"] = 3
    QSettings("Moxzk", "Moxzk").setValue("emotion_fonts/presets", json.dumps(values, ensure_ascii=False))


def font_for_block(block, base_font: str) -> str:
    if not automatic_fonts_enabled():
        return base_font
    preset = load_presets(base_font).get(normalize_emotion(getattr(block, "emotion", "normal")), "")
    return preset if font_has_thai(preset) else base_font
