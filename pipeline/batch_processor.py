from __future__ import annotations

import os
import json
import requests
import logging
import traceback
import imkit as imk
import time
import hashlib
from uuid import uuid4
from typing import TYPE_CHECKING
from datetime import datetime
from typing import List
from PySide6.QtCore import QCoreApplication
from PySide6.QtGui import QColor, QTextDocument

from modules.detection.processor import TextBlockDetector
from modules.translation.processor import Translator
from modules.translation.project_context import build_request_context
from modules.utils.textblock import sort_blk_list
from modules.utils.textblock_matching import find_text_block_for_rendered_item
from modules.utils.document_state import PROJECT_STATE_LOCK
from modules.utils.pipeline_config import get_config
from modules.utils.image_utils import generate_mask, get_smart_text_color
from modules.utils.language_utils import get_language_code, is_no_space_lang
from modules.utils.translator_utils import get_raw_translation, get_raw_text, set_upper_case, is_renderable_translation
from modules.rendering.render import get_best_render_area, pyside_word_wrap, is_vertical_block
from modules.rendering.emotion_fonts import font_for_block
from modules.utils.device import resolve_device
from app.path_materialization import ensure_path_materialized
from app.ui.canvas.text_item import OutlineInfo, OutlineType
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.messages import Messages
from .cache_manager import CacheManager
from .block_detection import BlockDetectionHandler
from .inpainting import InpaintingHandler, call_inpaint_image
from .ocr_handler import OCRHandler

if TYPE_CHECKING:
    from controller import Moxzk

logger = logging.getLogger(__name__)


