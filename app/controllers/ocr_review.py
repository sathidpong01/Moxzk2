"""On-demand Ollama OCR review for the current editor page."""

from __future__ import annotations

from uuid import uuid4
from dataclasses import replace
import logging

import imkit as imk
from PySide6 import QtCore

from app.path_materialization import ensure_path_materialized
from app.ui.commands.search_replace import ReplaceBlocksCommand, ReplaceChange
from modules.ocr.ollama_review import MissingText, detect_missing_boxes, read_with_ollama, same_ocr_text
from modules.translation.processor import Translator
from modules.translation.project_context import build_request_context
from modules.utils.document_state import capture_page_target, page_target_is_current
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.translator_utils import is_renderable_translation
from modules.utils.workflow_state import needs_translation, translation_input


class OCRReviewController(QtCore.QObject):
    def __init__(self, main):
        super().__init__(main)
        self.main = main
        self.panel = main.ocr_review_panel
        self._path = None
        self._target = None
        self._review_request = 0
        self._snapshot = {}
        self._suggestions = {}
        self._missing = {}
        self._selected = None
        self._translation_busy = False
        self._reading = False
        self.panel.read_page_requested.connect(self.read_page)
        self.panel.read_selected_requested.connect(self.read_selected)
        self.panel.accept_selected_requested.connect(self.accept_selected)
        self.panel.accept_all_requested.connect(self.accept_all)
        self.panel.retranslate_requested.connect(self.translate_corrected)
        self.panel.add_missing_requested.connect(self.add_missing)
        self.panel.restore_selected_requested.connect(self.restore_selected)
        self.panel.result_selected.connect(self.highlight)
        main.page_list.currentItemChanged.connect(self._page_changed)
        main.inspector_stack.currentChanged.connect(self._refresh_highlights)
        main.undo_group.indexChanged.connect(self._update_restore_action)
        main.undo_group.indexChanged.connect(self._refresh_highlights)

    def _page_changed(self, *_args):
        self._path = None
        self._target = None
        self._review_request += 1
        self._snapshot.clear()
        self._suggestions.clear()
        self._missing.clear()
        self._selected = None
        self.main.image_viewer.set_ocr_review_regions({})
        self.panel.results.clear()
        self.panel.location_hint.setText(self.panel.tr("Click a row to locate it on the image."))
        self.panel.add_missing_button.setEnabled(False)
        self.panel.status.setText(self.tr("Run a review when this page's OCR looks wrong."))

    def reset_document(self):
        self._reading = False
        self._translation_busy = False
        self._page_changed()

    def _current_path(self):
        index = self.main.curr_img_idx
        return self.main.image_files[index] if 0 <= index < len(self.main.image_files) else None

    def _review_current(self):
        return self._path == self._current_path() and page_target_is_current(self.main, self._target)

    @staticmethod
    def _error_text(error):
        # GenericWorker sends (exception type, exception, traceback).
        if isinstance(error, tuple) and len(error) >= 2:
            error = error[1]
        return str(error)

    def _original_image(self, path):
        try:
            ensure_path_materialized(path)
            return imk.read_image(path)
        except Exception:
            return None

    def read_page(self):
        self._read(selected=False)

    def read_selected(self):
        self._read(selected=True)

    def _read(self, *, selected: bool):
        if self._reading or self._translation_busy or not self.main.loading.isHidden():
            self.panel.status.setText(self.tr("An operation is running."))
            return
        path = self._current_path()
        if not path:
            self.panel.status.setText(self.tr("Open an image first."))
            return
        image = self._original_image(path)
        if image is None:
            self.panel.status.setText(self.tr("Could not load the image."))
            return
        blocks = list(self.main.blk_list)
        if selected:
            entry = self._snapshot.get(self.panel.selected_index()) if self._review_current() else None
            block = entry[0] if entry else self.main.curr_tblock
            if block not in blocks:
                self.panel.status.setText(self.tr("Select a text block first."))
                return
            indices = [blocks.index(block)]
        else:
            indices = list(range(len(blocks)))
        if selected:
            x1, y1, x2, y2 = (int(v) for v in blocks[indices[0]].xyxy)
            pad = max(20, int(max(x2 - x1, y2 - y1) * 0.35))
            left, top = max(0, x1 - pad), max(0, y1 - pad)
            right, bottom = min(image.shape[1], x2 + pad), min(image.shape[0], y2 + pad)
            if right <= left or bottom <= top:
                self.panel.status.setText(self.tr("The selected text block is outside the image."))
                return
            image_input = image[top:bottom, left:right].copy()
        else:
            left = top = 0
            image_input = image.copy()
        target = capture_page_target(self.main, path)
        self._review_request += 1
        request_id = self._review_request
        snapshot = {
            index: (block, str(block.text or "")) for index, block in enumerate(blocks) if index in indices
        }
        request_blocks = [
            (index, tuple(int(v) - (left if axis % 2 == 0 else top)
                          for axis, v in enumerate(block.xyxy)), old_text)
            for index, (block, old_text) in snapshot.items()
        ]
        source_lang = self.main.image_states.get(path, {}).get("source_lang") or to_canonical_language_name(
            self.main.s_combo.currentText(), self.main.lang_mapping
        )
        settings = dict(self.main.settings_page.get_ollama_settings())
        self.panel.provider.setText(self.tr("OCR: Ollama / {model}\nTranslation: {provider}").format(
            model=settings.get("model") or self.tr("No model selected"),
            provider=self.main.settings_page.get_tool_selection("translator")))
        gpu_enabled = self.main.settings_page.is_gpu_enabled()
        self.panel.set_busy(True)
        self._reading = True
        self.refresh_actions()
        self.main.workflow_state_changed.emit()
        self.main.inspector_stack.setCurrentWidget(self.panel)

        def work():
            missing_boxes = []
            detection_warning = None
            if not selected:
                try:
                    missing_boxes = detect_missing_boxes(
                        image_input, [coords for _, coords, _ in request_blocks], gpu_enabled=gpu_enabled)
                except Exception as exc:
                    logging.getLogger(__name__).warning("OCR review location detection failed (%s)", type(exc).__name__)
                    detection_warning = "Text location detection failed. Readings are still available without missing-text positions."
            review = read_with_ollama(image_input, request_blocks, source_lang, settings,
                                      selected_block=selected, missing_boxes=missing_boxes)
            if detection_warning:
                review = replace(review, warnings=(*review.warnings, detection_warning))
            return review

        def done(review):
            if self._current_path() != path or request_id != self._review_request or not page_target_is_current(self.main, target):
                return
            self._path = path
            self._target = target
            self._snapshot = snapshot
            self._suggestions = review.readings
            missing_texts = [MissingText(
                missing.text,
                tuple(v + (left if axis % 2 == 0 else top) for axis, v in enumerate(missing.box_xyxy))
                if missing.box_xyxy is not None else None,
            ) for missing in review.unmatched]
            self._missing = {-number: missing for number, missing in enumerate(missing_texts, 1)}
            self._selected = None
            rows = [(index, old, review.readings.get(index)) for index, (_block, old) in snapshot.items()]
            self.panel.show_review(rows, missing_texts)
            if review.warnings:
                self.panel.status.setText(self.panel.status.text() + "\n" + "\n".join(self.tr(w) for w in review.warnings))
            self._refresh_highlights()

        def failed(error):
            if request_id == self._review_request:
                self.panel.status.setText(self.tr(self._error_text(error)))

        def finished():
            self._reading = False
            self.panel.set_busy(False)
            self.refresh_actions()
            self.main.workflow_state_changed.emit()
        self.main.run_threaded(work, done, failed, finished)

    def _change(self, indices):
        if not self._review_current():
            self.panel.status.setText(self.tr("Run OCR review again for the current page."))
            return
        changes = []
        already_matches = False
        source_changed = False
        for index in indices:
            entry = self._snapshot.get(index)
            candidate = self._suggestions.get(index, "")
            if not entry or not candidate:
                continue
            block, original = entry
            if block not in self.main.blk_list:
                continue
            if same_ocr_text(block.text, candidate):
                already_matches = True
                continue
            if not same_ocr_text(block.text, original):
                source_changed = True
                continue
            changes.append(ReplaceChange(
                file_path=self._path,
                xyxy=tuple(int(v) for v in block.xyxy),
                angle=float(getattr(block, "angle", 0) or 0),
                object_id=getattr(block, "object_id", ""),
                old_text=block.text,
                new_text=candidate,
            ))
        if not changes:
            self._refresh_highlights()
            unread = any(index in self._snapshot and not self._snapshot[index][0].text.strip()
                         and not self._suggestions.get(index) for index in indices)
            self.panel.status.setText(self.tr("Source text changed since this review. Check selected text again before accepting.") if source_changed
                                      else self.tr("The current text already matches the Ollama reading.") if already_matches
                                      else self.tr("No reading returned. Check selected text with Ollama again.") if unread
                                      else self.tr("No new OCR corrections to accept."))
            return
        command = ReplaceBlocksCommand(
            self.main.search_ctrl, in_target=False, changes=changes,
            text=self.tr("Accept Ollama OCR reading"),
        )
        stack = self.main.undo_stacks.get(self._path)
        if stack is not None:
            stack.push(command)
        else:
            command.redo()
        self._refresh_highlights()
        self.panel.status.setText(self.tr("Accepted {count} corrections. Translate corrected text when ready.").format(count=len(changes)))

    def accept_selected(self):
        index = self.panel.selected_index()
        if index is not None and index >= 0:
            self._change([index])

    def accept_all(self):
        self._change(list(self._snapshot))

    def _region(self, index):
        if index is None:
            return None
        entry = self._snapshot.get(index)
        if entry and entry[0] in self.main.blk_list:
            x1, y1, x2, y2 = entry[0].xyxy
        elif index in self._missing and self._missing[index].box_xyxy is not None:
            x1, y1, x2, y2 = self._missing[index].box_xyxy
        else:
            return None
        return QtCore.QRectF(float(x1), float(y1), float(x2 - x1), float(y2 - y1))

    def _refresh_highlights(self, *_args):
        regions = {}
        if self._review_current():
            self.panel.update_current_texts({
                index: (block.text, original, self._suggestions.get(index))
                for index, (block, original) in self._snapshot.items() if block in self.main.blk_list})
        if self._review_current() and self.main.inspector_stack.currentWidget() is self.panel:
            indices = {index for index, (block, _old) in self._snapshot.items()
                       if block in self.main.blk_list and self._suggestions.get(index)
                       and not same_ocr_text(self._suggestions[index], block.text)}
            indices.update(self._missing)
            if self._selected is not None:
                indices.add(self._selected)
            for index in indices:
                region = self._region(index)
                if region is not None:
                    regions[index] = region
        self.main.image_viewer.set_ocr_review_regions(regions, self._selected)
        self.refresh_actions()

    def highlight(self, index):
        if not self._review_current():
            return
        self._selected = index
        self._refresh_highlights()
        region = self._region(index)
        if region is None:
            if index in self._missing:
                self.panel.status.setText(self.tr("No position found. Locate this text on the original image."))
                self.panel.location_hint.setText(self.tr(
                    "Ollama returned text without a position. It may repeat existing text. No box can be highlighted; add it manually only if it is missing."))
            return
        self.panel.location_hint.setText(self.panel.tr("Click a row to locate it on the image."))
        entry = self._snapshot.get(index)
        if entry:
            rect = self.main.rect_item_ctrl.find_corresponding_rect(entry[0], 0.5)
            if rect is not None:
                self.main.image_viewer.select_rectangle(rect)
        self.main.image_viewer.ensureVisible(region, 40, 40)
        self.panel.status.setText(self.tr("Highlighted on image. Review before accepting."))
        self._update_restore_action()
        if entry and entry[0] in self.main.text_ctrl.unrendered_blocks():
            self.panel.status.setText(self.tr("This OCR block has no translation box on the image."))

    def _update_restore_action(self, *_args):
        index = self.panel.selected_index()
        if index is None or index < 0:
            return
        entry = self._snapshot.get(index)
        missing = (self._review_current()
                   and entry is not None and entry[0] in self.main.text_ctrl.unrendered_blocks())
        has_translation = entry is not None and is_renderable_translation(entry[0].translation)
        target = self.main.image_states.get(self._current_path(), {}).get("target_lang", "Thai")
        has_translation = has_translation and not needs_translation(entry[0], target)
        self.panel.add_missing_button.setText(self.tr("Create missing translation box") if has_translation
                                              else self.tr("Translate and create box"))
        if entry and not entry[0].text.strip() and not has_translation:
            self.panel.add_missing_button.setText(self.tr("Check selected text"))
        self.panel.add_missing_button.setEnabled(missing and not self._translation_busy)
        self.panel.add_missing_button.setVisible(bool(missing))

    def _pending_indices(self):
        path = self._current_path()
        target = self.main.image_states.get(path, {}).get("target_lang") or to_canonical_language_name(
            self.main.t_combo.currentText(), self.main.lang_mapping)
        return [index for index, block in enumerate(self.main.blk_list)
                if needs_translation(block, target)
                and (not self._review_current() or not self._suggestions.get(index)
                     or same_ocr_text(block.text, self._suggestions[index]))]

    def refresh_actions(self):
        busy = self._reading or self._translation_busy or not self.main.loading.isHidden()
        has_page = self._current_path() is not None
        selected = self.panel.selected_index()
        valid = self._review_current()
        differences = {index for index, (block, original) in self._snapshot.items()
                       if valid and block in self.main.blk_list and self._suggestions.get(index)
                       and same_ocr_text(block.text, original)
                       and not same_ocr_text(block.text, self._suggestions[index])}
        pending = self._pending_indices() if has_page else []
        self.panel.read_page_button.setEnabled(has_page and not busy)
        self.panel.read_selected_button.setEnabled(has_page and not busy and (
            (valid and selected in self._snapshot) or self.main.curr_tblock in self.main.blk_list))
        self.panel.accept_selected_button.setEnabled(not busy and selected in differences)
        self.panel.accept_selected_button.setToolTip(self.tr("The current text already matches the Ollama reading.")
            if valid and selected in self._snapshot and self._suggestions.get(selected)
            and same_ocr_text(self._snapshot[selected][0].text, self._suggestions[selected])
            else self.tr("Review before accepting."))
        self.panel.accept_all_button.setEnabled(not busy and bool(differences))
        self.panel.accept_all_button.setText(self.tr("Accept differences in this page ({count})").format(count=len(differences)))
        self.panel.retranslate_button.setEnabled(not busy and bool(pending))
        self.panel.retranslate_button.setText(self.tr("Translate pending text ({count})").format(count=len(pending)))
        self.panel.retranslate_button.setToolTip(self.tr("Translate pending source text: {count}").format(count=len(pending)))
        if not pending:
            self.panel.retranslate_button.setToolTip(self.tr("Accept an OCR correction first.") if differences
                else self.tr("No accepted source text is waiting for translation."))
        self._update_restore_action()
        if busy:
            self.panel.add_missing_button.setEnabled(False)

    def _restore_boxes(self, blocks):
        self.main.image_ctrl.save_current_image_state()
        self.main.manual_workflow_ctrl.restore_missing_text(blocks)
        self._update_restore_action()

    def restore_selected(self):
        if not self._review_current() or self._translation_busy:
            return
        index = self.panel.selected_index()
        entry = self._snapshot.get(index)
        if entry is None or entry[0] not in self.main.text_ctrl.unrendered_blocks():
            return
        block = entry[0]
        if not block.text.strip() and not is_renderable_translation(block.translation):
            self.read_selected()
            return
        target = self.main.image_states.get(self._current_path(), {}).get("target_lang", "Thai")
        if is_renderable_translation(block.translation) and not needs_translation(block, target):
            self._restore_boxes([block])
            self.panel.status.setText(self.tr("Created a box from the saved translation. Source text is unchanged."))
        else:
            self.translate_corrected([index])

    def add_missing(self, text):
        if not self._review_current():
            return
        block = self.main.layers_ctrl.add_text(text)
        if block is not None:
            index = self.main.blk_list.index(block)
            self._snapshot[index] = (block, block.text)
            self._suggestions[index] = block.text
            self.panel.status.setText(self.tr("Text object added. Move it into place, then translate corrected text."))
            self.refresh_actions()

    def translate_corrected(self, indices=None):
        if self._translation_busy or self._reading or not self.main.loading.isHidden():
            return
        path = self._current_path()
        if path is None:
            return
        blocks = self.main.blk_list
        target = self.main.image_states.get(path, {}).get("target_lang") or to_canonical_language_name(
            self.main.t_combo.currentText(), self.main.lang_mapping)
        pending = self._pending_indices()
        changed = pending if indices is None else [index for index in indices
                   if 0 <= index < len(blocks) and needs_translation(blocks[index], target)]
        if not changed:
            self.panel.status.setText(self.tr("No accepted source text is waiting for translation."))
            return
        image = self._original_image(path)
        if image is None:
            self.panel.status.setText(self.tr("Could not load the image."))
            return
        source = self.main.image_states.get(path, {}).get("source_lang") or to_canonical_language_name(
            self.main.s_combo.currentText(), self.main.lang_mapping
        )
        target = self.main.image_states.get(path, {}).get("target_lang") or to_canonical_language_name(
            self.main.t_combo.currentText(), self.main.lang_mapping
        )
        copies = [blocks[index].deep_copy() for index in changed]
        original_blocks = {index: blocks[index] for index in changed}
        source_snapshot = {index: blocks[index].text for index in changed}
        translation_target = capture_page_target(self.main, path, content=True)
        context = build_request_context(self.main, path, blocks, is_llm=True)
        self.panel.status.setText(self.tr("Translating corrected text…"))
        self._translation_busy = True
        self.main.workflow_state_changed.emit()
        self.panel.retranslate_button.setEnabled(False)
        self.panel.add_missing_button.setEnabled(False)

        def work():
            translator = Translator(self.main, source, target)
            translator.translate(copies, image.copy(), context)
            return {index: block.translation for index, block in zip(changed, copies)}

        def done(translations):
            if self._current_path() != path or not page_target_is_current(self.main, translation_target):
                return
            changes = []
            translated_blocks = []
            for index, translation in translations.items():
                if index >= len(self.main.blk_list):
                    continue
                block = self.main.blk_list[index]
                if (original_blocks[index] is not block
                        or block.text != source_snapshot[index] or not is_renderable_translation(translation)):
                    continue
                translated_blocks.append(block)
                if block.translation == translation and block.translation_input == translation_input(block, target):
                    continue
                # A missing legacy layer needs an identity before replacing its translation.
                if block in self.main.text_ctrl.unrendered_blocks():
                    block.object_id = getattr(block, "object_id", "") or uuid4().hex
                changes.append(ReplaceChange(
                    file_path=path, xyxy=tuple(int(v) for v in block.xyxy),
                    angle=float(getattr(block, "angle", 0) or 0),
                    object_id=getattr(block, "object_id", ""),
                    old_text=block.translation, new_text=translation,
                    old_metadata={"translation_input": block.translation_input,
                                  "story_generated_translation": block.story_generated_translation,
                                  "story_previous_translation": block.story_previous_translation},
                    new_metadata={"translation_input": translation_input(block, target),
                                  "story_generated_translation": translation},
                ))
            stack = self.main.undo_stacks.get(path)
            if stack is not None:
                stack.beginMacro(self.tr("Translate corrected OCR"))
            try:
                if changes:
                    command = ReplaceBlocksCommand(
                        self.main.search_ctrl, in_target=True, changes=changes,
                        text=self.tr("Translate corrected OCR"),
                    )
                    if stack is not None:
                        stack.push(command)
                    else:
                        command.redo()
                self._restore_boxes(translated_blocks)
            finally:
                if stack is not None:
                    stack.endMacro()
            self.panel.status.setText(self.tr("Updated {count} translations.").format(count=len(changes))
                if translated_blocks else self.tr("No translations were applied. Pending source text was kept."))

        def finished():
            self._translation_busy = False
            self.refresh_actions()
            self._update_restore_action()
            self.main.workflow_state_changed.emit()

        self.main.run_threaded(
            work, done,
            lambda error: self.panel.status.setText(self._error_text(error)),
            finished,
        )
