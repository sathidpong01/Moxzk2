"""Ollama translation engine using the official Ollama client."""

from __future__ import annotations

import json
import logging
import re
import threading
from typing import Any

import numpy as np

from .base import BaseLLMTranslation
from .ollama_provider import (
    OllamaConfig,
    OllamaCancelled,
    OllamaProviderError,
    OllamaRequest,
    create_client,
    map_error,
    show_model,
)
from ..emotion_response import apply_response, emotion_instruction
from modules.rendering.emotion_fonts import EMOTIONS, automatic_fonts_enabled
from ...utils.textblock import TextBlock


logger = logging.getLogger(__name__)
INVALID_RESPONSE_ATTEMPTS = 4
JSON_SYNTAX_INSTRUCTION = (
    "Keep every property name unchanged inside double quotes, close its quote, then write a colon "
    "before its value. Quote string values and escape double quotes and line breaks inside them. "
    "Separate properties with commas. Never merge a block key with translated text."
)


class _TranslationRejection(ValueError):
    """Carry only counts and a fixed category into retry diagnostics."""

    def __init__(self, category: str, expected: int, returned: int | None = None,
                 missing: int | None = None, unexpected: int | None = None):
        super().__init__(category)
        self.category = category
        self.expected = expected
        self.returned = returned
        self.missing = missing
        self.unexpected = unexpected


