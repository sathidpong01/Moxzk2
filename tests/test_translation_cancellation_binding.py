from types import SimpleNamespace
from unittest.mock import Mock, patch

import pytest

from modules.translation.factory import TranslationFactory
from modules.translation.processor import Translator
from modules.translation.llm.ollama import OllamaTranslation


def test_translator_binds_document_and_worker_cancellation_without_network():
    engine = OllamaTranslation()
    main = SimpleNamespace(image_files=['page'], _project_generation=1, lang_mapping={},
        current_worker=SimpleNamespace(is_cancelled=False),
        settings_page=SimpleNamespace(get_tool_selection=lambda _: 'Ollama',
                                      ui=SimpleNamespace(tr=lambda value: value)))
    with patch.object(TranslationFactory, 'create_engine', return_value=engine):
        Translator(main, 'English', 'Thai')
    engine._check_cancelled()
    main.current_worker.is_cancelled = True
    with pytest.raises(InterruptedError):
        engine._check_cancelled()
    main.current_worker.is_cancelled = False
    main._project_generation += 1
    with pytest.raises(InterruptedError):
        engine._check_cancelled()


def test_factory_cancel_only_calls_capable_engines(monkeypatch):
    engine = SimpleNamespace(cancel=Mock())
    monkeypatch.setattr(TranslationFactory, '_engines', {'active': engine, 'other': object()})
    TranslationFactory.cancel_active()
    engine.cancel.assert_called_once_with()
