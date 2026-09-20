import numpy as np
from typing import List, Dict

from PySide6 import QtWidgets, QtCore, QtGui, QtSvg
from PySide6.QtWidgets import QGraphicsPathItem, QGraphicsPixmapItem
from PySide6.QtCore import Qt, QPointF
from PySide6.QtGui import QColor, QBrush, QPen, QPainterPath, QCursor, QPixmap, QImage, QPainter

from app.ui.commands.brush import BrushStrokeCommand, ClearBrushStrokesCommand, \
                            SegmentBoxesCommand, EraseUndoCommand
from app.ui.commands.base import PathCommandBase as pcb
import imkit as imk
from modules.utils.image_utils import build_block_mask_data, clip_mask_to_bubble, clip_mask_components_to_bubble
from modules.utils.textblock import adjust_text_line_coordinates
from modules.detection.utils.content import detect_content_mask_in_bbox
from app.ui.dayu_widgets import utils as dayu_utils


class DrawingManager:
    """Manages all drawing-related tools and state."""

    def __init__(self, viewer):
        self.viewer = viewer
        self._scene = viewer._scene

        self.brush_color = QColor(255, 0, 0, 100)
        self.repair_color = QColor(255, 255, 255)
        self.brush_size = 25
        self.eraser_size = 25
        self._brush_cursor_size = self.brush_size
        
        self.brush_cursor = self.create_inpaint_cursor('brush', self.brush_size)
        self.eraser_cursor = self.create_inpaint_cursor('eraser', self.eraser_size)
        self.repair_cursor = self.create_repair_cursor(self.brush_size)
        self.eyedropper_cursor = self.create_eyedropper_cursor()
        self._sampling_color = False

        self.current_path = None
        self.current_path_item = None
        
        self.before_erase_state = []
        self.after_erase_state = []

    def start_stroke(self, scene_pos: QPointF):
        """Starts a new drawing or erasing stroke."""
        self.viewer.drawing_path = QPainterPath() # drawing_path is on viewer in original
        self.viewer.drawing_path.moveTo(scene_pos)
        
        self.current_path = QPainterPath()
        self.current_path.moveTo(scene_pos)

        if self.viewer.current_tool == 'brush':
            pen = QPen(self.brush_color, self.brush_size, 
                       Qt.SolidLine, Qt.RoundCap, Qt.RoundJoin)
            self.current_path_item = self._scene.addPath(self.current_path, pen)
            self.current_path_item.setZValue(0.8)  

        elif self.viewer.current_tool == 'repair':
            pen = QPen(
                self.repair_color,
                self.brush_size,
                Qt.SolidLine,
                Qt.RoundCap,
                Qt.RoundJoin,
            )
            self.current_path_item = self._scene.addPath(self.current_path, pen)
            self.current_path_item.setData(1, 'repair')
            self.current_path_item.setZValue(0.7)
        
        elif self.viewer.current_tool == 'eraser':
            # Capture the current state before starting erase operation
            self.before_erase_state = []
            try:
                photo_item = getattr(self.viewer, 'photo', None)
                for item in self._scene.items():
                    if (isinstance(item, QGraphicsPathItem) and 
                        item != photo_item and
                        hasattr(item, 'path')):  # Ensure item has path method
                        props = pcb.save_path_properties(item)
                        if props:  # Only add valid properties
                            self.before_erase_state.append(props)
            except Exception as e:
                print(f"Warning: Error capturing before_erase_state: {e}")
                import traceback
                traceback.print_exc()
                self.before_erase_state = []

    def continue_stroke(self, scene_pos: QPointF):
        """Continues an existing drawing or erasing stroke."""
        if not self.current_path:
            return

        self.current_path.lineTo(scene_pos)
        if self.viewer.current_tool in {'brush', 'repair'} and self.current_path_item:
            self.current_path_item.setPath(self.current_path)
        elif self.viewer.current_tool == 'eraser':
            self.erase_at(scene_pos)

    def end_stroke(self):
        """Finalizes the current stroke and creates an undo command."""
        if self.current_path_item:
            if self.viewer.current_tool in {'brush', 'repair'}:
                command = BrushStrokeCommand(self.viewer, self.current_path_item)
                self.viewer.command_emitted.emit(command)

        if self.viewer.current_tool == 'eraser':
            # Capture the current state after erase operation
            self.after_erase_state = []
            try:
                photo_item = getattr(self.viewer, 'photo', None)
                for item in self._scene.items():
                    if (isinstance(item, QGraphicsPathItem) and 
                        item != photo_item and
                        hasattr(item, 'path')):  # Ensure item has path method
                        props = pcb.save_path_properties(item)
                        if props:  # Only add valid properties
                            self.after_erase_state.append(props)
            except Exception as e:
                print(f"Warning: Error capturing after_erase_state: {e}")
                import traceback
                traceback.print_exc()
                self.after_erase_state = []
            
            # Only create undo command if we have valid before/after states
            if hasattr(self, 'before_erase_state'):
                # Create copies of the lists before passing them to avoid clearing issues
                before_copy = list(self.before_erase_state)
                after_copy = list(self.after_erase_state)
                command = EraseUndoCommand(self.viewer, before_copy, after_copy)
                self.viewer.command_emitted.emit(command)
                self.before_erase_state.clear()
                self.after_erase_state.clear()
            else:
                print("Warning: No before_erase_state found, skipping undo command creation")
        
        self.current_path = None
        self.current_path_item = None
        self.viewer.drawing_path = None

    def erase_at(self, pos: QPointF):
        erase_path = QPainterPath()
        erase_path.addEllipse(pos, self.eraser_size, self.eraser_size)

        for item in self._scene.items(erase_path):
            if isinstance(item, QGraphicsPathItem) and item != self.viewer.photo:
                self._erase_item_path(item, erase_path, pos)

    def _erase_item_path(self, item, erase_path, pos):
        path = item.path()
        new_path = QPainterPath()
        
        brush_color = QColor(item.brush().color().name(QColor.HexArgb))
        if brush_color == "#80ff0000":  # Generated (filled) segmentation path
            # Map erase shape into item's local coordinates to ensure robust boolean ops
            try:
                local_erase_path = item.mapFromScene(erase_path)
            except Exception:
                # Fallback: translate by item position if mapping isn't available
                local_erase_path = QPainterPath(erase_path)
                local_erase_path.translate(-item.pos().x(), -item.pos().y())

            # Ensure consistent fill rule for robust subtraction of filled polygons
            path.setFillRule(Qt.FillRule.WindingFill)
            local_erase_path.setFillRule(Qt.FillRule.WindingFill)

            result = path.subtracted(local_erase_path)
            if not result.isEmpty():
                new_path = result
        else: # Human-drawn stroke
            element_count = path.elementCount()
            i = 0
            while i < element_count:
                e = path.elementAt(i)
                point = QPointF(e.x, e.y)
                if not erase_path.contains(point):
                    if e.type == QPainterPath.ElementType.MoveToElement: new_path.moveTo(point)
                    elif e.type == QPainterPath.ElementType.LineToElement: new_path.lineTo(point)
                    elif e.type == QPainterPath.ElementType.CurveToElement:
                        if i + 2 < element_count:
                            c1, c2 = path.elementAt(i + 1), path.elementAt(i + 2)
                            c1_p, c2_p = QPointF(c1.x, c1.y), QPointF(c2.x, c2.y)
                            if not (erase_path.contains(c1_p) or erase_path.contains(c2_p)):
                                new_path.cubicTo(point, c1_p, c2_p)
                        i += 2
                else:
                    if (i + 1) < element_count:
                        next_e = path.elementAt(i + 1)
                        next_p = QPointF(next_e.x, next_e.y)
                        if not erase_path.contains(next_p):
                            new_path.moveTo(next_p)
                            if next_e.type == QPainterPath.ElementType.CurveToDataElement:
                                i += 2
                i += 1

        if new_path.isEmpty():
            self._scene.removeItem(item)
        else:
            item.setPath(new_path)

    def set_brush_size(self, size, scaled_size):
        self.brush_size = size
        self._brush_cursor_size = scaled_size
        self.brush_cursor = self.create_inpaint_cursor("brush", scaled_size)
        self.repair_cursor = self.create_repair_cursor(scaled_size)
        self.eyedropper_cursor = self.create_eyedropper_cursor()

    def set_eraser_size(self, size, scaled_size):
        self.eraser_size = size
        self.eraser_cursor = self.create_inpaint_cursor("eraser", scaled_size)

    def create_inpaint_cursor(self, cursor_type, size):
        diameter = max(3, int(round(size)))
        padding = 14
        pixmap = QPixmap(diameter + padding, diameter + padding)
        pixmap.fill(Qt.transparent)
        painter = QPainter(pixmap)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        if cursor_type == "brush":
            painter.setBrush(QBrush(QColor(255, 0, 0, 127)))
            painter.setPen(QPen(QColor(255, 255, 255, 210), 1))
        elif cursor_type == "eraser":
            painter.setBrush(QBrush(QColor(0, 0, 0, 0)))
            painter.setPen(QPen(QColor(255, 255, 255, 220), 1))
        else:
            painter.setBrush(QBrush(QColor(0, 0, 0, 127)))
            painter.setPen(Qt.PenStyle.NoPen)
        painter.drawEllipse(7, 7, diameter - 1, diameter - 1)

        hotspot = 7 + diameter // 2
        if cursor_type == "brush":
            # Match Repair Brush: the crosshair and solid dot are centered on
            # the exact scene coordinate where the mask stroke will be drawn.
            contrast = QColor(255, 255, 255, 230)
            painter.setPen(QPen(contrast, 1))
            painter.drawLine(hotspot - 5, hotspot, hotspot - 3, hotspot)
            painter.drawLine(hotspot + 3, hotspot, hotspot + 5, hotspot)
            painter.drawLine(hotspot, hotspot - 5, hotspot, hotspot - 3)
            painter.drawLine(hotspot, hotspot + 3, hotspot, hotspot + 5)
            painter.setBrush(QColor(255, 0, 0))
            painter.drawEllipse(hotspot - 2, hotspot - 2, 4, 4)
        elif cursor_type == "eraser":
            # Eraser keeps its small identifying glyph outside the erase area.
            painter.setPen(QPen(QColor(25, 25, 25, 230), 3, Qt.SolidLine, Qt.RoundCap))
            painter.save()
            painter.translate(7, 7)
            painter.rotate(-45)
            painter.setBrush(QColor(235, 235, 235))
            painter.setPen(QPen(QColor(30, 30, 30), 1))
            painter.drawRoundedRect(-5, -3, 11, 7, 2, 2)
            painter.restore()
        painter.end()
        return QCursor(pixmap, hotspot, hotspot)

    def create_repair_cursor(self, size):
        diameter = max(3, int(round(size)))
        pixmap = QPixmap(diameter + 14, diameter + 14)
        pixmap.fill(Qt.transparent)
        painter = QPainter(pixmap)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)
        painter.setBrush(self.repair_color)
        painter.setPen(QPen(self._contrast_color(self.repair_color), 1))
        painter.drawEllipse(7, 7, diameter - 1, diameter - 1)
        hotspot = 7 + diameter // 2
        contrast = self._contrast_color(self.repair_color)
        painter.setPen(QPen(contrast, 1))
        painter.drawLine(hotspot - 5, hotspot, hotspot - 3, hotspot)
        painter.drawLine(hotspot + 3, hotspot, hotspot + 5, hotspot)
        painter.drawLine(hotspot, hotspot - 5, hotspot, hotspot - 3)
        painter.drawLine(hotspot, hotspot + 3, hotspot, hotspot + 5)
        painter.setBrush(self.repair_color)
        painter.drawEllipse(hotspot - 2, hotspot - 2, 4, 4)
        painter.end()
        return QCursor(pixmap, hotspot, hotspot)

    def create_eyedropper_cursor(self):
        """Create an eyedropper with a live swatch of the sampled repair color."""
        pixmap = QPixmap(34, 34)
        pixmap.fill(Qt.transparent)
        painter = QPainter(pixmap)
        painter.setRenderHint(QPainter.RenderHint.Antialiasing)

        # Render the supplied Bootstrap eyedropper SVG instead of maintaining
        # a second hand-drawn approximation in code.
        renderer = QtSvg.QSvgRenderer(dayu_utils.get_static_file('eyedropper.svg'))
        icon = QImage(25, 25, QImage.Format.Format_ARGB32_Premultiplied)
        icon.fill(Qt.transparent)
        icon_painter = QPainter(icon)
        renderer.render(icon_painter)
        icon_painter.setCompositionMode(QPainter.CompositionMode.CompositionMode_SourceIn)
        icon_painter.fillRect(icon.rect(), QColor(94, 203, 239))
        icon_painter.end()
        painter.drawImage(6, 2, icon)

        # The sampled color sits at the actual picking hotspot, not beside it.
        painter.setBrush(self.repair_color)
        painter.setPen(QPen(self._contrast_color(self.repair_color), 2))
        painter.drawEllipse(4, 26, 7, 7)
        painter.end()
        return QCursor(pixmap, 7, 29)

    @staticmethod
    def _contrast_color(color: QColor) -> QColor:
        luminance = 0.299 * color.red() + 0.587 * color.green() + 0.114 * color.blue()
        return QColor(20, 20, 20, 230) if luminance > 145 else QColor(255, 255, 255, 230)

    def update_cursor(self, sampling_color=None):
        """Install the cursor for the active drawing tool on view and viewport."""
        if sampling_color is not None:
            self._sampling_color = bool(sampling_color)

        tool = self.viewer.current_tool
        if tool == 'repair' and self._sampling_color:
            cursor = self.eyedropper_cursor
        elif tool == 'repair':
            cursor = self.repair_cursor
        elif tool == 'brush':
            cursor = self.brush_cursor
        elif tool == 'eraser':
            cursor = self.eraser_cursor
        else:
            return

        self.viewer.setCursor(cursor)
        self.viewer.viewport().setCursor(cursor)

    def sample_repair_color(self, scene_pos: QPointF) -> bool:
        """Sample the topmost rendered image/patch pixel below a scene point."""
        for item in self._scene.items(scene_pos):
            if not isinstance(item, QGraphicsPixmapItem):
                continue
            local = item.mapFromScene(scene_pos)
            x, y = int(local.x()), int(local.y())
            image = item.pixmap().toImage()
            if 0 <= x < image.width() and 0 <= y < image.height():
                self.repair_color = image.pixelColor(x, y)
                self.repair_color.setAlpha(255)
                self.repair_cursor = self.create_repair_cursor(self._brush_cursor_size)
                self.eyedropper_cursor = self.create_eyedropper_cursor()
                self.update_cursor()
                return True
        return False

    @staticmethod
    def is_repair_item(item) -> bool:
        return (
            isinstance(item, QGraphicsPathItem)
            and item.data(1) == 'repair'
        )
    
    def save_brush_strokes(self) -> List[Dict]:
        strokes = []
        
        # Also collect any currently visible strokes
        for item in self._scene.items():
            if isinstance(item, QGraphicsPathItem) and item != self.viewer.photo:
                strokes.append({
                    'path': item.path(),
                    'pen': item.pen().color().name(QColor.HexArgb),
                    'brush': item.brush().color().name(QColor.HexArgb),
                    'width': item.pen().width(),
                    'kind': item.data(1) or 'mask',
                })
        return strokes

    def load_brush_strokes(self, strokes: List[Dict]):
        self.clear_brush_strokes(page_switch=True)
        for stroke in reversed(strokes):
            pen = QPen()
            pen.setColor(QColor(stroke['pen']))
            pen.setWidth(stroke['width'])
            pen.setStyle(Qt.SolidLine)
            pen.setCapStyle(Qt.RoundCap)
            pen.setJoinStyle(Qt.RoundJoin)
            brush = QBrush(QColor(stroke['brush']))
            if brush.color() == QColor("#80ff0000"):
                item = self._scene.addPath(stroke['path'], pen, brush)
            else:
                item = self._scene.addPath(stroke['path'], pen)
            item.setData(1, stroke.get('kind', 'mask'))
            item.setZValue(0.7 if self.is_repair_item(item) else 0.8)
                
    def clear_brush_strokes(self, page_switch=False):
        if page_switch:      
            items_to_remove = [item for item in self._scene.items()
                               if isinstance(item, QGraphicsPathItem) and item != self.viewer.photo]
            for item in items_to_remove:
                self._scene.removeItem(item)
            self._scene.update()
        else:
            command = ClearBrushStrokesCommand(self.viewer)
            self.viewer.command_emitted.emit(command)
            
    def clear_brush_strokes_in_scene_rects(self, scene_rects):
        """Clear only strokes covered by completed webtoon inpainting patches."""
        if not scene_rects:
            return
        self.viewer.command_emitted.emit(ClearBrushStrokesCommand(self.viewer, scene_rects))
    def has_drawn_elements(self):
        for item in self._scene.items():
            if (
                isinstance(item, QGraphicsPathItem)
                and item != self.viewer.photo
                and not self.is_repair_item(item)
            ):
                return True
        return False
        
    def generate_mask_from_strokes(self):
        if not self.viewer.hasPhoto(): 
            return None
        
        # Check if there are any brush strokes to process
        if not self.has_drawn_elements():
            return None

        # Handle webtoon mode vs regular mode for getting dimensions
        is_webtoon_mode = self.viewer.webtoon_mode
        if is_webtoon_mode:
            # In webtoon mode, use visible area dimensions
            visible_image, mappings = self.viewer.get_visible_area_image()
            if visible_image is None:
                return None
            height, width = visible_image.shape[:2]
        else:
            # Regular mode - use photo dimensions
            image_rect = self.viewer.photo.boundingRect()
            width, height = int(image_rect.width()), int(image_rect.height())
        
        # Ensure we have valid dimensions
        if width <= 0 or height <= 0:
            return None
        
        human_qimg = QImage(width, height, QImage.Format_Grayscale8)
        gen_qimg = QImage(width, height, QImage.Format_Grayscale8)
        human_qimg.fill(0)
        gen_qimg.fill(0)

        human_painter, gen_painter = QPainter(human_qimg), QPainter(gen_qimg)
        
        # Get transformation values for debug logging
        visible_scene_top = 0
        visible_scene_left = 0
        
        # Set up coordinate transformation for webtoon mode
        if is_webtoon_mode:
            
            # Don't use viewport bounds - use the actual visible area bounds from the mappings
            visible_image, mappings = self.viewer.get_visible_area_image()
            if mappings:
                # Get the top-left corner of the visible area in scene coordinates
                # Use scene_y_start which is the actual scene coordinate where the visible area starts
                visible_scene_top = mappings[0]['scene_y_start']
                visible_scene_left = 0  # Assuming webtoon width starts at 0
                
                # Transform from scene coordinates to visible area image coordinates
                human_painter.translate(-visible_scene_left, -visible_scene_top)
                gen_painter.translate(-visible_scene_left, -visible_scene_top)
            else:
                # Fallback: no transformation if no mappings
                print(f"[DEBUG] No mappings available, using direct scene coordinates")
        
        human_pen = QPen(QColor(255, 255, 255), self.brush_size)
        # Generated segmentation paths already encode the dilated automatic
        # mask.  Rasterize their fill only: adding an outline and dilating it
        # again makes manual Clean cover substantially more than Automatic.
        gen_pen = QPen(Qt.PenStyle.NoPen)
        human_painter.setPen(human_pen)
        gen_painter.setPen(gen_pen)
        brush = QBrush(QColor(255, 255, 255))
        human_painter.setBrush(brush)
        gen_painter.setBrush(brush)

        for item in self._scene.items():
            if isinstance(item, QGraphicsPathItem) and item != self.viewer.photo:
                if self.is_repair_item(item):
                    continue
                painter = gen_painter if QColor(item.brush().color().name(QColor.HexArgb)) == "#80ff0000" else human_painter
                # Get the path bounding rect to see where the stroke is
                item_pos = item.pos()
                # Draw the path - the painter already has the transformation applied
                # We need to draw at the item position + path coordinates
                painter.save()
                painter.translate(item_pos)
                painter.drawPath(item.path())
                painter.restore()
        
        human_painter.end()
        gen_painter.end()
        
        def qimage_to_np(qimg):
            # Check for valid dimensions
            if qimg.width() <= 0 or qimg.height() <= 0:
                return np.zeros((max(1, qimg.height()), max(1, qimg.width())), dtype=np.uint8)
            
            ptr = qimg.constBits()
            arr = np.array(ptr).reshape(qimg.height(), qimg.bytesPerLine())
            return arr[:, :qimg.width()]
            
        human_mask = qimage_to_np(human_qimg)
        gen_mask = qimage_to_np(gen_qimg)

        # Human brush strokes are intentionally expanded for forgiving manual
        # cleanup.  Generated segmentation paths must retain their original
        # automatic-mask geometry.
        # A one-pixel halo catches antialiased edges without making the actual
        # cleanup area noticeably wider than the brush the user painted.
        human_mask = imk.dilate(human_mask, np.ones((3, 3), np.uint8), iterations=1)

        # Combine masks (bitwise_or equivalent)
        final_mask = np.where((human_mask > 0) | (gen_mask > 0), 255, 0).astype(np.uint8)
        return final_mask
    
    def draw_segmentation_lines(self, text_bbox, image=None, stroke=None):
        if stroke is None:
            stroke = self.make_segmentation_stroke_data(text_bbox, image)
        if stroke is None:
            return

        # Wrap in one GraphicsPathItem & emit
        fill_color = QtGui.QColor(255, 0, 0, 128)  # Semi-transparent red
        outline_color = QtGui.QColor(255, 0, 0)    # Solid red
        item = QtWidgets.QGraphicsPathItem(stroke['path'])
        item.setPen(QtGui.QPen(outline_color, 2, QtCore.Qt.SolidLine))
        item.setBrush(QtGui.QBrush(fill_color))

        self.viewer.command_emitted.emit(SegmentBoxesCommand(self.viewer, [item]))
        
        # Ensure the rectangles are visible
        self.viewer._scene.update()

    def make_segmentation_stroke_data(self, text_bbox, image=None):
        blk = text_bbox if hasattr(text_bbox, "xyxy") else None
        bbox = blk.xyxy if blk is not None else text_bbox
        if bbox is None or len(bbox) < 4:
            return None

        # 1) Use text_bbox coordinates directly
        min_x, min_y, max_x, max_y = [int(v) for v in bbox]
        w, h = max_x - min_x + 1, max_y - min_y + 1

        # 2) Get the image
        visible_scene_top = 0
        visible_scene_left = 0
        if image is None:
            if self.viewer.webtoon_mode:
                visible_image, mappings = self.viewer.get_visible_area_image()
                if visible_image is not None and mappings:
                    image = visible_image
                    visible_scene_top = mappings[0]['scene_y_start']
                    visible_scene_left = 0
                    img_min_x = int(min_x - visible_scene_left)
                    img_min_y = int(min_y - visible_scene_top)
                    img_max_x = int(max_x - visible_scene_left)
                    img_max_y = int(max_y - visible_scene_top)
                else:
                    image = None
            else:
                image = self.viewer.get_image_array()
        else:
            # Image is provided directly (e.g. from background or multi-page worker)
            if self.viewer.webtoon_mode:
                img_min_x = min_x
                img_min_y = min_y
                img_max_x = max_x
                img_max_y = max_y

        crop_mask = None
        cx1, cy1 = 0, 0
        if image is not None:
            try:
                if blk is not None and not self.viewer.webtoon_mode:
                    crop_mask, bounds = build_block_mask_data(
                        image,
                        blk,
                        default_padding=5,
                        require_text_or_translation=False,
                        clip_to_bubble=True,
                    )
                    if crop_mask is not None and bounds is not None:
                        cx1, cy1, _cx2, _cy2 = [int(v) for v in bounds]
                else:
                    if self.viewer.webtoon_mode:
                        crop_bbox = [img_min_x, img_min_y, img_max_x, img_max_y]
                    else:
                        crop_bbox = [min_x, min_y, max_x, max_y]

                    cx1, cy1, cx2, cy2 = adjust_text_line_coordinates(crop_bbox, 10, 10, image)
                    crop = image[cy1:cy2, cx1:cx2]

                    crop_mask = detect_content_mask_in_bbox(crop)
                    if crop_mask is not None and np.any(crop_mask):
                        close_kernel = imk.get_structuring_element(imk.MORPH_RECT, (3, 3))
                        crop_mask = imk.morphology_ex(crop_mask, imk.MORPH_CLOSE, close_kernel)
                        dil_kernel = np.ones((5, 5), np.uint8)
                        crop_mask = imk.dilate(crop_mask, dil_kernel, iterations=1)
            except Exception as e:
                print(f"Failed to generate pixel-accurate mask in make_segmentation_stroke_data: {e}")
                crop_mask = None

        if crop_mask is not None and np.any(crop_mask):
            contours, _ = imk.find_contours(crop_mask)
            path = QtGui.QPainterPath()
            path.setFillRule(Qt.FillRule.WindingFill)
            for cnt in contours:
                pts = cnt.squeeze(1)
                if pts.ndim != 2 or pts.shape[0] < 3:
                    continue
                x0, y0 = pts[0]
                offset_x = cx1 + visible_scene_left
                offset_y = cy1 + visible_scene_top
                path.moveTo(x0 + offset_x, y0 + offset_y)
                for x, y in pts[1:]:
                    path.lineTo(x + offset_x, y + offset_y)
                path.closeSubpath()
        else:
            # Fallback to block bounding box if crop mask generation fails
            path = QtGui.QPainterPath()
            path.addRect(min_x, min_y, w, h)

        if path.isEmpty():
            return None

        stroke = {
            'path': path,
            'pen': QColor(255, 0, 0).name(QColor.HexArgb),
            'brush': QColor(255, 0, 0, 128).name(QColor.HexArgb),
            'width': 2,
        }
        return stroke

    # def draw_segmentation_lines(self, bboxes, layers: int = 1, scale_factor: float = 1.0):
    #     if not self.viewer.hasPhoto() or not bboxes: return
        
    #     all_points = np.array(bboxes).reshape(-1, 2)
    #     centroid = np.mean(all_points, axis=0)

    #     scaled_segments = []
    #     for x1, y1, x2, y2 in bboxes:
    #         p1 = (np.array([x1, y1]) - centroid) * scale_factor + centroid
    #         p2 = (np.array([x2, y2]) - centroid) * scale_factor + centroid
    #         scaled_segments.append((*p1, *p2))
            
    #     fill_color = QColor(255, 0, 0, 128)
    #     outline_color = QColor(255, 0, 0)
    #     pen = QPen(outline_color, 2, Qt.SolidLine)
    #     brush = QBrush(fill_color)

    #     items = []
    #     for _ in range(layers):
    #         for x1, y1, x2, y2 in scaled_segments:
    #             path = QPainterPath()
    #             path.addRect(QtCore.QRectF(x1, y1, x2 - x1, y2 - y1))
    #             path_item = QGraphicsPathItem(path)
    #             path_item.setPen(pen)
    #             path_item.setBrush(brush)
    #             items.append(path_item)
        
    #     if items:
    #         command = SegmentBoxesCommand(self.viewer, items)
    #         self.viewer.command_emitted.emit(command)
