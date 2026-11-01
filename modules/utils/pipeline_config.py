from __future__ import annotations

from PySide6.QtCore import QCoreApplication
from typing import TYPE_CHECKING
from modules.inpainting.lama import LaMa
from modules.inpainting.mi_gan import MIGAN
from modules.inpainting.aot import AOT
from modules.inpainting.schema import Config
from app.ui.messages import Messages
from app.ui.settings.settings_page import SettingsPage

if TYPE_CHECKING:
    from controller import Moxzk

inpaint_map = {
    "LaMa": LaMa,
    "MI-GAN": MIGAN,
    "AOT": AOT,
}


def get_inpainter_backend(inpainter_key: str) -> str:
    inpainter_cls = inpaint_map[inpainter_key]
    return getattr(inpainter_cls, "preferred_backend", "onnx")

def get_config(settings_page: SettingsPage):
    strategy_settings = settings_page.get_hd_strategy_settings()
    if strategy_settings['strategy'] == settings_page.ui.tr("Resize"):
        config = Config(hd_strategy="Resize", hd_strategy_resize_limit = strategy_settings['resize_limit'])
    elif strategy_settings['strategy'] == settings_page.ui.tr("Crop"):
        config = Config(hd_strategy="Crop", hd_strategy_crop_margin = strategy_settings['crop_margin'],
                        hd_strategy_crop_trigger_size = strategy_settings['crop_trigger_size'])
    else:
        config = Config(hd_strategy="Original")

    return config

def validate_ocr(main: Moxzk):
    """Validate the selected OCR engine.

    The standalone build exposes local OCR engines. Individual remote OCR
    providers can add API-key validation if they are exposed in the future.
    """
    settings_page = main.settings_page
    tr = settings_page.ui.tr
    settings = settings_page.get_all_settings()
    ocr_tool = settings['tools']['ocr']

    if not ocr_tool:
        Messages.show_missing_tool_error(main, QCoreApplication.translate("Messages", "Text Recognition model"))
        return False

    if ocr_tool == "Windows OneOCR":
        from modules.ocr.oneocr_runtime import active_runtime_dir

        if active_runtime_dir() is None:
            Messages.show_oneocr_not_installed_error(main)
            return False
    if ocr_tool == "Xiaomi-OCR-0":
        from modules.ocr.xiaomi.runtime import is_installed

        if not is_installed():
            Messages.show_xiaomi_not_installed_error(main)
            return False
    
    return True


def validate_translator(main: Moxzk, target_lang: str):
    """Validate the selected standalone/BYOK translation provider."""
    settings_page = main.settings_page
    tr = settings_page.ui.tr
    settings = settings_page.get_all_settings()
    credentials = settings.get('credentials', {})
    translator_tool = settings['tools']['translator']

    if not translator_tool:
        Messages.show_missing_tool_error(main, QCoreApplication.translate("Messages", "Translator"))
        return False

    # Credential checks
    if "Custom" in translator_tool:
        # OpenAI-compatible local endpoints commonly do not require a key.
        service = tr('Custom')
        creds = credentials.get(service, {})
        # Check if all required fields are present and non-empty
        if not all([creds.get('api_url'), creds.get('model')]):
            Messages.show_custom_not_configured_error(main)
            return False
        return True

    if translator_tool == "Ollama":
        config = settings_page.get_ollama_settings()
        if not config.get("host") or not config.get("model"):
            Messages.show_ollama_not_configured_error(main)
            return False
        if config.get("mode") == "cloud" and not config.get("api_key"):
            Messages.show_ollama_not_configured_error(main)
            return False
        return True
        
    return True

def font_selected(main: Moxzk):
    if not main.render_settings().font_family:
        Messages.select_font_error(main)
        return False
    return True

def validate_settings(main: Moxzk, target_lang: str):
    if not validate_ocr(main):
        return False
    if not validate_translator(main, target_lang):
        return False
    if not font_selected(main):
        return False
    
    return True
