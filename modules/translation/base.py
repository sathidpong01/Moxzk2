from abc import ABC, abstractmethod
from typing import Any
import numpy as np

from ..utils.textblock import TextBlock
from ..utils.language_utils import is_no_space_lang


class TranslationEngine(ABC):
    """
    Abstract base class for all translation engines.
    Defines common interface and utility methods.
    """
    
    @abstractmethod
    def initialize(self, settings: Any, source_lang: str, target_lang: str, **kwargs) -> None:
        """
        Initialize the translation engine with necessary parameters.
        
        Args:
            settings: Settings object with credentials
            source_lang: Source language name
            target_lang: Target language name
            **kwargs: Engine-specific initialization parameters
        """
        pass
    
    def get_language_code(self, language: str) -> str:
        """
        Get standardized language code from language name.
        
        Args:
            language: Language name
            
        Returns:
            Standardized language code
        """
        from ..utils.language_utils import get_language_code
        return get_language_code(language)
    
    def preprocess_text(self, blk_text: str, source_lang_code: str) -> str:
        """
        PreProcess text based on language:
        - Remove spaces for Chinese and Japanese languages
        - Remove all newline/carriage-return characters
        - Keep original text for other languages (aside from the newline removal)
        
        Args:
            blk_text (str): The input text to process
            source_lang_code (str): Language code of the source text
        
        Returns:
            str: Processed text
        """
        # Remove newline and carriage‐return characters
        text = blk_text.replace('\r', '').replace('\n', '')

        # 2) If No-Space Language, also remove all spaces
        if is_no_space_lang(source_lang_code):
            return text.replace(' ', '')
        # 3) Otherwise, return the text (with newlines already removed)
        else:
            return text


class TraditionalTranslation(TranslationEngine):
    """Base class for traditional translation engines (non-LLM)."""
    
    @abstractmethod
    def translate(self, blk_list: list[TextBlock]) -> list[TextBlock]:
        """
        Translate text blocks using non-LLM translators.
        
        Args:
            blk_list: List of TextBlock objects containing text to translate
            
        Returns:
            List of updated TextBlock objects with translations
        """
        pass

    def preprocess_language_code(self, lang_code: str) -> str:
        """
        Preprocess language codes to match the specific translation API requirements.
        By default, returns the original language code.
        
        Args:
            lang_code: The language code to preprocess
            
        Returns:
            Preprocessed language code supported by the translation API
        """
        return lang_code  # Default implementation just returns the original code


TRANSLATION_PROMPT_VERSION = "comic-context-3"


