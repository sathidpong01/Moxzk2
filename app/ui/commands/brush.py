from __future__ import annotations

from typing import Any, List
from PySide6.QtCore import QRectF
from PySide6.QtGui import QUndoCommand
from PySide6.QtWidgets import QGraphicsPathItem, QGraphicsScene
from .base import PathCommandBase, PathProperties


def _resolve_scene_and_viewer(scene_or_viewer: Any) -> tuple[QGraphicsScene, Any]:
    """Resolve QGraphicsScene and optional viewer from scene, viewer, or CanvasContext."""
    if hasattr(scene_or_viewer, "_scene"):
        return scene_or_viewer._scene, scene_or_viewer
    elif hasattr(scene_or_viewer, "scene"):
        scene = scene_or_viewer.scene
        if callable(scene):
            scene = scene()
        viewer = getattr(scene_or_viewer, "viewer", None)
        return scene, viewer
    return scene_or_viewer, None


class BrushStrokeCommand(QUndoCommand, PathCommandBase):
    def __init__(self, scene_or_viewer, path_item: QGraphicsPathItem):
        super().__init__()
        self.scene, self.viewer = _resolve_scene_and_viewer(scene_or_viewer)
        self.properties = self.save_path_properties(path_item)

    def redo(self):
        if not self.find_matching_item(self.scene, self.properties):
            path_item = self.create_path_item(self.properties)
            self.scene.addItem(path_item)
            self.scene.update()

    def undo(self):
        matching_item = self.find_matching_item(self.scene, self.properties)
        if matching_item:
            self.scene.removeItem(matching_item)
            self.scene.update()


class SegmentBoxesCommand(QUndoCommand, PathCommandBase):
    def __init__(self, scene_or_viewer, path_items: List[QGraphicsPathItem]):
        super().__init__()
        self.scene, self.viewer = _resolve_scene_and_viewer(scene_or_viewer)
        self.properties_list = [self.save_path_properties(item) for item in path_items]

    def redo(self):
        for properties in self.properties_list:
            if not self.find_matching_item(self.scene, properties):
                path_item = self.create_path_item(properties)
                self.scene.addItem(path_item)
        self.scene.update()

    def undo(self):
        for properties in self.properties_list:
            item = self.find_matching_item(self.scene, properties)
            if item:
                self.scene.removeItem(item)
        self.scene.update()


class ClearBrushStrokesCommand(QUndoCommand, PathCommandBase):
    def __init__(self, scene_or_viewer, scene_rects: List[QRectF] | None = None):
        super().__init__()
        self.scene, self.viewer = _resolve_scene_and_viewer(scene_or_viewer)
        self.properties_list = []
        self.scene_rects = scene_rects or []

    def redo(self):
        self.properties_list = []
        photo_item = getattr(self.viewer, "photo", None)
        for item in self.scene.items():
            if isinstance(item, QGraphicsPathItem) and item != photo_item:
                if item.data(1) == "repair":
                    continue
                if self.scene_rects:
                    item_rect = item.mapRectToScene(item.boundingRect())
                    if not any(item_rect.intersects(rect) for rect in self.scene_rects):
                        continue
                self.properties_list.append(self.save_path_properties(item))
                self.scene.removeItem(item)
        self.scene.update()

    def undo(self):
        for properties in self.properties_list:
            path_item = self.create_path_item(properties)
            self.scene.addItem(path_item)
        self.scene.update()


class EraseUndoCommand(QUndoCommand, PathCommandBase):
    def __init__(self, scene_or_viewer, before_erase: PathProperties, after_erase: PathProperties):
        super().__init__()
        self.scene, self.viewer = _resolve_scene_and_viewer(scene_or_viewer)
        self.before_erase = before_erase or [] 
        self.after_erase = after_erase or []    
        self.first = True

    def redo(self):
        if self.first:
            self.first = False
            return
        self.restore_scene_state(self.after_erase)

    def undo(self):
        self.restore_scene_state(self.before_erase)

    def restore_scene_state(self, target_properties_list):
        """Restore the scene to match the target state by comparing with current state."""
        photo_item = getattr(self.viewer, "photo", None)
        current_items = [
            item for item in self.scene.items() 
            if (isinstance(item, QGraphicsPathItem) and 
                item != photo_item and
                hasattr(item, "path"))
        ]

        current_properties = []
        for item in current_items:
            try:
                props = self.save_path_properties(item)
                if props:
                    current_properties.append(props)
            except Exception as e:
                print(f"Warning: Failed to save properties for item: {e}")
                continue

        def props_to_key(props):
            try:
                path_str = ""
                if props.get("path"):
                    path = props["path"]
                    for i in range(path.elementCount()):
                        element = path.elementAt(i)
                        path_str += f"{element.type},{element.x:.2f},{element.y:.2f};"

                return (
                    path_str,
                    props.get("pen", ""),
                    props.get("brush", ""),
                    props.get("width", 0),
                )
            except Exception:
                return str(id(props))

        current_keys = {props_to_key(props): (props, item) for props, item in zip(current_properties, current_items)}
        target_keys = {props_to_key(props): props for props in target_properties_list}

        items_to_remove = []
        for key in current_keys:
            if key not in target_keys:
                _, item = current_keys[key]
                items_to_remove.append(item)

        for item in items_to_remove:
            try:
                self.scene.removeItem(item)
            except Exception as e:
                print(f"Warning: Failed to remove item: {e}")

        props_to_add = []
        for key in target_keys:
            if key not in current_keys:
                props_to_add.append(target_keys[key])

        for properties in props_to_add:
            try:
                path_item = self.create_path_item(properties)
                if path_item:
                    self.scene.addItem(path_item)
            except Exception as e:
                print(f"Warning: Failed to create path item during undo/redo: {e}")
                continue

        self.scene.update()
