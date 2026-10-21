import logging
from types import SimpleNamespace
from unittest.mock import Mock, patch

from pipeline.batch_processor import BatchProcessor


def test_progress_intervals_keep_original_start_for_duplicate_markers(caplog):
    main = SimpleNamespace(progress_update=Mock())
    processor = BatchProcessor(main, None, None, None, None)
    with caplog.at_level(logging.INFO, logger='pipeline.batch_processor'), \
         patch('pipeline.batch_processor.time.perf_counter', side_effect=[1.0, 1.5, 3.0]):
        processor.emit_progress(0, 2, 1, 10, False)
        processor.emit_progress(0, 2, 1, 10, False)
        processor.emit_progress(0, 2, 3, 10, False)
    intervals = [record.getMessage() for record in caplog.records if 'Progress interval:' in record.getMessage()]
    assert intervals == ['Progress interval: image_index=0 step=1 elapsed_ms=2000.0']
    assert main.progress_update.emit.call_count == 3