class OllamaTranslation(BaseLLMTranslation):
    """Translate TextBlocks through a local, cloud, or remote Ollama host."""

    def __init__(self):
        super().__init__()
        self.config = OllamaConfig()
        self.client = None
        self.supports_images = False
        self.model_metadata = {}
        self.last_usage = {}
        self._operation_lock = threading.RLock()
        self._generation = 0
        self._cancelled = False
        self._cancel_check = None
        self._active_request = None

    def begin_operation(self, cancel_check=None):
        self.cancel()
        with self._operation_lock:
            self._cancelled = False
            self._cancel_check = cancel_check

    def cancel(self):
        with self._operation_lock:
            self._generation += 1
            self._cancelled = True
            if self._active_request is not None:
                self._active_request.cancel()

    def close(self):
        self.cancel()
        close = getattr(self.client, "close", None)
        if close:
            close()

    def _check_cancelled(self, generation=None):
        if (self._cancelled or (generation is not None and generation != self._generation)
                or (self._cancel_check is not None and self._cancel_check())):
            raise OllamaCancelled("Ollama request cancelled.")

    def _chat(self, *, operation_generation=None, **kwargs):
        generation = self._generation if operation_generation is None else operation_generation
        self._check_cancelled(generation)
        # Cloud context is server-managed; num_ctx remains our conservative
        # application chunk/context budget, not the advertised model maximum.
        if self.config.is_cloud:
            kwargs["options"] = {key: value for key, value in kwargs.get("options", {}).items()
                                 if key != "num_ctx"}
        thinking = self.model_metadata.get("thinking")
        values = thinking.get("values") if isinstance(thinking, dict) else None
        if isinstance(values, list) and not any(value is False for value in values):
            kwargs.pop("think", None)
        if self.config.is_cloud and kwargs.get("format"):
            kwargs["messages"] = [dict(message) for message in kwargs["messages"]]
            kwargs["messages"][0]["content"] += (
                "\nReturn exactly one JSON object matching this output schema, without markdown "
                "or commentary. Use exactly its required keys and value types:\n"
                + json.dumps(kwargs["format"], ensure_ascii=False, separators=(",", ":"))
                + "\n" + JSON_SYNTAX_INSTRUCTION
            )
        if self.config.is_cloud:
            kwargs.pop("format", None)
        request = OllamaRequest(self.config, self.client)
        with self._operation_lock:
            self._check_cancelled(generation)
            self._active_request = request
        try:
            response = request.chat(**kwargs)
            self._check_cancelled(generation)
            self.last_usage = request.usage
            return response
        except Exception:
            self._check_cancelled(generation)
            raise
        finally:
            with self._operation_lock:
                if self._active_request is request:
                    self._active_request = None

    def initialize(
        self,
        settings: Any,
        source_lang: str,
        target_lang: str,
        model_name: str,
        **kwargs,
    ) -> None:
        super().initialize(settings, source_lang, target_lang, **kwargs)
        values = settings.get_ollama_settings()
        if not values.get("model") and model_name != "Ollama":
            values["model"] = model_name
        self.config = OllamaConfig.from_mapping(values)
        if not self.config.model:
            raise OllamaProviderError("Select an Ollama model in Settings > LLMs.")
        self.model = self.config.model
        self.temperature = self.config.temperature
        self.max_tokens = self.config.num_predict
        self.client = create_client(self.config)
        details = show_model(self.config)
        self.model_metadata = details
        self.supports_images = "vision" in details.get("capabilities", [])
        if self.img_as_llm_input and not self.supports_images:
            # Image context is optional. Falling back to text keeps translation
            # available while avoiding an invalid multimodal request.
            self.img_as_llm_input = False

    def translate(
        self,
        blk_list: list[TextBlock],
        image: np.ndarray,
        extra_context: str,
    ) -> list[TextBlock]:
        """Translate in context-sized batches and update blocks atomically."""
        generation = self._generation
        self._check_cancelled(generation)
        system_prompt = self.get_system_prompt(self.source_lang, self.target_lang)
        if automatic_fonts_enabled():
            system_prompt += "\n" + emotion_instruction()
        layout = self.get_page_layout_context(blk_list, image)
        detail_image = self.get_page_detail_image(blk_list, image)
        prompt_prefix = f"{extra_context}\n{layout}\nMake the translation sound as natural as possible.\nTranslate this:\n"

        # Tokenization differs between Ollama models. Three UTF-8 characters per
        # token is deliberately conservative for multilingual translation, while
        # the fixed reserve leaves space for instructions and generated JSON.
        char_budget = max(1024, self.config.num_ctx * 3 - len(system_prompt) - len(prompt_prefix) - 1024)
        chunks: list[dict[str, str]] = []
        current: dict[str, str] = {}
        for index, block in enumerate(blk_list):
            key = f"block_{index}"
            candidate = {**current, key: block.text}
            if current and len(json.dumps(candidate, ensure_ascii=False)) > char_budget:
                chunks.append(current)
                current = {key: block.text}
            else:
                current = candidate
            if len(json.dumps(current, ensure_ascii=False)) > char_budget:
                raise OllamaProviderError(
                    f"Text block {index + 1} is too large for the selected Ollama context length."
                )
        if current:
            chunks.append(current)

        translated: dict[str, Any] = {}
        for chunk in chunks:
            self._check_cancelled(generation)
            response = self._perform_translation(
                prompt_prefix + json.dumps(chunk, ensure_ascii=False, indent=4),
                system_prompt,
                image,
                detail_image=detail_image,
                operation_generation=generation,
            )
            translated.update(json.loads(response))

        expected = {f"block_{index}" for index in range(len(blk_list))}
        if set(translated) != expected:
            raise OllamaProviderError(
                "Ollama returned an incomplete translation. Existing text was not changed."
            )
        # This is the only mutation point; all batches have already succeeded.
        with self._operation_lock:
            self._check_cancelled(generation)
            apply_response(blk_list, json.dumps(translated, ensure_ascii=False))
        return blk_list

    def extract_story_facts(self, pages, story_notes=""):
        generation = self._generation
        from ..story_facts import SCHEMA, extraction_prompt, validate_extraction
        prompt = extraction_prompt(pages, self.target_lang, story_notes)
        for attempt in range(3):
            try:
                response = self._chat(
                    operation_generation=generation,
                    model=self.model, messages=[{"role": "user", "content": prompt}],
                    format=SCHEMA, stream=False, think=False,
                    options={"temperature": 0.2 if not attempt else 0.0,
                             "num_ctx": self.config.num_ctx, "num_predict": min(self.config.num_predict, 1600)},
                    keep_alive=self.config.keep_alive,
                )
            except Exception as exc:
                raise map_error(exc) from exc
            try:
                if getattr(response, "done_reason", None) == "length":
                    raise ValueError("Story facts response was truncated")
                message = response.get("message", {}) if isinstance(response, dict) else response.message
                content = message.get("content", "") if isinstance(message, dict) else message.content
                decoder = json.JSONDecoder()
                candidates = []
                for match in re.finditer(r"\{", content):
                    try:
                        candidate, _ = decoder.raw_decode(content[match.start():])
                        candidates.append(validate_extraction(candidate, pages, discard_unverified=attempt == 2))
                    except (ValueError, TypeError):
                        continue
                if not candidates:
                    raise ValueError("Expected facts [{page, statement, quote}], scene, uncertain with exact source quotes")
                self._check_cancelled(generation)
                return candidates[-1]
            except (ValueError, TypeError, AttributeError) as exc:
                if attempt == 2:
                    raise OllamaProviderError(f"Invalid source-backed story facts: {exc}") from exc
                prompt += "\nYour response was rejected: " + str(exc) + ". Use exact source quotes and the supplied page numbers."

    def summarize_story(self, previous_memory: str, page_text: str, story_notes: str = "") -> str:
        generation = self._generation
        prompt = (
            "Existing story memory:\n" + (previous_memory or "(none)")
            + "\n\nNew page dialogue (source => translation):\n" + page_text[:6000]
            + ("\n\nAuthoritative user story notes (override errors in the dialogue):\n"
               + story_notes[:4000] if story_notes else "")
            + "\n\nUpdate a concise factual memory for translating later comic pages. "
            "Keep names, relationships, pronouns, recurring terms, tone, and unresolved "
            "references. Remove repetition. Respond with plain text in the target "
            f"language ({self.target_lang}), at most 1500 characters. Never preserve "
            "a detail that contradicts the authoritative user story notes."
        )
        try:
            response = self._chat(
                operation_generation=generation,
                model=self.model,
                messages=[{"role": "user", "content": prompt}],
                stream=False,
                think=False,
                options={
                    "temperature": 0.2,
                    "num_ctx": self.config.num_ctx,
                    "num_predict": min(self.config.num_predict, 700),
                },
                keep_alive=self.config.keep_alive,
            )
        except Exception as exc:
            raise map_error(exc) from exc
        message = response.get("message", {}) if isinstance(response, dict) else response.message
        self._check_cancelled(generation)
        return (message.get("content", "") if isinstance(message, dict) else message.content).strip()

    def suggest_correction_rule(self, source: str, before: str, after: str, context: str) -> tuple[str, str]:
        generation = self._generation
        from ..correction_rules import correction_prompt, decode_suggestion
        schema = {
            "type": "object", "properties": {
                "kind": {"type": "string", "enum": ["note", "glossary"]},
                "text": {"type": "string"},
            }, "required": ["kind", "text"], "additionalProperties": False,
        }
        try:
            response = self._chat(
                operation_generation=generation,
                model=self.model,
                messages=[{"role": "user", "content": correction_prompt(source, before, after, context, self.target_lang)}],
                format=schema, stream=False, think=False,
                options={"temperature": 0.2, "num_ctx": self.config.num_ctx,
                         "num_predict": min(self.config.num_predict, 700)},
                keep_alive=self.config.keep_alive,
            )
        except Exception as exc:
            raise map_error(exc) from exc
        message = response.get("message", {}) if isinstance(response, dict) else response.message
        content = message.get("content", "") if isinstance(message, dict) else message.content
        self._check_cancelled(generation)
        return decode_suggestion(content)

    def _perform_translation(self, user_prompt: str, system_prompt: str, image: np.ndarray, *, detail_image=None,
                             operation_generation=None) -> str:
        generation = self._generation if operation_generation is None else operation_generation
        self._check_cancelled(generation)
        # The prompt contains the source JSON produced by get_raw_text(). Building
        # the schema from those stable keys preserves the existing TextBlock contract.
        marker = "Translate this:\n"
        if marker not in user_prompt:
            raise OllamaProviderError("Could not build the translation response schema.")
        source = json.loads(user_prompt.rsplit(marker, 1)[1])
        expected_keys = list(source.keys())
        emotion_enabled = automatic_fonts_enabled()
        value_schema = (
            {"type": "object", "properties": {
                "text": {"type": "string"},
                "emotion": {"type": "string", "enum": list(EMOTIONS)},
            }, "required": ["text", "emotion"], "additionalProperties": False}
            if emotion_enabled else {"type": "string"}
        )
        schema = {
            "type": "object",
            "properties": {key: value_schema for key in expected_keys},
            "required": expected_keys,
            "additionalProperties": False,
        }
        if (self.target_lang or "").strip().casefold() in {"thai", "ไทย", "ภาษาไทย"}:
            system_prompt += (
                "\nFor translated text in this Thai response, do not leave Japanese or Chinese "
                "source-script fragments; translate them into Thai. Keep JSON keys and emotion "
                "labels exactly as required by the schema."
            )

        user_message: dict[str, Any] = {"role": "user", "content": user_prompt}
        if self.img_as_llm_input and image is not None:
            encoded_image, _ = self.encode_image(image)
            user_message["images"] = [encoded_image]
            if detail_image is not None:
                encoded_detail, _ = self.encode_image(detail_image, ".png")
                user_message["images"].append(encoded_detail)
                user_message["content"] = (
                    "The first image is the page. The second contains enlarged text crops "
                    "labelled with the same block keys; use them to verify the visible wording "
                    "when OCR is wrong. Use the full page for speakers and panel context.\n"
                    + user_prompt
                )

        invalid_response_error: Exception | None = None
        translated: dict[str, Any] | None = None
        for attempt in range(INVALID_RESPONSE_ATTEMPTS):
            self._check_cancelled(generation)
            request_message = dict(user_message)
            if attempt:
                request_message["content"] = (
                    user_message["content"]
                    + "\n\nYour previous response could not be accepted. Return exactly one JSON "
                    "object matching the supplied schema, with no markdown or commentary. "
                    f"Translate every value completely into {self.target_lang}; do not leave "
                    "Japanese or Chinese source-script fragments in the result."
                )
                if (isinstance(invalid_response_error, _TranslationRejection)
                        and invalid_response_error.category == "invalid_json"):
                    request_message["content"] += (
                        "\nThe previous response was invalid JSON, so none of its translations "
                        "could be accepted. Check the JSON punctuation before replying. "
                        + JSON_SYNTAX_INSTRUCTION
                    )
            try:
                response = self._chat(
                    operation_generation=generation,
                    model=self.model,
                    messages=[
                        {"role": "system", "content": system_prompt},
                        request_message,
                    ],
                    format=schema,
                    stream=False,
                    think=False,
                    options={
                        # A deterministic retry is more likely to obey the schema.
                        "temperature": self.config.temperature if attempt == 0 else 0.0,
                        "num_ctx": self.config.num_ctx,
                        "num_predict": self.config.num_predict,
                    },
                    keep_alive=self.config.keep_alive,
                )
                message = response.get("message", {}) if isinstance(response, dict) else response.message
                content = message.get("content", "") if isinstance(message, dict) else message.content
                candidate = self._extract_valid_translation(content, expected_keys, emotion_enabled)
                # Empty OCR regions must not acquire invented dialogue from
                # visual context; keep their slots and their empty text.
                for key in expected_keys:
                    if not str(source[key] or "").strip():
                        candidate[key] = {"text": "", "emotion": "normal"} if emotion_enabled else ""
                self._validate_target_language(candidate)
                translated = candidate
                logger.info(
                    "Ollama structured output accepted: attempt=%d expected=%d returned=%d.",
                    attempt + 1, len(expected_keys), len(candidate),
                )
                break
            except (json.JSONDecodeError, AttributeError, TypeError, ValueError) as exc:
                invalid_response_error = exc
                rejection = exc if isinstance(exc, _TranslationRejection) else _TranslationRejection(
                    "response_shape", len(expected_keys)
                )
                logger.warning(
                    "Ollama structured output rejected: category=%s attempt=%d/%d "
                    "expected=%d returned=%s missing=%s unexpected=%s.",
                    rejection.category, attempt + 1, INVALID_RESPONSE_ATTEMPTS,
                    rejection.expected, rejection.returned, rejection.missing, rejection.unexpected,
                )
                if attempt + 1 < INVALID_RESPONSE_ATTEMPTS:
                    continue
            except OllamaProviderError:
                raise
            except Exception as exc:
                # Network, authentication, rate-limit and provider errors are
                # mapped immediately; repeating them here would hide the cause.
                raise map_error(exc) from exc

        if translated is None:
            raise OllamaProviderError("Ollama returned an invalid translation response.") from invalid_response_error

        ordered = {key: translated[key] for key in expected_keys}
        self._check_cancelled(generation)
        return json.dumps(ordered, ensure_ascii=False)

    @staticmethod
    def _extract_valid_translation(content: str, expected_keys: list[str], emotion_enabled: bool = False) -> dict[str, Any]:
        """Extract the last complete JSON object from a possibly chatty model.

        Some Ollama cloud models currently ignore a supplied JSON schema and
        wrap or repeat the final object. We still require the exact block
        contract; surrounding prose is ignored, but partial/extra-key objects
        are never accepted.
        """
        if not isinstance(content, str) or not content.strip():
            raise _TranslationRejection("empty_response", len(expected_keys))
        expected = set(expected_keys)
        decoder = json.JSONDecoder()
        valid: list[dict[str, Any]] = []
        rejection = _TranslationRejection("invalid_json", len(expected))
        best_overlap = -1
        for index, character in enumerate(content):
            if character != "{":
                continue
            try:
                candidate, _ = decoder.raw_decode(content[index:])
            except json.JSONDecodeError:
                continue
            if not isinstance(candidate, dict):
                continue
            keys = set(candidate)
            missing, unexpected = len(expected - keys), len(keys - expected)
            if missing or unexpected:
                category = "missing_and_unexpected_ids" if missing and unexpected else (
                    "missing_ids" if missing else "unexpected_ids"
                )
            elif any(not isinstance(candidate[key], str) and not (
                emotion_enabled and isinstance(candidate[key], dict)
                and set(candidate[key]) == {"text", "emotion"}
                and isinstance(candidate[key]["text"], str)
                and isinstance(candidate[key]["emotion"], str)
                and candidate[key]["emotion"] in EMOTIONS
            ) for key in expected_keys):
                category = "emotion_payload" if emotion_enabled else "value_type"
            else:
                valid.append(candidate)
                continue
            # Nested emotion objects are also JSON; diagnose the closest block
            # object rather than replacing its reason with an inner object's keys.
            overlap = len(expected & keys)
            if overlap > best_overlap:
                best_overlap = overlap
                rejection = _TranslationRejection(category, len(expected), len(keys), missing, unexpected)
        if not valid:
            raise rejection
        return valid[-1]

    def _validate_target_language(self, translated: dict[str, Any]) -> None:
        """Reject obvious untranslated CJK fragments in Thai output so retry can recover."""
        target = (self.target_lang or "").strip().casefold()
        if target not in {"thai", "ไทย", "ภาษาไทย"}:
            return

        cjk_source_script = re.compile(r"[\u3040-\u30ff\u3400-\u4dbf\u4e00-\u9fff]")
        contaminated = [
            key for key, value in translated.items()
            if cjk_source_script.search(value.get("text", "") if isinstance(value, dict) else value)
        ]
        if contaminated:
            raise _TranslationRejection("wrong_target_language", len(translated), len(translated), 0, 0)
