from types import SimpleNamespace as NS
from unittest.mock import Mock, patch
from contextlib import nullcontext

import numpy as np

from app.controllers.manual_workflow import ManualWorkflowController
from modules.utils.textblock import TextBlock
from modules.utils.document_state import capture_page_target
from modules.translation.config import TranslationConfig, TranslationResult
from PySide6 import QtGui, QtWidgets
from app.ui.canvas.image_viewer import ImageViewer
from app.ui.canvas.text.text_item_properties import TextItemProperties


def host():
    blocks = {path: [TextBlock([0, 0, 20, 20], text='', object_id=path)] for path in ('A', 'B')}
    main = NS(image_files=['A', 'B'], curr_img_idx=0, _project_generation=0,
              image_states={path: {'blk_list': items, 'source_lang': 'English', 'viewer_state': {}}
                            for path, items in blocks.items()}, blk_list=blocks['A'],
              image_data={path: np.zeros((24, 24, 3), np.uint8) for path in blocks},
              get_selected_page_paths=lambda: ['A', 'B'], image_ctrl=Mock(), loading=Mock(),
              disable_hbutton_group=Mock(), mark_project_dirty=Mock(), default_error_handler=Mock(),
              on_manual_finished=Mock(), s_combo=NS(currentText=lambda: 'English'), lang_mapping={})
    main.text_ctrl = NS(_commit_pending_text_command=Mock())
    main.pipeline = NS(ocr_handler=NS(recognize_missing=lambda image, items, source: setattr(items[0], 'text', 'OCR result')))
    main.run_threaded = lambda *args: setattr(main, 'job', args)
    for path in main.image_files:
        capture_page_target(main, path)
    return main


def test_selected_ocr_does_not_mutate_document_before_admission():
    main = host()
    with patch('app.controllers.manual_workflow.validate_ocr', return_value=True):
        ManualWorkflowController(main).ocr()
    work, ready = main.job[:2]
    result = work()
    assert main.image_states['A']['blk_list'][0].text == ''
    main.blk_list[0].text = 'Owner corrected source'
    ready(result)
    assert main.image_states['A']['blk_list'][0].text == 'Owner corrected source'
    assert main.image_states['B']['blk_list'][0].text == 'OCR result'


def test_selected_ocr_rejects_deleted_reinserted_same_path():
    main = host()
    with patch('app.controllers.manual_workflow.validate_ocr', return_value=True):
        ManualWorkflowController(main).ocr()
    work, ready = main.job[:2]
    result = work()
    main._page_lifetimes.pop('A')
    main.image_states['A'] = {'blk_list': [TextBlock([0, 0, 20, 20], text='New page')]}
    main.blk_list = main.image_states['A']['blk_list']
    ready(result)
    assert main.blk_list[0].text == 'New page'
    assert main.image_states['B']['blk_list'][0].text == 'OCR result'


def test_single_translation_uses_copy_and_rejects_later_manual_edit():
    main = host()
    main.blk_list[0].text = 'Source'
    main.get_selected_page_paths = lambda: ['A']
    main.loading.isVisible.return_value = False
    main.t_combo = NS(currentText=lambda: 'Thai')
    main.curr_tblock = main.blk_list[0]
    main.image_viewer = NS(get_image_array=lambda **kwargs: main.image_data['A'], selected_rect=None)
    main.text_ctrl = NS(_commit_pending_text_command=Mock())
    main.retranslate_page_button = Mock()
    main.pipeline.model_operation = nullcontext
    main.render_settings = lambda: None
    main.pipeline.get_selected_block = lambda: main.blk_list[0]

    def translate(request, *args):
        request.blocks[0].translation = 'AI result'
        return TranslationResult(request.blocks)

    main.pipeline.translation_handler = NS(_get_translation_config=lambda: TranslationConfig(),
        service=NS(build_continuity_context=lambda **kwargs: '', translate_blocks=translate))
    with patch('app.controllers.manual_workflow.validate_translator', return_value=True):
        ManualWorkflowController(main).translate_image(single_block=True)
    work, ready = main.job[:2]
    result = work()
    assert main.blk_list[0].translation == ''
    main.blk_list[0].translation = 'Owner edit'
    ready(result)
    assert main.blk_list[0].translation == 'Owner edit'
    assert main.image_states['A']['blk_list'][0].translation == 'Owner edit'


def test_old_image_decode_does_not_poison_reinserted_page_cache():
    main = host()
    old_image = main.image_data['A']
    main.image_data['A'] = None
    replacement_image = np.full_like(old_image, 220)

    def load(path):
        main._page_lifetimes.pop(path)
        main.image_data[path] = replacement_image
        return old_image

    main.image_ctrl.load_image.side_effect = load
    ManualWorkflowController(main)._load_page_image('A')
    assert main.image_data['A'] is replacement_image


def test_late_text_fit_does_not_overwrite_undo_or_manual_translation():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    viewer = ImageViewer(None)
    item = viewer.add_text_item(TextItemProperties(text='old visible', width=100,
        object_id='A', text_color=QtGui.QColor('black')))
    block = TextBlock([0, 0, 100, 50], text='source', translation='requested new text', object_id='A')
    jobs = []
    main = NS(image_files=['A'], curr_img_idx=0, image_viewer=viewer, blk_list=[block],
        image_states={'A': {'blk_list': [block]}},
        text_ctrl=NS(_find_text_block_for_item=lambda item: block, _suspend_text_command=False,
                     _last_item_text={}, _last_item_html={}, _refresh_correction_action=Mock()),
        render_settings=lambda: NS(upper_case=False), lang_mapping={'English': 'English'},
        t_combo=NS(currentText=lambda: 'English'), default_error_handler=Mock(),
        on_manual_finished=Mock(), run_threaded=lambda *args: jobs.append(args), run_finish_only=Mock())
    flow = ManualWorkflowController(main)
    flow._resolve_current_page_if_translated = Mock()
    flow.update_translated_text_items(False)
    block.translation = 'Owner undid translation'
    jobs[0][1](('stale wrapped text', 18, 100, 20))
    assert item.toPlainText() == 'old visible'
    assert block.translation == 'Owner undid translation'
    viewer.close()
