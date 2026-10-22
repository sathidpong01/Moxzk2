"""Offline model ownership checks; no weights, provider calls or preferences."""

import threading
from types import SimpleNamespace
from unittest.mock import Mock, patch

import pytest

from modules.detection.factory import DetectionEngineFactory
from modules.ocr.factory import OCRFactory
from modules.translation.factory import TranslationFactory
from pipeline.main_pipeline import MODEL_IDLE_SECONDS, MoxzkPipeline


@pytest.fixture
def pipeline():
    value = MoxzkPipeline(SimpleNamespace())
    with patch.object(value.engine, "release_caches"):
        yield value


def test_ten_batches_reuse_inpainter_and_idle_releases_it(pipeline):
    settings = SimpleNamespace(get_tool_selection=lambda _: "LaMa", is_gpu_enabled=lambda: True)
    pipeline.main_page.settings_page = settings
    clock = [0.0]
    with patch("pipeline.main_pipeline.time.monotonic", side_effect=lambda: clock[0]), patch(
        "pipeline.inpainting.inpaint_map", {"LaMa": Mock(return_value=object())}
    ) as models, patch("pipeline.inpainting.get_inpainter_backend", return_value="onnx"), patch(
        "pipeline.inpainting.resolve_device", return_value="cuda"
    ):
        instances = []
        for batch in range(10):
            clock[0] = float(batch)
            with pipeline.model_operation():
                instances.append(pipeline.inpainting._ensure_inpainter())
        assert all(value is instances[0] for value in instances)
        assert models["LaMa"].call_count == 1
        pipeline.engine.release_caches.assert_not_called()
        clock[0] += MODEL_IDLE_SECONDS - 1
        assert not pipeline.release_if_idle()
        clock[0] += 1
        assert pipeline.release_if_idle()
        assert pipeline.inpainting.inpainter_cache is None
        pipeline.engine.release_caches.assert_called_once()
        assert not pipeline.release_if_idle()


def test_reset_does_not_close_active_operation_and_releases_on_exit(pipeline):
    entered, finish = threading.Event(), threading.Event()
    pipeline.batch_processor._reviewed_inputs["old-page"] = "old-input"

    def work():
        with pipeline.model_operation():
            entered.set()
            assert finish.wait(2)

    thread = threading.Thread(target=work)
    thread.start()
    try:
        assert entered.wait(2)
        pipeline.reset_model_state()
        assert not pipeline.batch_processor._reviewed_inputs
        pipeline.engine.release_caches.assert_not_called()
        assert not pipeline.release_if_idle()
    finally:
        finish.set()
        thread.join(2)
    assert not thread.is_alive()
    pipeline.engine.release_caches.assert_called_once()
    assert pipeline._model_active == 0


def test_failure_still_releases_pending_models(pipeline):
    with pytest.raises(RuntimeError):
        with pipeline.model_operation():
            assert not pipeline.release_model_caches()
            raise RuntimeError("offline inference failure")
    pipeline.engine.release_caches.assert_called_once()
    assert pipeline._model_active == 0


@pytest.mark.parametrize("factory", [DetectionEngineFactory, OCRFactory, TranslationFactory])
def test_factory_keeps_one_configuration_and_closes_evicted_engine(factory):
    previous = factory._engines
    factory._engines = {}
    settings = SimpleNamespace(is_gpu_enabled=lambda: False)
    engines = [SimpleNamespace(close=Mock(), initialize=Mock()) for _ in range(11)]
    try:
        if factory is DetectionEngineFactory:
            context = patch.object(factory, "_create_rtdetr_v2", side_effect=engines)
            create = lambda key: factory.create_engine(settings, key)
        elif factory is OCRFactory:
            context = patch.object(factory, "_create_new_engine", side_effect=engines)
            settings.get_credentials = lambda _: {}
            create = lambda key: factory.create_engine(settings, key, "Default")
        else:
            engine_class = Mock(side_effect=engines)
            context = patch.object(factory, "_get_engine_class", return_value=engine_class)
            create = lambda key: factory.create_engine(settings, key, "Thai", "Ollama")
        with context:
            first = create("same")
            for _ in range(10):
                assert create("same") is first
            assert len(factory._engines) == 1
            for index in range(10):
                current = create(f"changed-{index}")
                assert current is engines[index + 1]
                engines[index].close.assert_called_once()
                assert len(factory._engines) == 1
            factory.clear_cache()
            engines[-1].close.assert_called_once()
            assert not factory._engines
            factory.clear_cache()
            engines[-1].close.assert_called_once()
    finally:
        factory._engines = previous