class LLMTranslation(TranslationEngine):
    """Base class for LLM-based translation engines."""
    
    @abstractmethod
    def translate(self, blk_list: list[TextBlock], image: np.ndarray, extra_context: str) -> list[TextBlock]:
        """
        Translate text blocks using LLM.
        
        Args:
            blk_list: List of TextBlock objects containing text to translate
            image: Image as numpy array (for context)
            extra_context: Additional context information for translation
            
        Returns:
            List of updated TextBlock objects with translations
        """
        pass
    
    def get_system_prompt(self, source_lang: str, target_lang: str) -> str:
        """
        Get system prompt for LLM translation.
        
        Args:
            source_lang: Source language
            target_lang: Target language
            
        Returns:
            Formatted system prompt
        """
        prompt = f"""Translate comic dialogue from {source_lang} into natural {target_lang}.
Return exactly one JSON object with the supplied block keys unchanged and every block translated. Do not add explanations, markdown, or text outside the JSON.

Read the current page as a scene before choosing each translation. If an image is supplied, use the visible words, balloon positions, and panels to resolve OCR errors and who is speaking. Repair an OCR typo only when the visible text or context supports the reading; do not invent missing dialogue.
Distinguish spoken dialogue, inner thoughts, narration, and quoted or remembered speech. Track the speaker, the person addressed, and people merely being discussed. Preserve who did what to whom, negation, time, and uncertainty. Do not turn first-person thoughts into questions addressed to someone else.
Use nearby source dialogue for continuity. Previous translations and automatic summaries are fallible hints, not evidence overriding the current source. Follow explicit user rules and confirmed story notes. Do not invent gender, romance, or a relationship status from appearance or closeness. A person being discussed need not be present or be the listener.
Convey idioms, slang, teasing, and cultural terms by their intended meaning and the character's tone, not word for word. Keep names and recurring terms consistent. Do not add emotion, explanations, or facts absent from the source, and do not omit content just to shorten a balloon.
If a block is empty, keep it empty. If it is already in {target_lang}, keep it. If genuinely unreadable and context cannot resolve it, keep the supplied text rather than fabricate a meaning.
Before returning the JSON, check that all blocks are present and the translations preserve the source meaning and each speaker's voice."""
        if target_lang.casefold() in {"thai", "th", "ภาษาไทย", "ไทย"}:
            prompt += """

For Thai dialogue:
- Write idiomatic Thai that sounds like a person speaking or thinking in this scene. Preserve differences between narration, casual talk, polite talk, and intimate talk without exaggerating them.
- Choose self-reference, address terms, and particles from the actual speaker/listener relationship and register. Do not automatically translate I as ผม, you as คุณ, or add ครับ/ค่ะ to every line. Do not assume female speech from an ambiguous name or unspecified gender.
- Omit a pronoun when natural Thai remains unambiguous; never hide a change of actor or listener by dropping it. Keep narration and inner thoughts in the original perspective.
- Translate figurative expressions by meaning. Use familiar Thai loanwords for cultural concepts where appropriate, preserving the original setting. Do not replace that setting with Thai customs or add parenthetical explanations.
- Prefer concise, connected Thai phrasing over English sentence structure, while preserving every substantive detail."""
            prompt += "\n- OCR line wrapping is not dialogue structure. Write continuous Thai sentences; do not copy the OCR's short line breaks or insert spaces inside Thai words. Keep a line break only for a genuine paragraph or separate utterance."
        return prompt

    def get_page_layout_context(self, blk_list, image) -> str:
        """Associate request block keys with boxes on the actual supplied image."""
        if not getattr(self, "img_as_llm_input", False) or image is None:
            return ""
        import json

        height, width = image.shape[:2]
        boxes = {}
        for index, block in enumerate(blk_list):
            bbox = getattr(block, "xyxy", None)
            if bbox is None or len(bbox) != 4:
                continue
            if not np.isfinite(bbox).all():
                continue
            x1, y1, x2, y2 = [int(round(value)) for value in bbox]
            x1, x2 = max(0, x1), min(width, x2)
            y1, y2 = max(0, y1), min(height, y2)
            if x1 >= x2 or y1 >= y2:
                continue
            boxes[f"block_{index}"] = [x1, y1, x2, y2]
        if not boxes:
            return ""
        return (
            "Current image layout (context only; translate only the requested text JSON):\n"
            f"Image width={width}, height={height}. Boxes use pixel [left, top, right, bottom] "
            "from the top-left of this image, keyed to the same text blocks. "
            "Use these locations to match OCR to visible balloons and panels. "
            "Block numbering identifies text; infer panel reading order from the image.\n"
            + json.dumps(boxes, ensure_ascii=False)
        )

    def get_page_detail_image(self, blk_list, image):
        """Enlarge the requested lettering without another model call."""
        if not getattr(self, "img_as_llm_input", False) or image is None:
            return None
        from PIL import Image, ImageDraw, ImageFont

        height, width = image.shape[:2]
        crops = []
        for index, block in enumerate(blk_list):
            bbox = getattr(block, "xyxy", None)
            if not str(getattr(block, "text", "") or "").strip() or bbox is None or len(bbox) != 4:
                continue
            if not np.isfinite(bbox).all():
                continue
            x1, y1, x2, y2 = [int(round(value)) for value in bbox]
            x1, y1 = max(0, x1 - 4), max(0, y1 - 4)
            x2, y2 = min(width, x2 + 4), min(height, y2 + 4)
            if x1 >= x2 or y1 >= y2:
                continue
            crop = Image.fromarray(image[y1:y2, x1:x2])
            scale = min(300 / crop.width, 224 / crop.height, 3)
            crop = crop.resize((max(1, round(crop.width * scale)), max(1, round(crop.height * scale))), Image.Resampling.LANCZOS)
            crops.append((f"block_{index}", crop))
        if not crops:
            return None
        columns = min(3, len(crops))
        rows = (len(crops) + columns - 1) // columns
        sheet = Image.new("RGB", (columns * 320, rows * 264), "white")
        draw = ImageDraw.Draw(sheet)
        font = ImageFont.load_default(size=18)
        for index, (key, crop) in enumerate(crops):
            x, y = (index % columns) * 320, (index // columns) * 264
            draw.text((x + 8, y + 4), key, fill="black", font=font)
            sheet.paste(crop, (x + 8, y + 30))
        return np.asarray(sheet)
