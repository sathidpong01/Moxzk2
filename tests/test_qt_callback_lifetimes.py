"""Native event-loop checks: queued UI work expires with its QObject owner."""
import sys
from unittest.mock import Mock

from PySide6 import QtCore, QtWidgets
import pytest

from app.ui.dayu_widgets.expanding_text_edit import MExpandingTextEdit
from app.ui.dayu_widgets.popup import MPopup
from app.controllers.layers import TextLayersController
from app.ui.settings.llms_page import LlmsPage
from app.ui.title_bar import CustomTitleBar


_app = QtWidgets.QApplication.instance() or QtWidgets.QApplication([])


@pytest.mark.parametrize('component', ['expanding', 'popup', 'layers', 'llms', 'title'])
def test_pending_callbacks_expire_when_owner_is_deleted(monkeypatch, component):
    errors = []
    monkeypatch.setattr(sys, 'excepthook', lambda kind, error, traceback: errors.append(error))
    parent = QtWidgets.QWidget()
    if component == 'expanding':
        widget = MExpandingTextEdit(parent=parent)
        widget.setPlainText('changed before deletion')
    elif component == 'popup':
        widget = MPopup(parent)
        widget.setProperty('border_radius', 4)
    elif component == 'llms':
        widget = LlmsPage(parent)
        widget._refresh_after_pull = True
        widget._on_ollama_worker_finished()
    elif component == 'title':
        widget = CustomTitleBar(parent)
        QtWidgets.QApplication.sendEvent(widget, QtCore.QEvent(QtCore.QEvent.LayoutRequest))
    else:
        parent.layers_panel = Mock()
        parent.right_tabs = QtWidgets.QTabWidget(parent)
        parent.page_list = QtWidgets.QListWidget(parent)
        parent.image_viewer = Mock()
        parent.webtoon_toggle = Mock()
        controller = TextLayersController(parent)
        parent.page_list.addItem('page')
        parent.page_list.setCurrentRow(0)
    parent.deleteLater()
    QtCore.QCoreApplication.sendPostedEvents(parent, QtCore.QEvent.DeferredDelete)
    _app.processEvents()
    assert errors == [], [str(error) for error in errors]
