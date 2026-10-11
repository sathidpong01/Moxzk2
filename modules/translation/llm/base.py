from typing import Any
import numpy as np
from abc import abstractmethod
import base64
import json
import imkit as imk

from ..base import LLMTranslation
from ...utils.textblock import TextBlock
from ...utils.translator_utils import get_raw_text
from ..emotion_response import apply_response, emotion_instruction
from modules.rendering.emotion_fonts import automatic_fonts_enabled


class BaseLLMTranslation(LLMTranslation):
    """Base class for LLM-based translation engines with shared functionality."""
    
    def __init__(self):
        self.source_lang = None
        self.target_lang = None
        self.api_key = None
        self.api_url = None
        self.model = None
        self.img_as_llm_input = False
        self.temperature = None
        self.max_tokens = None
        self.timeout = 30  
    
    def initialize(self, settings: Any, source_lang: str, target_lang: str, **kwargs) -> None:
        """
        Initialize the LLM translation engine.
        
        Args:
            settings: Settings object with credentials
            source_lang: Source language name
            target_lang: Target language name
            **kwargs: Engine-specific initialization parameters
        """
        llm_settings = settings.get_llm_settings()
        self.source_lang = source_lang
        self.target_lang = target_lang
        self.img_as_llm_input = llm_settings.get('image_input_enabled', True)
        self.temperature = 1.0
        self.max_tokens = 5000
        
    def translate(self, blk_list: list[TextBlock], image: np.ndarray, extra_context: str) -> list[TextBlock]:
        """
        Translate text blocks using LLM.
        
        Args:
            blk_list: List of TextBlock objects to translate
            image: Image as numpy array
            extra_context: Additional context information for translation
            
        Returns:
            List of updated TextBlock objects with translations
        """
        entire_raw_text = get_raw_text(blk_list)
        system_prompt = self.get_system_prompt(self.source_lang, self.target_lang)
        if automatic_fonts_enabled():
            system_prompt += "\n" + emotion_instruction()
        layout = self.get_page_layout_context(blk_list, image)
        user_prompt = f"{extra_context}\n{layout}\nMake the translation sound as natural as possible.\nTranslate this:\n{entire_raw_text}"
        
        entire_translated_text = self._perform_translation(user_prompt, system_prompt, image)
        apply_response(blk_list, entire_translated_text)
            
        return blk_list

    def summarize_story(self, previous_memory: str, page_text: str, story_notes: str = "") -> str:
        """Condense translated page facts into a bounded, text-only memory."""
        old_image_input = self.img_as_llm_input
        old_max_tokens = self.max_tokens
        old_temperature = self.temperature
        try:
            self.img_as_llm_input = False
            self.max_tokens = 700
            self.temperature = 0.2
            prompt = (
                "Existing story memory:\n" + (previous_memory or "(none)")
                + "\n\nNew page dialogue (source => translation):\n"
                + page_text[:6000]
                + ("\n\nAuthoritative user story notes (override errors in the dialogue):\n"
                   + story_notes[:4000] if story_notes else "")
                + "\n\nUpdate the memory for later comic translation. Preserve names, "
                "relationships, pronouns, recurring terms, tone, and unresolved references. "
                "Remove obsolete or repetitive details. Write plain text in the target "
                f"language ({self.target_lang}), at most 1500 characters. "
                "Do not translate the dialogue again. Never preserve a detail that "
                "contradicts the authoritative user story notes."
            )
            return self._perform_translation(
                prompt,
                "You maintain concise, factual story memory for a comic translator.",
                None,
            ).strip()
        finally:
            self.img_as_llm_input = old_image_input
            self.max_tokens = old_max_tokens
            self.temperature = old_temperature

    def suggest_correction_rule(self, source: str, before: str, after: str, context: str) -> tuple[str, str]:
        from ..correction_rules import correction_prompt, decode_suggestion
        previous = self.img_as_llm_input, self.max_tokens, self.temperature
        try:
            self.img_as_llm_input, self.max_tokens, self.temperature = False, 700, 0.2
            response = self._perform_translation(
                correction_prompt(source, before, after, context, self.target_lang),
                "Draft one conditional comic translation guideline for user review. Return JSON with kind and text.",
                None,
            )
            return decode_suggestion(response)
        finally:
            self.img_as_llm_input, self.max_tokens, self.temperature = previous

    def extract_story_facts(self, pages, story_notes=""):
        from ..story_facts import extraction_prompt
        previous = self.img_as_llm_input, self.max_tokens, self.temperature
        try:
            self.img_as_llm_input, self.max_tokens, self.temperature = False, 1600, 0.2
            response = self._perform_translation(
                extraction_prompt(pages, self.target_lang, story_notes),
                "Return JSON with facts [{page, statement, quote}], scene (string), uncertain (string array).",
                None,
            )
            return json.JSONDecoder().raw_decode(response[response.index("{"):])[0]
        finally:
            self.img_as_llm_input, self.max_tokens, self.temperature = previous
    
    @abstractmethod
    def _perform_translation(self, user_prompt: str, system_prompt: str, image: np.ndarray) -> str:
        """
        Perform translation using specific LLM.
        
        Args:
            user_prompt: User prompt for LLM
            system_prompt: System prompt for LLM
            image: Image as numpy array
            
        Returns:
            Translated JSON text
        """
        pass

    def encode_image(self, image: np.ndarray, ext=".jpg"):
        """
        Encode CV2/numpy image directly to base64 string using cv2.imencode.
        
        Args:
            image: Numpy array representing the image
            ext: Extension/format to encode the image as (".png" by default for higher quality)
                
        Returns:
            Tuple of (Base64 encoded string, mime_type)
        """
        # Direct encoding from numpy/cv2 format to bytes
        buffer = imk.encode_image(image, ext.lstrip('.'))
        
        # Convert to base64
        img_str = base64.b64encode(buffer).decode('utf-8')
        
        # Map extension to mime type
        mime_types = {
            ".jpg": "image/jpeg", 
            ".jpeg": "image/jpeg",
            ".png": "image/png",
            ".webp": "image/webp"
        }
        mime_type = mime_types.get(ext.lower(), f"image/{ext[1:].lower()}")
        
        return img_str, mime_type
