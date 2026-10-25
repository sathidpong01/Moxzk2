from io import BytesIO
from types import SimpleNamespace
from unittest.mock import Mock
import zipfile

import numpy as np
from PIL import Image
import pytest
from PySide6 import QtWidgets

from app.controllers.image import ImageStateController
from app.controllers.projects import ProjectController
from app.ui.dayu_widgets.browser import MClickSaveFileToolButton
from app.ui.export_chapters_dialog import ExportChaptersDialog, ExportChapterRow


@pytest.fixture(scope='module')
def app():
    return QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


@pytest.mark.parametrize('label,suffix,encoding', [('PNG', 'png', 'PNG'), ('JPG', 'jpg', 'JPEG'), ('WebP', 'webp', 'WEBP')])
@pytest.mark.parametrize('typed_suffix', ['', '.bmp'])
def test_single_image_type_controls_suffix_and_encoding(app, tmp_path, monkeypatch, label, suffix, encoding, typed_suffix):
    button = MClickSaveFileToolButton(file_types=[('PNG', 'png'), ('JPG', 'jpg'), ('WebP', 'webp')])
    selected_filter = f'{label} (*.{suffix})'
    monkeypatch.setattr(QtWidgets.QFileDialog, 'getSaveFileName', lambda *args: (str(tmp_path / f'page{typed_suffix}'), selected_filter))
    controller = ImageStateController.__new__(ImageStateController)
    controller.main = SimpleNamespace(image_viewer=SimpleNamespace(get_image_array=lambda **kwargs: np.full((16, 24, 3), 160, np.uint8)), text_ctrl=SimpleNamespace(_commit_pending_text_command=Mock()))
    controller.save_current_image_state = Mock()
    button.sig_file_changed.connect(controller.save_current_image)
    button.slot_save_file()
    assert button.get_path() == str(tmp_path / f'page.{suffix}')
    with Image.open(button.get_path()) as image:
        assert image.format == encoding
        assert image.size == (24, 16)
    dialog = Mock(return_value=('', ''))
    monkeypatch.setattr(QtWidgets.QFileDialog, 'getSaveFileName', dialog)
    button.slot_save_file()
    assert dialog.call_args.args[2].endswith(f'untitled.{suffix}')
    assert dialog.call_args.args[4] == selected_filter


@pytest.mark.parametrize('accept', [True, False])
def test_single_image_confirms_actual_normalized_target(app, tmp_path, monkeypatch, accept):
    target = tmp_path / 'page.jpg'
    target.write_bytes(b'existing')
    button = MClickSaveFileToolButton(file_types=[('JPG', 'jpg')])
    emitted = []
    button.sig_file_changed.connect(emitted.append)
    monkeypatch.setattr(QtWidgets.QFileDialog, 'getSaveFileName', lambda *args: (str(tmp_path / 'page.png'), 'JPG (*.jpg)'))
    confirm = Mock(return_value=QtWidgets.QMessageBox.Yes if accept else QtWidgets.QMessageBox.No)
    monkeypatch.setattr(QtWidgets.QMessageBox, 'question', confirm)
    button.slot_save_file()
    assert str(target) in confirm.call_args.args[2]
    assert emitted == ([str(target)] if accept else [])
    assert target.read_bytes() == b'existing'


@pytest.mark.parametrize('suffix,encoding', [('png', 'PNG'), ('jpg', 'JPEG'), ('webp', 'WEBP')])
def test_zip_mixed_sources_use_selected_encoding_and_unique_names(app, tmp_path, suffix, encoding):
    paths = ['same.jpeg', 'same.png', 'other.bmp']
    controller = ProjectController.__new__(ProjectController)
    controller.main = SimpleNamespace(image_files=paths, image_patches={},
        file_handler=SimpleNamespace(should_pre_materialize=lambda paths: False),
        load_image=lambda path: np.full((16, 24, 3), 40 + 60 * paths.index(path), np.uint8))
    target = tmp_path / f'{suffix}.zip'
    controller.save_and_make_worker([{'page_indices': [2, 0, 1], 'output_path': str(target)}],
        {path: {'viewer_state': {}} for path in paths}, image_format=suffix)
    with zipfile.ZipFile(target) as archive:
        assert archive.namelist() == [f'other.{suffix}', f'same.{suffix}', f'same_0003.{suffix}']
        for name, expected in zip(archive.namelist(), [160, 40, 100]):
            with Image.open(BytesIO(archive.read(name))) as image:
                assert image.format == encoding
                assert image.size == (24, 16)
                assert abs(np.array(image).mean() - expected) < 3


