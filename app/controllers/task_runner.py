from __future__ import annotations

from collections import deque
from typing import TYPE_CHECKING, Callable

from PySide6 import QtCore
from PySide6.QtCore import QCoreApplication

from app.thread_worker import GenericWorker

if TYPE_CHECKING:
    from controller import Moxzk


class TaskRunnerController:
    def __init__(self, main: Moxzk):
        self.main = main
        self.operation_queue = deque()
        self.is_processing_queue = False

    def run_threaded(
        self,
        callback: Callable,
        result_callback: Callable = None,
        error_callback: Callable = None,
        finished_callback: Callable = None,
        *args,
        **kwargs,
    ):
        return self._queue_operation(
            callback,
            result_callback,
            error_callback,
            finished_callback,
            *args,
            **kwargs,
        )

    def _queue_operation(
        self,
        callback: Callable,
        result_callback: Callable = None,
        error_callback: Callable = None,
        finished_callback: Callable = None,
        *args,
        **kwargs,
    ):
        operation = {
            "generation": getattr(self.main, '_project_generation', 0),
            "callback": callback,
            "result_callback": result_callback,
            "error_callback": error_callback,
            "finished_callback": finished_callback,
            "args": args,
            "kwargs": kwargs,
        }

        self.operation_queue.append(operation)
        if not self.is_processing_queue:
            self._process_next_operation()

    def _process_next_operation(self):
        while self.operation_queue and self.operation_queue[0]['generation'] != getattr(self.main, '_project_generation', 0):
            self.operation_queue.popleft()
        if not self.operation_queue:
            self.is_processing_queue = False
            return

        self.is_processing_queue = True
        operation = self.operation_queue.popleft()

        def enhanced_finished_callback():
            if operation['generation'] == getattr(self.main, '_project_generation', 0) and operation["finished_callback"]:
                operation["finished_callback"]()
            QtCore.QTimer.singleShot(0, self.main, self._process_next_operation)

        def enhanced_error_callback(error_tuple):
            if operation['generation'] == getattr(self.main, '_project_generation', 0) and operation["error_callback"]:
                operation["error_callback"](error_tuple)

        def enhanced_result_callback(result):
            if operation['generation'] == getattr(self.main, '_project_generation', 0) and operation["result_callback"]:
                operation["result_callback"](result)

        self._execute_single_operation(
            operation["callback"],
            enhanced_result_callback,
            enhanced_error_callback,
            enhanced_finished_callback,
            *operation["args"],
            **operation["kwargs"],
        )

    def _execute_single_operation(
        self,
        callback: Callable,
        result_callback: Callable = None,
        error_callback: Callable = None,
        finished_callback: Callable = None,
        *args,
        **kwargs,
    ):
        worker = GenericWorker(callback, *args, **kwargs)

        if result_callback:
            worker.signals.result.connect(
                lambda result: QtCore.QTimer.singleShot(
                    0, self.main, lambda: result_callback(result)
                )
            )
        if error_callback:
            worker.signals.error.connect(
                lambda error: QtCore.QTimer.singleShot(
                    0, self.main, lambda: error_callback(error)
                )
            )
        if finished_callback:
            worker.signals.finished.connect(
                lambda: QtCore.QTimer.singleShot(0, self.main, finished_callback)
            )

        self.main.current_worker = worker
        self.main.threadpool.start(worker)


    def clear_operation_queue(self):
        for operation in self.operation_queue:
            for argument in operation["args"]:
                ticket = getattr(argument, "_save_ticket", None)
                if ticket is not None and ticket.status == "pending":
                    ticket.status = "cancelled"
            if any(getattr(argument, "_save_ticket", None) is not None for argument in operation["args"]):
                if operation["finished_callback"]:
                    operation["finished_callback"]()
        self.operation_queue.clear()

    def cancel_current_task(self):
        if self.main.current_worker:
            self.main.current_worker.cancel()

        if self.main._batch_active or getattr(self.main, "_retranslation_active", False):
            self.main._batch_cancel_requested = True
            self.main.cancel_button.setEnabled(False)
            self.main.progress_bar.setFormat(
                QCoreApplication.translate("Messages", "Cancelling... %p%")
            )

        self.clear_operation_queue()
        self.is_processing_queue = False

    def run_finish_only(
        self, finished_callback: Callable, error_callback: Callable = None
    ):
        def _noop():
            pass

        self._queue_operation(
            callback=_noop,
            result_callback=None,
            error_callback=error_callback,
            finished_callback=finished_callback,
        )