class BatchProcessor:
    """Handles batch processing of comic translation."""
    
    def __init__(
            self, 
            main_page: Moxzk,
            cache_manager: CacheManager, 
            block_detection_handler: BlockDetectionHandler, 
            inpainting_handler: InpaintingHandler, 
            ocr_handler: OCRHandler 
        ):
        
        self.main_page = main_page
        self.cache_manager = cache_manager
        # Use shared handlers from the main pipeline
        self.block_detection = block_detection_handler
        self.inpainting = inpainting_handler
        self.ocr_handler = ocr_handler
        self._translation_exports = {}
        self._progress_stage = None
        self._progress_started = None
        self._reviewed_inputs = {}
        self._review_generation = None

    def skip_save(self, directory, timestamp, base_name, extension, archive_bname, image):
        logger.info("Skipping fallback translated image save for '%s'.", base_name)

    def emit_progress(self, index, total, step, steps, change_name):
        """Wrapper around main_page.progress_update.emit that logs a human-readable stage."""
        now = time.perf_counter()
        marker = (index, step)
        if marker != self._progress_stage:
            if self._progress_stage is not None:
                logger.info("Progress interval: image_index=%s step=%s elapsed_ms=%.1f",
                            *self._progress_stage, (now - self._progress_started) * 1000)
            self._progress_stage = marker
            self._progress_started = now
        stage_map = {
            0: 'start-image',
            1: 'text-region-selection',
            2: 'ocr-processing',
            3: 'translation',
            5: 'pre-inpaint-setup',
            7: 'inpainting',
            9: 'text-rendering-prepare',
            10: 'save-and-finish',
        }
        stage_name = stage_map.get(step, f'stage-{step}')
        logger.info(f"Progress: image_index={index}/{total} step={step}/{steps} ({stage_name}) change_name={change_name}")
        self.main_page.progress_update.emit(index, total, step, steps, change_name)

    def log_skipped_image(self, directory, timestamp, image_path, reason="", full_traceback=""):
        # Deprecated: skip details are captured by batch reporting/UI signals.
        return

    def _is_cancelled(self) -> bool:
        worker = getattr(self, '_batch_worker', getattr(self.main_page, "current_worker", None))
        document = getattr(self, '_batch_document', None)
        changed = document is not None and document != (
            getattr(self.main_page, '_project_generation', 0), tuple(self.main_page.image_files))
        return bool(worker and worker.is_cancelled) or changed

    def review_memory_translations(self, flush=True, *, automatic=False):
        """Correct AI drafts after later source evidence, preserving page formatting."""
        from modules.translation.story_facts import checkpoint, review_page, normalized, nearby_review_sources, memory_text
        main = self.main_page
        generation = getattr(main, "_project_generation", 0)
        if not automatic or self._review_generation != generation:
            self._reviewed_inputs.clear()
        self._review_generation = generation
        paths = tuple(main.image_files)
        states = main.image_states
        worker = getattr(main, "current_worker", None)
        def cancelled():
            return (bool(worker and worker.is_cancelled) or
                    generation != getattr(main, "_project_generation", 0) or
                    paths != tuple(main.image_files) or states is not main.image_states)
        if cancelled():
            return
        if not main.settings_page.get_llm_settings().get("auto_story_memory_enabled", False):
            return
        notes = main.settings_page.get_llm_settings().get("project_memory", "")
        last_engine = None
        unapplied = 0
        try:
            for path in main.image_files:
                state = main.image_states.get(path, {})
                if state.get("blk_list"):
                    last_engine = Translator(main, state['source_lang'], state['target_lang']).engine
                    break
            if last_engine is None or not hasattr(last_engine, "extract_story_facts"):
                return
            memory = checkpoint(last_engine, paths, states, notes, flush=flush, is_cancelled=cancelled)
            if cancelled():
                return
            if memory is None and any(state.get('story_facts') for state in main.image_states.values()):
                memory = memory_text(main.image_files, main.image_states)
            if memory is not None:
                main.auto_story_memory = memory
                main.summarized_story_pages = {p for p in main.image_files if main.image_states.get(p, {}).get("story_facts")}
                main.story_memory_updated.emit(memory)
            memory = main.auto_story_memory
            if not memory:
                return
            for index, path in enumerate(main.image_files):
                if cancelled():
                    return
                main.story_memory_review_progress.emit(path, index + 1, len(main.image_files))
                state = main.image_states.get(path, {})
                blocks = state.get("blk_list", [])
                if not blocks:
                    continue
                engine = Translator(main, state['source_lang'], state['target_lang']).engine
                if not hasattr(engine, "extract_story_facts"):
                    continue
                def request_context():
                    return (build_request_context(main, path, blocks, include_nearby_pages=False) +
                            "\n" + nearby_review_sources(main.image_files, main.image_states, path))
                context = request_context()
                def fingerprint():
                    payload = (paths, state['source_lang'], state['target_lang'], request_context(),
                               main.settings_page.get_llm_settings(),
                               main.settings_page.get_ollama_settings() if hasattr(main.settings_page, 'get_ollama_settings') else {},
                               main.settings_page.get_tool_selection('translator') if hasattr(main.settings_page, 'get_tool_selection') else '',
                               [(getattr(b, 'object_id', ''), b.text, b.translation,
                                 getattr(b, 'story_generated_translation', None)) for b in blocks],
                               state.get('viewer_state', {}).get('text_items_state', []))
                    return hashlib.sha256(json.dumps(payload, sort_keys=True, default=str,
                                                     ensure_ascii=False).encode()).hexdigest()
                before = fingerprint()
                if automatic and self._reviewed_inputs.get(path) == before:
                    continue
                changes = review_page(engine, blocks, "", context)
                if cancelled() or main.image_states.get(path) is not state:
                    return
                if fingerprint() != before:
                    continue
                items = state.get("viewer_state", {}).get("text_items_state", [])
                rendered = [b for b in blocks if is_renderable_translation(b.translation)]
                item_by_block = {}
                ambiguous = set()
                for item in items:
                    identity = item.get('object_id')
                    if identity:
                        matches = [b for b in rendered if getattr(b, 'object_id', None) == identity]
                        block = matches[0] if len(matches) == 1 else None
                    else:
                        block = find_text_block_for_rendered_item(
                            rendered, *item.get('position', (0, 0)), item.get('rotation', 0),
                            item.get('text', ''), unique=True)
                    if block is not None:
                        key = id(block)
                        if key in item_by_block:
                            ambiguous.add(key)
                        item_by_block[key] = item
                for key in ambiguous:
                    item_by_block.pop(key, None)
                with PROJECT_STATE_LOCK:
                    if cancelled() or fingerprint() != before:
                        continue
                    changed = 0
                    for index, translation, emotion in changes:
                        block = blocks[index]
                        item = item_by_block.get(id(block))
                        if item is None:
                            continue
                        saved_text = item['text']
                        if str(saved_text).lstrip().startswith('<'):
                            if '<span' in saved_text:
                                # Preserve inline formatting instead of flattening it.
                                continue
                            document = QTextDocument()
                            document.setHtml(saved_text)
                            saved_text = document.toPlainText()
                        if normalized(saved_text) != normalized(block.story_generated_translation):
                            continue
                        props = TextItemProperties.from_dict(item)
                        _, _, width, height = block.xywh
                        width = props.width or width
                        height = max(height, props.height or 0)
                        language_code = get_language_code(state['target_lang'])
                        wrapped, size, rw, rh = pyside_word_wrap(
                            translation, props.font_family, width, height, props.line_spacing,
                            props.outline_width, props.bold, props.italic, props.underline,
                            props.alignment, props.direction, props.font_size, min(props.font_size, 8),
                            props.vertical, is_no_space_lang(language_code), language_code=language_code,
                            return_metrics=True)
                        props.text, props.font_size, props.height = wrapped, size, rh
                        props.layout_overflow = rw + 2 * props.outline_width > width or rh + 2 * props.outline_width > height
                        item.update(props.to_dict())
                        block.story_previous_translation = block.translation
                        block.translation, block.emotion = translation, emotion
                        block.story_generated_translation = translation
                        changed += 1
                if changed:
                    export_path = self._translation_exports.get(path)
                    if export_path:
                        with open(export_path, 'w', encoding='UTF-8') as stream:
                            stream.write(get_raw_translation(blocks))
                    state['viewer_state']['push_to_stack'] = True
                    main.render_state_ready.emit(path)
                if changed == len(changes):
                    self._reviewed_inputs[path] = fingerprint()
                else:
                    unapplied += len(changes) - changed
            if unapplied:
                logger.warning("Story review skipped %d corrections with changed or ambiguous text objects", unapplied)
                main.story_memory_failed.emit("Some review corrections could not be matched safely. Manual text was kept; check the page before retrying.")
            else:
                main.story_memory_failed.emit("")
        except InterruptedError:
            logger.info("Story memory retrospective review cancelled")
        except Exception:
            logger.exception("Story memory retrospective review failed")
            main.story_memory_failed.emit("Memory review could not finish. Completed translations and corrections were kept; review can be retried.")

    def batch_process(self, selected_paths: List[str] = None, use_existing_regions: bool = False):
        self._batch_worker = getattr(self.main_page, 'current_worker', None)
        self._batch_document = (getattr(self.main_page, '_project_generation', 0),
                                tuple(self.main_page.image_files))
        self._translation_exports = {}
        timestamp = datetime.now().strftime("%b-%d-%Y_%I-%M-%S%p")
        image_list = selected_paths if selected_paths is not None else self.main_page.image_files
        total_images = len(image_list)
        try:
            if self.main_page.file_handler.should_pre_materialize(image_list):
                count = self.main_page.file_handler.pre_materialize(image_list)
                logger.info("Batch pre-materialized %d paths before full-run processing.", count)
        except Exception:
            logger.debug("Batch pre-materialization failed; continuing lazily.", exc_info=True)

        for index, image_path in enumerate(image_list):
            if self._is_cancelled():
                return

            file_on_display = self.main_page.image_files[self.main_page.curr_img_idx]

            # index, step, total_steps, change_name
            self.emit_progress(index, total_images, 0, 10, True)

            settings_page = self.main_page.settings_page
            source_lang = self.main_page.image_states[image_path]['source_lang']
            target_lang = self.main_page.image_states[image_path]['target_lang']

            trg_lng_cd = get_language_code(target_lang)
            
            base_name = os.path.splitext(os.path.basename(image_path))[0].strip()
            extension = os.path.splitext(image_path)[1]
            directory = os.path.dirname(image_path)

            archive_bname = ""
            for archive in self.main_page.file_handler.archive_info:
                images = archive['extracted_images']
                archive_path = archive['archive_path']

                for img_pth in images:
                    if img_pth == image_path:
                        directory = os.path.dirname(archive_path)
                        archive_bname = os.path.splitext(os.path.basename(archive_path))[0].strip()

            ensure_path_materialized(image_path)
            image = imk.read_image(image_path)

            # skip UI-skipped images
            state = self.main_page.image_states.get(image_path, {})
            if state.get('skip', False):
                self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                self.log_skipped_image(directory, timestamp, image_path, "User-skipped")
                continue

            # Text Block Detection
            self.emit_progress(index, total_images, 1, 10, False)
            if self._is_cancelled():
                return

            existing = state.get('blk_list') if use_existing_regions else None
            if existing:
                logger.info("Using %d saved text regions for %s; detection skipped", len(existing), image_path)
                blk_list = [blk.deep_copy() for blk in existing]
            else:
                # Use the shared block detector from the handler
                if self.block_detection.block_detector_cache is None:
                    self.block_detection.block_detector_cache = TextBlockDetector(settings_page)
                blk_list = self.block_detection.block_detector_cache.detect(image)

            self.emit_progress(index, total_images, 2, 10, False)
            if self._is_cancelled():
                return

            if not existing:
                self.block_detection.annotate_language_if_auto(image, blk_list, source_lang)

            if blk_list:
                # Get ocr cache key for batch processing
                ocr_model = settings_page.get_tool_selection('ocr')
                device = resolve_device(settings_page.is_gpu_enabled())
                cache_key = self.cache_manager._get_ocr_cache_key(image, source_lang, ocr_model, device)
                # Use the shared OCR processor from the handler
                self.ocr_handler.ocr.initialize(self.main_page, source_lang)
                try:
                    self.ocr_handler.ocr.process(image, blk_list)
                    # Cache the OCR results for potential future use
                    self.cache_manager._cache_ocr_results(cache_key, blk_list)
                    rtl = True if source_lang == 'Japanese' else False
                    blk_list = sort_blk_list(blk_list, rtl)
                    
                except InterruptedError:
                    return
                except Exception as e:
                    # if it's a connection/network error, give a short message
                    if isinstance(e, requests.exceptions.ConnectionError):
                        err_msg = QCoreApplication.translate("Messages", "Unable to connect to the server.\nPlease check your internet connection.")
                    # if it's an HTTPError, try to pull the "error_description" field
                    elif isinstance(e, requests.exceptions.HTTPError):
                        status_code = e.response.status_code if e.response is not None else 500
                        if status_code >= 500:
                            err_msg = Messages.get_server_error_text(status_code, context='ocr')
                        else:
                            try:
                                err_json = e.response.json()
                                if "detail" in err_json and isinstance(err_json["detail"], dict):
                                    err_msg = err_json["detail"].get("error_description", str(e))
                                else:
                                    err_msg = err_json.get("error_description", str(e))
                            except Exception:
                                err_msg = str(e)
                    else:
                        err_msg = str(e)

                    logger.exception(f"OCR processing failed: {err_msg}")
                    reason = f"OCR: {err_msg}"
                    full_traceback = traceback.format_exc()
                    self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                    self.main_page.image_skipped.emit(image_path, "OCR", err_msg)
                    self.log_skipped_image(directory, timestamp, image_path, reason, full_traceback)
                    continue
            else:
                self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                self.main_page.image_skipped.emit(image_path, "Text Blocks", "")
                self.log_skipped_image(directory, timestamp, image_path, "No text blocks detected")
                continue

            self.emit_progress(index, total_images, 3, 10, False)
            if self._is_cancelled():
                return

            # Get Translations/ Export if selected
            translator_key = settings_page.get_tool_selection('translator')
            translator = Translator(self.main_page, source_lang, target_lang)
            request_context = build_request_context(
                self.main_page, image_path, blk_list, is_llm=translator.is_llm_engine
            )
            
            # Get translation cache key for batch processing
            model_key = (
                settings_page.get_ollama_settings().get("model", "")
                if translator_key == "Ollama"
                else ""
            )
            translation_cache_key = self.cache_manager._get_translation_cache_key(
                image,
                source_lang,
                target_lang,
                translator_key,
                request_context,
                model_key,
                image_input_enabled=settings_page.get_llm_settings().get("image_input_enabled", False),
            )
            
            try:
                # Publish blocks and their layout together after this page succeeds.
                translator.translate(blk_list, image, request_context)
                # Cache the translation results for potential future use
                self.cache_manager._cache_translation_results(translation_cache_key, blk_list)
            except InterruptedError:
                return
            except Exception as e:
                # if it's a connection/network error, give a short message
                if isinstance(e, requests.exceptions.ConnectionError):
                    err_msg = QCoreApplication.translate("Messages", "Unable to connect to the server.\nPlease check your internet connection.")
                # if it's an HTTPError, try to pull the "error_description" field
                elif isinstance(e, requests.exceptions.HTTPError):
                    status_code = e.response.status_code if e.response is not None else 500
                    if status_code >= 500:
                        err_msg = Messages.get_server_error_text(status_code, context='translation')
                    else:
                        try:
                            err_json = e.response.json()
                            if "detail" in err_json and isinstance(err_json["detail"], dict):
                                err_msg = err_json["detail"].get("error_description", str(e))
                            else:
                                err_msg = err_json.get("error_description", str(e))
                        except Exception:
                            err_msg = str(e)
                else:
                    err_msg = str(e)

                logger.exception(f"Translation failed: {err_msg}")
                reason = f"Translator: {err_msg}"
                full_traceback = traceback.format_exc()
                self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                self.main_page.image_skipped.emit(image_path, "Translator", err_msg)
                self.log_skipped_image(directory, timestamp, image_path, reason, full_traceback)
                continue

            if self._is_cancelled():
                return

            entire_raw_text = get_raw_text(blk_list)
            entire_translated_text = get_raw_translation(blk_list)

            # Parse JSON strings and check if they're empty objects or invalid
            try:
                raw_text_obj = json.loads(entire_raw_text)
                translated_text_obj = json.loads(entire_translated_text)
                
                if (not raw_text_obj) or (not translated_text_obj):
                    self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                    self.main_page.image_skipped.emit(image_path, "Translator", "")
                    self.log_skipped_image(directory, timestamp, image_path, "Translator: empty JSON")
                    continue
            except json.JSONDecodeError as e:
                # Handle invalid JSON
                error_message = str(e)
                reason = f"Translator: JSONDecodeError: {error_message}"
                logger.exception(reason)
                full_traceback = traceback.format_exc()
                self.skip_save(directory, timestamp, base_name, extension, archive_bname, image)
                self.main_page.image_skipped.emit(image_path, "Translator", error_message)
                self.log_skipped_image(directory, timestamp, image_path, reason, full_traceback)
                continue

            export_settings = settings_page.get_export_settings()

            if export_settings['export_raw_text']:
                path = os.path.join(directory, f"moxzk_{timestamp}", "raw_texts", archive_bname)
                if not os.path.exists(path):
                    os.makedirs(path, exist_ok=True)
                with open(
                    os.path.join(path, os.path.splitext(os.path.basename(image_path))[0] + "_raw.json"),
                    'w',
                    encoding='UTF-8',
                ) as file:
                    file.write(entire_raw_text)

            if export_settings['export_translated_text']:
                path = os.path.join(directory, f"moxzk_{timestamp}", "translated_texts", archive_bname)
                if not os.path.exists(path):
                    os.makedirs(path, exist_ok=True)
                self._translation_exports[image_path] = os.path.join(path, os.path.splitext(os.path.basename(image_path))[0] + "_translated.json")
                with open(
                    os.path.join(path, os.path.splitext(os.path.basename(image_path))[0] + "_translated.json"),
                    'w',
                    encoding='UTF-8',
                ) as file:
                    file.write(entire_translated_text)

            self.emit_progress(index, total_images, 5, 10, False)
            if self._is_cancelled():
                return

            # Clean Image of text
            config = get_config(settings_page)
            
            # Filter blocks to only inpaint if both OCR text and Translation are non-empty
            # and the translation will actually be rendered (single-character translations
            # like an echoed "?" are skipped at render time).
            inpaint_blk_list = [
                blk for blk in blk_list
                if blk.text and blk.text.strip() and blk.translation and blk.translation.strip()
                and is_renderable_translation(blk.translation)
            ]
            
            logger.info("pre-inpaint: generating mask (inpaint_blk_list=%d blocks out of %d)", len(inpaint_blk_list), len(blk_list))
            t0 = time.time()
            mask = generate_mask(image, inpaint_blk_list)
            t1 = time.time()
            logger.info("pre-inpaint: mask generated in %.2fs (mask shape=%s)", t1 - t0, getattr(mask, 'shape', None))

            self.emit_progress(index, total_images, 7, 10, False)
            if self._is_cancelled():
                return

            inpaint_input_img = call_inpaint_image(self.inpainting, image, mask, config, blk_list=inpaint_blk_list)
            inpaint_input_img = imk.convert_scale_abs(inpaint_input_img)

            # Saving cleaned image
            patches = self.inpainting.get_inpainted_patches(mask, inpaint_input_img)

            if export_settings['export_inpainted_image']:
                path = os.path.join(directory, f"moxzk_{timestamp}", "cleaned_images", archive_bname)
                if not os.path.exists(path):
                    os.makedirs(path, exist_ok=True)
                imk.write_image(os.path.join(path, f"{base_name}_cleaned{extension}"), inpaint_input_img)

            self.emit_progress(index, total_images, 9, 10, False)
            if self._is_cancelled():
                return

            # Text Rendering
            render_settings = self.main_page.render_settings()
            upper_case = render_settings.upper_case
            outline = render_settings.outline
            set_upper_case(blk_list, upper_case)
            get_best_render_area(
                blk_list, image, inpaint_input_img, target_lang_code=trg_lng_cd
            )

            font = render_settings.font_family
            setting_font_color = QColor(render_settings.color)

            max_font_size = render_settings.max_font_size
            min_font_size = render_settings.min_font_size
            line_spacing = float(render_settings.line_spacing) 
            outline_width = float(render_settings.outline_width)
            outline_color = QColor(render_settings.outline_color) if outline else None
            bold = render_settings.bold
            italic = render_settings.italic
            underline = render_settings.underline
            alignment_id = render_settings.alignment_id
            alignment = self.main_page.button_to_alignment[alignment_id]
            direction = render_settings.direction
                
            text_items_state = []
            for blk in blk_list:
                x1, y1, block_width, block_height = blk.xywh

                translation = blk.translation
                if not is_renderable_translation(translation):
                    continue
                
                # Determine if this block should use vertical rendering
                vertical = is_vertical_block(blk, trg_lng_cd)

                block_font = font_for_block(blk, font)
                translation, font_size, rendered_width, rendered_height = pyside_word_wrap(
                    translation, 
                    block_font,
                    block_width, 
                    block_height,
                    line_spacing, 
                    outline_width, 
                    bold, 
                    italic, 
                    underline,
                    alignment, 
                    direction, 
                    max_font_size, 
                    min_font_size,
                    vertical,
                    is_no_space_lang(trg_lng_cd),
                    language_code=trg_lng_cd,
                    return_metrics=True
                )
                layout_overflow = (
                    rendered_width + 2 * outline_width > block_width
                    or rendered_height + 2 * outline_width > block_height
                )
                blk.layout_overflow = layout_overflow
                
                # Smart Color Override
                font_color = get_smart_text_color(blk.font_color, setting_font_color)

                item_y = y1
                item_width = rendered_width
                if not vertical and blk.text_class == "text_bubble":
                    item_y = y1 + max(0.0, (block_height - rendered_height) / 2.0)
                    item_width = block_width

                # Use TextItemProperties for consistent text item creation
                text_props = TextItemProperties(
                    object_id=blk.object_id or str(uuid4()),
                    text=translation,
                    font_family=block_font,
                    font_size=font_size,
                    text_color=font_color,
                    alignment=alignment,
                    line_spacing=line_spacing,
                    emotion=getattr(blk, "emotion", "normal"),
                    outline_color=outline_color,
                    outline_width=outline_width,
                    bold=bold,
                    italic=italic,
                    underline=underline,
                    position=(x1, item_y),
                    rotation=blk.angle,
                    scale=1.0,
                    transform_origin=blk.tr_origin_point,
                    width=item_width,
                    height=rendered_height,
                    direction=direction,
                    vertical=vertical,
                    layout_overflow=layout_overflow,
                    selection_outlines=[
                        OutlineInfo(0, len(translation), 
                        outline_color, 
                        outline_width, 
                        OutlineType.Full_Document)
                    ] if outline else [],
                )
                blk.object_id = text_props.object_id
                text_items_state.append(text_props.to_dict())

            self.emit_progress(index, total_images, 9, 10, False)
            if self._is_cancelled():
                return

            # Saving blocks with texts to history
            with PROJECT_STATE_LOCK:
                if self._is_cancelled():
                    return
                state = self.main_page.image_states[image_path]
                state.update(blk_list=blk_list, viewer_state={**state.get('viewer_state', {}),
                    'text_items_state': text_items_state, 'push_to_stack': True})
            self.main_page.patches_processed.emit(patches, image_path)

            # Notify UI that this page's render state is finalized.
            # This enables a deterministic refresh when the user navigates to this page
            # during processing and misses live blk_rendered events.
            self.main_page.render_state_ready.emit(image_path)

            if image_path == file_on_display:
                self.main_page.blk_list = blk_list

            from modules.translation.story_memory import update_story_memory
            update_story_memory(self.main_page, translator, image_path, blk_list)

            self.emit_progress(index, total_images, 10, 10, False)

        if not self._is_cancelled():
            self.review_memory_translations(automatic=True)

