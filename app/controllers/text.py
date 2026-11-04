from __future__ import annotations

import os
import copy
import math
import numpy as np
from typing import TYPE_CHECKING

from PySide6 import QtCore
from PySide6.QtGui import QColor, QTextCursor

from app.ui.commands.textformat import TextFormatCommand, TextRotationCommand, TextGeometryCommand
from app.ui.commands.box import AddTextItemCommand, ResizeBlocksCommand
from app.ui.commands.text_edit import TextEditCommand
from app.ui.canvas.text_item import TextBlockItem
from app.ui.canvas.text.text_item_properties import TextItemProperties

from modules.utils.textblock import TextBlock
from modules.utils.document_state import capture_page_target, page_target_is_current
from modules.rendering.render import TextRenderingSettings, manual_wrap, is_vertical_block, pyside_word_wrap
from modules.utils.pipeline_config import font_selected
from modules.utils.language_utils import get_language_code, get_layout_direction, is_no_space_lang
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.image_utils import get_smart_text_color
from modules.utils.common_utils import is_close
from modules.utils.translator_utils import set_upper_case, is_renderable_translation
from modules.rendering.emotion_fonts import EMOTIONS, automatic_fonts_enabled, font_for_block, normalize_emotion
from types import SimpleNamespace

if TYPE_CHECKING:
    from controller import Moxzk


from modules.utils.textblock_matching import find_text_block_for_rendered_item


def apply_text_delta_to_document(doc, new_text: str) -> bool:
    old_text = doc.toPlainText()
    new_text = new_text.replace("\r\n", "\n").replace("\r", "\n").replace("\u2029", "\n")
    if old_text == new_text:
        return False
    prefix = 0
    while prefix < min(len(old_text), len(new_text)) and old_text[prefix] == new_text[prefix]:
        prefix += 1
    suffix = 0
    while (suffix < min(len(old_text) - prefix, len(new_text) - prefix)
           and old_text[-suffix - 1] == new_text[-suffix - 1]):
        suffix += 1
    old_end, new_end = len(old_text) - suffix, len(new_text) - suffix
    # QTextCursor offsets count UTF-16 code units, unlike Python string indexes.
    start = len(old_text[:prefix].encode("utf-16-le")) // 2
    end = len(old_text[:old_end].encode("utf-16-le")) // 2
    cursor = QTextCursor(doc)
    cursor.setPosition(start)
    if prefix < len(old_text):
        cursor.movePosition(QTextCursor.NextCharacter, QTextCursor.KeepAnchor)
    insert_format = cursor.charFormat()
    cursor.beginEditBlock()
    cursor.setPosition(start)
    cursor.setPosition(end, QTextCursor.KeepAnchor)
    cursor.insertText(new_text[prefix:new_end], insert_format)
    cursor.endEditBlock()
    return True


