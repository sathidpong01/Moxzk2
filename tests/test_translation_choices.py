import json
import time
from threading import Event
from contextlib import nullcontext
from types import SimpleNamespace as NS
from unittest.mock import Mock, patch

import numpy as np
import pytest
from PySide6 import QtCore, QtWidgets, QtGui, QtTest

from app.controllers.manual_workflow import ManualWorkflowController
from app.ui.translation_choices import TranslationChoicesDialog
from app.ui.dayu_widgets import dayu_theme
from app.ui.dayu_widgets.clickable_card import ClickCard
from modules.translation.config import TranslationConfig, TranslationRequest
from modules.translation.llm.base import BaseLLMTranslation
from modules.translation.service import TranslationService
from modules.utils.textblock import TextBlock


class Engine(BaseLLMTranslation):
    def _perform_translation(self, user_prompt, system_prompt, image):
        self.calls = getattr(self, 'calls', 0) + 1
        self.prompt = user_prompt
        return self.response


@pytest.mark.parametrize('values', [('First', 'Second', 'Third'), ('Same', 'same ', 'Other'), ('', 'Second', 'Third')])
def test_suggestions_use_context_without_mutating_or_caching(values):
    engine = Engine()
    engine.source_lang, engine.target_lang = 'Japanese', 'English'
    engine.response = json.dumps({f'block_{i}': text for i, text in enumerate(values)})
    blocks = [TextBlock([0, 0, 20, 20], text='Selected source', translation='Old', object_id='chosen'),
              TextBlock([30, 0, 50, 20], text='Neighbour source', translation='Keep')]
    service = TranslationService(Mock())
    request = TranslationRequest(blocks=blocks, single_block_index=0, extra_context='Story notes and previous pages')
    with patch('modules.translation.service.TranslationFactory.create_engine', return_value=engine):
        if values[0] == 'First':
            drafts = service.suggest_translations(request, TranslationConfig(), previous_translations=['Earlier choice'])
            assert [draft.translation for draft in drafts] == list(values)
            assert all(draft.object_id == 'chosen' and draft.story_generated_translation == draft.translation for draft in drafts)
            assert 'Earlier choice' in engine.prompt
        else:
            with pytest.raises(ValueError, match='three distinct'):
                service.suggest_translations(request, TranslationConfig())
    assert [block.translation for block in blocks] == ['Old', 'Keep']
    assert engine.calls == 1
    assert all(text in engine.prompt for text in ('Neighbour source', 'Story notes and previous pages', 'Old', 'alternative translations'))
    assert service.cache_manager.mock_calls == []


def test_suggestions_reject_traditional_provider_and_cancellation():
    service = TranslationService()
    request = TranslationRequest(blocks=[TextBlock([0, 0, 20, 20], text='Source')], single_block_index=0)
    with patch('modules.translation.service.TranslationFactory.create_engine', return_value=object()):
        with pytest.raises(ValueError, match='AI translator'):
            service.suggest_translations(request, TranslationConfig())
    with pytest.raises(InterruptedError):
        service.suggest_translations(request, TranslationConfig(), lambda: True)


def test_dialog_requires_selection_and_can_cancel():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    dialog = TranslationChoicesDialog('<source>', 'Old', [NS(translation=t) for t in ('One', 'Two', 'Three')])
    buttons = dialog.findChild(QtWidgets.QDialogButtonBox)
    apply = dialog.apply_button
    cancel = next(button for button in buttons.buttons()
                  if buttons.buttonRole(button) == QtWidgets.QDialogButtonBox.ButtonRole.RejectRole)
    assert not apply.isEnabled()
    assert dialog.choices.checkedId() == -1
    dialog.choices.button(1).click()
    assert apply.isEnabled() and dialog.choices.checkedId() == 1
    cancel.click()
    assert dialog.result() == dialog.DialogCode.Rejected
    apply.click()
    assert dialog.result() == dialog.DialogCode.Accepted
    dialog.close()