def test_ocr_cancellation_aborts_worker_without_evicting_engine():
    engine = SimpleNamespace(cancel=Mock(), close=Mock())
    with patch.object(OCRFactory, "_engines", {"active": engine}):
        OCRFactory.cancel_active()
        engine.cancel.assert_called_once()
        engine.close.assert_not_called()
        assert OCRFactory._engines["active"] is engine


def test_explicit_release_closes_factory_workers_and_drops_handler_refs():
    pipeline = MoxzkPipeline(SimpleNamespace())
    engine = SimpleNamespace(close=Mock())
    pipeline.block_detection.block_detector_cache = object()
    pipeline.block_detection.script_detector_cache = object()
    pipeline.inpainting.inpainter_cache = object()
    pipeline.inpainting.cached_inpainter_key = "old"
    pipeline.engine._translation_service = object()
    with patch.object(OCRFactory, "_engines", {"active": engine}):
        assert pipeline.release_model_caches()
        engine.close.assert_called_once()
    assert pipeline.block_detection.block_detector_cache is None
    assert pipeline.block_detection.script_detector_cache is None
    assert pipeline.inpainting.inpainter_cache is None
    assert pipeline.inpainting.cached_inpainter_key is None
    assert pipeline.engine._translation_service is None


@pytest.mark.parametrize("method", ["run_threaded", "run_threaded_immediate"])
def test_controller_guards_worker_execution_without_locking_queued_work(pipeline, method):
    from controller import Moxzk

    runner = Mock()
    owner = SimpleNamespace(pipeline=pipeline, task_runner_ctrl=runner)

    def callback(value, *, suffix):
        assert pipeline._model_active == 1
        assert not pipeline.release_model_caches()
        return value + suffix

    getattr(Moxzk, method)(owner, callback, None, None, None, "done", suffix="!")
    assert pipeline._model_active == 0
    call = getattr(runner, method).call_args
    assert call.args[0](*call.args[4:], **call.kwargs) == "done!"
    assert pipeline._model_active == 0
    pipeline.engine.release_caches.assert_called_once()


def test_controller_cancel_propagates_to_reusable_ocr():
    from controller import Moxzk

    owner = SimpleNamespace(task_runner_ctrl=Mock())
    with patch.object(OCRFactory, "cancel_active") as cancel:
        Moxzk.cancel_current_task(owner)
    owner.task_runner_ctrl.cancel_current_task.assert_called_once()
    cancel.assert_called_once()


def test_clear_memory_invalidates_successful_review_marker(pipeline):
    from controller import Moxzk

    pipeline.batch_processor._reviewed_inputs["old-page"] = "old-input"
    owner = SimpleNamespace(
        pipeline=pipeline, auto_story_memory="old", summarized_story_pages={"page"},
        image_states={"page": {"story_facts": "old-facts"}}, settings_page=Mock(),
        context_panel=Mock(), mark_project_dirty=Mock(),
    )
    Moxzk.clear_story_memory(owner)
    assert not pipeline.batch_processor._reviewed_inputs
    assert not owner.summarized_story_pages
    assert "story_facts" not in owner.image_states["page"]


def test_failed_engine_close_does_not_keep_stale_cache_or_block_replacement():
    old = SimpleNamespace(close=Mock(side_effect=RuntimeError("offline close failure")))
    with patch.object(OCRFactory, "_engines", {"old": old}):
        OCRFactory.clear_cache()
        assert not OCRFactory._engines
        old.close.assert_called_once()


def test_shutdown_rejects_queued_model_work(pipeline):
    pipeline.close_model_state()
    with pytest.raises(InterruptedError):
        with pipeline.model_operation():
            pytest.fail("Queued work started after shutdown")
    assert pipeline._model_active == 0
    pipeline.engine.release_caches.assert_called_once()


def test_ollama_model_setting_replaces_cached_translator():
    config = {"model": "model-a", "mode": "cloud"}
    settings = SimpleNamespace(get_ollama_settings=lambda: dict(config))
    engines = [SimpleNamespace(close=Mock(), initialize=Mock()) for _ in range(2)]
    with patch.object(TranslationFactory, "_engines", {}), patch.object(
        TranslationFactory, "_get_engine_class", return_value=Mock(side_effect=engines)
    ):
        create = lambda: TranslationFactory.create_engine(settings, "English", "Thai", "Ollama")
        assert create() is engines[0]
        assert create() is engines[0]
        config["model"] = "model-b"
        assert create() is engines[1]
        engines[0].close.assert_called_once()
        assert len(TranslationFactory._engines) == 1
