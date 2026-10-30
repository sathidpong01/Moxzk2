from __future__ import annotations

import logging
from dataclasses import dataclass, field
from typing import Any, Sequence
import numpy as np

from modules.utils.textblock import TextBlock

logger = logging.getLogger(__name__)


@dataclass
class TranslationConfig:
    """
    Immutable typed domain configuration for translation engines and services.

    Zero PySide6 GUI dependencies. Can be populated directly from pure Python,
    from a dictionary, or via the `from_settings` adapter method for legacy UI.
    """
    translator_key: str = "Ollama"
    source_lang: str = "Japanese"
    target_lang: str = "English"
    uppercase: bool = False

    # Credentials & API Endpoint
    api_key: str = ""
    api_url: str = ""

    # LLM Settings
    model: str = ""
    temperature: float = 1.0
    max_tokens: int = 5000
    image_input_enabled: bool = False
    extra_context: str = ""
    general_translation_rules: str = ""
    project_glossary: str = ""
    project_memory: str = ""
    auto_story_memory_enabled: bool = False
    continuity_enabled: bool = False
    previous_context_pages: int = 2
    next_preview_pages: int = 1
    skip_empty_context_pages: bool = True
    skip_sfx_only_context_pages: bool = True

    # Engine-specific configuration payloads
    ollama_settings: dict[str, Any] = field(default_factory=dict)
    credentials: dict[str, Any] = field(default_factory=dict)
    extra_options: dict[str, Any] = field(default_factory=dict)

    def get_llm_settings(self) -> dict[str, Any]:
        """Duck-typed provider of LLM settings dict for legacy engines."""
        return {
            "extra_context": self.extra_context,
            "general_translation_rules": self.general_translation_rules,
            "project_glossary": self.project_glossary,
            "project_memory": self.project_memory,
            "auto_story_memory_enabled": self.auto_story_memory_enabled,
            "image_input_enabled": self.image_input_enabled,
            "continuity_enabled": self.continuity_enabled,
            "previous_context_pages": self.previous_context_pages,
            "next_preview_pages": self.next_preview_pages,
            "skip_empty_context_pages": self.skip_empty_context_pages,
            "skip_sfx_only_context_pages": self.skip_sfx_only_context_pages,
            "ollama": dict(self.ollama_settings),
        }

    def get_ollama_settings(self) -> dict[str, Any]:
        """Duck-typed provider of Ollama settings dict for legacy engines."""
        res = dict(self.ollama_settings)
        if self.model and not res.get("model"):
            res["model"] = self.model
        if self.api_key and not res.get("api_key"):
            res["api_key"] = self.api_key
        if self.api_url and not res.get("base_url"):
            res["base_url"] = self.api_url
        return res

    def get_credentials(self, key: str) -> dict[str, Any] | None:
        """Duck-typed provider of engine credentials."""
        if self.credentials:
            return self.credentials.get(key, self.credentials)
        if self.api_key or self.api_url:
            return {"api_key": self.api_key, "api_url": self.api_url}
        return None

    @classmethod
    def from_settings(
        cls,
        settings_page: Any,
        source_lang: str = "Japanese",
        target_lang: str = "English",
        uppercase: bool | None = None,
        translator_key: str | None = None,
    ) -> TranslationConfig:
        """
        Adapter method extracting translation configuration from a legacy SettingsPage.
        Isolates GUI widget queries to the boundary.
        """
        if settings_page is None:
            return cls(source_lang=source_lang, target_lang=target_lang)

        # Translator key resolution
        resolved_key = translator_key
        if resolved_key is None and hasattr(settings_page, "get_tool_selection"):
            try:
                resolved_key = settings_page.get_tool_selection("translator")
            except Exception:
                resolved_key = "Ollama"

        # Uppercase resolution
        is_uppercase = uppercase
        if is_uppercase is None:
            ui = getattr(settings_page, "ui", None)
            uppercase_cb = getattr(ui, "uppercase_checkbox", None) if ui else None
            is_uppercase = bool(uppercase_cb.isChecked()) if uppercase_cb is not None else False

        # LLM settings extraction
        llm_settings = {}
        if hasattr(settings_page, "get_llm_settings"):
            try:
                llm_settings = settings_page.get_llm_settings() or {}
            except Exception:
                pass

        ollama_settings = {}
        if hasattr(settings_page, "get_ollama_settings"):
            try:
                ollama_settings = settings_page.get_ollama_settings() or {}
            except Exception:
                pass

        credentials = {}
        if hasattr(settings_page, "get_credentials") and resolved_key:
            try:
                credentials = settings_page.get_credentials(resolved_key) or {}
            except Exception:
                pass

        model = ollama_settings.get("model", "") if resolved_key == "Ollama" else ""

        return cls(
            translator_key=resolved_key or "Ollama",
            source_lang=source_lang,
            target_lang=target_lang,
            uppercase=is_uppercase,
            model=model,
            image_input_enabled=bool(llm_settings.get("image_input_enabled", False)),
            extra_context=str(llm_settings.get("extra_context", "")),
            general_translation_rules=str(llm_settings.get("general_translation_rules", "")),
            project_glossary=str(llm_settings.get("project_glossary", "")),
            project_memory=str(llm_settings.get("project_memory", "")),
            auto_story_memory_enabled=bool(llm_settings.get("auto_story_memory_enabled", False)),
            continuity_enabled=bool(llm_settings.get("continuity_enabled", False)),
            previous_context_pages=int(llm_settings.get("previous_context_pages", 2)),
            next_preview_pages=int(llm_settings.get("next_preview_pages", 1)),
            skip_empty_context_pages=bool(llm_settings.get("skip_empty_context_pages", True)),
            skip_sfx_only_context_pages=bool(llm_settings.get("skip_sfx_only_context_pages", True)),
            ollama_settings=ollama_settings,
            credentials=credentials,
        )


@dataclass
class TranslationRequest:
    """Immutable data contract for a translation task."""
    blocks: list[TextBlock]
    image: np.ndarray | None = None
    page_path: str = ""
    extra_context: str = ""
    single_block_index: int | None = None
    force_retranslate: bool = False
    only_pending: bool = False


@dataclass
class TranslationResult:
    """Immutable outcome of a translation task."""
    blocks: list[TextBlock]
    success: bool = True
    from_cache: bool = False
    error: str = ""
