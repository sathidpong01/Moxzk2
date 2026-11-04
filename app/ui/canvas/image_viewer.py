import numpy as np
import uuid
from typing import List, Dict

from PySide6 import QtWidgets, QtCore, QtGui
from PySide6.QtWidgets import QGraphicsView, QGraphicsPixmapItem, QGraphicsScene
from PySide6.QtCore import Signal, Qt, QRectF, QPointF

from app.ui.dayu_widgets import dayu_theme

from .text_item import TextBlockItem
from .text.text_item_properties import TextItemProperties
from .rectangle import MoveableRectItem
from .rotate_cursor import RotateHandleCursors
from .drawing_manager import DrawingManager
from .interaction_manager import InteractionManager
from .event_handler import EventHandler


class ImageViewer(QGraphicsView):
    # Signals
    transform_changed = Signal()
    rectangle_created = Signal(MoveableRectItem)
    rectangle_selected = Signal(QRectF)
    rectangle_deleted = Signal(QRectF)
    command_emitted = Signal(QtGui.QUndoCommand)
    connect_rect_item = Signal(MoveableRectItem)
    connect_text_item =  Signal(TextBlockItem)
    text_group_moved = Signal(object)
    clear_text_edits = Signal()

    def __init__(self, parent):
        super().__init__(parent)
        
        # Core Setup
        self._scene = QGraphicsScene(self)
        self.setScene(self._scene)
        self.photo = QGraphicsPixmapItem()
        self.photo.setShapeMode(QGraphicsPixmapItem.BoundingRectShape)
        self._scene.addItem(self.photo)

        # Managers using Composition
        self.drawing_manager = DrawingManager(self)
        self.interaction_manager = InteractionManager(self)
        self.event_handler = EventHandler(self)

        # Viewer Properties
        self.setTransformationAnchor(QGraphicsView.AnchorUnderMouse)
        self.setResizeAnchor(QGraphicsView.AnchorUnderMouse)
        self.setVerticalScrollBarPolicy(Qt.ScrollBarAsNeeded)
        self.setHorizontalScrollBarPolicy(Qt.ScrollBarAsNeeded)
        self.apply_theme()
        self.setFrameShape(QtWidgets.QFrame.NoFrame)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        self.viewport().setAttribute(Qt.WidgetAttribute.WA_AcceptTouchEvents, True)
        self.viewport().grabGesture(Qt.GestureType.PanGesture)
        # Default to NoDrag; only enable ScrollHandDrag when explicit 'pan' tool is active
        self.setDragMode(QGraphicsView.DragMode.NoDrag)
        
        # State
        self.empty = True
        self.zoom = 0
        self.current_tool = None
        self._space_pan_active = False
        self._space_pan_previous_tool = None
        self.panning = False
        self.pan_start_pos = None
        self.last_pan_pos = QtCore.QPoint()
        self.total_scale_factor = 0.2 
        self.rotate_cursors = RotateHandleCursors()
        
        # Item lists
        self.rectangles: list[MoveableRectItem] = []
        self.text_items: list[TextBlockItem] = []
        self.selected_rect: MoveableRectItem = None
        
        # Box drawing state
        self.start_point: QPointF = None
        self.current_rect: MoveableRectItem = None
        self._ocr_review_regions = {}
        self._ocr_review_selected = None
        from .zoom_control import ZoomControl
        self.zoom_control = ZoomControl(self)

    def zoom_in(self):
        self.zoom_by(1.25)

    def zoom_out(self):
        self.zoom_by(1 / 1.25)

    def zoom_by(self, factor):
        if not self.hasPhoto():
            return
        anchor = self.transformationAnchor()
        self.setTransformationAnchor(QGraphicsView.AnchorViewCenter)
        try:
            self.scale(factor, factor)
        finally:
            self.setTransformationAnchor(anchor)

    def set_ocr_review_regions(self, regions: dict[int, QRectF], selected: int | None = None):
        self._ocr_review_regions = regions
        self._ocr_review_selected = selected
        self.viewport().update()

    def drawForeground(self, painter, rect):
        super().drawForeground(painter, rect)
        # View-only markers stay out of scene exports and project state.
        for index, region in sorted(self._ocr_review_regions.items(), key=lambda entry: entry[0] == self._ocr_review_selected):
            selected = index == self._ocr_review_selected
            color = QtGui.QColor("#ff5d8f" if selected else "#41b9ff" if index < 0 else "#f6c344")
            painter.save()
            pen = QtGui.QPen(color, 4 if selected else 2)
            pen.setCosmetic(True)
            painter.setPen(pen)
            fill = QtGui.QColor(color)
            fill.setAlpha(35)
            painter.setBrush(fill)
            painter.drawRect(region)
            point = self.viewportTransform().map(region.topLeft())
            painter.resetTransform()
            label = f"M{-index}" if index < 0 else str(index + 1)
            font = painter.font()
            font.setPixelSize(13)
            font.setBold(True)
            painter.setFont(font)
            bounds = painter.fontMetrics().boundingRect(label).adjusted(-3, -2, 3, 2)
            bounds.moveTopLeft(QtCore.QPoint(round(point.x()), round(point.y())))
            painter.fillRect(bounds, color)
            painter.setPen(QtGui.QColor("#101010"))
            painter.drawText(bounds, Qt.AlignCenter, label)
            painter.restore()

    def apply_theme(self, is_dark: bool = True) -> None:
        color = dayu_theme.canvas_color if is_dark else "#1e1e1e"
        self.setBackgroundBrush(QtGui.QBrush(QtGui.QColor(color)))
        self.viewport().update()

    # Public API
    def hasPhoto(self) -> bool:
        return not self.empty
    


    def fitInView(self):
        if self.hasPhoto():
            rect = self.photo.boundingRect()
            if not rect.isNull():
                self.setSceneRect(rect)
                unity = self.transform().mapRect(QRectF(0, 0, 1, 1))
                self.scale(1 / unity.width(), 1 / unity.height())
                viewrect = self.viewport().rect()
                scenerect = self.transform().mapRect(rect)
                factor = min(viewrect.width() / scenerect.width(),
                             viewrect.height() / scenerect.height())
                self.scale(factor, factor)
                self.centerOn(rect.center())

    def set_tool(self, tool: str):
        self.event_handler.cancel_interaction()
        if self._space_pan_active:
            # A toolbar change made while Space is down becomes the tool to
            # return to when the temporary pan ends.
            self._space_pan_previous_tool = tool
            self.viewport().setCursor(Qt.CursorShape.OpenHandCursor)
            return
        self.current_tool = tool
        self.transform_changed.emit()
        self.setInteractive(tool not in {'brush', 'eraser', 'repair'})
        if tool == 'pan':
            self.setDragMode(QGraphicsView.ScrollHandDrag)
        elif tool in ['brush', 'eraser', 'repair']:
            self.setDragMode(QGraphicsView.NoDrag)
            self.drawing_manager.update_cursor(sampling_color=False)
        else:
            self.setDragMode(QGraphicsView.NoDrag)
            self.viewport().unsetCursor()

    @property
    def brush_size(self):
        return self.drawing_manager.brush_size

    @brush_size.setter
    def brush_size(self, size: int):
        self.drawing_manager.set_brush_size(size)

    @property
    def eraser_size(self):
        return self.drawing_manager.eraser_size

    @eraser_size.setter
    def eraser_size(self, size: int):
        self.drawing_manager.set_eraser_size(size)

    def scale(self, sx, sy):
        super().scale(sx, sy)
        self.transform_changed.emit()
        self.drawing_manager.update_cursor()

    def setTransform(self, matrix, combine=False):
        super().setTransform(matrix, combine)
        self.transform_changed.emit()
        self.drawing_manager.update_cursor()

    def resetTransform(self):
        super().resetTransform()
        self.transform_changed.emit()
        self.drawing_manager.update_cursor()

    # Event Handler Methods (Delegated to EventHandler)
    def mousePressEvent(self, event):
        self.event_handler.handle_mouse_press(event)

    def mouseMoveEvent(self, event):
        self.event_handler.handle_mouse_move(event)

    def mouseReleaseEvent(self, event):
        self.event_handler.handle_mouse_release(event)

    def wheelEvent(self, event):
        self.event_handler.handle_wheel(event)

    def viewportEvent(self, event):
        return self.event_handler.handle_viewport_event(event)

    def keyPressEvent(self, event):
        if event.key() == Qt.Key_Escape:
            self.event_handler.cancel_interaction()
            event.accept()
            return
        focus_item = self._scene.focusItem()
        if event.key() == Qt.Key.Key_Space and not (
            isinstance(focus_item, TextBlockItem) and focus_item.editing_mode
        ):
            self.begin_temporary_pan()
            event.accept()
            return
        if event.key() == Qt.Key.Key_Alt and self.current_tool == 'repair':
            self.drawing_manager.update_cursor(sampling_color=True)
        super().keyPressEvent(event)

    def keyReleaseEvent(self, event):
        if event.key() == Qt.Key.Key_Space and self._space_pan_active:
            if not event.isAutoRepeat():
                self.end_temporary_pan()
            event.accept()
            return
        if event.key() == Qt.Key.Key_Alt and self.current_tool == 'repair':
            self.drawing_manager.update_cursor(sampling_color=False)
        super().keyReleaseEvent(event)

    def focusOutEvent(self, event):
        self.event_handler.cancel_interaction()
        self.end_temporary_pan()
        super().focusOutEvent(event)

    def begin_temporary_pan(self):
        if self._space_pan_active:
            return
        self._space_pan_previous_tool = self.current_tool
        self.set_tool('pan')
        self._space_pan_active = True
        self.transform_changed.emit()

    def end_temporary_pan(self):
        if not self._space_pan_active:
            return
        previous_tool = self._space_pan_previous_tool
        self._space_pan_active = False
        self._space_pan_previous_tool = None
        self.panning = False
        self.set_tool(previous_tool)

    def constrain_point(self, point: QPointF) -> QPointF:
        if self.hasPhoto():
            return QPointF(
                max(0, min(point.x(), self.photo.pixmap().width())),
                max(0, min(point.y(), self.photo.pixmap().height()))
            )
        return point


    def get_image_array(self, paint_all=False, include_patches=True):
        """
        Return the current page with optional patches and scene items.
        """
        if not self.hasPhoto():
            return None


        # Handle regular single image mode
        if self.photo.pixmap() is None:
            return None

        qimage = None
        if paint_all:
            from .save_renderer import ImageSaveRenderer
            renderer = ImageSaveRenderer(self.get_image_array(include_patches=include_patches))
            state = self.save_state()
            state['brush_strokes'] = self.drawing_manager.save_brush_strokes()
            renderer.add_state_to_image(state)
            return renderer.render_to_image()

        if include_patches:
            pixmap = self.photo.pixmap()
            qimage = QtGui.QImage(pixmap.size(), QtGui.QImage.Format_ARGB32)
            qimage.fill(Qt.transparent)
            painter = QtGui.QPainter(qimage)
            painter.setRenderHint(QtGui.QPainter.RenderHint.SmoothPixmapTransform, True)
            painter.drawPixmap(0, 0, pixmap)
            
            # Updated patch detection logic - patches are now added directly to scene
            for item in self._scene.items(QtCore.Qt.SortOrder.AscendingOrder):
                if isinstance(item, QGraphicsPixmapItem) and item != self.photo:
                    # Check if this is a patch item (has the hash key data)
                    if item.data(0) is not None:  # HASH_KEY = 0 from PatchCommandBase
                        pos = item.pos()
                        painter.drawPixmap(int(pos.x()), int(pos.y()), item.pixmap())
            painter.end()
        else:
            qimage = self.photo.pixmap().toImage()

        # Convert QImage to image
        qimage = qimage.convertToFormat(QtGui.QImage.Format.Format_RGB888)
        width = qimage.width()
        height = qimage.height()
        bytes_per_line = qimage.bytesPerLine()

        byte_count = qimage.sizeInBytes()
        expected_size = height * bytes_per_line  # bytes per line can include padding

        if byte_count != expected_size:
            print(f"QImage sizeInBytes: {byte_count}, Expected size: {expected_size}")
            print(f"Image dimensions: ({width}, {height}), Format: {qimage.format()}")
            raise ValueError(f"Byte count mismatch: got {byte_count} but expected {expected_size}")

        ptr = qimage.bits()

        # Convert memoryview to a numpy array considering the complete data with padding
        arr = np.array(ptr).reshape((height, bytes_per_line))
        # Exclude the padding bytes, keeping only the relevant image data
        arr = arr[:, :width * 3]
        # Reshape to the correct dimensions without the padding bytes
        arr = arr.reshape((height, width, 3))

        return arr
    
    def qimage_from_array(self, img_array: np.ndarray):
        height, width, channel = img_array.shape
        bytes_per_line = 3 * width
        qimage = QtGui.QImage(img_array.data, width, height, bytes_per_line, QtGui.QImage.Format.Format_RGB888)
        return qimage

    def display_image_array(self, img_array: np.ndarray, fit: bool = True):
        qimage = self.qimage_from_array(img_array)
        pixmap = QtGui.QPixmap.fromImage(qimage)
        self.clear_scene()
        self.setPhoto(pixmap, fit=fit)

    def clear_scene(self):
        self.event_handler.cancel_interaction()
        self.set_ocr_review_regions({})
        self._scene.clear()
        self.rectangles.clear()
        self.text_items.clear()
        self.selected_rect = None
        self.photo = QGraphicsPixmapItem()
        self.photo.setShapeMode(QGraphicsPixmapItem.BoundingRectShape)
        self._scene.addItem(self.photo)
        self.empty = True
        self.transform_changed.emit()

    def setPhoto(self, pixmap: QtGui.QPixmap = None, fit: bool = True):
        self.event_handler.cancel_interaction()
        if pixmap and not pixmap.isNull():
            self.empty = False
            self.photo.setPixmap(pixmap)
            # The regular-page drag handlers constrain items to the scene's
            # rectangle. QGraphicsView.setSceneRect (used when restoring the
            # saved view) does not set QGraphicsScene.sceneRect, so keep the
            # scene bounds tied to the displayed image as well.
            self._scene.setSceneRect(self.photo.boundingRect())
            if fit:
                self.fitInView()
        else:
            self.empty = True
            self.photo.setPixmap(QtGui.QPixmap())
        self.zoom = 0

        self.transform_changed.emit()

    def get_mask_for_inpainting(self):
        mask = self.drawing_manager.generate_mask_from_strokes()
        return mask
    
    def create_rect_item(self, rect: QRectF, scene_pos: QPointF = None) -> MoveableRectItem:
        rect_item = MoveableRectItem(rect, None)
        self._scene.addItem(rect_item)
        return rect_item

    def add_rectangle(self, rect: QRectF, position: QPointF, rotation: float = 0, origin: QPointF = None) -> MoveableRectItem:
        rect_item = self.create_rect_item(rect)
        rect_item.setPos(position)
        rect_item.setRotation(rotation)
        if origin:
            rect_item.setTransformOriginPoint(origin)
        self.connect_rect_item.emit(rect_item)
        self.rectangles.append(rect_item)
        return rect_item
    
    def add_text_item(self, properties) -> TextBlockItem:
        """
        Create and add a TextBlockItem to the scene using TextItemProperties.
        
        Args:
            properties: TextItemProperties dataclass containing all text item settings
            
        Returns:
            TextBlockItem: The created text item
        """
        
        # If properties is a dict, convert to TextItemProperties
        if isinstance(properties, dict):
            properties = TextItemProperties.from_dict(properties)
        
        # Create the TextBlockItem with the most up-to-date construction logic
        # Based on the load_state function which has the most complete setup
        item = TextBlockItem(
            text=properties.text, 
            font_family=properties.font_family,
            font_size=properties.font_size, 
            render_color=properties.text_color,
            alignment=properties.alignment, 
            line_spacing=properties.line_spacing,
            outline_color=properties.outline_color, 
            outline_width=properties.outline_width,
            bold=properties.bold, 
            italic=properties.italic, 
            underline=properties.underline,
            direction=properties.direction,
        )
        item.emotion = properties.emotion
        item.font_manual = properties.font_manual
        item.layout_target_size = properties.layout_target_size
        item.set_layout_overflow(properties.layout_overflow)
        
        # Apply width if specified
        if properties.width is not None:
            item.set_text(properties.text, properties.width)
        
        # Set direction if specified
        item.set_direction(properties.direction)
        
        # Set position, rotation, and scale
        item.setPos(QPointF(*properties.position))
        item.setRotation(properties.rotation)
        item.setScale(properties.scale)
        if not properties.object_id:
            properties.object_id = uuid.uuid4().hex
        item.object_id = properties.object_id
        item.setZValue(properties.z_value)

        item.set_vertical(bool(properties.vertical))
        item.set_color(properties.text_color)
        if item.layout and properties.width is not None and properties.height is not None:
            item.layout.set_max_size(properties.width, properties.height)
        if properties.transform_origin:
            item.setTransformOriginPoint(QPointF(*properties.transform_origin))
            
        # Set selection outlines
        item.selection_outlines = properties.selection_outlines.copy()
        item.refresh_layout_overflow()
        
        # Update the item
        item.update()

        # Add to scene and track
        self._scene.addItem(item)
        self.text_items.append(item)
        
        # Emit the connect signal for the text item
        self.connect_text_item.emit(item)
        
        return item

    def get_selected_text_items(self) -> list[TextBlockItem]:
        return [item for item in self.text_items if item.selected]

    def get_selected_rectangles(self) -> list[MoveableRectItem]:
        return [item for item in self.rectangles if item.selected]
    
    # InteractionManager proxy methods
    def sel_rot_item(self):
        return self.interaction_manager.sel_rot_item()
    
    def select_rectangle(self, rect: MoveableRectItem):
        return self.interaction_manager.select_rectangle(rect)
    
    def deselect_rect(self, rect: MoveableRectItem):
        return self.interaction_manager.deselect_rect(rect)
    
    def deselect_all(self):
        return self.interaction_manager.deselect_all()
    
    def clear_rectangles(self, page_switch=False):
        self.event_handler.cancel_interaction()
        return self.interaction_manager.clear_rectangles(page_switch)
        
    
    def clear_text_items(self, delete=True):
        self.event_handler.cancel_interaction()
        return self.interaction_manager.clear_text_items(delete)
    
    # DrawingManager proxy methods
    def clear_brush_strokes(self, page_switch=False):
        self.drawing_manager.clear_brush_strokes(page_switch)

    def load_brush_strokes(self, strokes: List[Dict]):
        self.drawing_manager.load_brush_strokes(strokes)

    def save_brush_strokes(self) -> List[Dict]:
        return self.drawing_manager.save_brush_strokes()

    def draw_segmentation_lines(self, text_bbox, image=None, stroke=None):
        self.drawing_manager.draw_segmentation_lines(text_bbox, image, stroke)

    def has_drawn_elements(self) -> bool:
        return self.drawing_manager.has_drawn_elements()


        
    # State Management
    def save_state(self) -> Dict:
        transform = self.transform()
        center = self.mapToScene(self.viewport().rect().center())
        
        rectangles_state = []
        for item in self._scene.items():
            if isinstance(item, MoveableRectItem):
                rectangles_state.append({
                    'rect': (item.pos().x(), item.pos().y(), item.boundingRect().width(), item.boundingRect().height()),
                    'rotation': item.rotation(),
                    'transform_origin': (item.transformOriginPoint().x(), item.transformOriginPoint().y())
                })
            
        text_items_state = []
        for item in self.text_items:  # insertion order matches load order; avoids Z-inversion from _scene.items()
            text_props = TextItemProperties.from_text_item(item)
            text_items_state.append(text_props.to_dict())

        return {
            'rectangles': rectangles_state,
            'transform': (transform.m11(), transform.m12(), transform.m13(),
                          transform.m21(), transform.m22(), transform.m23(),
                          transform.m31(), transform.m32(), transform.m33()),
            'center': (center.x(), center.y()),
            'scene_rect': (self.sceneRect().x(), self.sceneRect().y(), 
                           self.sceneRect().width(), self.sceneRect().height()),
            'text_items_state': text_items_state
        }

    def load_state(self, state: Dict):
        self.event_handler.cancel_interaction()
        scene_rect = state.get('scene_rect')
        if scene_rect:
            self.setSceneRect(QRectF(*scene_rect))

        transform = state.get('transform')
        if transform:
            self.setTransform(QtGui.QTransform(*transform))

        center = state.get('center')
        if center:
            self.centerOn(QPointF(*center))

        for data in state['rectangles']:
            x, y, w, h = data['rect']
            origin = QPointF(*data.get('transform_origin', (0,0))) if 'transform_origin' in data else None
            self.add_rectangle(QRectF(0,0,w,h), QPointF(x,y), data.get('rotation', 0), origin)

        for data in state.get('text_items_state', []):
            # Use the new add_text_item function for consistency
            self.add_text_item(data)
