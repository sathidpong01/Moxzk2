"""Bundled capabilities for the local, Ollama-first desktop build."""

import platform
from typing import Any

from modules.utils.language_utils import language_codes

_SCHEMA_VERSION = 1


def _fallback_rendering(language: str) -> dict[str, bool | str]:
    return {
        "direction": "rtl" if language in {"Arabic", "Hebrew", "Persian"} else "ltr",
        "no_space": language in {"Japanese", "Simplified Chinese", "Traditional Chinese", "Thai"},
        "vertical": language in {"Japanese", "Simplified Chinese", "Traditional Chinese"},
    }


class ClientCatalog:
    """Provides the capabilities bundled with this standalone application."""

    @staticmethod
    def fallback() -> dict[str, Any]:
        catalog = {
            "schema_version": _SCHEMA_VERSION,
            "translators": [
                {"id": "Ollama", "label": "Ollama"},
                {"id": "Custom", "label": "Custom"},
                {"id": "Gemini-3.8-Flash", "label": "Gemini-3.8-Flash"},
                {"id": "Gemini-3.5-Flash-Lite", "label": "Gemini-3.5-Flash-Lite"},
                {"id": "Gemini-3.1-Flash-Lite", "label": "Gemini-3.1-Flash-Lite"},
            ],
            "ocr_models": [
                {"id": "Default", "label": "Default"},
            ],
            "target_languages": [
                {"value": value, "label": label, "code": language_codes[value], "rendering": _fallback_rendering(value)} for value, label in [
                    ("English", "English"), ("Korean", "한국어"), ("Japanese", "日本語"),
                    ("French", "Français"), ("Simplified Chinese", "简体中文"),
                    ("Traditional Chinese", "繁體中文"), ("Russian", "Русский"), ("German", "Deutsch"),
                    ("Dutch", "Nederlands"), ("Spanish", "Español"), ("Italian", "Italiano"),
                    ("Turkish", "Türkçe"), ("Polish", "Polski"), ("Portuguese", "Português"),
                    ("Brazilian Portuguese", "Português (Brasil)"), ("Thai", "ไทย"), ("Vietnamese", "Tiếng Việt"),
                    ("Hungarian", "Magyar"), ("Indonesian", "Bahasa Indonesia"), ("Finnish", "Suomi"),
                    ("Arabic", "العربية"), ("Hebrew", "עברית"), ("Czech", "Čeština"),
                    ("Croatian", "Hrvatski"), ("Persian", "فارسی"), ("Romanian", "Română"), ("Mongolian", "Монгол"),
                ]
            ],
        }
        if platform.system() == "Windows":
            catalog["ocr_models"].append({"id": "Xiaomi-OCR-0", "label": "Xiaomi-OCR-0 (Local)"})
            catalog["ocr_models"].append({
                "id": "Windows OneOCR",
                "label": "Windows OneOCR (Experimental)",
            })
        return catalog

    def load(self) -> dict[str, Any]:
        return self.fallback()