def test_whole_card_and_keyboard_selection():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    dialog = TranslationChoicesDialog('Source', 'Old', [NS(translation=t) for t in ('One', 'Two', 'Three')])
    errors = []
    def exercise():
        try:
            dialog.activateWindow()
            assert QtTest.QTest.qWaitForWindowActive(dialog, 2000)
            cards = dialog.findChildren(ClickCard)
            QtTest.QTest.mouseClick(cards[1], QtCore.Qt.MouseButton.LeftButton,
                                   pos=QtCore.QPoint(cards[1].width() - 30, cards[1].height() - 20))
            assert dialog.choices.checkedId() == 1
            assert [card.property('chosen') for card in cards] == [False, True, False]
            QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_3)
            QtTest.QTest.qWait(150)
            assert dialog.choices.checkedId() == 2
            assert [card.property('chosen') for card in cards] == [False, False, True]
            QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_Return)
            assert dialog.result() == dialog.DialogCode.Accepted
        except Exception as error:
            errors.append(error)
            dialog.reject()
    QtCore.QTimer.singleShot(0, exercise)
    result = dialog.exec()
    if errors:
        raise errors[0]
    assert result == dialog.DialogCode.Accepted


def test_short_dialog_is_compact_with_separate_reference_rows():
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    dialog = TranslationChoicesDialog('First\nSecond\nThird', 'Current text',
                                      [NS(translation=t) for t in ('One', 'Two', 'Three')])
    dialog.show()
    app.processEvents()
    assert dialog.width() <= 500 and dialog.height() < 400
    for name in ('sourceReference', 'currentReference'):
        panel = dialog.findChild(QtWidgets.QFrame, name)
        heading, text = panel.findChildren(QtWidgets.QLabel)
        assert text.geometry().left() > heading.geometry().right()
    assert [button.text() for button in dialog.choices.buttons()] == ['1', '2', '3']
    dialog.close()


@pytest.mark.parametrize('theme', ['dark', 'light'])
def test_long_text_scrolls_and_escape_cancels(theme):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    original_theme = dayu_theme.theme
    dayu_theme.set_theme(theme)
    try:
        dialog = TranslationChoicesDialog('ต้นฉบับ\n' * 20, 'Old',
            [NS(translation='คำแปลภาษาไทยที่ยาวกว่าพื้นที่ในกล่อง ' * 30) for _ in range(3)])
        dialog.show()
        app.processEvents()
        scroll = dialog.findChild(QtWidgets.QScrollArea)
        assert scroll.verticalScrollBar().maximum() > 0
        assert scroll.horizontalScrollBar().maximum() == 0
        assert dialog.height() <= int(dialog.screen().availableGeometry().height() * 0.85)
        scroll.ensureWidgetVisible(dialog.findChildren(ClickCard)[2])
        assert scroll.verticalScrollBar().value() > 0
        QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_Escape)
        assert dialog.result() == dialog.DialogCode.Rejected
        dialog.close()
    finally:
        dayu_theme.set_theme(original_theme)


