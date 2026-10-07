from typing import Any
from copy import deepcopy
from pathlib import Path
import hashlib
import json
import logging
import math
import tempfile
import time
from email.utils import parsedate_to_datetime
import numpy as np
import requests

from .base import BaseLLMTranslation
from ...utils.translator_utils import MODEL_MAP

logger = logging.getLogger(__name__)


def test_connection(api_key: str, model_name: str = "Gemini-3.8-Flash") -> None:
    """Verify that the key can generate text with the selected Gemini model."""
    from ..config import TranslationConfig

    engine = GeminiTranslation()
    engine.initialize(TranslationConfig(api_key=api_key.strip()), "English", "English", model_name)
    engine.max_tokens = 1024
    engine._perform_translation("Reply only with OK.", "", None)


class GeminiTranslation(BaseLLMTranslation):
    """Translation engine using Google Gemini models via REST API."""
    
    def __init__(self):
        super().__init__()
        self.model_name = None
        self.api_key = None
        self.api_base_url = "https://generativelanguage.googleapis.com/v1beta/models"
    
    def initialize(self, settings: Any, source_lang: str, target_lang: str, model_name: str, **kwargs) -> None:
        """
        Initialize Gemini translation engine.
        
        Args:
            settings: Settings object with credentials
            source_lang: Source language name
            target_lang: Target language name
            model_name: Gemini model name
        """
        super().initialize(settings, source_lang, target_lang, **kwargs)
        
        self.model_name = model_name
        credentials = settings.get_credentials('Google Gemini') or {}
        self.api_key = credentials.get('api_key', '')
        
        # Map friendly model name to API model name
        self.model_api_name = MODEL_MAP.get(self.model_name)
    
    def _perform_translation(self, user_prompt: str, system_prompt: str, image: np.ndarray) -> str:
        """
        Perform translation using Gemini REST API.
        
        Args:
            user_prompt: The prompt to send to the model
            system_prompt: System instructions for the model
            image: Image data as numpy array
            
        Returns:
            Translated text from the model
        """
        # Create API endpoint URL
        if not self.api_key:
            raise ValueError("Add a Google Gemini API key in Settings before translating.")
        if not self.model_api_name:
            raise ValueError("Select a supported Google Gemini model in Settings.")
        url = f"{self.api_base_url}/{self.model_api_name}:generateContent"
        
        # Setup generation config
        if self.model_api_name in ("gemini-3.1-flash-lite", "gemini-3.5-flash-lite"):
            thinking_level = "minimal"
        else:
            thinking_level = "low"

        generation_config = {
            "maxOutputTokens": self.max_tokens,
            "thinkingConfig": {
                "thinkingLevel": thinking_level
            },
        }
        if self.model_api_name.startswith("gemini-2."):
            # Older saved model selections use budget-based thinking.
            generation_config.pop("thinkingConfig")
            generation_config["temperature"] = self.temperature
        
        # Setup safety settings
        safety_settings = [
            {"category": "HARM_CATEGORY_HARASSMENT", "threshold": "BLOCK_NONE"},
            {"category": "HARM_CATEGORY_HATE_SPEECH", "threshold": "BLOCK_NONE"},
            {"category": "HARM_CATEGORY_SEXUALLY_EXPLICIT", "threshold": "BLOCK_NONE"},
            {"category": "HARM_CATEGORY_DANGEROUS_CONTENT", "threshold": "BLOCK_NONE"},
        ]
        
        # Prepare parts for the request
        parts = []
        
        # Add image if needed
        if self.img_as_llm_input:
            if image is None:
                raise ValueError("Image input is enabled but no page image is available.")
            # Base64 encode the image

            img_b64, mime_type = self.encode_image(image)
            parts.append({
                "inline_data": {
                    "mime_type": mime_type,
                    "data": img_b64
                }
            })
        
        # Add text prompt
        parts.append({"text": user_prompt})
        
        # Create the request payload
        payload = {
            "contents": [{
                "parts": parts
            }],
            "generationConfig": generation_config,
            "safetySettings": safety_settings
        }
        
        # Add system instructions if provided
        if system_prompt:
            payload["systemInstruction"] = {"parts": [{"text": system_prompt}]}

        request_hash = hashlib.sha256(json.dumps(
            {"model": self.model_api_name, "request": payload},
            ensure_ascii=False, sort_keys=True,
        ).encode("utf-8")).hexdigest()
        image_parts = sum("inline_data" in part for part in parts)
        operation = "story_memory" if system_prompt.startswith((
            "Return JSON with facts", "You maintain concise, factual story memory",
        )) else "translation"
        logger.info("Gemini request operation=%s model=%s request_sha256=%s image_parts=%s",
                    operation, self.model_api_name, request_hash, image_parts)
        
        # Send request to Gemini API
        headers = {
            "Content-Type": "application/json",
            "x-goog-api-key": self.api_key,
        }
        
        for attempt in range(3):
            try:
                response = requests.post(url, headers=headers, json=payload, timeout=self.timeout)
            except requests.RequestException:
                raise RuntimeError("Could not reach Google Gemini. Check your connection and try again.") from None
            if response.status_code not in (429, 503) or attempt == 2:
                break
            delay = self._retry_delay(response, attempt)
            # ponytail: wait at most 30s per retry; longer quota resets need a later run.
            if delay > 30:
                break
            logger.info("Gemini HTTP %s: retrying in %.1fs", response.status_code, delay)
            time.sleep(delay)
        
        # Handle response
        if response.status_code != 200:
            advice = {
                400: "Check the selected model and request settings.",
                401: "Check your Gemini API key.",
                403: "Check your Gemini API key and project permissions.",
                404: "The selected model is unavailable for this API key.",
                429: "Quota exceeded. Check AI Studio limits/billing and retry later.",
                503: "Google Gemini is busy. Retry later.",
            }.get(response.status_code, "Retry later or check AI Studio.")
            raise RuntimeError(f"Gemini API HTTP {response.status_code}. {advice}")
        
        # Extract text from response
        try:
            response_data = response.json()
        except ValueError:
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.") from None
        if not isinstance(response_data, dict):
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")
        usage = response_data.get("usageMetadata") or {}
        if not isinstance(usage, dict):
            usage = {}
        logger.info(
            "Gemini usage model=%s request_sha256=%s input=%s output=%s thinking=%s total=%s",
            self.model_api_name, request_hash, usage.get("promptTokenCount", 0),
            usage.get("candidatesTokenCount", 0), usage.get("thoughtsTokenCount", 0),
            usage.get("totalTokenCount", 0),
        )
        # Extract the generated text from the response
        candidates = response_data.get("candidates", [])
        if not isinstance(candidates, list):
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")
        if not candidates:
            feedback = response_data.get("promptFeedback") or {}
            if isinstance(feedback, dict) and feedback.get("blockReason"):
                details = self._feedback_details(feedback, "blockReason")
                logger.warning("Gemini rejected prompt request_sha256=%s: %s", request_hash, details)
                path = self._save_blocked_request(payload, request_hash, details, operation)
                diagnostic = f" Diagnostic request: {path}." if path else ""
                raise RuntimeError(f"Google Gemini blocked the prompt ({details}). No translation was returned. request_sha256={request_hash}.{diagnostic}")
            raise RuntimeError("Google Gemini returned no translation candidates. No block reason was provided by the API; this does not confirm a safety block.")
        if not isinstance(candidates[0], dict):
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")

        finish_reason = candidates[0].get("finishReason")
        if finish_reason != "STOP":
            details = self._feedback_details(candidates[0], "finishReason")
            logger.warning("Gemini incomplete response: %s", details)
            if finish_reason == "MAX_TOKENS":
                raise RuntimeError(f"Google Gemini reached the output token limit ({details}). Translate fewer blocks and retry.")
            raise RuntimeError(f"Google Gemini did not complete the translation ({details}). No partial translation was applied.")

        content = candidates[0].get("content") or {}
        if not isinstance(content, dict):
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")
        parts = content.get("parts", [])
        if not isinstance(parts, list):
            raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")
        
        # Concatenate all text parts
        result = ""
        for part in parts:
            if not isinstance(part, dict):
                raise RuntimeError("Google Gemini returned an invalid response. Retry this page.")
            if isinstance(part.get("text"), str) and not part.get("thought"):
                result += part["text"]
        if not result.strip():
            raise RuntimeError("Google Gemini returned no translation text. Retry this page.")
        return result

    def _save_blocked_request(self, payload, request_hash, details, operation):
        """Keep one local diagnostic; auth headers and image bytes are never saved."""
        request = deepcopy(payload)
        image_parts = 0
        for content in request["contents"]:
            for part in content["parts"]:
                if "inline_data" in part:
                    image_parts += 1
                    part["inline_data"]["data"] = "<image data omitted>"
        record = {"model": self.model_api_name, "operation": operation,
                  "request_sha256": request_hash, "block_details": details,
                  "image_parts": image_parts, "request": request}
        # ponytail: keep the latest block only; use dated files if concurrent runs need history.
        path = Path(tempfile.gettempdir()) / "Moxzk" / "diagnostics" / "gemini-last-blocked-request.json"
        try:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(json.dumps(record, ensure_ascii=False, indent=2), encoding="utf-8")
        except OSError:
            logger.warning("Could not save Gemini diagnostic request_sha256=%s", request_hash)
            return None
        return path

    @staticmethod
    def _feedback_details(feedback, field):
        """Only show documented reason codes; never echo free-form response content."""
        reasons = {"BLOCK_REASON_UNSPECIFIED", "FINISH_REASON_UNSPECIFIED", "SAFETY", "OTHER", "BLOCKLIST",
                   "PROHIBITED_CONTENT", "IMAGE_SAFETY", "STOP", "MAX_TOKENS", "RECITATION", "LANGUAGE",
                   "SPII", "MALFORMED_FUNCTION_CALL", "IMAGE_PROHIBITED_CONTENT", "IMAGE_OTHER", "NO_IMAGE",
                   "IMAGE_RECITATION", "UNEXPECTED_TOOL_CALL", "TOO_MANY_TOOL_CALLS", "MISSING_THOUGHT_SIGNATURE",
                   "MALFORMED_RESPONSE", "ESCALATION", "PUP_LIMITED_DISABLED"}
        raw = feedback.get(field)
        reason = raw if isinstance(raw, str) and raw in reasons else "UNSPECIFIED"
        categories = {"HARM_CATEGORY_HARASSMENT", "HARM_CATEGORY_HATE_SPEECH", "HARM_CATEGORY_SEXUALLY_EXPLICIT",
                      "HARM_CATEGORY_DANGEROUS_CONTENT", "HARM_CATEGORY_CIVIC_INTEGRITY", "HARM_CATEGORY_JAILBREAK"}
        ratings = feedback.get("safetyRatings", [])
        blocked = sorted({rating["category"] for rating in ratings
                          if isinstance(rating, dict) and rating.get("blocked") is True
                          and isinstance(rating.get("category"), str) and rating["category"] in categories}) if isinstance(ratings, list) else []
        return f"{field}={reason}" + (f"; blocked categories={', '.join(blocked)}" if blocked else "")

    @staticmethod
    def _retry_delay(response, attempt):
        """Honor server backoff; fall back to short, bounded exponential retries."""
        raw = response.headers.get("Retry-After")
        if raw is None:
            try:
                details = response.json().get("error", {}).get("details", [])
                raw = next((item["retryDelay"] for item in details if isinstance(item, dict) and "retryDelay" in item), None)
            except (ValueError, AttributeError, TypeError):
                pass
        if raw is not None:
            try:
                delay = float(raw.removesuffix("s"))
            except (ValueError, AttributeError):
                try:
                    delay = parsedate_to_datetime(raw).timestamp() - time.time()
                except (ValueError, TypeError, OverflowError):
                    delay = 2 ** (attempt + 1)
            if math.isfinite(delay):
                return max(0, delay)
        return 2 ** (attempt + 1)
