"""On-demand Ollama OCR review for the current editor page."""

from __future__ import annotations

import imkit as imk
from PySide6 import QtCore

from app.path_materialization import ensure_path_materialized
from app.ui.commands.search_replace import ReplaceBlocksCommand, ReplaceChange
from modules.ocr.ollama_review import read_with_ollama
from modules.translation.processor import Translator
from modules.translation.project_context import build_request_context
from modules.utils.language_utils import to_canonical_language_name


class OCRReviewController(QtCore.QObject):
    def __init__(self, main):
        super().__init__(main)
        self.main = main
        self.panel = main.ocr_review_panel
        self._path = None
        self._snapshot = {}
        self._suggestions = {}
        self._changed = set()
        self._translation_busy = False
        self.panel.read_page_requested.connect(self.read_page)
        self.panel.read_selected_requested.connect(self.read_selected)
        self.panel.accept_selected_requested.connect(self.accept_selected)
        self.panel.accept_all_requested.connect(self.accept_all)
        self.panel.retranslate_requested.connect(self.translate_corrected)
        self.panel.add_missing_requested.connect(self.add_missing)
        self.panel.result_selected.connect(self.highlight)
        main.page_list.currentItemChanged.connect(self._page_changed)

    def _page_changed(self, *_args):
        self._path = None
        self._snapshot.clear()
        self._suggestions.clear()
        self._changed.clear()
        self.panel.results.clear()
        self.panel.add_missing_button.setEnabled(False)
        self.panel.status.setText(self.tr("Run a review when this page's OCR looks wrong."))

    def _current_path(self):
        index = self.main.curr_img_idx
        return self.main.image_files[index] if 0 <= index < len(self.main.image_files) else None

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
        path = self._current_path()
        if not path:
            self.panel.status.setText(self.tr("Open an image first."))
            return
        if self.main.webtoon_mode:
            self.panel.status.setText(self.tr("Switch to page view to review OCR for this image."))
            return
        image = self._original_image(path)
        if image is None:
            self.panel.status.setText(self.tr("Could not load the image."))
            return
        blocks = list(self.main.blk_list)
        if selected:
            block = self.main.curr_tblock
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
        self.panel.set_busy(True)
        self.main.right_tabs.setCurrentWidget(self.panel)

        def work():
            return read_with_ollama(image_input, request_blocks, source_lang, settings, selected_block=selected)

        def done(review):
            if self._current_path() != path:
                return
            self._path = path
            self._snapshot = snapshot
            self._suggestions = review.readings
            self._changed.clear()
            rows = [(index, old, review.readings.get(index, "")) for index, (_block, old) in snapshot.items()]
            self.panel.show_review(rows, review.unmatched)

        def failed(error):
            self.panel.status.setText(self._error_text(error))

        self.main.run_threaded(work, done, failed, lambda: self.panel.set_busy(False))

    def _change(self, indices):
        if self._path != self._current_path():
            self.panel.status.setText(self.tr("Run OCR review again for the current page."))
            return
        changes = []
        for index in indices:
            entry = self._snapshot.get(index)
            candidate = self._suggestions.get(index, "")
            if not entry or not candidate:
                continue
            block, original = entry
            if block not in self.main.blk_list or block.text != original or candidate == original:
                continue
            changes.append(ReplaceChange(
                file_path=self._path,
                xyxy=tuple(int(v) for v in block.xyxy),
                angle=float(getattr(block, "angle", 0) or 0),
                object_id=getattr(block, "object_id", ""),
                old_text=original,
                new_text=candidate,
            ))
            self._changed.add(index)
        if not changes:
            self.panel.status.setText(self.tr("No new OCR corrections to accept."))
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
        self.panel.status.setText(self.tr("Accepted {count} corrections. Translate corrected text when ready.").format(count=len(changes)))

    def accept_selected(self):
        index = self.panel.selected_index()
        if index is not None and index >= 0:
            self._change([index])

    def accept_all(self):
        self._change(list(self._snapshot))

    def highlight(self, index):
        if self._path != self._current_path():
            return
        entry = self._snapshot.get(index)
        if not entry:
            return
        rect = self.main.rect_item_ctrl.find_corresponding_rect(entry[0], 0.5)
        if rect is not None:
            self.main.image_viewer.select_rectangle(rect)
            self.main.image_viewer.centerOn(rect)

    def add_missing(self, text):
        if self._path != self._current_path():
            return
        block = self.main.layers_ctrl.add_text(text)
        if block is not None:
            index = self.main.blk_list.index(block)
            self._snapshot[index] = (block, block.text)
            self._suggestions[index] = block.text
            self._changed.add(index)
            self.panel.status.setText(self.tr("Text object added. Move it into place, then translate corrected text."))

    def translate_corrected(self):
        if self._translation_busy:
            return
        if self._path != self._current_path():
            return
        path = self._path
        blocks = self.main.blk_list
        changed = [index for index in sorted(self._changed)
                   if index < len(blocks) and self._snapshot.get(index, (None,))[0] is blocks[index]
                   and blocks[index].text == self._suggestions.get(index)]
        if not changed:
            self.panel.status.setText(self.tr("Accept an OCR correction first."))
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
        source_snapshot = {index: blocks[index].text for index in changed}
        context = build_request_context(self.main, path, blocks, is_llm=True)
        self.panel.status.setText(self.tr("Translating corrected text…"))
        self._translation_busy = True
        self.panel.retranslate_button.setEnabled(False)

        def work():
            translator = Translator(self.main, source, target)
            translator.translate(copies, image.copy(), context)
            return {index: block.translation for index, block in zip(changed, copies)}

        def done(translations):
            if self._current_path() != path:
                return
            changes = []
            for index, translation in translations.items():
                if index >= len(self.main.blk_list):
                    continue
                block = self.main.blk_list[index]
                if block.text != source_snapshot[index] or block.translation == translation:
                    continue
                changes.append(ReplaceChange(
                    file_path=path, xyxy=tuple(int(v) for v in block.xyxy),
                    angle=float(getattr(block, "angle", 0) or 0),
                    object_id=getattr(block, "object_id", ""),
                    old_text=block.translation, new_text=translation,
                ))
                self._changed.discard(index)
            if changes:
                command = ReplaceBlocksCommand(
                    self.main.search_ctrl, in_target=True, changes=changes,
                    text=self.tr("Translate corrected OCR"),
                )
                stack = self.main.undo_stacks.get(path)
                if stack is not None:
                    stack.push(command)
                else:
                    command.redo()
            self.panel.status.setText(self.tr("Updated {count} translations.").format(count=len(changes)))

        def finished():
            self._translation_busy = False
            self.panel.retranslate_button.setEnabled(True)

        self.main.run_threaded(
            work, done,
            lambda error: self.panel.status.setText(self._error_text(error)),
            finished,
        )