class TextController:
    def __init__(self, main: Moxzk):
        self.main = main
        self.main.image_viewer.text_group_moved.connect(self._on_group_moved)

        # List of widgets to block signals for during manual rendering
        self.widgets_to_block = [
            self.main.font_dropdown,
            self.main.font_size_dropdown,
            self.main.line_spacing_spinbox,
            self.main.block_font_color_button,
            self.main.outline_font_color_button,
            self.main.outline_width_dropdown,
            self.main.outline_checkbox
        ]
        self._text_change_timer = QtCore.QTimer(self.main)
        self._text_change_timer.setSingleShot(True)
        self._text_change_timer.setInterval(400)
        self._text_change_timer.timeout.connect(self._commit_pending_text_command)
        self._pending_text_command = None
        self._last_item_text = {}
        self._last_item_html = {}
        self._suspend_text_command = False
        self._is_updating_from_edit = False
        self._render_macro_stack = None
        self._correction_baselines = {}
        self.main.settings_page.ui.text_rendering_page.emotion_fonts_checkbox.toggled.connect(
            self._update_font_auto_button
        )

    def connect_text_item_signals(self, text_item: TextBlockItem, force_reconnect: bool = False):
        if getattr(text_item, "_ct_signals_connected", False) and not force_reconnect:
            return

        if force_reconnect:
            try:
                text_item.rotationChanged.disconnect(self.sync_rotation_control)
            except (TypeError, RuntimeError):
                pass
            try:
                text_item.item_selected.disconnect(self.on_text_item_selected)
            except (TypeError, RuntimeError):
                pass
            try:
                text_item.item_deselected.disconnect(self.on_text_item_deselected)
            except (TypeError, RuntimeError):
                pass
            if hasattr(text_item, "_ct_text_changed_slot"):
                try:
                    text_item.text_changed.disconnect(text_item._ct_text_changed_slot)
                except (TypeError, RuntimeError):
                    pass
            try:
                text_item.text_highlighted.disconnect(self.set_values_from_highlight)
            except (TypeError, RuntimeError):
                pass
            try:
                text_item.change_undo.disconnect(self.main.rect_item_ctrl.rect_change_undo)
            except (TypeError, RuntimeError):
                pass
            try:
                text_item.retranslate_requested.disconnect(self.retranslate_text_item)
            except (TypeError, RuntimeError):
                pass

        if not hasattr(text_item, "_ct_text_changed_slot"):
            text_item._ct_text_changed_slot = (
                lambda text, ti=text_item: self.update_text_block_from_item(ti, text)
            )

        text_item.rotationChanged.connect(self.sync_rotation_control)
        text_item.item_selected.connect(self.on_text_item_selected)
        text_item.item_deselected.connect(self.on_text_item_deselected)
        text_item.text_changed.connect(text_item._ct_text_changed_slot)
        text_item.text_highlighted.connect(self.set_values_from_highlight)
        text_item.change_undo.connect(self.main.rect_item_ctrl.rect_change_undo)
        text_item.retranslate_requested.connect(self.retranslate_text_item)
        self._last_item_text[text_item] = text_item.toPlainText()
        self._last_item_html[text_item] = text_item.document().toHtml()
        text_item._ct_signals_connected = True
        block = self._find_text_block_for_item(text_item)
        if text_item.layout_target_size is None:
            height = float(block.xywh[3]) if block is not None else text_item.boundingRect().height()
            width = float(block.xywh[2]) if block is not None else text_item.boundingRect().width()
            text_item.layout_target_size = (width, height)
        text_item.refresh_layout_overflow()

    def retranslate_text_item(self, text_item: TextBlockItem) -> None:
        self.on_text_item_selected(text_item)
        if self.main.curr_tblock is not None:
            self.main.translate_image(True, True, suggest_alternatives=True)

    def selected_correction(self):
        item = self.main.curr_tblock_item
        if item is None or item not in self.main.image_viewer.text_items:
            return None
        block = self._find_text_block_for_item(item)
        if block is None or not str(block.text).strip():
            return None
        before = getattr(block, "story_generated_translation", None)
        if before is None:
            baseline = getattr(self, "_correction_baselines", {}).get(item.object_id)
            if baseline is None or baseline[0] != str(block.text):
                return None
            before = baseline[1]
        after = item.toPlainText()
        if not str(before).strip() or not after.strip() or "".join(str(before).split()) == "".join(after.split()):
            return None
        return item.object_id, str(block.text), str(before), after

    def _refresh_correction_action(self):
        controller = getattr(self.main, "translation_rule_ctrl", None)
        if controller is not None:
            controller.refresh()

    def clear_text_edits(self):
        self.main.curr_tblock = None
        self.main.curr_tblock_item = None
        self.main.rotation_spinbox.setEnabled(False)
        self.main.s_text_edit.clear()
        self.main.t_text_edit.clear()
        self.show_mixed_controls()
        self._refresh_correction_action()

    def on_blk_rendered(self, text: str, font_size: int, blk: TextBlock, image_path: str):
        if self.main.curr_img_idx < 0 or self.main.curr_img_idx >= len(self.main.image_files):
            return
        current_file = self.main.image_files[self.main.curr_img_idx]
        if os.path.normcase(current_file) != os.path.normcase(image_path):
            return

        if not self.main.image_viewer.hasPhoto():
            print("No main image to add to.")
            return

        target_lang = self.main.lang_mapping.get(self.main.t_combo.currentText(), None)
        trg_lng_cd = get_language_code(target_lang)

        render_settings = self.render_settings()
        font_family = font_for_block(blk, render_settings.font_family)
        text_color_str = render_settings.color
        text_color = QColor(text_color_str)

        # Smart Color Override
        text_color = get_smart_text_color(blk.font_color, text_color)

        id = render_settings.alignment_id
        alignment = self.main.button_to_alignment[id]
        line_spacing = float(render_settings.line_spacing)
        outline_color_str = render_settings.outline_color
        outline_color = QColor(outline_color_str) if self.main.outline_checkbox.isChecked() else None
        outline_width = float(render_settings.outline_width)
        bold = render_settings.bold
        italic = render_settings.italic
        underline = render_settings.underline
        direction = render_settings.direction
        vertical = is_vertical_block(blk, trg_lng_cd)

        properties = TextItemProperties(
            text=text,
            font_family=font_family,
            font_size=font_size,
            text_color=text_color,
            alignment=alignment,
            line_spacing=line_spacing,
            emotion=getattr(blk, "emotion", "normal"),
            outline_color=outline_color,
            outline_width=outline_width,
            bold=bold,
            italic=italic,
            underline=underline,
            direction=direction,
            position=(blk.xyxy[0], blk.xyxy[1]),
            rotation=blk.angle,
            vertical=vertical,
            layout_overflow=bool(getattr(blk, "layout_overflow", False)),
            layout_target_size=(float(blk.xywh[2]), float(blk.xywh[3])),
        )
        
        text_item = self.main.image_viewer.add_text_item(properties)
        text_item.set_plain_text(text)

        # Update or append the block in the main controller's blk_list
        existing_idx = next(
            (
                i for i, b in enumerate(self.main.blk_list)
                if is_close(b.xyxy[0], blk.xyxy[0], 5) and is_close(b.xyxy[1], blk.xyxy[1], 5)
                and is_close(b.angle, blk.angle, 1)
            ),
            None
        )
        if existing_idx is not None:
            self.main.blk_list[existing_idx] = blk
        else:
            self.main.blk_list.append(blk)

        command = AddTextItemCommand(self.main, text_item)
        self.main.push_command(command)

    def on_text_item_selected(self, text_item: TextBlockItem):
        self._commit_pending_text_command()
        self.main.curr_tblock_item = text_item
        self._last_item_text[text_item] = text_item.toPlainText()
        self._last_item_html[text_item] = text_item.document().toHtml()

        self.main.curr_tblock = self._find_text_block_for_item(text_item)

        # Update both s_text_edit and t_text_edit
        if self.main.curr_tblock:
            self.main.s_text_edit.blockSignals(True)
            self.main.s_text_edit.setPlainText(self.main.curr_tblock.text)
            self.main.s_text_edit.blockSignals(False)

        self.main.t_text_edit.blockSignals(True)
        self.main.t_text_edit.setPlainText(text_item.toPlainText())
        self.main.t_text_edit.blockSignals(False)

        self.set_values_for_blk_item(text_item)
        self._update_font_auto_button()
        self._refresh_correction_action()

    def on_text_item_deselected(self):
        self._commit_pending_text_command()
        selected_items = self.main.image_viewer.get_selected_text_items()
        if selected_items:
            if self.main.curr_tblock_item not in selected_items:
                self.on_text_item_selected(selected_items[-1])
            return
        self.clear_text_edits()
        blocker = QtCore.QSignalBlocker(self.main.font_dropdown)
        self.main.font_dropdown.setCurrentText(getattr(self.main, "default_font_family", ""))
        del blocker
        self.main.emotion_fonts_status.setText(self.main.tr("รูปแบบ: บทพูดปกติ"))
        self._update_font_auto_button()

    def _update_font_auto_button(self, _checked=None):
        items = self._selected_text_items()
        self.main.font_auto_button.setEnabled(
            automatic_fonts_enabled() and any(getattr(item, "font_manual", False) for item in items)
        )

    def _selected_text_items(self) -> list[TextBlockItem]:
        selected_items = self.main.image_viewer.get_selected_text_items()
        if selected_items:
            return selected_items
        return [self.main.curr_tblock_item] if self.main.curr_tblock_item else []

    def _apply_format_to_selected(self, macro_name: str, apply_fn):
        bar = getattr(self.main, "floating_text_toolbar", None)
        if bar is not None and bar.interacting:
            if not self.restore_format_target(bar.context):
                bar.interacting = False
                bar.sync()
                return
            bar.interacting = False
        items = self._selected_text_items()
        stack = self.main.undo_group.activeStack()
        if not items or stack is None:
            return
        paths, index = self.main.image_files, self.main.curr_img_idx
        if (0 <= index < len(paths)
                and self.main.undo_stacks.get(paths[index]) is not stack):
            return
        self._commit_pending_text_command()
        cursor_range = None
        if len(items) == 1 and items[0].textCursor().hasSelection():
            cursor = items[0].textCursor()
            cursor_range = (cursor.anchor(), cursor.position())

        commands = []
        for item in items:
            command = TextFormatCommand(self.main.image_viewer, item)
            if len(items) > 1:
                cursor = item.textCursor()
                cursor.clearSelection()
                item.setTextCursor(cursor)
            apply_fn(item)
            command.finalize_new_state()
            if command.old_item_prp != command.new_item_prp:
                commands.append(command)

        if len(commands) > 1:
            stack.beginMacro(macro_name)
        try:
            for command in commands:
                stack.push(command)
        finally:
            if len(commands) > 1:
                stack.endMacro()

        if cursor_range is not None:
            cursor = items[0].textCursor()
            cursor.setPosition(cursor_range[0])
            cursor.setPosition(cursor_range[1], QTextCursor.KeepAnchor)
            items[0].setTextCursor(cursor)

        if self.main.curr_tblock_item in items:
            self.set_values_for_blk_item(self.main.curr_tblock_item)

    def refresh_format_controls(self):
        items = self._selected_text_items()
        bar = getattr(self.main, "floating_text_toolbar", None)
        context = bar.context if bar is not None else None
        if (context is not None and context["cursor"] is not None and len(items) == 1
                and items[0].object_id in context["objects"]
                and page_target_is_current(self.main, context["page"])
                and items[0].toPlainText() == context.get("text")):
            cursor = items[0].textCursor()
            cursor.setPosition(context["cursor"][0])
            cursor.setPosition(context["cursor"][1], QTextCursor.KeepAnchor)
            items[0].setTextCursor(cursor)
        if items and items[0] in self.main.image_viewer.text_items:
            self.set_values_for_blk_item(self.main.curr_tblock_item if self.main.curr_tblock_item in items else items[0])
        else:
            self.show_mixed_controls()
        bar = getattr(self.main, "floating_text_toolbar", None)
        if bar is not None:
            bar.schedule()

    def capture_format_target(self):
        paths, index = self.main.image_files, self.main.curr_img_idx
        path = paths[index] if 0 <= index < len(paths) else None
        items = self._selected_text_items()
        cursor = items[0].textCursor() if len(items) == 1 else None
        return {
            "path": path, "page": capture_page_target(self.main, path),
            "generation": getattr(self.main, "_project_generation", 0),
            "objects": tuple(sorted(item.object_id for item in items)),
            "revisions": {item.object_id: item.document().revision() for item in items},
            "cursor": (cursor.anchor(), cursor.position()) if cursor is not None else None,
            "text": items[0].toPlainText() if len(items) == 1 else None,
        }

    def format_target_is_current(self, target):
        if target is None or target["generation"] != getattr(self.main, "_project_generation", 0):
            return False
        paths, index = self.main.image_files, self.main.curr_img_idx
        path = paths[index] if 0 <= index < len(paths) else None
        items = self._selected_text_items()
        return (path == target["path"]
                and (path is None or page_target_is_current(self.main, target["page"]))
                and tuple(sorted(item.object_id for item in items)) == target["objects"]
                and all(item.document().revision() == target["revisions"].get(item.object_id) for item in items))

    def restore_format_target(self, target):
        if not self.format_target_is_current(target):
            return False
        items = self._selected_text_items()
        if len(items) == 1 and target["cursor"] is not None:
            cursor = items[0].textCursor()
            cursor.setPosition(target["cursor"][0])
            cursor.setPosition(target["cursor"][1], QTextCursor.KeepAnchor)
            items[0].setTextCursor(cursor)
        return True

    def format_state(self):
        items = self._selected_text_items()
        names = ("font_family", "font_size", "text_color", "bold", "italic", "underline", "alignment",
                 "line_spacing", "outline", "outline_color", "outline_width", "rotation")
        if not items:
            return {name: None for name in names}
        if len(items) == 1 and items[0].textCursor().hasSelection():
            state = {name: items[0].rotation() if name == "rotation" else getattr(items[0], name) for name in names}
            state.update(items[0].get_selected_text_properties(items[0].textCursor()))
            for name in ("text_color", "outline_color"):
                if isinstance(state.get(name), str):
                    state[name] = QColor(state[name])
            return state
        def value(item, name):
            return item.rotation() if name == "rotation" else getattr(item, name)
        return {name: value(items[0], name) if all(value(item, name) == value(items[0], name)
                                                for item in items) else None for name in names}

    def show_mixed_controls(self, state=None):
        from app.ui.compact_controls import set_mixed
        state = state or self.format_state()
        items = self._selected_text_items()
        mixed_selection = len(items) > 1
        has_selection = bool(items)
        for name, widget in (("font_family", self.main.font_dropdown), ("font_size", self.main.font_size_dropdown),
                             ("bold", self.main.bold_button), ("italic", self.main.italic_button),
                             ("underline", self.main.underline_button), ("line_spacing", self.main.line_spacing_spinbox),
                             ("rotation", self.main.rotation_spinbox), ("outline", self.main.outline_checkbox),
                             ("outline_width", self.main.outline_width_dropdown)):
            mixed = has_selection and state[name] is None
            if name == "outline_width" and state["outline"] is False:
                mixed = False
            set_mixed(widget, mixed)
        for widget in self.main.alignment_tool_group.get_button_group().buttons():
            set_mixed(widget, has_selection and state["alignment"] is None)
        for name, widget in (("text_color", self.main.block_font_color_button),
                             ("outline_color", self.main.outline_font_color_button)):
            mixed = has_selection and state[name] is None
            if name == "outline_color" and state["outline"] is False:
                mixed = False
            set_mixed(widget, mixed)
            widget.setText("—" if mixed else "")
        for editor in (self.main.s_text_edit, self.main.t_text_edit):
            editor.setReadOnly(mixed_selection)
        manual_fonts = {bool(item.font_manual) for item in items}
        mode = self.main.tr("Mixed") if len(manual_fonts) > 1 else (
            self.main.tr("Manual") if True in manual_fonts else self.main.tr("Auto"))
        self.main.emotion_fonts_status.setText(self.main.tr("Font: {mode}").format(mode=mode))
        roles = {EMOTIONS[normalize_emotion(getattr(item, "emotion", "normal"))] for item in items}
        self.main.emotion_fonts_status.setToolTip("\n".join(sorted(roles)))
        summary = getattr(self.main, "selection_summary", None)
        if summary is not None:
            count = len(self._selected_text_items())
            summary.setText(self.main.tr("Selected text: {count}").format(count=count) if count else
                            self.main.tr("Select text to edit"))
        refresh = getattr(self.main, "_refresh_property_summaries", None)
        if refresh:
            refresh()

    def _on_group_moved(self, states):
        stack = self.main.undo_group.activeStack()
        if stack is None or not states:
            return
        stack.beginMacro("Move selected text")
        try:
            for before, after in states:
                stack.push(TextGeometryCommand(self.main, before, after))
        finally:
            stack.endMacro()

    def make_tools_widget(self):
        from app.ui.canvas.text_tools import TextTools
        return TextTools(self)

    def refit_selected(self):
        items = self._selected_text_items()
        if not items:
            return 0
        self._commit_pending_text_command()
        minimum = max(1, self.main.settings_page.get_min_font_size())
        maximum = max(minimum, self.main.settings_page.get_max_font_size())

        def fit(item):
            cursor = item.textCursor()
            cursor.clearSelection()
            item.setTextCursor(cursor)
            if item.layout_target_size is not None:
                item.setTextWidth(item.layout_target_size[0])
            low, high = minimum, maximum
            best = minimum
            while low <= high:
                size = (low + high) // 2
                item.set_font_size(size)
                if item.layout and item.layout_target_size is not None:
                    item.layout.set_max_size(*item.layout_target_size)
                item.refresh_layout_overflow()
                if item.layout_overflow:
                    high = size - 1
                else:
                    best = size
                    low = size + 1
            item.set_font_size(best)
            if item.layout and item.layout_target_size is not None:
                item.layout.set_max_size(*item.layout_target_size)
            item.refresh_layout_overflow()

        suspended = self._suspend_text_command
        self._suspend_text_command = True
        try:
            self._apply_format_to_selected("Fit selected text", fit)
        finally:
            self._suspend_text_command = suspended
        return sum(item.layout_overflow for item in items)

    def expand_selected_text_area(self):
        self._commit_pending_text_command()
        def expand(item):
            content_width, content_height = item.layout_content_size()
            width, height = item.layout_target_size or (content_width, content_height)
            item.layout_target_size = (max(width, content_width), max(height, content_height))
            item.refresh_layout_overflow()
        self._apply_format_to_selected("Expand selected text areas", expand)

    def update_text_block(self):
        if self.main.curr_tblock:
            from modules.utils.workflow_state import remember_translation_input
            target = to_canonical_language_name(self.main.t_combo.currentText(), self.main.lang_mapping)
            remember_translation_input(self.main.curr_tblock, target)
            self.main.curr_tblock.text = self.main.s_text_edit.toPlainText()
            self.main.curr_tblock.translation = self.main.t_text_edit.toPlainText()
            self.main.refresh_retranslate_page_button()
            self.main.mark_project_dirty()

    def update_text_block_from_edit(self):
        self._is_updating_from_edit = True
        try:
            new_text = self.main.t_text_edit.toPlainText()
            old_translation = None
            old_item_text = None
            if self.main.curr_tblock:
                old_translation = self.main.curr_tblock.translation
                self.main.curr_tblock.translation = new_text

            if self.main.curr_tblock_item and self.main.curr_tblock_item in self.main.image_viewer._scene.items():
                old_item_text = self.main.curr_tblock_item.toPlainText()
                cursor_position = self.main.t_text_edit.textCursor().position()
                apply_text_delta_to_document(self.main.curr_tblock_item.document(), new_text)

                # Restore cursor position
                cursor = self.main.t_text_edit.textCursor()
                cursor.setPosition(cursor_position)
                self.main.t_text_edit.setTextCursor(cursor)
            if (old_translation is None or old_translation == new_text) and (
                old_item_text is None or old_item_text == new_text
            ):
                return
            self.main.refresh_retranslate_page_button()
        finally:
            self._is_updating_from_edit = False

    def update_text_block_from_item(self, text_item: TextBlockItem, new_text: str):
        if self._suspend_text_command:
            return
        blk = self._find_text_block_for_item(text_item)
        if blk:
            blk.translation = new_text
            self.main.refresh_retranslate_page_button()

        if self.main.curr_tblock_item == text_item and not self._is_updating_from_edit:
            if not text_item.editing_mode:
                with QtCore.QSignalBlocker(self.main.font_size_dropdown):
                    self.main.font_size_dropdown.setValue(float(text_item.font_size))
            self.main.curr_tblock = blk
            self.main.t_text_edit.blockSignals(True)
            self.main.t_text_edit.setPlainText(new_text)
            self.main.t_text_edit.blockSignals(False)

        self._schedule_text_change_command(text_item, new_text, blk)


    def save_src_trg(self):
        source_lang = to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping)
        target_lang = to_canonical_language_name(self.main.t_combo.currentText(), self.main.lang_mapping)
        
        if self.main.curr_img_idx >= 0:
            current_file = self.main.image_files[self.main.curr_img_idx]
            self.main.image_states[current_file]['source_lang'] = source_lang
            self.main.image_states[current_file]['target_lang'] = target_lang

        target_en = self.main.lang_mapping.get(target_lang, target_lang)
        t_direction = get_layout_direction(target_en)
        t_text_option = self.main.t_text_edit.document().defaultTextOption()
        t_text_option.setTextDirection(t_direction)
        self.main.t_text_edit.document().setDefaultTextOption(t_text_option)

        if self.main.curr_img_idx >= 0:
            self.main.mark_project_dirty()

    def set_src_trg_all(self):
        source_lang = to_canonical_language_name(self.main.s_combo.currentText(), self.main.lang_mapping)
        target_lang = to_canonical_language_name(self.main.t_combo.currentText(), self.main.lang_mapping)
        for image_path in self.main.image_files:
            self.main.image_states[image_path]['source_lang'] = source_lang
            self.main.image_states[image_path]['target_lang'] = target_lang
        if self.main.image_files:
            self.main.mark_project_dirty()

    def change_all_blocks_size(self, diff: int):
        if len(self.main.blk_list) == 0:
            return
        command = ResizeBlocksCommand(self.main, self.main.blk_list, diff)
        stack = self.main.undo_group.activeStack()
        if stack:
            stack.push(command)
        else:
            command.redo()
            self.main.mark_project_dirty()

    def _find_text_block_for_item(self, text_item: TextBlockItem) -> TextBlock | None:
        if not text_item:
            return None

        object_id = getattr(text_item, "object_id", "")
        if object_id:
            matches = [blk for blk in self.main.blk_list if getattr(blk, "object_id", "") == object_id]
            if matches:
                return matches[0] if len(matches) == 1 else None

        x1, y1 = int(text_item.pos().x()), int(text_item.pos().y())
        rotation = text_item.rotation()

        block = find_text_block_for_rendered_item(
            self.main.blk_list,
            x1,
            y1,
            rotation,
            text_item.toPlainText(),
            unique=True,
        )
        if block is not None and object_id:
            if getattr(block, 'object_id', '') not in ('', object_id):
                return None
            block.object_id = object_id
        return block

    def unrendered_blocks(self) -> list[TextBlock]:
        rendered_ids = {
            id(block)
            for item in self.main.image_viewer.text_items
            if (block := self._find_text_block_for_item(item)) is not None
        }
        return [block for block in self.main.blk_list if id(block) not in rendered_ids]

    def _schedule_text_change_command(self, text_item: TextBlockItem, new_text: str, blk: TextBlock | None):
        if self._suspend_text_command:
            return

        pending = self._pending_text_command
        if pending and pending['item'] is not text_item:
            self._commit_pending_text_command()
            pending = None

        new_html = text_item.document().toHtml()
        if pending is None:
            old_text = self._last_item_text.get(text_item, new_text)
            old_html = self._last_item_html.get(text_item, new_html)
            if old_text == new_text:
                self._last_item_text[text_item] = new_text
                self._last_item_html[text_item] = new_html
                return
            paths, index = self.main.image_files, self.main.curr_img_idx
            target = capture_page_target(self.main, paths[index] if 0 <= index < len(paths) else None)
            if target is None:
                return
            pending = {
                'item': text_item,
                'old_text': old_text,
                'new_text': new_text,
                'old_html': old_html,
                'new_html': new_html,
                'blk': blk,
                'target': target,
                'stack': self.main.undo_group.activeStack(),
            }
            self._pending_text_command = pending
            if blk is not None:
                baselines = getattr(self, "_correction_baselines", None)
                if baselines is None:
                    self._correction_baselines = baselines = {}
                source = str(blk.text or "")
                baseline = baselines.get(text_item.object_id)
                if baseline is None or baseline[0] != source:
                    baselines[text_item.object_id] = (source, old_text)
        else:
            pending['new_text'] = new_text
            pending['new_html'] = new_html
            pending['blk'] = blk

        self._last_item_text[text_item] = new_text
        self._last_item_html[text_item] = new_html
        self._text_change_timer.start()
        self._refresh_correction_action()

    def _commit_pending_text_command(self):
        if not self._pending_text_command:
            return
        self._text_change_timer.stop()
        pending = self._pending_text_command
        self._pending_text_command = None

        if (pending['old_text'] == pending['new_text'] or
                not page_target_is_current(self.main, pending['target'])):
            return

        command = TextEditCommand(
            self.main,
            pending['item'],
            pending['old_text'],
            pending['new_text'],
            old_html=pending.get('old_html'),
            new_html=pending.get('new_html'),
            blk=pending['blk'],
            page_target=pending['target'],
        )
        stack = pending['stack']
        if stack:
            stack.push(command)
        else:
            command.redo()
            self.main.mark_project_dirty()

    def apply_text_from_command(self, text_item: TextBlockItem, text: str,
                                html: str | None = None, blk: TextBlock | None = None,
                                page_path: str | None = None):
        object_id = getattr(text_item, "object_id", "")
        paths = self.main.image_files
        index = self.main.curr_img_idx
        current_path = paths[index] if 0 <= index < len(paths) else None
        if page_path is not None and page_path != current_path:
            state = self.main.image_states.get(page_path, {})
            for saved_block in state.get("blk_list", []):
                if getattr(saved_block, "object_id", "") == object_id:
                    saved_block.translation = text
            for saved_item in state.get("viewer_state", {}).get("text_items_state", []):
                if saved_item.get("object_id") == object_id:
                    saved_item["text"] = html if html is not None else text
            return
        if object_id:
            text_item = next((item for item in self.main.image_viewer.text_items
                              if getattr(item, "object_id", "") == object_id), None)
        if text_item is not None:
            blk = self._find_text_block_for_item(text_item) or blk
        self._suspend_text_command = True
        try:
            if text_item and text_item in self.main.image_viewer._scene.items():
                if html is not None:
                    if text_item.document().toHtml() != html:
                        text_item.document().setHtml(html)
                elif text_item.toPlainText() != text:
                    text_item.set_plain_text(text)
            if blk is None:
                blk = self._find_text_block_for_item(text_item)
            if blk:
                blk.translation = text
            if self.main.curr_tblock_item == text_item:
                self.main.curr_tblock = blk
                # Only update if the text is actually different to avoid cursor reset
                if self.main.t_text_edit.toPlainText() != text:
                    self.main.t_text_edit.blockSignals(True)
                    self.main.t_text_edit.setPlainText(text)
                    self.main.t_text_edit.blockSignals(False)
        finally:
            self._suspend_text_command = False
        if text_item:
            self._last_item_text[text_item] = text
            self._last_item_html[text_item] = text_item.document().toHtml()
        if object_id and 0 <= self.main.curr_img_idx < len(self.main.image_files):
            state = self.main.image_states.get(self.main.image_files[self.main.curr_img_idx], {})
            for saved_block in state.get("blk_list", []):
                if getattr(saved_block, "object_id", "") == object_id:
                    saved_block.translation = text
            for saved_item in state.get("viewer_state", {}).get("text_items_state", []):
                if saved_item.get("object_id") == object_id:
                    saved_item["text"] = html if html is not None else text
        self._refresh_correction_action()

    # Formatting actions
    def on_font_dropdown_change(self, font_family: str):
        with QtCore.QSignalBlocker(self.main.font_dropdown):
            self.main.font_dropdown.setCurrentText(font_family)
        if self._selected_text_items() and font_family:
            font_size = self.main.font_size_dropdown.value()
            def choose_font(item):
                item.set_font(font_family, font_size)
                item.font_manual = True
                self.main.emotion_fonts_status.setText(
                    self.main.tr("รูปแบบ: ") + EMOTIONS[normalize_emotion(getattr(item, "emotion", "normal"))]
                    + self.main.tr(" (เลือกฟอนต์เอง)")
                )
            self._apply_format_to_selected(
                "change_text_font",
                choose_font,
            )
            self._update_font_auto_button()
        elif font_family:
            self.main.default_font_family = font_family

    def reset_font_to_auto(self):
        if not automatic_fonts_enabled():
            return
        base_font = self.render_settings().font_family

        def reset(item):
            cursor = item.textCursor()
            cursor.clearSelection()
            item.setTextCursor(cursor)
            family = font_for_block(SimpleNamespace(emotion=getattr(item, "emotion", "normal")), base_font)
            item.set_font(family, item.font_size)
            item.font_family = family
            item.font_manual = False

        self._apply_format_to_selected("reset_text_font_to_auto", reset)
        self._update_font_auto_button()

    def on_font_size_change(self, font_size: float):
        with QtCore.QSignalBlocker(self.main.font_size_dropdown):
            self.main.font_size_dropdown.setValue(float(font_size))
        if self._selected_text_items() and font_size:
            font_size = float(font_size)
            self._apply_format_to_selected(
                "change_text_font_size",
                lambda item: item.set_font_size(font_size),
            )

    def sync_rotation_control(self, text_item=None):
        if text_item is None:
            text_item = self.main.curr_tblock_item
        if text_item is not None and self.main.curr_tblock_item is text_item:
            with QtCore.QSignalBlocker(self.main.rotation_spinbox):
                angle = text_item.rotation()
                self.main.rotation_spinbox.setValue(angle if -360 <= angle <= 360 else math.remainder(angle, 360))
            self.main.rotation_spinbox.setEnabled(True)

    def on_rotation_change(self, angle: float):
        items = [item for item in self._selected_text_items() if item.rotation() != angle]
        stack = self.main.undo_group.activeStack()
        if not items or stack is None:
            return
        commands = [TextRotationCommand(self.main.image_viewer, item, angle,
                                       self._find_text_block_for_item(item)) for item in items]
        if len(commands) > 1:
            stack.beginMacro("Rotate text")
        try:
            for command in commands:
                stack.push(command)
        finally:
            if len(commands) > 1:
                stack.endMacro()

    def on_line_spacing_change(self, line_spacing: float):
        self._apply_format_to_selected(
            "Change line spacing", lambda item: item.set_line_spacing(float(line_spacing)))

    @staticmethod
    def _set_user_color(item, color):
        if item.textCursor().hasSelection():
            item.set_color(color)
            return
        cursor = item.textCursor()
        cursor.select(QTextCursor.Document)
        item.setTextCursor(cursor)
        item.set_color(color)
        item.text_color = color

    def on_font_color_change(self):
        target = self.capture_format_target()
        font_color = self.main.get_color(self.main.block_font_color_button, self.main.tr("Text color"))
        if font_color and font_color.isValid() and self.restore_format_target(target):
            self.set_font_color(font_color)

    def set_font_color(self, font_color):
        if font_color.isValid():
            self.main.block_font_color_button.setStyleSheet(
                f"background-color: {font_color.name()}; border: none; border-radius: 5px;"
            )
            self.main.block_font_color_button.setProperty('selected_color', font_color.name())
            if self._selected_text_items():
                self._apply_format_to_selected(
                    "change_text_color",
                    lambda item: self._set_user_color(item, font_color),
                )

    def left_align(self):
        self.set_alignment(QtCore.Qt.AlignLeft)

    def center_align(self):
        self.set_alignment(QtCore.Qt.AlignCenter)

    def right_align(self):
        self.set_alignment(QtCore.Qt.AlignRight)

    def set_alignment(self, value):
        for button, alignment in zip(self.main.alignment_tool_group.get_button_group().buttons(),
                                     (QtCore.Qt.AlignLeft, QtCore.Qt.AlignCenter, QtCore.Qt.AlignRight)):
            with QtCore.QSignalBlocker(button):
                button.setChecked(value == alignment)
        self._apply_format_to_selected("Align text", lambda item: item.set_alignment(value))

    def bold(self, state=None):
        state = self.main.bold_button.isChecked() if state is None else state
        with QtCore.QSignalBlocker(self.main.bold_button):
            self.main.bold_button.setChecked(state)
        self._apply_format_to_selected("Bold text", lambda item: item.set_bold(state))

    def italic(self, state=None):
        state = self.main.italic_button.isChecked() if state is None else state
        with QtCore.QSignalBlocker(self.main.italic_button):
            self.main.italic_button.setChecked(state)
        self._apply_format_to_selected("Italic text", lambda item: item.set_italic(state))

    def underline(self, state=None):
        state = self.main.underline_button.isChecked() if state is None else state
        with QtCore.QSignalBlocker(self.main.underline_button):
            self.main.underline_button.setChecked(state)
        self._apply_format_to_selected("Underline text", lambda item: item.set_underline(state))

    def on_outline_color_change(self):
        target = self.capture_format_target()
        outline_color = self.main.get_color(self.main.outline_font_color_button, self.main.tr("Outline color"))
        if outline_color and outline_color.isValid() and self.restore_format_target(target):
            self.set_outline_color(outline_color)

    def set_outline_color(self, outline_color):
        if outline_color.isValid():
            self.main.outline_font_color_button.setStyleSheet(
                f"background-color: {outline_color.name()}; border: none; border-radius: 5px;"
            )
            self.main.outline_font_color_button.setProperty('selected_color', outline_color.name())
            outline_width = self.main.outline_width_dropdown.value()

            if self.main.outline_checkbox.isChecked() or self.main.outline_checkbox.property("mixed"):
                multiple = len(self._selected_text_items()) > 1
                self._apply_format_to_selected(
                    "Change outline color", lambda item: item.set_outline(
                        outline_color, item.outline_width if multiple else outline_width)
                    if not multiple or item.outline else None)

    def on_outline_width_change(self, outline_width):
        if self.main.outline_checkbox.isChecked() or self.main.outline_checkbox.property("mixed"):
            color = QColor(self.main.outline_font_color_button.property('selected_color'))
            multiple = len(self._selected_text_items()) > 1
            self._apply_format_to_selected(
                "Change outline width", lambda item: item.set_outline(
                    item.outline_color if multiple else color, float(outline_width))
                if not multiple or item.outline else None)

    def toggle_outline_settings(self, state):
        enabled = state == 2
        color = QColor(self.main.outline_font_color_button.property('selected_color')) if enabled else None
        width = self.main.outline_width_dropdown.value() if enabled else None
        multiple = len(self._selected_text_items()) > 1
        self._apply_format_to_selected("Toggle text outline", lambda item: item.set_outline(
            item.outline_color or color if enabled and multiple else color,
            item.outline_width if enabled and multiple else width))

    # Widget helpers
    def block_text_item_widgets(self, widgets):
        controls = list(widgets) + [self.main.bold_button, self.main.italic_button,
                                    self.main.underline_button]
        controls += self.main.alignment_tool_group.get_button_group().buttons()
        self._format_blockers = [QtCore.QSignalBlocker(widget) for widget in controls]

    def unblock_text_item_widgets(self, widgets):
        self._format_blockers = []
        self.show_mixed_controls()
        bar = getattr(self.main, "floating_text_toolbar", None)
        if bar is not None:
            bar.schedule()

    def set_values_for_blk_item(self, text_item: TextBlockItem):

        self.block_text_item_widgets(self.widgets_to_block)

        try:
            # Set values
            self.sync_rotation_control(text_item)
            self.main.set_font(text_item.font_family)
            self.main.font_size_dropdown.setValue(float(text_item.font_size))

            self.main.line_spacing_spinbox.setValue(float(text_item.line_spacing))

            self.main.block_font_color_button.setStyleSheet(
                f"background-color: {text_item.text_color.name()}; border: none; border-radius: 5px;"
            )
            self.main.block_font_color_button.setProperty('selected_color', text_item.text_color.name())

            if text_item.outline_color is not None:
                self.main.outline_font_color_button.setStyleSheet(
                    f"background-color: {text_item.outline_color.name()}; border: none; border-radius: 5px;"
                )
                self.main.outline_font_color_button.setProperty('selected_color', text_item.outline_color.name())
            else:
                self.main.outline_font_color_button.setStyleSheet(
                    "background-color: white; border: none; border-radius: 5px;"
                )
                self.main.outline_font_color_button.setProperty('selected_color', '#ffffff')

            self.main.outline_width_dropdown.setValue(float(text_item.outline_width))
            self.main.outline_checkbox.setChecked(text_item.outline)

            self.main.bold_button.setChecked(text_item.bold)
            self.main.italic_button.setChecked(text_item.italic)
            self.main.underline_button.setChecked(text_item.underline)

            alignment_to_button = {
                QtCore.Qt.AlignmentFlag.AlignLeft: 0,
                QtCore.Qt.AlignmentFlag.AlignCenter: 1,
                QtCore.Qt.AlignmentFlag.AlignRight: 2,
            }

            alignment = text_item.alignment
            button_group = self.main.alignment_tool_group.get_button_group()

            if alignment in alignment_to_button:
                button_index = alignment_to_button[alignment]
                button_group.buttons()[button_index].setChecked(True)

        finally:
            self.unblock_text_item_widgets(self.widgets_to_block)

        if len(self._selected_text_items()) == 1 and text_item.textCursor().hasSelection():
            self.set_values_from_highlight(text_item.get_selected_text_properties(text_item.textCursor()))

    def set_values_from_highlight(self, item_highlighted = None):

        self.block_text_item_widgets(self.widgets_to_block)

        # Attributes
        font_family = item_highlighted['font_family']
        font_size = item_highlighted['font_size']
        text_color =  item_highlighted['text_color']

        outline_color = item_highlighted['outline_color']
        outline_width =  item_highlighted['outline_width']
        outline = item_highlighted['outline']

        bold = item_highlighted['bold']
        italic =  item_highlighted['italic']
        underline = item_highlighted['underline']

        alignment = item_highlighted['alignment']

        try:
            # Set values
            self.main.set_font(font_family) if font_family else None
            if font_size:
                self.main.font_size_dropdown.setValue(float(font_size))

            if text_color is not None:
                self.main.block_font_color_button.setStyleSheet(
                    f"background-color: {text_color}; border: none; border-radius: 5px;"
                )
                self.main.block_font_color_button.setProperty('selected_color', text_color)

            if outline_color is not None:
                self.main.outline_font_color_button.setStyleSheet(
                    f"background-color: {outline_color}; border: none; border-radius: 5px;"
                )
                self.main.outline_font_color_button.setProperty('selected_color', outline_color)
            else:
                self.main.outline_font_color_button.setStyleSheet(
                    "background-color: white; border: none; border-radius: 5px;"
                )
                self.main.outline_font_color_button.setProperty('selected_color', '#ffffff')

            self.main.outline_width_dropdown.setValue(float(outline_width)) if outline_width else None
            if outline is not None:
                self.main.outline_checkbox.setChecked(outline)

            for control, value in ((self.main.bold_button, bold), (self.main.italic_button, italic),
                                   (self.main.underline_button, underline)):
                if value is not None:
                    control.setChecked(value)

            alignment_to_button = {
                QtCore.Qt.AlignmentFlag.AlignLeft: 0,
                QtCore.Qt.AlignmentFlag.AlignCenter: 1,
                QtCore.Qt.AlignmentFlag.AlignRight: 2,
            }

            button_group = self.main.alignment_tool_group.get_button_group()

            if alignment in alignment_to_button:
                button_index = alignment_to_button[alignment]
                button_group.buttons()[button_index].setChecked(True)

        finally:
            self.unblock_text_item_widgets(self.widgets_to_block)

    # Rendering
    def _begin_render_macro(self):
        if self._render_macro_stack is not None:
            return

        stack = self.main.undo_group.activeStack()
        if stack is None:
            return

        stack.beginMacro("render_text")
        self._render_macro_stack = stack

    def _end_render_macro(self):
        stack = self._render_macro_stack
        self._render_macro_stack = None
        if stack is None:
            return

        try:
            stack.endMacro()
        except RuntimeError:
            pass

    def _handle_render_error(self, error_tuple: tuple):
        self._end_render_macro()
        self.main.default_error_handler(error_tuple)

    def render_text(self):
        selected_paths = self.main.get_selected_page_paths()
        if self.main.image_viewer.hasPhoto() and len(selected_paths) > 1:
            self.main.set_tool(None)
            if not font_selected(self.main):
                return
            self.clear_text_edits()
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()

            context = self.main.manual_workflow_ctrl._prepare_multi_page_context(selected_paths)
            render_settings = self.render_settings()
            upper = render_settings.upper_case
            line_spacing = self.main.line_spacing_spinbox.value()
            font_family = render_settings.font_family
            outline_width = self.main.outline_width_dropdown.value()
            bold = self.main.bold_button.isChecked()
            italic = self.main.italic_button.isChecked()
            underline = self.main.underline_button.isChecked()
            align_id = self.main.alignment_tool_group.get_dayu_checked()
            alignment = self.main.button_to_alignment[align_id]
            direction = render_settings.direction
            max_font_size = self.main.settings_page.get_max_font_size()
            min_font_size = self.main.settings_page.get_min_font_size()
            setting_font_color = QColor(render_settings.color)
            outline_color = (
                QColor(render_settings.outline_color)
                if render_settings.outline
                else None
            )

            def render_selected_pages() -> set[str]:
                updated_paths: set[str] = set()
                target_lang_fallback = self.main.t_combo.currentText()
                for file_path in selected_paths:
                    state = self.main.image_states.get(file_path, {})
                    blk_list = state.get("blk_list", [])
                    if not blk_list:
                        continue

                    target_lang = state.get("target_lang", target_lang_fallback)
                    target_lang_en = self.main.lang_mapping.get(target_lang, None)
                    trg_lng_cd = get_language_code(target_lang_en)
                    set_upper_case(blk_list, upper)

                    viewer_state = state.setdefault("viewer_state", {})
                    existing_text_items = list(viewer_state.get("text_items_state", []))
                    existing_keys = {
                        (
                            int(item.get("position", (0, 0))[0]),
                            int(item.get("position", (0, 0))[1]),
                            float(item.get("rotation", 0)),
                        )
                        for item in existing_text_items
                    }

                    new_text_items_state = []
                    for blk in blk_list:
                        block_font = font_for_block(blk, font_family)
                        blk_key = (int(blk.xyxy[0]), int(blk.xyxy[1]), float(blk.angle))
                        if blk_key in existing_keys:
                            continue

                        x1, y1, block_width, block_height = blk.xywh
                        translation = blk.translation
                        if not is_renderable_translation(translation):
                            continue

                        vertical = is_vertical_block(blk, trg_lng_cd)
                        wrapped, font_size, rendered_width, rendered_height = pyside_word_wrap(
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
                            return_metrics=True,
                        )
                        layout_overflow = (
                            rendered_width + 2 * outline_width > block_width
                            or rendered_height + 2 * outline_width > block_height
                        )

                        font_color = get_smart_text_color(blk.font_color, setting_font_color)
                        text_props = TextItemProperties(
                            text=wrapped,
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
                            direction=direction,
                            position=(x1, y1),
                            rotation=blk.angle,
                            scale=1.0,
                            transform_origin=blk.tr_origin_point if blk.tr_origin_point else (0, 0),
                            width=rendered_width,
                            height=rendered_height,
                            vertical=vertical,
                            layout_overflow=layout_overflow,
                            layout_target_size=(float(block_width), float(block_height)),
                        )
                        new_text_items_state.append(text_props.to_dict())

                    if new_text_items_state:
                        viewer_state["text_items_state"] = existing_text_items + new_text_items_state
                        viewer_state["push_to_stack"] = True
                        state["blk_list"] = blk_list
                        updated_paths.add(file_path)

                return updated_paths

            def on_selected_render_ready(updated_paths: set[str]) -> None:
                if not updated_paths:
                    return

                current_file = context["current_file"]
                if current_file in updated_paths:
                    self.main.blk_list = self.main.image_states.get(current_file, {}).get("blk_list", []).copy()
                    self.main.image_ctrl.on_render_state_ready(current_file)

                self.main.mark_project_dirty()

            self.main.run_threaded(
                render_selected_pages,
                on_selected_render_ready,
                self.main.default_error_handler,
                self.main.on_manual_finished,
            )
            return

        if self.main.image_viewer.hasPhoto() and self.main.blk_list:
            self.main.set_tool(None)
            if not font_selected(self.main):
                return
            self.clear_text_edits()
            self.main.loading.setVisible(True)
            self.main.disable_hbutton_group()

            # Add items to the scene if they're not already present
            for item in self.main.image_viewer.text_items:
                if item not in self.main.image_viewer._scene.items():
                    self.main.image_viewer._scene.addItem(item)

            new_blocks = self.unrendered_blocks()

            self.main.image_viewer.clear_rectangles()
            self.main.curr_tblock = None
            self.main.curr_tblock_item = None

            render_settings = self.render_settings()
            upper = render_settings.upper_case

            line_spacing = self.main.line_spacing_spinbox.value()
            font_family = render_settings.font_family
            outline_width = self.main.outline_width_dropdown.value()

            bold = self.main.bold_button.isChecked()
            italic = self.main.italic_button.isChecked()
            underline = self.main.underline_button.isChecked()

            self.main.run_threaded(
                lambda: set_upper_case(self.main.blk_list, upper)
            )

            min_font_size = self.main.settings_page.get_min_font_size()
            max_font_size = self.main.settings_page.get_max_font_size()

            align_id = self.main.alignment_tool_group.get_dayu_checked()
            alignment = self.main.button_to_alignment[align_id]
            direction = render_settings.direction

            # Retrieve current image path to fix blk_rendered error
            image_path = ""
            if 0 <= self.main.curr_img_idx < len(self.main.image_files):
                image_path = self.main.image_files[self.main.curr_img_idx]

            if new_blocks:
                self._begin_render_macro()

            self.main.run_threaded(
                manual_wrap, 
                self.on_render_complete, 
                self._handle_render_error,
                None, 
                self.main, 
                new_blocks, 
                image_path,
                font_family, 
                line_spacing, 
                outline_width,
                bold, 
                italic, 
                underline, 
                alignment, 
                direction, 
                max_font_size,
                min_font_size
            )

    def on_render_complete(self, rendered_image: np.ndarray):
        # self.main.set_image(rendered_image) 
        self.main.loading.setVisible(False)
        self.main.enable_hbutton_group()
        self._end_render_macro()

    def render_settings(self) -> TextRenderingSettings:
        target_lang = self.main.lang_mapping.get(self.main.t_combo.currentText(), None)
        direction = get_layout_direction(target_lang)

        return TextRenderingSettings(
            alignment_id = self.main.alignment_tool_group.get_dayu_checked(),
            font_family = getattr(self.main, "default_font_family", self.main.font_dropdown.currentText()),
            min_font_size = int(self.main.settings_page.ui.min_font_spinbox.value()),
            max_font_size = int(self.main.settings_page.ui.max_font_spinbox.value()),
            color = self.main.block_font_color_button.property('selected_color'),
            upper_case = self.main.settings_page.ui.uppercase_checkbox.isChecked(),
            outline = self.main.outline_checkbox.isChecked(),
            outline_color = self.main.outline_font_color_button.property('selected_color'),
            outline_width = str(self.main.outline_width_dropdown.value()),
            bold = self.main.bold_button.isChecked(),
            italic = self.main.italic_button.isChecked(),
            underline = self.main.underline_button.isChecked(),
            line_spacing = str(self.main.line_spacing_spinbox.value()),
            direction = direction
        )
