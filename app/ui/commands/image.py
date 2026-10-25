import numpy as np
import tempfile
from PySide6.QtGui import QUndoCommand
import imkit as imk
from modules.utils.document_state import capture_page_target, page_target_is_current
from app.path_materialization import ensure_path_materialized


class SetImageCommand(QUndoCommand):
    def __init__(self, parent, file_path: str, img_array: np.ndarray, 
                 display: bool = True):
        super().__init__()
        self.ct = parent
        self.target = capture_page_target(parent, file_path)
        if self.target is not None:
            self.update_image_history(file_path, img_array)
        self.first = True
        self.display_first_time = display

    def _display_if_current(self, image):
        index = self.ct.curr_img_idx
        if 0 <= index < len(self.ct.image_files) and self.ct.image_files[index] == self.target.path:
            self.ct.image_viewer.display_image_array(image)

    def redo(self):
        if not page_target_is_current(self.ct, self.target):
            return
        file_path = self.target.path
        if self.first:
            self.first = False
            if self.display_first_time:
                self._display_if_current(self.get_img(file_path, self.ct.current_history_index[file_path]))
            return
        current_index = self.ct.current_history_index[file_path]
        if current_index < len(self.ct.image_history[file_path]) - 1:
            current_index += 1
            self.ct.current_history_index[file_path] = current_index
            image = self.get_img(file_path, current_index)
            self.ct.image_data[file_path] = image
            self._display_if_current(image)

    def undo(self):
        if not page_target_is_current(self.ct, self.target):
            return
        file_path = self.target.path
        current_index = self.ct.current_history_index[file_path]
        if current_index > 0:
            current_index -= 1
            self.ct.current_history_index[file_path] = current_index
            image = self.get_img(file_path, current_index)
            self.ct.image_data[file_path] = image
            self._display_if_current(image)

    def update_image_history(self, file_path: str, img_array: np.ndarray):
        im = self.ct.load_image(file_path)

        if not np.array_equal(im, img_array):
            self.ct.image_data[file_path] = img_array
            
            # Update file path history
            history = self.ct.image_history[file_path]
            current_index = self.ct.current_history_index[file_path]
            
            # Remove any future history if we're not at the end
            del history[current_index + 1:]
            
            # # Save new image to temp file and add to history
            temp_file = tempfile.NamedTemporaryFile(delete=False, suffix='.png', dir=self.ct.temp_dir)
            imk.write_image(temp_file.name, img_array)
            temp_file.close()

            history.append(temp_file.name)

            # Update in-memory history if this image is loaded
            if self.ct.in_memory_history.get(file_path, []):
                in_mem_history = self.ct.in_memory_history[file_path]
                del in_mem_history[current_index + 1:]
                in_mem_history.append(img_array.copy())

            self.ct.current_history_index[file_path] = len(history) - 1

    def get_img(self, file_path, current_index):
        history = self.ct.in_memory_history.get(file_path, [])
        if current_index < len(history) and history[current_index] is not None:
            return history[current_index]
        path = self.ct.image_history[file_path][current_index]
        ensure_path_materialized(path)
        return imk.read_image(path)


class ToggleSkipImagesCommand(QUndoCommand):
    def __init__(self, main, file_paths: list[str], skip_status: bool):
        super().__init__()
        self.main = main
        self.file_paths = file_paths
        self.new_status = skip_status
        self.old_status = {
            path: main.image_states.get(path, {}).get('skip', False)
            for path in file_paths
        }

    def _apply_status(self, file_path: str, skip_status: bool):
        if file_path not in self.main.image_states:
            return
        self.main.image_states[file_path]['skip'] = skip_status

        try:
            idx = self.main.image_files.index(file_path)
        except ValueError:
            return

        item = self.main.page_list.item(idx)
        if item:
            fnt = item.font()
            fnt.setStrikeOut(skip_status)
            item.setFont(fnt)

    def redo(self):
        for file_path in self.file_paths:
            self._apply_status(file_path, self.new_status)

    def undo(self):
        for file_path in self.file_paths:
            self._apply_status(file_path, self.old_status.get(file_path, False))
