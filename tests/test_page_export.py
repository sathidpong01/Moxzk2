"""Exercise retained export outputs and failure-safe ZIP publication."""
from io import BytesIO
from types import SimpleNamespace
from unittest.mock import Mock
import zipfile

import imkit as imk
import numpy as np
from PIL import Image
import pytest
from PySide6 import QtGui, QtWidgets

from app.controllers.image import ImageStateController
from app.controllers.projects import ProjectController
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.save_renderer import ImageSaveRenderer
from app.ui.canvas.text.text_item_properties import TextItemProperties
from modules.utils.archives import make_zip


@pytest.fixture(scope='module')
def app():
    return QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


def test_zip_contains_rendered_pages_in_project_order(app, tmp_path):
    paths = [str(tmp_path / name) for name in ['page-10.png', 'page-2.png']]
    images = {path: np.full((100, 120, 3), 240 - 40 * index, np.uint8)
              for index, path in enumerate(paths)}
    properties = TextItemProperties(text='ทดสอบ', position=(10, 5), width=90,
                                    font_family='Tahoma', font_size=16,
                                    text_color=QtGui.QColor('black')).to_dict()
    stroke = QtGui.QPainterPath()
    stroke.moveTo(10, 75)
    stroke.lineTo(100, 75)
    states = {path: {'viewer_state': {'text_items_state': [properties],
                                    'brush_strokes': [dict(path=stroke, pen='#ff00ff00', width=5, kind='repair')]}}
              for path in paths}
    patch = {'bbox': (80, 40, 10, 10), 'image': np.full((10, 10, 3), 90, np.uint8)}
    controller = ProjectController.__new__(ProjectController)
    controller.main = SimpleNamespace(image_files=paths,
                                     file_handler=SimpleNamespace(should_pre_materialize=lambda paths: False),
                                     image_patches={paths[0]: [patch]},
                                     load_image=lambda path: images[path].copy())
    target = tmp_path / 'chapter.zip'
    controller.save_and_make_worker([{'page_indices': [0, 1], 'output_path': str(target)}], states)
    with zipfile.ZipFile(target) as archive:
        names = archive.namelist()
        assert len(names) == 2
        assert names == ['page-10.png', 'page-2.png']
        first = np.array(Image.open(BytesIO(archive.read(names[0]))).convert('RGB'))
        second = np.array(Image.open(BytesIO(archive.read(names[1]))).convert('RGB'))
    assert first.shape == (100, 120, 3)
    np.testing.assert_array_equal(first[0, 0], images[paths[0]][0, 0])
    np.testing.assert_array_equal(second[0, 0], images[paths[1]][0, 0])
    np.testing.assert_array_equal(first[45, 85], [90, 90, 90])
    np.testing.assert_array_equal(first[75, 50], [0, 255, 0])
    assert (first[5:35, 10:100] < 100).any(), 'Rendered Thai text is absent'


def test_current_image_exports_full_page_with_edits_and_no_warning(app, tmp_path):
    viewer = ImageViewer(None)
    viewer.display_image_array(np.full((90, 130, 3), 255, np.uint8), fit=False)
    item = viewer.add_text_item(TextItemProperties(text='Hi', position=(25, 30), width=60,
                                                 font_size=16, text_color=QtGui.QColor('black')))
    item.set_layout_overflow(True)
    item.setSelected(True)
    viewer.scale(3, 3)
    original_transform = viewer.transform()
    original_scene_rect = viewer.sceneRect()
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = SimpleNamespace(image_viewer=viewer, text_ctrl=SimpleNamespace(_commit_pending_text_command=Mock()))
    controller.save_current_image_state = Mock()
    target = tmp_path / 'current.png'
    controller.save_current_image(str(target))
    output = imk.read_image(str(target))
    assert output.shape == (90, 130, 3)
    assert (output[30:65, 25:85] < 100).any()
    orange = (output[:, :, 0] > 200) & (output[:, :, 1] > 90) & (output[:, :, 1] < 210) & (output[:, :, 2] < 100)
    assert not orange.any()
    assert item._overflow_badge.isVisible()
    assert viewer.transform() == original_transform
    assert viewer.sceneRect() == original_scene_rect
    renderer = ImageSaveRenderer(np.full((90, 130, 3), 255, np.uint8))
    renderer.add_state_to_image(viewer.save_state())
    np.testing.assert_array_equal(output, renderer.render_to_image())
    viewer.close()


def test_failed_zip_preserves_existing_output_and_removes_partial(tmp_path, monkeypatch):
    source = tmp_path / 'pages'
    source.mkdir()
    Image.new('RGB', (4, 4), 'white').save(source / 'page.png')
    target = tmp_path / 'chapter.zip'
    target.write_bytes(b'existing output')

    def fail(*args, **kwargs):
        raise OSError('disk write failed')

    monkeypatch.setattr(zipfile.ZipFile, 'write', fail)
    with pytest.raises(OSError, match='disk write failed'):
        make_zip([str(source / 'page.png')], str(target))
    assert target.read_bytes() == b'existing output'
    assert not list(tmp_path.glob('.moxzk-*.zip'))


def test_zip_writer_rejects_removed_output_format(tmp_path):
    with pytest.raises(ValueError, match='ZIP'):
        make_zip([], str(tmp_path / 'book.pdf'))


def test_cancel_during_packaging_does_not_replace_output(tmp_path, monkeypatch):
    page = tmp_path / 'page.png'
    Image.new('RGB', (4, 4), 'white').save(page)
    target = tmp_path / 'chapter.zip'
    target.write_bytes(b'previous complete output')
    cancelled = False
    original = zipfile.ZipFile.write

    def write_then_cancel(*args, **kwargs):
        nonlocal cancelled
        original(*args, **kwargs)
        cancelled = True

    monkeypatch.setattr(zipfile.ZipFile, 'write', write_then_cancel)
    with pytest.raises(InterruptedError):
        make_zip([str(page)], str(target), lambda: cancelled)
    assert target.read_bytes() == b'previous complete output'
    assert not list(tmp_path.glob('.moxzk-*.zip'))


def test_cancelled_export_worker_never_loads_or_publishes(tmp_path):
    controller = ProjectController.__new__(ProjectController)
    def unexpected_load(_path):
        pytest.fail('Cancelled export must not load a page')
    controller.main = SimpleNamespace(current_worker=SimpleNamespace(is_cancelled=True),
                                     load_image=unexpected_load)
    target = tmp_path / 'cancelled.zip'
    controller.save_and_make_worker([{'page_indices': [0], 'output_path': str(target)}], {})
    assert not target.exists()