@pytest.mark.parametrize('mode', ['accept', 'cancel', 'edited', 'edited_in_dialog', 'navigated', 'failed', 'retry_accept'])
def test_choice_publication_and_undo(mode):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    main = QtWidgets.QWidget()
    main.tr = lambda text: text
    main.image_files, main.curr_img_idx = ['page'], 0
    main._project_generation = 0
    main.blk_list = [TextBlock([0, 0, 20, 20], text='Source', translation='Old', object_id='one')]
    main.curr_tblock = main.blk_list[0]
    main.image_states = {'page': {'blk_list': main.blk_list}}
    main.image_data = {'page': np.zeros((24, 24, 3), np.uint8)}
    main.image_ctrl, main.text_ctrl = Mock(), Mock()
    main.loading = Mock()
    main.loading.isVisible.return_value = False
    main.retranslate_page_button = Mock()
    main.t_combo = NS(currentText=lambda: 'English')
    main.lang_mapping = {}
    main.image_viewer = NS(get_image_array=lambda: main.image_data['page'], selected_rect=None)
    main.image_viewer.clear_text_items = Mock()
    main.image_viewer.load_state = Mock()
    main.render_settings = lambda: None
    main.disable_hbutton_group = Mock()
    main.mark_project_dirty, main.on_manual_finished, main.default_error_handler = Mock(), Mock(), Mock()
    main.get_selected_page_paths = lambda: ['page']
    main.undo_group = QtGui.QUndoGroup(main)
    stack = QtGui.QUndoStack(main.undo_group)
    main.undo_group.setActiveStack(stack)
    def suggest(*args, **kwargs):
        prefix = 'New ' if kwargs.get('previous_translations') else ''
        return [TextBlock([0, 0, 20, 20], text='Source', translation=prefix + t, object_id='one')
                for t in ('One', 'Two', 'Three')]
    service = NS(build_continuity_context=lambda **kwargs: '', suggest_translations=Mock(side_effect=suggest))
    main.pipeline = NS(model_operation=nullcontext, translation_handler=NS(service=service,
        _get_translation_config=lambda: TranslationConfig()))
    jobs = []
    main.run_threaded = lambda *args: jobs.append(args)
    workflow = ManualWorkflowController(main)
    main.manual_workflow_ctrl = workflow
    workflow.update_translated_text_items = Mock()
    workflow.restore_missing_text = Mock()
    workflow._update_saved_translation_layout = Mock()
    dialog = Mock()
    dialog.DialogCode.Accepted = 1
    dialog.choices.checkedId.return_value = 1
    def choose():
        dialog.drafts = popup.call_args.args[2]
        if mode == 'retry_accept':
            dialog.drafts = popup.call_args.kwargs['regenerate'](['One', 'Two', 'Three'], lambda: False)
        if mode == 'edited_in_dialog':
            main.blk_list[0].translation = 'Owner edit'
        return 0 if mode == 'cancel' else 1
    dialog.exec.side_effect = choose
    with patch('app.controllers.manual_workflow.validate_translator', return_value=True), \
         patch('app.controllers.manual_workflow.TranslationChoicesDialog', return_value=dialog) as popup:
        workflow.translate_image(True, True, suggest_alternatives=True)
        work, ready, _, finish = jobs[0]
        if mode != 'failed':
            ready(work())
        assert main.blk_list[0].translation == 'Old'
        if mode == 'edited':
            main.blk_list[0].translation = 'Owner edit'
        if mode == 'navigated':
            main.curr_img_idx = -1
        finish()
        if mode in ('edited', 'navigated', 'failed'):
            popup.assert_not_called()
    accepted = mode in ('accept', 'retry_accept')
    expected = 'New Two' if mode == 'retry_accept' else 'Two' if accepted else 'Owner edit' if mode.startswith('edited') else 'Old'
    assert main.blk_list[0].translation == expected
    assert stack.count() == (1 if accepted else 0)
    if accepted:
        stack.undo()
        assert main.blk_list[0].translation == 'Old'
        stack.redo()
        assert main.blk_list[0].translation == expected
    else:
        main.mark_project_dirty.assert_not_called()
    main.close()


@pytest.mark.parametrize('mode', ['success', 'error', 'cancel'])
def test_regeneration_keeps_dialog_responsive_and_preserves_drafts_on_failure(mode):
    app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])
    started, release = Event(), Event()
    calls = []
    def regenerate(previous, cancelled):
        calls.append(previous)
        started.set()
        assert release.wait(3)
        if mode == 'error':
            raise ValueError('Provider unavailable')
        return [NS(translation=t) for t in ('New One', 'New Two', 'New Three')]
    dialog = TranslationChoicesDialog('Source', 'Old', [NS(translation=t) for t in ('One', 'Two', 'Three')],
                                      regenerate=regenerate)
    dialog.show()
    dialog.choices.button(1).click()
    dialog.retry_button.click()
    try:
        assert started.wait(2)
        assert not dialog.retry_button.isEnabled() and not dialog.apply_button.isEnabled()
        assert [draft.translation for draft in dialog.drafts] == ['One', 'Two', 'Three']
        dialog._start_retry()
        assert calls == [['One', 'Two', 'Three']]
        if mode == 'cancel':
            QtTest.QTest.keyClick(dialog, QtCore.Qt.Key.Key_Escape)
            assert dialog.result() == dialog.DialogCode.Rejected
            assert dialog._retry_cancel.is_set()
    finally:
        release.set()
    deadline = time.monotonic() + 3
    while dialog._worker is not None and time.monotonic() < deadline:
        QtTest.QTest.qWait(10)
    assert dialog._worker is None
    if mode == 'success':
        assert [draft.translation for draft in dialog.drafts] == ['New One', 'New Two', 'New Three']
        assert dialog.choices.checkedId() == -1
        assert not dialog.apply_button.isEnabled()
        dialog.choices.button(2).click()
        assert dialog.apply_button.isEnabled()
    else:
        assert [draft.translation for draft in dialog.drafts] == ['One', 'Two', 'Three']
        if mode == 'error':
            assert 'Provider unavailable' in dialog.status.text()
            assert dialog.retry_button.isEnabled() and dialog.apply_button.isEnabled()
    dialog.close()
