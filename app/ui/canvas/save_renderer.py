from PySide6 import QtCore, QtGui, QtWidgets
import imkit as imk
import numpy as np
from app.path_materialization import ensure_path_materialized
from .text_item import TextBlockItem
from .text.text_item_properties import TextItemProperties


def _repair_pen(stroke):
    pen = QtGui.QPen(QtGui.QColor(stroke['pen']))
    pen.setWidthF(stroke['width'])
    pen.setCapStyle(QtCore.Qt.RoundCap)
    pen.setJoinStyle(QtCore.Qt.RoundJoin)
    return pen




class ImageSaveRenderer:
    def __init__(self, image: np.ndarray):
        self.rgb_image = np.ascontiguousarray(image)
        self.scene = QtWidgets.QGraphicsScene()

        self.qimage = self.img_array_to_qimage(self.rgb_image)
        # Create a QGraphicsPixmapItem with the QPixmap
        self.pixmap = QtGui.QPixmap.fromImage(self.qimage)
        self.pixmap_item = QtWidgets.QGraphicsPixmapItem(self.pixmap)

        # Set scene size to match image
        self.scene.setSceneRect(0, 0, self.qimage.width(), self.qimage.height())

        # Add QGraphicsPixmapItem to the scene
        self.scene.addItem(self.pixmap_item)


    def img_array_to_qimage(self, rgb_img: np.ndarray) -> QtGui.QImage:
        height, width, channel = rgb_img.shape
        bytes_per_line = channel * width
        return QtGui.QImage(rgb_img.data, width, height, bytes_per_line, QtGui.QImage.Format.Format_RGB888)

    def add_state_to_image(self, state):
        state = state.copy()
        self.add_repair_strokes(state.get('brush_strokes', []))

        for text_block in state.get('text_items_state', []):
            # Use TextItemProperties for consistent text item construction
            text_props = TextItemProperties.from_dict(text_block)
            
            text_item = TextBlockItem(
                text=text_props.text,
                font_family=text_props.font_family,
                font_size=text_props.font_size,
                render_color=text_props.text_color,
                alignment=text_props.alignment,
                line_spacing=text_props.line_spacing,
                outline_color=text_props.outline_color,
                outline_width=text_props.outline_width,
                bold=text_props.bold,
                italic=text_props.italic,
                underline=text_props.underline,
                direction=text_props.direction,
            )

            text_item.set_text(text_props.text, text_props.width)
            if text_props.direction:
                text_item.set_direction(text_props.direction)
            text_item.setPos(QtCore.QPointF(*text_props.position))
            text_item.setRotation(text_props.rotation)
            text_item.setScale(text_props.scale)
            text_item.setZValue(text_props.z_value)
            text_item.set_vertical(bool(text_props.vertical))
            text_item.set_color(text_props.text_color)
            if text_item.layout and text_props.width is not None and text_props.height is not None:
                text_item.layout.set_max_size(text_props.width, text_props.height)
            if text_props.transform_origin:
                text_item.setTransformOriginPoint(QtCore.QPointF(*text_props.transform_origin))
            text_item.selection_outlines = text_props.selection_outlines.copy()
            text_item.update()

            self.scene.addItem(text_item)

    def add_repair_strokes(self, strokes):
        # Saved scene items are ordered from newest/topmost to oldest.
        for stroke in reversed(strokes):
            if stroke.get('kind') != 'repair':
                continue
            item = self.scene.addPath(stroke['path'], _repair_pen(stroke))
            item.setZValue(0.7)  # Above inpaint patches, below translated text.



    def render_to_image(self):
        # Render at the source resolution. QPainter still applies text and shape
        # antialiasing; supersampling the whole page at 2x creates four times as
        # many pixels and then immediately downsamples them during every export.
        original_size = self.pixmap.size()
        qimage = QtGui.QImage(original_size, QtGui.QImage.Format.Format_ARGB32)
        qimage.fill(QtCore.Qt.transparent)

        # Create a QPainter with antialiasing
        painter = QtGui.QPainter(qimage)
        painter.setRenderHint(QtGui.QPainter.RenderHint.Antialiasing, True)
        painter.setRenderHint(QtGui.QPainter.RenderHint.TextAntialiasing, True)
        painter.setRenderHint(QtGui.QPainter.RenderHint.SmoothPixmapTransform, True)

        # Render the scene
        self.scene.render(painter)
        painter.end()

        # Convert QImage to RGB numpy array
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

    def save_image(self, output_path: str):
        final_rgb = self.render_to_image()
        imk.write_image(output_path, final_rgb)

    def apply_patches(self, patches: list[dict]):
        """Apply inpainting patches to the image."""

        for patch in patches:
            # Extract data from the patch dict
            x, y, w, h = patch['bbox']
            if 'png_path' in patch:
                patch_path = patch['png_path']
                ensure_path_materialized(patch_path)
                patch_image = imk.read_image(patch_path)
            else:
                # Handle direct image data (expected to be RGB format)
                patch_image = patch['image']
            
            # Convert patch to QImage
            patch_qimage = self.img_array_to_qimage(patch_image)
            patch_pixmap = QtGui.QPixmap.fromImage(patch_qimage)
            
            # Create a pixmap item for the patch
            patch_item = QtWidgets.QGraphicsPixmapItem(patch_pixmap, self.pixmap_item)
            
            # Position the patch relative to its parent (pixmap_item)
            patch_item.setPos(x, y)
            patch_item.setZValue(self.pixmap_item.zValue() + 0.5)



