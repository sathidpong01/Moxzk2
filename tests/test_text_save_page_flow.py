import sys

import imkit as imk
import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtWidgets

from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.settings.llms_page import LlmsPage
from app.ui.settings.settings_page import SettingsPage
from controller import Moxzk
from modules.utils.document_state import capture_page_target, page_target_is_current
from modules.utils.textblock import TextBlock


@pytest.mark.parametrize('replace_method', ['replace_current', 'replace_all'])
def test_pending_text_save_delete_middle_reorder_and_reopen(monkeypatch, tmp_path, replace_method):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    original_settings = QtCore.QSettings

    class IsolatedSettings(original_settings):
        def __init__(self, *args, **kwargs):
            super().__init__(str(tmp_path / 'settings.ini'), original_settings.IniFormat)

    for name, module in list(sys.modules.items()):
        if module and (name == 'controller' or name.startswith('app.')) and getattr(module, 'QSettings', None) is original_settings:
            monkeypatch.setattr(module, 'QSettings', IsolatedSettings)
    monkeypatch.setattr(QtCore, 'QSettings', IsolatedSettings)
    monkeypatch.setattr(SettingsPage, 'save_settings', lambda self: None)
    monkeypatch.setattr(LlmsPage, 'refresh_ollama_models', lambda self: None)
    window = Moxzk()
    errors = []
    window.default_error_handler = errors.append

    def synchronous(work, ready=None, error=None, finished=None, *args, **kwargs):
        result = work(*args, **kwargs)
        if ready:
            ready(result)
        if finished:
            finished()

    window.run_threaded = synchronous
    paths = []
    try:
        for index, label in enumerate('ABCDE'):
            path = str(tmp_path / f'{label}.png')
            imk.write_image(path, np.full((180, 240, 3), 40 + index * 35, np.uint8))
            paths.append(path)
        first = window.image_ctrl.load_initial_image(paths)
        window.image_ctrl.on_initial_image_loaded(first)
        for path, label in zip(paths, 'ABCDE'):
            block = TextBlock([10, 20, 220, 100], text=f'source-{label}', translation=f'text-{label}', object_id=f'block-{label}')
            properties = TextItemProperties(text=block.translation, object_id=block.object_id,
                position=(10, 20), width=210, font_size=18, text_color=QtGui.QColor('black'))
            window.image_states[path]['blk_list'] = [block]
            window.image_states[path]['viewer_state'] = {**window.image_viewer.save_state(), 'text_items_state': [properties.to_dict()]}
        window.image_ctrl.display_image(0, switch_page=False)
        item = window.image_viewer.text_items[0]
        item.setSelected(True)
        window.text_ctrl.on_text_item_selected(item)
        window.t_text_edit.setPlainText('A แก้ด้วยมือ ไทย🙂')
        assert window.text_ctrl._pending_text_command is not None
        target = str(tmp_path / 'project.mxpr')
        window.project_file = target
        assert window.project_ctrl.thread_save_project()
        assert window.text_ctrl._pending_text_command is None
        assert not window.has_unsaved_changes()
        content_before_format = capture_page_target(window, paths[0], content=True)
        window.text_ctrl._apply_format_to_selected('Format', lambda text_item: text_item.set_font('Arial', 20))
        assert not page_target_is_current(window, content_before_format), 'Live formatting must invalidate pending page work'

        removed_target = capture_page_target(window, paths[2])
        window.image_ctrl.handle_image_deletion([paths[2]])
        assert paths[2] not in window.image_states
        assert not page_target_is_current(window, removed_target)
        assert QtCore.QFile.exists(paths[2]), 'Removing a project page must not delete its source'
        order = [paths[4], paths[0], paths[3], paths[1]]
        window.image_ctrl.handle_image_reorder(order)
        assert window.image_files == order
        assert window.project_ctrl.thread_save_project()
        window.project_ctrl.thread_load_project(target)
        labels = [window.image_states[path]['blk_list'][0].text for path in window.image_files]
        assert labels == ['source-E', 'source-A', 'source-D', 'source-B']
        for path, label in zip(window.image_files, 'EADB'):
            block = window.image_states[path]['blk_list'][0]
            assert block.object_id == f'block-{label}'
            assert block.translation == ('A แก้ด้วยมือ ไทย🙂' if label == 'A' else f'text-{label}')
            assert int(window.image_ctrl.load_image(path)[0, 0, 0]) == 40 + 'ABCDE'.index(label) * 35
        window.image_ctrl.display_image(1, switch_page=False)
        window.search_panel.find_input.setText('A')
        window.search_panel.replace_input.setText('B')
        window.search_ctrl.search()
        item = window.image_viewer.text_items[0]
        item.setSelected(True)
        window.text_ctrl.on_text_item_selected(item)
        window.t_text_edit.setPlainText('A pending text')
        assert window.text_ctrl._pending_text_command is not None
        getattr(window.search_ctrl, replace_method)()
        assert window.text_ctrl._pending_text_command is None
        assert window.blk_list[0].translation == 'B pending text'
        stack = window.undo_group.activeStack()
        stack.undo()
        assert window.blk_list[0].translation == 'A pending text'
        stack.undo()
        assert window.blk_list[0].translation == 'A แก้ด้วยมือ ไทย🙂'
        assert not errors
    finally:
        window.threadpool.waitForDone(3000)
        window._skip_close_prompt = True
        window.close()
        window.deleteLater()
        app.processEvents()
