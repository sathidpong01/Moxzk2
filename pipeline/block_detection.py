import logging
from typing import List
from PySide6 import QtCore

from modules.detection.processor import TextBlockDetector
from modules.detection.script_detection import ScriptDetector
from modules.utils.textblock import TextBlock
from modules.rendering.render import get_best_render_area


logger = logging.getLogger(__name__)


class BlockDetectionHandler:
    """Handles text block detection and coordinate loading."""
    
    def __init__(self, main_page):
        self.main_page = main_page
        self.block_detector_cache = None
        self.script_detector_cache = None

    def load_box_coords(self, blk_list: List[TextBlock]):
        self.main_page.image_viewer.clear_rectangles()

        if self.main_page.image_viewer.hasPhoto() and blk_list:
            for blk in blk_list:
                x1, y1, x2, y2 = blk.xyxy
                rect = QtCore.QRectF(0, 0, x2 - x1, y2 - y1)
                transform_origin = QtCore.QPointF(*blk.tr_origin_point) if blk.tr_origin_point else None

                rect_item = self.main_page.image_viewer.add_rectangle(
                    rect, QtCore.QPointF(x1, y1), blk.angle, transform_origin
                )
                self.main_page.connect_rect_item_signals(rect_item)

            first_block = self.main_page.blk_list[0]

            rect = self.main_page.rect_item_ctrl.find_corresponding_rect(first_block, 0.5)
            self.main_page.image_viewer.select_rectangle(rect)
            self.main_page.set_tool('box')

    def _sync_current_page_blocks(self):
        if not self.main_page.image_files or self.main_page.curr_img_idx >= len(self.main_page.image_files):
            return

        file_path = self.main_page.image_files[self.main_page.curr_img_idx]
        state = self.main_page.image_states.get(file_path)
        if state is None:
            return

        state["blk_list"] = [blk.deep_copy() for blk in self.main_page.blk_list]

    def _source_lang_english(self) -> str:
        source_lang = self.main_page.s_combo.currentText()
        return self.main_page.lang_mapping.get(source_lang, source_lang)

    def get_script_detector(self) -> ScriptDetector:
        if self.script_detector_cache is None:
            self.script_detector_cache = ScriptDetector()
        return self.script_detector_cache

    def annotate_language_if_auto(self, image, blk_list: List[TextBlock], source_lang_english: str):
        if blk_list and source_lang_english == 'Auto':
            self.get_script_detector().annotate_blocks(image, blk_list)

    def _maybe_annotate_language(self, image, blk_list: List[TextBlock]):
        self.annotate_language_if_auto(image, blk_list, self._source_lang_english())

    def detect_blocks(self, load_rects=True):
        if self.main_page.image_viewer.hasPhoto():
            if self.block_detector_cache is None:
                self.block_detector_cache = TextBlockDetector(self.main_page.settings_page)
            
            image = self.main_page.image_viewer.get_image_array()
            blk_list = self.block_detector_cache.detect(image)
            if blk_list:
                get_best_render_area(blk_list, image)
                self._maybe_annotate_language(image, blk_list)
            return blk_list, load_rects

    def on_blk_detect_complete(self, result): 
        if hasattr(self.main_page, "manual_workflow_ctrl") and self.main_page.manual_workflow_ctrl is not None:
            return self.main_page.manual_workflow_ctrl.on_blk_detect_complete(result)

        # Fallback for environments where manual_workflow_ctrl is not present
        if result and len(result) > 0:
            self.main_page.blk_list = result[0]
