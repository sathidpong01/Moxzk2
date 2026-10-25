from types import SimpleNamespace
from unittest.mock import Mock

import imkit as imk
import numpy as np
import pytest
from PySide6 import QtCore, QtGui, QtWidgets

from app.controllers.text import TextController
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from app.ui.commands.image import SetImageCommand
from modules.utils.textblock import TextBlock


@pytest.fixture(scope='module')
def app():
    return QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


@pytest.mark.parametrize('stale', [None, 'document', 'page'])
def test_pending_typing_commits_and_replays_on_origin_page_after_switch(app, stale):
    viewers = [ImageViewer(None), ImageViewer(None)]
    stacks = {path: QtGui.QUndoStack() for path in ('A', 'B')}
    group = QtGui.QUndoGroup()
    for stack in stacks.values():
        group.addStack(stack)
    group.setActiveStack(stacks['A'])
    blocks = [TextBlock([0, 0, 90, 80], object_id='same-block-id', translation=text)
              for text in ('A before', 'B untouched')]
    items = [viewer.add_text_item(TextItemProperties(text=block.translation,
             width=90, object_id=block.object_id, text_color=QtGui.QColor('black')))
             for viewer, block in zip(viewers, blocks)]
    main = SimpleNamespace(image_files=['A', 'B'], curr_img_idx=0,
        image_viewer=viewers[0], blk_list=[blocks[0]], undo_group=group, undo_stacks=stacks,
        image_states={path: {'blk_list': [block], 'viewer_state': viewer.save_state()}
                      for path, block, viewer in zip(('A', 'B'), blocks, viewers)},
        curr_tblock_item=None, mark_project_dirty=Mock(), _project_generation=0)
    ctrl = TextController.__new__(TextController)
    main.text_ctrl = ctrl
    ctrl.main = main
    ctrl._pending_text_command = None
    ctrl._suspend_text_command = False
    ctrl._last_item_text = {items[0]: 'A before'}
    items[0].document().setHtml('<p><b>A before</b></p>')
    ctrl._last_item_html = {items[0]: items[0].toHtml()}
    ctrl._text_change_timer = QtCore.QTimer(viewers[0])
    ctrl._refresh_correction_action = Mock()
    items[0].set_plain_text('A after ไทย🙂')
    blocks[0].translation = 'A after ไทย🙂'
    ctrl._schedule_text_change_command(items[0], blocks[0].translation, blocks[0])
    main.curr_img_idx = 1
    main.image_viewer = viewers[1]
    main.blk_list = [blocks[1]]
    group.setActiveStack(stacks['B'])
    if stale == 'document':
        main._project_generation += 1
    elif stale == 'page':
        main._page_lifetimes['A'] = 'replacement-page'
    ctrl._commit_pending_text_command()
    assert stacks['A'].count() == (0 if stale else 1)
    assert stacks['B'].count() == 0
    assert blocks[1].translation == 'B untouched'
    assert items[1].toPlainText() == 'B untouched'
    if not stale:
        stacks['A'].undo()
        assert main.image_states['A']['blk_list'][0].translation == 'A before'
        document = QtGui.QTextDocument()
        document.setHtml(main.image_states['A']['viewer_state']['text_items_state'][0]['text'])
        cursor = QtGui.QTextCursor(document)
        cursor.setPosition(1)
        assert cursor.charFormat().fontWeight() == QtGui.QFont.Bold
        assert items[1].toPlainText() == 'B untouched'
        stacks['A'].redo()
        assert main.image_states['A']['blk_list'][0].translation == 'A after ไทย🙂'
        assert items[1].toPlainText() == 'B untouched'
    for stack in stacks.values():
        stack.clear()
    for viewer in viewers:
        viewer.close()


def image_host(tmp_path):
    paths = [str(tmp_path / name) for name in ('A.png', 'B.png')]
    images = {path: np.full((8, 8, 3), value, np.uint8) for path, value in zip(paths, (30, 80))}
    for path in paths:
        imk.write_image(path, images[path])
    main = SimpleNamespace(image_files=paths, curr_img_idx=0,
        image_states={path: {} for path in paths},
        image_history={path: [path] for path in paths},
        current_history_index={path: 0 for path in paths},
        in_memory_history={path: [images[path].copy()] for path in paths},
        image_data={path: image.copy() for path, image in images.items()},
        image_viewer=SimpleNamespace(display_image_array=Mock()),
        load_image=lambda path: images[path], temp_dir=str(tmp_path), _project_generation=0)
    return main, paths


def test_image_history_replay_changes_origin_without_repainting_other_page(app, tmp_path):
    main, (origin, other) = image_host(tmp_path)
    command = SetImageCommand(main, origin, np.full((8, 8, 3), 150, np.uint8), display=False)
    command.redo()  # QUndoStack.push first redo is already applied by construction.
    main.curr_img_idx = 1
    command.undo()
    assert main.current_history_index[origin] == 0
    assert main.current_history_index[other] == 0
    assert main.image_data[origin].mean() == 30
    main.image_viewer.display_image_array.assert_not_called()
    command.redo()
    assert main.current_history_index[origin] == 1
    assert main.current_history_index[other] == 0
    assert main.image_data[origin].mean() == 150
    main.image_viewer.display_image_array.assert_not_called()


@pytest.mark.parametrize('replacement', ['document', 'page'])
def test_old_image_command_does_not_change_replacement_document(app, tmp_path, replacement):
    main, (origin, other) = image_host(tmp_path)
    command = SetImageCommand(main, origin, np.full((8, 8, 3), 150, np.uint8), display=False)
    command.redo()
    if replacement == 'document':
        main._project_generation += 1
    else:
        main._page_lifetimes[origin] = 'replacement-page'
    main.current_history_index[origin] = 1
    command.undo()
    assert main.current_history_index[origin] == 1


def test_image_history_undo_reads_lazy_memory_placeholder(app, tmp_path):
    main, (origin, _) = image_host(tmp_path)
    command = SetImageCommand(main, origin, np.full((8, 8, 3), 150, np.uint8), display=False)
    command.redo()
    main.in_memory_history[origin][0] = None
    command.undo()
    assert main.current_history_index[origin] == 0
    assert main.image_data[origin].mean() == 30


def test_deleted_page_image_result_cannot_create_history(app, tmp_path):
    main, (origin, other) = image_host(tmp_path)
    main.image_files.remove(origin)
    main.image_history.pop(origin)
    main.current_history_index.pop(origin)
    command = SetImageCommand(main, origin, np.full((8, 8, 3), 150, np.uint8), display=False)
    command.redo()
    assert origin not in main.image_history
    assert origin not in main.current_history_index
    assert main.current_history_index[other] == 0
