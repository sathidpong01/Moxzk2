from dataclasses import dataclass, field
from typing import Optional, List, Any
from PySide6.QtGui import QColor
from PySide6.QtCore import Qt
from app.ui.canvas.text_item import OutlineType

@dataclass
class TextItemProperties:
    """Dataclass for TextBlockItem properties to reduce duplication in construction"""
    text: str = ""
    font_family: str = ""
    font_size: float = 20
    text_color: QColor = None
    alignment: Qt.AlignmentFlag = Qt.AlignmentFlag.AlignCenter
    line_spacing: float = 1.0
    emotion: str = "normal"
    font_manual: bool = False
    outline_color: Optional[QColor] = None
    outline_width: float = 1
    outline: bool = False
    bold: bool = False
    italic: bool = False
    underline: bool = False
    direction: Qt.LayoutDirection = Qt.LayoutDirection.LeftToRight
    
    # Position and transformation properties
    position: tuple = (0, 0)  # (x, y)
    rotation: float = 0
    scale: float = 1.0
    z_value: float = 1.0
    object_id: str = ""
    transform_origin: Optional[tuple] = None  # (x, y)
    
    # Layout properties
    width: Optional[float] = None
    height: Optional[float] = None
    vertical: bool = False
    layout_overflow: bool = False
    layout_target_size: Optional[tuple] = None
    
    # Advanced properties
    selection_outlines: list = field(default_factory=list)
            
    @classmethod
    def from_dict(cls, data: dict) -> 'TextItemProperties':
        """Create TextItemProperties from dictionary state"""
        props = cls()
        
        # Basic text properties
        props.text = data.get('text', '')
        props.font_family = data.get('font_family', '')
        props.font_size = data.get('font_size', 20)
        props.line_spacing = data.get('line_spacing', 1.2)
        props.emotion = data.get('emotion', 'normal')
        props.font_manual = bool(data.get('font_manual', False))
        props.bold = data.get('bold', False)
        props.italic = data.get('italic', False)
        props.underline = data.get('underline', False)
        
        # Color properties
        if 'text_color' in data:
            if isinstance(data['text_color'], QColor):
                props.text_color = data['text_color']
            elif data['text_color'] is not None:
                props.text_color = QColor(data['text_color'])
        
        if 'outline_color' in data:
            if isinstance(data['outline_color'], QColor):
                props.outline_color = data['outline_color']
            elif data['outline_color']:
                props.outline_color = QColor(data['outline_color'])
                
        props.outline_width = data.get('outline_width', 1)
        if 'outline' in data:
            props.outline = bool(data.get('outline', False))
        else:
            props.outline = _has_full_document_outline(data.get('selection_outlines', []))
        
        # Alignment
        if 'alignment' in data:
            if isinstance(data['alignment'], int):
                props.alignment = Qt.AlignmentFlag(data['alignment'])
            else:
                props.alignment = data['alignment']
                
        # Direction – stored as Qt.LayoutDirection enum but may arrive as a plain
        # integer after JSON round-trips (RightToLeft=1, LeftToRight=0).
        if 'direction' in data:
            dir_val = data['direction']
            if isinstance(dir_val, int):
                try:
                    props.direction = Qt.LayoutDirection(dir_val)
                except (ValueError, KeyError):
                    props.direction = Qt.LayoutDirection.LeftToRight
            else:
                props.direction = dir_val
            
        # Position and transformation
        props.position = data.get('position', (0, 0))
        props.rotation = data.get('rotation', 0)
        props.scale = data.get('scale', 1.0)
        props.z_value = float(data.get('z_value', 1.0))
        props.object_id = str(data.get('object_id') or '')
        props.transform_origin = data.get('transform_origin')
        
        # Layout
        props.width = data.get('width')
        props.height = data.get('height')
        props.vertical = data.get('vertical', False)
        props.layout_overflow = bool(data.get('layout_overflow', False))
        target = data.get('layout_target_size')
        if isinstance(target, (tuple, list)) and len(target) == 2:
            import math
            if all(isinstance(value, (int, float)) and math.isfinite(value) and value > 0 for value in target):
                props.layout_target_size = tuple(target)
        
        # Advanced
        props.selection_outlines = data.get('selection_outlines', [])
        
        return props
    
    @classmethod
    def from_text_item(cls, item) -> 'TextItemProperties':
        """Create TextItemProperties from an existing TextBlockItem"""
        props = cls()
        
        # Basic text properties
        props.text = item.toHtml()
        props.font_family = item.font_family
        props.font_size = item.font_size
        props.text_color = item.text_color
        props.alignment = item.alignment
        props.line_spacing = item.line_spacing
        props.emotion = getattr(item, 'emotion', 'normal')
        props.font_manual = bool(getattr(item, 'font_manual', False))
        props.outline_color = item.outline_color
        props.outline_width = item.outline_width
        props.outline = bool(getattr(item, 'outline', False))
        props.bold = item.bold
        props.italic = item.italic
        props.underline = item.underline
        props.direction = item.direction
        
        # Position and transformation
        props.position = (item.pos().x(), item.pos().y())
        props.rotation = item.rotation()
        props.scale = item.scale()
        props.z_value = item.zValue()
        props.object_id = str(getattr(item, 'object_id', ''))
        if hasattr(item, 'transformOriginPoint'):
            origin = item.transformOriginPoint()
            props.transform_origin = (origin.x(), origin.y())
        
        # Layout properties
        props.width = item.boundingRect().width()
        props.height = item.boundingRect().height()
        props.vertical = getattr(item, 'vertical', False)
        props.layout_overflow = bool(getattr(item, 'layout_overflow', False))
        props.layout_target_size = getattr(item, 'layout_target_size', None)
        
        # Advanced properties
        props.selection_outlines = getattr(item, 'selection_outlines', []).copy()
        
        return props
    
    def to_dict(self) -> dict:
        """Convert TextItemProperties to dictionary"""
        return {
            'text': self.text,
            'font_family': self.font_family,
            'font_size': self.font_size,
            'text_color': self.text_color,
            'alignment': self.alignment,
            'line_spacing': self.line_spacing,
            'emotion': self.emotion,
            'font_manual': self.font_manual,
            'outline_color': self.outline_color,
            'outline_width': self.outline_width,
            'outline': self.outline,
            'bold': self.bold,
            'italic': self.italic,
            'underline': self.underline,
            'direction': self.direction,
            'position': self.position,
            'rotation': self.rotation,
            'scale': self.scale,
            'z_value': self.z_value,
            'object_id': self.object_id,
            'transform_origin': self.transform_origin,
            'width': self.width,
            'height': self.height,
            'vertical': self.vertical,
            'layout_overflow': self.layout_overflow,
            'layout_target_size': self.layout_target_size,
            'selection_outlines': self.selection_outlines,
        }


def _has_full_document_outline(selection_outlines: list) -> bool:
    for outline in selection_outlines or []:
        outline_type = outline.get('type') if isinstance(outline, dict) else getattr(outline, 'type', None)
        if outline_type == OutlineType.Full_Document:
            return True
        if isinstance(outline_type, str) and outline_type.lower() == "full_document":
            return True
    return False