@pytest.mark.parametrize('suffix,label', [('png', 'PNG'), ('jpg', 'JPG'), ('webp', 'WebP')])
def test_zip_save_type_selects_image_format(app, tmp_path, monkeypatch, suffix, label):
    controller = ProjectController.__new__(ProjectController)
    controller.main = QtWidgets.QWidget()
    dialog = Mock(return_value=(str(tmp_path / 'chapter.zip'), f'ZIP with {label} images (*.zip)'))
    monkeypatch.setattr(QtWidgets.QFileDialog, 'getSaveFileName', dialog)
    assert controller._launch_export_file_dialog('zip', initial_dir=str(tmp_path), image_format=suffix) == (str(tmp_path / 'chapter.zip'), suffix)
    assert dialog.call_args.args[3].count(';;') == 2
    assert dialog.call_args.args[4] == f'ZIP with {label} images (*.zip)'


@pytest.mark.parametrize('partition', [False, True])
@pytest.mark.parametrize('group_count', [1, 2])
def test_zip_format_reaches_worker_plan_for_all_routes(app, tmp_path, monkeypatch, partition, group_count):
    controller = ProjectController.__new__(ProjectController)
    controller.main = SimpleNamespace(image_files=['one', 'two'])
    controller._build_export_rows = lambda: []
    controller._should_show_partition_dialog = lambda rows: partition
    controller._get_default_export_dir = lambda: str(tmp_path)
    controller._launch_export_file_dialog = Mock(return_value=(str(tmp_path / 'chapter.zip'), 'webp'))
    controller._prompt_for_partition = Mock(return_value=({'one': 'A', 'two': 'B' if group_count == 2 else 'A'}, str(tmp_path), 'jpg'))
    controller._group_page_indices = lambda groups: {'A': [0, 1]} if group_count == 1 else {'A': [0], 'B': [1]}
    controller._save_and_make_internal = Mock()
    controller._build_export_plan_for_directory = Mock(return_value=[{'page_indices': [0, 1]}])
    controller._run_export_plan = Mock()
    controller.export_zip()
    if partition and group_count == 2:
        assert controller._run_export_plan.call_args.args[1] == 'jpg'
    else:
        assert controller._save_and_make_internal.call_args.kwargs['image_format'] == 'webp'
        if partition:
            assert controller._launch_export_file_dialog.call_args.kwargs['image_format'] == 'jpg'


def test_partition_dialog_exposes_only_three_image_formats(app, tmp_path):
    controller = ProjectController.__new__(ProjectController)
    dialog = ExportChaptersDialog([ExportChapterRow(0, 'one.png', 'one.png', 'A')], str(tmp_path), '.zip', controller._build_export_filename)
    assert [dialog.image_format_combo.itemData(i) for i in range(dialog.image_format_combo.count())] == ['png', 'jpg', 'webp']
    assert dialog.selected_image_format() == 'png'
    dialog.image_format_combo.setCurrentIndex(2)
    assert dialog.selected_image_format() == 'webp'
    dialog.close()


def test_zip_rejects_unsupported_encoding_before_writing(tmp_path):
    controller = ProjectController.__new__(ProjectController)
    with pytest.raises(ValueError, match='Unsupported export image format'):
        controller.save_and_make_worker([], {}, image_format='bmp')


@pytest.mark.parametrize('suffix,label,encoding', [('png', 'PNG', 'PNG'), ('jpg', 'JPG', 'JPEG'), ('webp', 'WebP', 'WEBP')])
def test_export_zip_dialog_choice_reaches_actual_archive(app, tmp_path, monkeypatch, suffix, label, encoding):
    main = QtWidgets.QWidget()
    main.image_files = ['first.jpeg', 'second.bmp']
    main.image_states = {path: {'viewer_state': {}} for path in main.image_files}
    main.image_patches = {}
    main.project_file = None
    main.image_ctrl = SimpleNamespace(save_current_image_state=Mock())
    main.text_ctrl = SimpleNamespace(_commit_pending_text_command=Mock())
    main.file_handler = SimpleNamespace(should_pre_materialize=lambda paths: False)
    main.load_image = lambda path: np.full((16, 24, 3), 120, np.uint8)
    main.loading = QtWidgets.QLabel(main)
    main.progress_bar = QtWidgets.QProgressBar(main)
    main.default_error_handler = Mock()

    def run_threaded(function, result, error, finished, *args, **kwargs):
        function(*args, **kwargs)
        finished()

    main.run_threaded = run_threaded
    target = tmp_path / f'chapter-{suffix}.zip'
    monkeypatch.setattr(QtWidgets.QFileDialog, 'getSaveFileName', lambda *args: (str(target), f'ZIP with {label} images (*.zip)'))
    controller = ProjectController.__new__(ProjectController)
    controller.main = main
    controller.export_zip()
    main.image_ctrl.save_current_image_state.assert_called_once()
    with zipfile.ZipFile(target) as archive:
        assert archive.namelist() == [f'first.{suffix}', f'second.{suffix}']
        for name in archive.namelist():
            with Image.open(BytesIO(archive.read(name))) as image:
                assert image.format == encoding
    main.close()
