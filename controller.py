import os
import requests
import numpy as np
import shutil
import tempfile
from typing import Callable, Tuple

from PySide6 import QtCore, QtWidgets
from PySide6.QtCore import QCoreApplication, QThreadPool
from PySide6.QtGui import QUndoGroup, QUndoStack, QIcon

from app.ui.dayu_widgets.qt import MPixmap
from app.ui.main_window import MoxzkUI
from app.ui.messages import Messages
from app.ui.unsaved_changes_dialog import UnsavedChangesDialog
from app.ui.dayu_widgets.message import MMessage

from app.ui.canvas.text_item import TextBlockItem
from app.ui.commands.box import DeleteBoxesCommand

from modules.utils.textblock import TextBlock
from modules.utils.workflow_state import evaluate_actions, needs_translation
from modules.utils.translator_utils import has_translatable_content, is_renderable_translation
from modules.translation.processor import Translator
from modules.translation.story_memory import rebuild_story_memory, translated_page_lines
from modules.utils.language_utils import to_canonical_language_name
from modules.utils.file_handler import FileHandler
from modules.utils.pipeline_config import validate_settings
from modules.utils.download import mandatory_models, set_download_callback, ensure_mandatory_models
from pipeline.main_pipeline import MoxzkPipeline

from app.controllers.image import ImageStateController
from app.controllers.rect_item import RectItemController
from app.controllers.projects import ProjectController
from app.controllers.text import TextController
from app.controllers.translation_rules import TranslationRuleController
from app.controllers.search_replace import SearchReplaceController
from app.controllers.layers import TextLayersController
from app.controllers.ocr_review import OCRReviewController
from app.controllers.shortcuts import ShortcutController
from app.controllers.task_runner import TaskRunnerController
from app.controllers.batch_report import BatchReportController
from app.controllers.manual_workflow import ManualWorkflowController
from app.controllers.clean_preview import CleanPreviewController


# Ensure any pre-declared mandatory models
ensure_mandatory_models()

# Toggle memory logging.
ENABLE_MEMLOGGER = False

class Moxzk(MoxzkUI):
    image_processed = QtCore.Signal(int, object, str)
    patches_processed = QtCore.Signal(list, str, object)
    progress_update = QtCore.Signal(int, int, int, int, bool)
    image_skipped = QtCore.Signal(str, str, str)
    blk_rendered = QtCore.Signal(str, int, object, str)
    render_state_ready = QtCore.Signal(str)
    story_memory_review_progress = QtCore.Signal(str, int, int)
    download_event = QtCore.Signal(str, str)  # status, name
    story_memory_updated = QtCore.Signal(str)
    story_memory_failed = QtCore.Signal(str)
    story_memory_rebuild_progress = QtCore.Signal(int, int)
    page_translation_progress = QtCore.Signal(int, int, str)
    story_memory_progress = QtCore.Signal(str)
    workflow_state_changed = QtCore.Signal()

    def __init__(self, parent=None):
        super(Moxzk, self).__init__(parent)
        self.setWindowTitle("Project1.mxpr[*]")

        # Memory logging toggle for local diagnostics.
        # Start as early as possible after QWidget init so we can attribute idle RSS.
        self._memlogger = None
        if ENABLE_MEMLOGGER:
            try:
                from modules.utils.memlog import MemLogger

                self._memlogger = MemLogger(self)
                self._memlogger.start()
                self._memlogger.emit("after_super_init")
            except Exception:
                self._memlogger = None

        # Explicitly set window icon to ensure it persists after splash screen
        current_file_dir = os.path.dirname(os.path.abspath(__file__))
        icon_path = os.path.join(current_file_dir, 'resources', 'icons', 'icon.ico')
        self.setWindowIcon(QIcon(icon_path))

        self.blk_list: list[TextBlock] = []   
        self.curr_tblock: TextBlock = None
        self.curr_tblock_item: TextBlockItem = None     

        self.image_files = []
        self.selected_batch = []
        self.curr_img_idx = -1
        self.image_states = {}
        self.auto_story_memory = ""
        self.summarized_story_pages = set()
        self.image_data = {}  # Store the latest version of each image
        self.image_history = {}  # Store file path history for all images
        self.in_memory_history = {}  # Store image history for recent images
        self.current_history_index = {}  # Current position in the history for each image
        self.displayed_images = set()  # Set to track displayed images
        self.image_patches = {}  # Store patches for each image
        self.in_memory_patches = {}  # Store patches in memory for each image
        self.max_images_in_memory = 5
        self.loaded_images = []

        self.undo_group = QUndoGroup(self)
        self.undo_stacks: dict[str, QUndoStack] = {}
        self.project_file = None
        self.temp_dir = tempfile.mkdtemp()
        self._manual_dirty = False
        self._dirty_revision = 0
        self._skip_close_prompt = False
        self.pipeline = MoxzkPipeline(self)
        self._model_cache_timer = QtCore.QTimer(self)
        self._model_cache_timer.setInterval(30_000)
        self._model_cache_timer.timeout.connect(self.pipeline.release_if_idle)
        self._model_cache_timer.start()
        try:
            if self._memlogger is not None:
                self._memlogger.emit("after_pipeline_init")
        except Exception:
            pass
        self.file_handler = FileHandler()
        self.threadpool = QThreadPool()
        self.current_worker = None
        self._batch_active = False
        self._retranslation_active = False
        self._batch_cancel_requested = False
        self.workflow_settings = {}

        self.image_ctrl = ImageStateController(self)
        self.rect_item_ctrl = RectItemController(self)
        self.project_ctrl = ProjectController(self)
        self.text_ctrl = TextController(self)
        self.translation_rule_ctrl = TranslationRuleController(self)
        self.search_ctrl = SearchReplaceController(self)
        self.layers_ctrl = TextLayersController(self)
        self.ocr_review_ctrl = OCRReviewController(self)
        self.shortcut_ctrl = ShortcutController(self)
        self.task_runner_ctrl = TaskRunnerController(self)
        self.batch_report_ctrl = BatchReportController(self)
        self.manual_workflow_ctrl = ManualWorkflowController(self)
        self.clean_preview_ctrl = CleanPreviewController(self)
        self._workflow_refresh = QtCore.QTimer(self)
        self._workflow_refresh.setSingleShot(True)
        self._workflow_refresh.setInterval(40)
        self._workflow_refresh.timeout.connect(self.refresh_workflow_actions)
        self.workflow_state_changed.connect(self._schedule_workflow_refresh)
        self.undo_group.indexChanged.connect(self._schedule_workflow_refresh)
        self.text_tools_widget = self.text_ctrl.make_tools_widget()
        self.text_tools_layout.addWidget(self.text_tools_widget)
        from app.ui.canvas.floating_text_toolbar import FloatingTextToolbar
        from app.ui.compact_controls import ApplicationHelp
        self.floating_text_toolbar = FloatingTextToolbar(self)
        self._application_help = ApplicationHelp(self)
        self.undo_group.indexChanged.connect(lambda _index: self.text_ctrl.refresh_format_controls())
        try:
            if self._memlogger is not None:
                self._memlogger.emit("after_controllers_init")
        except Exception:
            pass

        self.image_skipped.connect(self.image_ctrl.on_image_skipped)
        self.image_processed.connect(self.image_ctrl.on_image_processed)
        self.patches_processed.connect(self.image_ctrl.on_inpaint_patches_processed)
        self.progress_update.connect(self.update_progress)
        self.page_translation_progress.connect(self._display_page_translation_progress)
        self.blk_rendered.connect(self.text_ctrl.on_blk_rendered)
        self.render_state_ready.connect(self.image_ctrl.on_render_state_ready)
        self.render_state_ready.connect(self.project_ctrl._on_batch_page_done)
        self.download_event.connect(self.on_download_event)

        self.connect_ui_elements()
        self.setFocusPolicy(QtCore.Qt.FocusPolicy.StrongFocus)

        self.project_ctrl.load_main_page_settings()
        self.settings_page.load_settings()
        # Populate the toolbar selector from the active Ollama connection without
        # requiring the user to open Settings and press Refresh Models first.
        QtCore.QTimer.singleShot(
            0, self.settings_page.ui.llms_page, self.settings_page.ui.llms_page.refresh_ollama_models
        )
        self.project_ctrl.initialize_autosave()

        # Populate the home screen with any previously-saved recent projects
        self.startup_home.populate(self.project_ctrl.get_recent_projects())
        
        # Check for updates in background


        # Hook the global download callback so utils can notify us
        def _dl_cb(status: str, name: str):
            # Ensure cross-thread safe emit
            try:
                self.download_event.emit(status, name)
            except Exception:
                pass
        set_download_callback(_dl_cb)

    def connect_ui_elements(self):
        project_llms = self.settings_page.ui.llms_page
        self.story_memory_updated.connect(
            self._display_auto_story_memory
        )
        self.story_memory_failed.connect(project_llms.story_memory_status.setText)
        self.story_memory_failed.connect(self.context_panel.story_memory_status.setText)
        self.story_memory_progress.connect(project_llms.story_memory_status.setText)
        self.story_memory_progress.connect(self.context_panel.story_memory_status.setText)
        project_llms.project_glossary.textChanged.connect(self.mark_project_dirty)
        project_llms.project_memory.textChanged.connect(self.mark_project_dirty)
        project_llms.extra_context.textChanged.connect(self.mark_project_dirty)
        project_llms.auto_story_memory.textChanged.connect(self._on_auto_story_memory_edited)
        project_llms.auto_story_memory_enabled.toggled.connect(self.mark_project_dirty)
        project_llms.clear_auto_story_memory.clicked.connect(self.clear_story_memory)
        self.context_panel.rebuild_memory.clicked.connect(self.rebuild_project_story_memory)
        self.page_list.itemSelectionChanged.connect(self.context_panel.refresh_translation_scope)
        self.context_panel.review_translations.clicked.connect(self.review_previous_translations)
        self.story_memory_review_progress.connect(
            lambda path, current, total: self.context_panel.story_memory_status.setText(
                self.tr("Reviewing earlier translations: {current}/{total} pages").format(current=current, total=total)))
        self.context_panel.retranslate_pages.clicked.connect(
            lambda: self.manual_workflow_ctrl.translate_image(force_retranslate=True)
        )
        self.story_memory_rebuild_progress.connect(
            lambda current, total: self.context_panel.story_memory_status.setText(
                self.tr("Rebuilding memory: {current}/{total} pages").format(
                    current=current, total=total
                )
            )
        )
        # Browsers
        self.image_browser_button.sig_files_changed.connect(self.image_ctrl.thread_load_images)
        self.document_browser_button.sig_files_changed.connect(self.image_ctrl.thread_load_images)
        self.archive_browser_button.sig_files_changed.connect(self.image_ctrl.thread_load_images)
        self.comic_browser_button.sig_files_changed.connect(self.image_ctrl.thread_load_images)
        self.project_browser_button.sig_file_changed.connect(self.project_ctrl.thread_load_project)
        self.insert_browser_button.sig_files_changed.connect(self.image_ctrl.thread_insert)

        self.save_browser.sig_file_changed.connect(self.image_ctrl.save_current_image)
        self.save_project_button.clicked.connect(self.project_ctrl.thread_save_project)
        self.save_as_project_button.clicked.connect(self.project_ctrl.thread_save_as_project)
        self.title_bar.project_target_requested.connect(self.project_ctrl.thread_change_project_file)
        self.drag_browser.sig_files_changed.connect(self._guarded_thread_load_images)
       
        self.manual_radio.clicked.connect(self.manual_mode_selected)
        self.automatic_radio.clicked.connect(self.batch_mode_selected)
        self.use_existing_regions_checkbox.toggled.connect(self._remember_workflow)
        self.page_list.itemSelectionChanged.connect(self.workflow_state_changed.emit)
        self.image_viewer._scene.changed.connect(lambda *_: self.workflow_state_changed.emit())
        

        # Connect buttons from button_groups
        self.hbutton_group.get_button_group().buttons()[0].clicked.connect(lambda: self.block_detect())
        self.hbutton_group.get_button_group().buttons()[1].clicked.connect(self.ocr)
        self.hbutton_group.get_button_group().buttons()[2].clicked.connect(self.translate_image)
        self.hbutton_group.get_button_group().buttons()[3].clicked.connect(self.load_segmentation_points)
        self.hbutton_group.get_button_group().buttons()[4].clicked.connect(self.inpaint_and_set)
        self.hbutton_group.get_button_group().buttons()[5].clicked.connect(self.manual_workflow_ctrl.render_missing_text)

        self.undo_tool_group.get_button_group().buttons()[0].clicked.connect(self.undo_group.undo)
        self.undo_tool_group.get_button_group().buttons()[1].clicked.connect(self.undo_group.redo)

        # Connect other buttons and widgets
        self.translate_button.clicked.connect(self.start_batch_process)
        self.retranslate_current_page_action.triggered.connect(self.retranslate_current_page)
        self.retranslate_all_pages_action.triggered.connect(self.retranslate_all_pages)
        self.cancel_button.clicked.connect(self.cancel_current_task)
        self.retry_failed_button.clicked.connect(
            self.batch_report_ctrl.retry_latest_skipped_images
        )
        self.batch_report_button.clicked.connect(self.show_latest_batch_report)
        settings_model_combo = self.settings_page.ui.llms_page.ollama_model_combo
        settings_model_combo.currentTextChanged.connect(
            self._sync_ollama_model_toolbar
        )
        self.settings_page.ui.llms_page.ollama_models_changed.connect(
            self._sync_ollama_model_toolbar
        )
        self.settings_page.ui.translator_combo.currentTextChanged.connect(
            lambda _text: self._sync_ollama_model_toolbar()
        )
        self.settings_page.ui.credential_widgets["Custom_model"].textChanged.connect(
            lambda _text: self._sync_ollama_model_toolbar()
        )
        self.settings_page.ui.credentials_page.gemini_status_changed.connect(
            self._sync_gemini_connection_indicator
        )
        self.ollama_model_toolbar_combo.currentTextChanged.connect(
            self._set_ollama_model_from_toolbar
        )
        self._sync_ollama_model_toolbar(settings_model_combo.currentText())
        self.set_all_button.clicked.connect(self.text_ctrl.set_src_trg_all)
        self.clear_rectangles_button.clicked.connect(self.image_viewer.clear_rectangles)
        self.clear_brush_strokes_button.clicked.connect(self.image_viewer.clear_brush_strokes)
        self.clean_mask_button.clicked.connect(self.inpaint_and_set)
        self.preview_text_clean_button.clicked.connect(self.clean_preview_ctrl.open)
        self.draw_blklist_blks.clicked.connect(self.restore_text_blocks)
        self.change_all_blocks_size_dec.clicked.connect(lambda: self.text_ctrl.change_all_blocks_size(-int(self.change_all_blocks_size_diff.text())))
        self.change_all_blocks_size_inc.clicked.connect(lambda: self.text_ctrl.change_all_blocks_size(int(self.change_all_blocks_size_diff.text())))
        self.delete_button.clicked.connect(self.delete_selected_box)
        self.add_text_button.clicked.connect(self.layers_ctrl.add_text)

        # Connect text edit widgets
        self.s_text_edit.textChanged.connect(self.text_ctrl.update_text_block)
        self.s_text_edit.textChanged.connect(self.ocr_review_ctrl._refresh_highlights)
        self.t_text_edit.textChanged.connect(self.text_ctrl.update_text_block_from_edit)

        self.s_combo.currentTextChanged.connect(self.text_ctrl.save_src_trg)
        self.t_combo.currentTextChanged.connect(self.text_ctrl.save_src_trg)

        # Connect image viewer signals for both modes
        self.image_viewer.rectangle_selected.connect(self.rect_item_ctrl.handle_rectangle_selection)
        self.image_viewer.rectangle_created.connect(self.rect_item_ctrl.handle_rectangle_creation)
        self.image_viewer.rectangle_deleted.connect(self.rect_item_ctrl.handle_rectangle_deletion)
        self.image_viewer.command_emitted.connect(self.push_command)
        self.image_viewer.connect_rect_item.connect(self.rect_item_ctrl.connect_rect_item_signals)
        self.image_viewer.connect_text_item.connect(self.text_ctrl.connect_text_item_signals)
        self.image_viewer.clear_text_edits.connect(self.text_ctrl.clear_text_edits)

        try:
            if self._memlogger is not None:
                self._memlogger.emit("after_signal_wiring")
        except Exception:
            pass

        # Rendering
        self.font_dropdown.currentTextChanged.connect(self.text_ctrl.on_font_dropdown_change)
        self.font_auto_button.clicked.connect(self.text_ctrl.reset_font_to_auto)
        self.font_size_dropdown.valueChanged.connect(self.text_ctrl.on_font_size_change)
        self.rotation_spinbox.valueChanged.connect(self.text_ctrl.on_rotation_change)
        self.line_spacing_spinbox.valueChanged.connect(self.text_ctrl.on_line_spacing_change)
        self.block_font_color_button.clicked.connect(self.text_ctrl.on_font_color_change)
        self.alignment_tool_group.get_button_group().buttons()[0].clicked.connect(self.text_ctrl.left_align)
        self.alignment_tool_group.get_button_group().buttons()[1].clicked.connect(self.text_ctrl.center_align)
        self.alignment_tool_group.get_button_group().buttons()[2].clicked.connect(self.text_ctrl.right_align)
        self.bold_button.clicked.connect(self.text_ctrl.bold)
        self.italic_button.clicked.connect(self.text_ctrl.italic)
        self.underline_button.clicked.connect(self.text_ctrl.underline)
        self.outline_font_color_button.clicked.connect(self.text_ctrl.on_outline_color_change)
        self.outline_width_dropdown.valueChanged.connect(self.text_ctrl.on_outline_width_change)
        self.outline_checkbox.stateChanged.connect(self.text_ctrl.toggle_outline_settings)

        # Page List
        self.page_list.currentItemChanged.connect(self.image_ctrl.on_page_list_current_item_changed)
        self.page_list.order_changed.connect(self.image_ctrl.handle_image_reorder)
        self.page_list.files_dropped.connect(self.image_ctrl.thread_insert)
        self.page_list.del_img.connect(self.image_ctrl.handle_image_deletion)
        self.page_list.insert_browser.sig_files_changed.connect(self.image_ctrl.thread_insert)
        self.page_list.toggle_skip_img.connect(self.image_ctrl.handle_toggle_skip_images)
        self.page_list.translate_imgs.connect(self.batch_translate_selected)

        # New project and safety confirmations
        self.new_project_button.clicked.connect(self._on_new_project_clicked)

        # Home screen signals
        self.startup_home.sig_open_files.connect(self._guarded_thread_load_images)
        self.startup_home.sig_open_project.connect(self._open_project_from_home)
        self.startup_home._sig_remove_one.connect(self._on_home_remove_recent)
        self.startup_home._sig_clear_all.connect(self._on_home_clear_recent)
        self.startup_home._sig_pin.connect(
            lambda path, pinned: self.project_ctrl.toggle_pin_project(path, pinned)
        )

    def _sync_ollama_model_toolbar(self, selected_model: str = "") -> None:
        """Show the active provider's model; only Ollama has toolbar choices."""
        source = self.settings_page.ui.llms_page.ollama_model_combo
        target = self.ollama_model_toolbar_combo
        provider = self.settings_page.get_tool_selection("translator")
        if provider == "Ollama":
            models = [source.itemText(index) for index in range(source.count())]
            selected_model = (selected_model or source.currentText()).strip()
            if selected_model and selected_model not in models:
                models.append(selected_model)
        else:
            selected_model = provider
            if provider == "Custom":
                selected_model = self.settings_page.ui.credential_widgets["Custom_model"].text().strip() or provider
            models = [selected_model]

        blocker = QtCore.QSignalBlocker(target)
        target.setEditable(provider == "Ollama")
        target.clear()
        target.addItems(models)
        target.setCurrentText(selected_model)
        target.setEnabled(provider == "Ollama" and bool(models))
        target.setToolTip(QCoreApplication.translate("Moxzk", "Model used for the next translation"))
        del blocker
        credentials_page = self.settings_page.ui.credentials_page
        self._sync_gemini_connection_indicator(
            credentials_page.gemini_connection_state,
            credentials_page.gemini_test_status.text(),
        )

    def _sync_gemini_connection_indicator(self, state: str, detail: str) -> None:
        indicator = self.gemini_connection_indicator
        indicator.setVisible(self.settings_page.get_tool_selection("translator").startswith("Gemini-"))
        color, label = {
            "passed": ("#3eaf6e", "Test passed"),
            "failed": ("#e76a6a", "Test failed"),
            "quota": ("#d6a93d", "Quota reached"),
            "testing": ("#d6a93d", "Testing"),
        }.get(state, ("#999999", "Not tested"))
        indicator.setText("● " + QCoreApplication.translate("Moxzk", label))
        indicator.setStyleSheet(f"color: {color};")
        indicator.setToolTip(detail)
        indicator.setAccessibleName(QCoreApplication.translate("Moxzk", "Gemini connection") + ": " + indicator.text())

    def _set_ollama_model_from_toolbar(self, model: str) -> None:
        """Select and persist the Ollama model without opening Settings."""
        if self.settings_page.get_tool_selection("translator") != "Ollama":
            return
        model = (model or "").strip()
        if not model:
            return

        settings_combo = self.settings_page.ui.llms_page.ollama_model_combo
        if settings_combo.currentText() != model:
            settings_combo.setCurrentText(model)

        settings = QtCore.QSettings("Moxzk", "Moxzk")
        settings.beginGroup("llm")
        settings.beginGroup("ollama")
        settings.setValue("model", model)
        settings.endGroup()
        settings.endGroup()

    def _guarded_thread_load_images(self, paths: list[str]):
        """Wrap thread_load_images with unsaved-project confirmation and clear state."""
        if not paths:
            # Empty list = "New Project" action from the home screen
            self._on_new_project_clicked()
            return
        if not self._confirm_start_new_project():
            return
        self.image_ctrl.thread_load_images(paths)

    def _on_new_project_clicked(self):
        """Clear the app to initial state after confirmation."""
        if not self._confirm_start_new_project():
            return
        self.project_ctrl.clear_recovery_checkpoint()
        # Clear state and switch to the main editor showing the drag area
        self.image_ctrl.clear_state()
        self.central_stack.setCurrentWidget(self.drag_browser)
        self.show_main_page()
        self.project_ctrl.ensure_autosave_project_file_for_new_project()
        pass

    # Home screen helper methods

    def _open_project_from_home(self, path: str):
        """Load a .mxpr project selected on the home screen."""
        if not self._confirm_start_new_project():
            return
        if not path or not path.lower().endswith(".mxpr"):
            # Treat as generic files
            self._guarded_thread_load_images([path])
            return
        self.project_ctrl.thread_load_project(path, on_success=self.show_main_page)

    def _on_home_remove_recent(self, path: str):
        """Persist removal of one entry from the recent list."""
        self.project_ctrl.remove_recent_project(path)

    def _on_home_clear_recent(self):
        """Persist clearing of the entire recent list."""
        self.project_ctrl.clear_recent_projects()

    def connect_rect_item_signals(self, rect_item, force_reconnect: bool = False): return self.rect_item_ctrl.connect_rect_item_signals(rect_item, force_reconnect=force_reconnect)
    def apply_inpaint_patches(self, patches): return self.image_ctrl.apply_inpaint_patches(patches)
    def render_settings(self): return self.text_ctrl.render_settings()
    def load_image(self, file_path: str) -> np.ndarray: return self.image_ctrl.load_image(file_path)
    def get_selected_page_paths(self) -> list[str]:
        selected_paths: list[str] = []
        seen: set[str] = set()
        for item in self.page_list.selectedItems():
            path = item.data(QtCore.Qt.ItemDataRole.UserRole)
            if not isinstance(path, str) or path not in self.image_files:
                idx = self.page_list.row(item)
                if 0 <= idx < len(self.image_files):
                    path = self.image_files[idx]
            if isinstance(path, str) and path in self.image_files and path not in seen:
                selected_paths.append(path)
                seen.add(path)
        return selected_paths


    def restore_text_blocks(self):
        if self.blk_list:
            self.pipeline.load_box_coords(self.blk_list)

    def _any_undo_dirty(self) -> bool:
        for stack in self.undo_stacks.values():
            try:
                if stack and not stack.isClean():
                    return True
            except Exception:
                continue
        return False

    def has_unsaved_changes(self) -> bool:
        return bool(self._manual_dirty) or self._any_undo_dirty()

    def _bump_dirty_revision(self, *_, page_path=None):
        self._dirty_revision += 1
        if page_path is not None and page_path in self.image_files:
            if not hasattr(self, "_page_undo_revisions"):
                self._page_undo_revisions = {}
            self._page_undo_revisions[page_path] = self._page_undo_revisions.get(page_path, 0) + 1
        try:
            self.project_ctrl.notify_project_dirty_revision_changed()
        except Exception:
            pass

    def mark_project_dirty(self):
        if getattr(self.settings_page, "_loading_settings", False):
            return
        self._bump_dirty_revision()
        self._manual_dirty = True
        self._update_window_modified()
        self.workflow_state_changed.emit()

    def _on_auto_story_memory_edited(self):
        self.auto_story_memory = self.settings_page.ui.llms_page.auto_story_memory.toPlainText()
        self.mark_project_dirty()

    def _display_auto_story_memory(self, memory: str):
        editor = self.settings_page.ui.llms_page.auto_story_memory
        blocker = QtCore.QSignalBlocker(editor)
        editor.setPlainText(memory)
        del blocker
        self.context_panel.set_auto_memory(memory)
        self.mark_project_dirty()

    def clear_story_memory(self):
        self.pipeline.batch_processor._reviewed_inputs.clear()
        self.auto_story_memory = ""
        self.summarized_story_pages.clear()
        for state in self.image_states.values():
            state.pop("story_facts", None)
        self.settings_page.ui.llms_page.auto_story_memory.clear()
        self.settings_page.ui.llms_page.story_memory_status.clear()
        self.context_panel.story_memory_status.clear()
        self.mark_project_dirty()

    def review_previous_translations(self):
        if not self.loading.isHidden() or self._batch_active or self.task_runner_ctrl.is_processing_queue:
            return
        if not self.settings_page.get_llm_settings().get("auto_story_memory_enabled", False):
            self.context_panel.story_memory_status.setText(self.tr("Enable automatic story memory before reviewing translations."))
            return
        self.text_ctrl._commit_pending_text_command()
        self.image_ctrl.save_current_image_state()
        self.loading.setVisible(True)
        self.context_panel.review_translations.setEnabled(False)

        def finish():
            self.loading.setVisible(False)
            self.context_panel.review_translations.setEnabled(True)
            self.refresh_retranslate_page_button()

        self.run_threaded(self.pipeline.batch_processor.review_memory_translations,
                          lambda _: self.mark_project_dirty(),
                          lambda error: self.story_memory_failed.emit(str(error[1])), finish)

    def rebuild_project_story_memory(self):
        """Rebuild a rolling summary from saved page translations without rewriting them."""
        if not self.image_files:
            self.context_panel.story_memory_status.setText(self.tr("No project pages to summarize."))
            return
        if (
            not self.loading.isHidden()
            or self._batch_active
            or getattr(self.task_runner_ctrl, "is_processing_queue", False)
        ):
            self.context_panel.story_memory_status.setText(self.tr("Wait for translation to finish."))
            return

        self.text_ctrl._commit_pending_text_command()
        self.image_ctrl.save_current_image_state()

        pages = [
            (path, translated_page_lines(self.image_states.get(path, {}).get("blk_list", [])))
            for path in self.image_files
        ]
        pages = [(path, lines) for path, lines in pages if lines]
        from modules.translation.story_facts import source_lines
        source_paths = [p for p in self.image_files if source_lines(self.image_states.get(p, {}).get('blk_list', []))]
        if not source_paths:
            self.context_panel.story_memory_status.setText(self.tr("No source text to summarize."))
            return

        first_state = self.image_states.get(source_paths[0], {})
        source_lang = first_state.get("source_lang") or to_canonical_language_name(
            self.s_combo.currentText(), self.lang_mapping
        )
        target_lang = first_state.get("target_lang") or to_canonical_language_name(
            self.t_combo.currentText(), self.lang_mapping
        )
        try:
            translator = Translator(self, source_lang, target_lang)
        except Exception as exc:
            self.context_panel.story_memory_status.setText(str(exc))
            return
        if not translator.is_llm_engine:
            self.context_panel.story_memory_status.setText(self.tr("Select an AI translator first."))
            return

        self.pipeline.batch_processor._reviewed_inputs.clear()
        story_notes = self.settings_page.get_llm_settings().get("project_memory", "").strip()
        project_identity = (self.project_file, tuple(self.image_files))
        dirty_revision = self._dirty_revision
        self.context_panel.rebuild_memory.setEnabled(False)
        self.context_panel.retranslate_pages.setEnabled(False)
        self.loading.setVisible(True)
        self.translate_button.setEnabled(False)
        self.retranslate_page_button.setEnabled(False)
        self.disable_hbutton_group()
        self.context_panel.story_memory_status.setText(
            self.tr("Rebuilding memory from {count} source pages...").format(count=len(source_paths))
        )

        def work():
            if hasattr(translator.engine, "extract_story_facts"):
                from modules.translation.story_facts import rebuild_checkpoints
                return rebuild_checkpoints(
                    translator.engine, self.image_files, self.image_states, story_notes,
                    lambda current, total: self.story_memory_rebuild_progress.emit(current, total),
                    lambda: bool(self.current_worker and self.current_worker.is_cancelled))
            return rebuild_story_memory(
                translator.engine, pages, story_notes,
                lambda current, total: self.story_memory_rebuild_progress.emit(current, total),
                lambda: bool(self.current_worker and self.current_worker.is_cancelled),
            )

        def apply_result(result):
            if (self.project_file, tuple(self.image_files)) != project_identity or self._dirty_revision != dirty_revision:
                self.context_panel.story_memory_status.setText(
                    self.tr("Project changed during rebuild. Run it again to include the latest edits.")
                )
                return
            memory, summarized_paths = result
            if isinstance(summarized_paths, dict):
                for path, state in self.image_states.items():
                    state.pop("story_facts", None)
                    if path in summarized_paths:
                        state["story_facts"] = summarized_paths[path]
                summarized_paths = set(summarized_paths)
            self.summarized_story_pages = summarized_paths
            self.auto_story_memory = memory
            self.story_memory_updated.emit(memory)
            self.context_panel.story_memory_status.setText(
                self.tr("Memory rebuilt from {count} source pages. Review earlier translations to apply later evidence.").format(
                    count=len(summarized_paths)
                )
            )

        def show_error(error_tuple):
            self.context_panel.story_memory_status.setText(
                self.tr("Memory rebuild failed: {error}").format(error=error_tuple[1])
            )

        def finish():
            self.context_panel.rebuild_memory.setEnabled(True)
            self.context_panel.retranslate_pages.setEnabled(True)
            self.loading.setVisible(False)
            self.translate_button.setEnabled(True)
            self.refresh_retranslate_page_button()
            self.enable_hbutton_group()

        self.run_threaded(work, apply_result, show_error, finish)

    def set_project_clean(self):
        self._manual_dirty = False
        for stack in self.undo_stacks.values():
            try:
                stack.setClean()
            except Exception:
                continue
        self._update_window_modified()

    def _update_window_modified(self):
        try:
            self.setWindowModified(self.has_unsaved_changes())
        except Exception:
            pass

    def _finish_close_after_save(self):
        self._skip_close_prompt = not self.has_unsaved_changes()
        self.close()

    def _retry_close_after_save(self):
        if getattr(self, "_is_shutting_down", False):
            return
        if self.project_ctrl.has_pending_saves():
            QtCore.QTimer.singleShot(100, self, self._retry_close_after_save)
            return
        self._waiting_for_save_close = False
        self.close()

    def push_command(self, command):
        if self.undo_group.activeStack():
            self.undo_group.activeStack().push(command)

    def _selected_delete_targets(self):
        targets = []
        seen = set()

        for rect_item in self.image_viewer.get_selected_rectangles():
            rect_coords = rect_item.mapRectToScene(rect_item.rect()).getCoords()
            blk = self.rect_item_ctrl.find_corresponding_text_block(rect_coords, 0.5)
            text_item = None
            for candidate in self.image_viewer.text_items:
                if self.text_ctrl._find_text_block_for_item(candidate) is blk:
                    text_item = candidate
                    break

            key = ("blk", id(blk)) if blk is not None else ("rect", id(rect_item))
            if key in seen:
                continue
            seen.add(key)
            targets.append((rect_item, text_item, blk))

        for text_item in self.image_viewer.get_selected_text_items():
            blk = self.text_ctrl._find_text_block_for_item(text_item)
            rect_item = self.rect_item_ctrl.find_corresponding_rect(blk, 0.5) if blk else None
            key = ("blk", id(blk)) if blk is not None else ("text", id(text_item))
            if key in seen:
                continue
            seen.add(key)
            targets.append((rect_item, text_item, blk))

        if not targets and self.curr_tblock:
            targets.append((
                self.image_viewer.selected_rect,
                self.curr_tblock_item,
                self.curr_tblock,
            ))

        return targets

    def delete_selected_box(self):
        targets = [target for target in self._selected_delete_targets() if target[2] is not None]
        if not targets:
            return

        stack = self.undo_group.activeStack()
        if stack is None:
            return

        if len(targets) > 1:
            stack.beginMacro("delete_selected_boxes")
        try:
            for rect_item, text_item, blk in targets:
                command = DeleteBoxesCommand(
                    self,
                    rect_item,
                    text_item,
                    blk,
                    self.blk_list,
                )
                stack.push(command)
        finally:
            if len(targets) > 1:
                stack.endMacro()

    def batch_mode_selected(self):
        self.disable_hbutton_group()
        self.translate_button.setEnabled(True)
        self.cancel_button.setEnabled(False)
        self._remember_workflow()

    def manual_mode_selected(self):
        self.enable_hbutton_group()
        self.translate_button.setEnabled(False)
        self.cancel_button.setEnabled(False)
        self._remember_workflow()

    def _remember_workflow(self, *_args):
        values = {"mode": "manual" if self.manual_radio.isChecked() else "automatic",
                  "use_existing_regions": self.use_existing_regions_checkbox.isChecked()}
        changed = values != self.workflow_settings
        self.workflow_settings = values
        if changed and self.image_files:
            self.mark_project_dirty()
        self.workflow_state_changed.emit()

    def on_manual_finished(self):
        self.loading.setVisible(False)
        self.refresh_workflow_actions()

    def run_threaded(self, callback: Callable, result_callback: Callable=None,
                    error_callback: Callable=None, finished_callback: Callable=None,
                    *args, **kwargs):
        def work(*work_args, **work_kwargs):
            with self.pipeline.model_operation():
                return callback(*work_args, **work_kwargs)
        return self.task_runner_ctrl.run_threaded(
            work, result_callback, error_callback, finished_callback, *args, **kwargs
        )


    def clear_operation_queue(self):
        self.task_runner_ctrl.clear_operation_queue()

    def cancel_current_task(self):
        self.task_runner_ctrl.cancel_current_task()
        from modules.ocr.factory import OCRFactory
        OCRFactory.cancel_active()
        from modules.translation.factory import TranslationFactory
        TranslationFactory.cancel_active()

    def run_finish_only(self, finished_callback: Callable, error_callback: Callable = None):
        self.task_runner_ctrl.run_finish_only(finished_callback, error_callback)

    def default_error_handler(self, error_tuple: Tuple):
        exctype, value, traceback_str = error_tuple
        
        # Handle HTTP Errors (Server-side)
        if issubclass(exctype, requests.exceptions.HTTPError):
            response = value.response
            if response is not None:
                status_code = response.status_code
                
                # Content Flagged / Moderation Blocked
                if status_code == 400:
                    try:
                        detail = response.json().get('detail', {})
                        err_type = detail.get('type') if isinstance(detail, dict) else ""
                        if err_type == 'CONTENT_FLAGGED_UNSAFE':
                            Messages.show_content_flagged_error(self)
                            self.loading.setVisible(False)
                            self.enable_hbutton_group()
                            return
                    except Exception:
                        pass # Fall through if parsing fails
                        
                # Server Errors (5xx)
                if 500 <= status_code < 600:
                    # Try to determine context from error type for better messaging
                    context = None
                    try:
                        detail = response.json().get('detail', {})
                        if isinstance(detail, dict):
                            err_type = detail.get('type', '')
                            if 'OCR' in err_type:
                                context = 'ocr'
                            elif 'TRANSLAT' in err_type:
                                context = 'translation'
                    except Exception:
                        pass
                    
                    Messages.show_server_error(self, status_code, context)
                    self.loading.setVisible(False)
                    self.enable_hbutton_group()
                    return

            # If not handled above, fall through to generic error (with traceback)
            error_msg = f"An error occurred:\n{exctype.__name__}: {value}"
            error_msg_trcbk = f"An error occurred:\n{exctype.__name__}: {value}\n\nTraceback:\n{traceback_str}"
            Messages.show_error_with_copy(self, self.tr("Error"), error_msg, error_msg_trcbk)

        # Handle Network Errors (Connection, Timeout, etc.)
        elif issubclass(exctype, requests.exceptions.RequestException):
            Messages.show_network_error(self)

        else:
            error_msg = f"An error occurred:\n{exctype.__name__}: {value}"
            error_msg_trcbk = f"An error occurred:\n{exctype.__name__}: {value}\n\nTraceback:\n{traceback_str}"
            print(error_msg_trcbk)
            Messages.show_error_with_copy(self, self.tr("Error"), error_msg, error_msg_trcbk)

        self.loading.setVisible(False)
        self.enable_hbutton_group()

    def _start_batch_report(self, batch_paths: list[str]):
        self.batch_report_ctrl.start_batch_report(batch_paths)

    def _finalize_batch_report(self, was_cancelled: bool):
        return self.batch_report_ctrl.finalize_batch_report(was_cancelled)

    def show_latest_batch_report(self):
        self.batch_report_ctrl.show_latest_batch_report()

    def register_batch_skip(self, image_path: str, skip_reason: str, error: str):
        self.batch_report_ctrl.register_batch_skip(image_path, skip_reason, error)

    def start_batch_process(self):
        try:
            if self._memlogger is not None:
                self._memlogger.emit("batch_start_all")
        except Exception:
            pass
        self._run_batch_for_paths(self.image_files)

    def batch_translate_selected(self, selected_file_names: list[str]):
        try:
            if self._memlogger is not None:
                self._memlogger.emit("batch_start_selected")
        except Exception:
            pass
        # map base‐name back to full paths
        selected_paths = [
            p for p in self.image_files
            if os.path.basename(p) in selected_file_names
        ]
        self._run_batch_for_paths(selected_paths)

    def retry_skipped_batch_images(self):
        report = getattr(self.batch_report_ctrl, "_latest_batch_report", None)
        if not report:
            return

        skipped_entries = report.get("skipped_entries", [])
        retry_paths = [
            entry.get("image_path")
            for entry in skipped_entries
            if isinstance(entry.get("image_path"), str)
            and entry.get("image_path") in self.image_files
        ]
        self._run_batch_for_paths(retry_paths)

    def _run_batch_for_paths(self, batch_paths: list[str]):
        unique_paths: list[str] = []
        seen: set[str] = set()
        for path in batch_paths or []:
            if not isinstance(path, str):
                continue
            if path not in self.image_files or path in seen:
                continue
            seen.add(path)
            unique_paths.append(path)

        if not unique_paths:
            return

        for path in unique_paths:
            tgt = self.image_states[path]['target_lang']
            if not validate_settings(self, tgt):
                return

        self.text_ctrl._commit_pending_text_command()
        use_existing_regions = self.use_existing_regions_checkbox.isChecked()
        if use_existing_regions:
            self.image_ctrl.save_current_image_state()

        self.image_ctrl.clear_page_skip_errors_for_paths(unique_paths)
        self._start_batch_report(unique_paths)
        self.selected_batch = [] if len(unique_paths) == len(self.image_files) else unique_paths

        if self.manual_radio.isChecked():
            self.automatic_radio.setChecked(True)
            self.batch_mode_selected()
        self._batch_active = True
        self.batch_report_ctrl.refresh_button_state()
        self._batch_cancel_requested = False
        self.translate_button.setEnabled(False)
        self.retranslate_page_button.setEnabled(False)
        self.cancel_button.setEnabled(True)
        self.save_as_project_button.setEnabled(False)
        self.progress_bar.setVisible(True)

        self.run_threaded(
            lambda: self.pipeline.batch_process(unique_paths, use_existing_regions),
            None,
            self.default_error_handler,
            self.on_batch_process_finished,
        )

    def on_batch_process_finished(self):
        try:
            if self._memlogger is not None:
                self._memlogger.emit("batch_finished")
        except Exception:
            pass
        was_cancelled = self._batch_cancel_requested
        report = self._finalize_batch_report(was_cancelled)
        self._batch_active = False
        self.batch_report_ctrl.refresh_button_state()
        self._batch_cancel_requested = False
        self.progress_bar.setVisible(False)
        self.translate_button.setEnabled(True)
        self.refresh_retranslate_page_button()
        self.cancel_button.setEnabled(True)
        self.save_as_project_button.setEnabled(True)
        self.selected_batch = []
        if report and report["skipped_count"] > 0:
            Messages.show_batch_skipped_summary(self, report["skipped_count"])
        elif not was_cancelled:
            Messages.show_translation_complete(self)

        # Trigger autosave after batch to persist batch report
        if report:
            self.project_ctrl.autosave_project(prefer_project_file=True)

    def disable_hbutton_group(self):
        for button in self.hbutton_group.get_button_group().buttons():
            button.setEnabled(False)

    def enable_hbutton_group(self):
        self.refresh_workflow_actions()

    @QtCore.Slot()
    def _schedule_workflow_refresh(self):
        self._workflow_refresh.start()

    def refresh_workflow_actions(self):
        paths = self.get_selected_page_paths()
        if not paths and 0 <= self.curr_img_idx < len(self.image_files):
            paths = [self.image_files[self.curr_img_idx]]
        busy = (not self.loading.isHidden() or self._batch_active or self._retranslation_active
                or self.ocr_review_ctrl._reading or self.ocr_review_ctrl._translation_busy)
        self.translate_button.setEnabled(bool(self.image_files) and self.automatic_radio.isChecked() and not busy)
        states = []
        for path in paths:
            state = dict(self.image_states.get(path, {}))
            rendered = None
            if path == self.manual_workflow_ctrl._current_file_path():
                state["blk_list"] = self.blk_list
                state["brush_strokes"] = self.image_viewer.save_brush_strokes()
                state["target_lang"] = to_canonical_language_name(self.t_combo.currentText(), self.lang_mapping)
                rendered = {block.object_id or id(block) for item in self.image_viewer.text_items
                            if (block := self.text_ctrl._find_text_block_for_item(item)) is not None}
            has_image = path != self.manual_workflow_ctrl._current_file_path() or self.image_viewer.hasPhoto()
            states.append(evaluate_actions(state, rendered_ids=rendered, busy=busy, has_image=has_image))
        scope = self.tr("Current page") if len(paths) == 1 else self.tr("Selected pages: {count}").format(count=len(paths))
        names = ("detect", "ocr", "translate", "segment", "clean", "render")
        for button, name in zip(self.hbutton_group.get_button_group().buttons(), names):
            ready = [state[name] for state in states if state[name].enabled]
            button.setEnabled(self.manual_radio.isChecked() and bool(ready))
            reason = (self.tr("Ready: {count}").format(count=sum(state.count for state in ready)) if ready
                      else self.tr(states[0][name].reason) if states else self.tr("Open an image first."))
            if ready and not self.manual_radio.isChecked():
                reason = self.tr("Switch to Manual mode.")
            button.setToolTip(scope + ": " + reason)
        clean = any(state["clean"].enabled for state in states)
        self.clean_mask_button.setEnabled(clean)
        if hasattr(self, "workflow_status"):
            blocks = self.blk_list
            target = to_canonical_language_name(self.t_combo.currentText(), self.lang_mapping)
            missing = len([block for block in self.text_ctrl.unrendered_blocks() if is_renderable_translation(block.translation)])
            self.workflow_status.setText(self.tr(
                "{scope} · {regions} regions · {pending} pending translations · {missing} missing boxes").format(
                    scope=scope, regions=len(blocks), pending=sum(needs_translation(block, target) for block in blocks), missing=missing))
        self.ocr_review_ctrl.refresh_actions()
        self.refresh_retranslate_page_button()
        if busy:
            self.retranslate_page_button.setEnabled(False)
            self.retranslate_current_page_action.setEnabled(False)
            self.retranslate_all_pages_action.setEnabled(False)

    def block_detect(self, load_rects: bool = True):
        if not self._manual_action_allowed(0):
            return
        self.manual_workflow_ctrl.block_detect(load_rects)

    def finish_ocr_translate(self, single_block=False):
        self.manual_workflow_ctrl.finish_ocr_translate(single_block)

    def ocr(self, single_block=False):
        if not self._manual_action_allowed(1, single_block):
            return
        self.manual_workflow_ctrl.ocr(single_block)

    def translate_image(self, single_block=False, force_retranslate=False, *, suggest_alternatives=False):
        if not force_retranslate and not self._manual_action_allowed(2, single_block):
            return
        self.manual_workflow_ctrl.translate_image(
            single_block, force_retranslate=force_retranslate, suggest_alternatives=suggest_alternatives
        )

    def _manual_action_allowed(self, index, single_block=False):
        names = ("detect", "ocr", "translate", "segment", "clean", "render")
        if single_block:
            rect = self.image_viewer.selected_rect
            availability = self.rect_item_ctrl._block_actions(rect)[names[index]]
            ready, reason = availability.enabled, self.tr(availability.reason)
        else:
            self.refresh_workflow_actions()
            button = self.hbutton_group.get_button_group().buttons()[index]
            ready, reason = button.isEnabled(), button.toolTip()
        if not ready:
            self.workflow_status.setText(reason)
        return ready

    def retranslate_current_page(self):
        self.manual_workflow_ctrl.translate_image(
            force_retranslate=True,
            current_page_only=True,
        )

    def retranslate_all_pages(self):
        self.manual_workflow_ctrl.translate_image(
            force_retranslate=True,
            page_paths=list(self.image_files),
        )

    def refresh_retranslate_page_button(self) -> None:
        """Enable explicit retranslation only for scopes containing source text."""
        blocks = []
        if 0 <= self.curr_img_idx < len(self.image_files):
            current_path = self.image_files[self.curr_img_idx]
            blocks = self.image_states.get(current_path, {}).get("blk_list", [])
        else:
            blocks = self.blk_list

        has_source = any(has_translatable_content(getattr(block, "text", "")) for block in blocks)
        busy = bool(not self.loading.isHidden() or self._batch_active)
        has_story_text = any(
            has_translatable_content(getattr(block, "text", ""))
            for path in self.image_files
            for block in self.image_states.get(path, {}).get("blk_list", [])
        )
        self.retranslate_current_page_action.setEnabled(has_source and not busy)
        self.retranslate_all_pages_action.setEnabled(has_story_text and not busy)
        self.retranslate_page_button.setEnabled((has_source or has_story_text) and not busy)
        rule_controller = getattr(self, "translation_rule_ctrl", None)
        if rule_controller is not None:
            rule_controller.refresh()

    def _get_visible_text_items(self):
        return self.manual_workflow_ctrl._get_visible_text_items()

    def update_translated_text_items(self, single_blk: bool):
        self.manual_workflow_ctrl.update_translated_text_items(single_blk)

    def inpaint_and_set(self):
        self.manual_workflow_ctrl.inpaint_and_set()

    def blk_detect_segment(self, result): 
        self.manual_workflow_ctrl.blk_detect_segment(result)

    def load_segmentation_points(self):
        self.manual_workflow_ctrl.load_segmentation_points()
                
    def _on_segmentation_bboxes_ready(self, results):
        self.manual_workflow_ctrl._on_segmentation_bboxes_ready(results)

    def update_progress(self, index: int, total_images: int, step: int, total_steps: int, change_name: bool):
        if self._batch_cancel_requested:
            return

        # Assign weights to image processing and archiving (adjust as needed)
        image_processing_weight = 0.9
        archiving_weight = 0.1

        archive_info_list = self.file_handler.archive_info
        total_archives = len(archive_info_list)
        image_list = self.selected_batch if self.selected_batch else self.image_files

        if change_name:
            if index < total_images:
                im_path = image_list[index]
                im_name = os.path.basename(im_path)
                self.progress_bar.setFormat(QCoreApplication.translate('Messages', 'Processing:') + f" {im_name} . . . %p%")
            else:
                archive_index = index - total_images
                self.progress_bar.setFormat(QCoreApplication.translate('Messages', 'Archiving:') + f" {archive_index + 1}/{total_archives} . . . %p%")

        if index < total_images:
            # Image processing progress
            task_progress = (index / total_images) * image_processing_weight
            step_progress = (step / total_steps) * (1 / total_images) * image_processing_weight
        else:
            # Archiving progress
            archive_index = index - total_images
            task_progress = image_processing_weight + (archive_index / total_archives) * archiving_weight
            step_progress = (step / total_steps) * (1 / total_archives) * archiving_weight

        progress = (task_progress + step_progress) * 100 
        self.progress_bar.setValue(int(progress))

    def _display_page_translation_progress(self, completed: int, total: int, message: str):
        if self._batch_cancel_requested:
            return
        self.progress_bar.setRange(0, 100)
        self.progress_bar.setValue(int(100 * completed / max(1, total)))
        self.progress_bar.setFormat(message + " — %p%")
        self.progress_bar.setVisible(True)

    def on_download_event(self, status: str, name: str):
        """Show a loading-type MMessage while models/files are being downloaded."""
        # Keep a counter of active downloads to handle multiple files
        if not hasattr(self, "_active_downloads"):
            self._active_downloads = 0
        if not hasattr(self, "_download_message"):
            self._download_message = None

        if status == 'start':
            self._active_downloads += 1
            # Create a persistent loading message if not already shown
            if self._download_message is None:
                try:
                    # Extract just the filename and use it in the initial message
                    import os
                    filename = os.path.basename(name)
                    # Use a specific message with the filename
                    self._download_message = MMessage.loading(self.tr(f"Downloading model file: {filename}"), parent=self)
                except Exception:
                    # If loading message cannot be shown, do nothing; avoid touching global spinner here
                    pass
            else:
                # Optionally update text with the most recent file name
                try:
                    # Extract just the filename from the path/name and format the message
                    import os
                    filename = os.path.basename(name)
                    # Access the internal label to update text
                    self._download_message._content_label.setText(self.tr(f"Downloading model file: {filename}"))
                except Exception:
                    pass
        elif status == 'end':
            self._active_downloads = max(0, self._active_downloads - 1)
            if self._active_downloads == 0:
                # Close the loading message
                try:
                    if self._download_message is not None:
                        self._download_message.close()
                finally:
                    self._download_message = None
                # Do not change the main window loading spinner here; it's managed by the running task lifecycle

    def keyPressEvent(self, event):
        if event.key() == QtCore.Qt.Key_Left:
            self.image_ctrl.navigate_images(-1)
        elif event.key() == QtCore.Qt.Key_Right:
            self.image_ctrl.navigate_images(1)
        else:
            super().keyPressEvent(event)

    def closeEvent(self, event):
        try:
            self.text_ctrl._commit_pending_text_command()
        except Exception:
            pass
        if self.project_ctrl.has_pending_saves():
            event.ignore()
            if not getattr(self, "_waiting_for_save_close", False):
                self._waiting_for_save_close = True
                MMessage.info(self.tr("Waiting for the project save to finish before closing…"), parent=self, duration=3)
                QtCore.QTimer.singleShot(100, self, self._retry_close_after_save)
            return
        if not getattr(self, "_skip_close_prompt", False):
            if self.has_unsaved_changes():
                choice = UnsavedChangesDialog(self).exec()
                if choice == UnsavedChangesDialog.SAVE:
                    self.project_ctrl.thread_save_project(
                        post_save_callback=self._finish_close_after_save
                    )
                    event.ignore()
                    return
                if choice != UnsavedChangesDialog.DISCARD:
                    event.ignore()
                    return
        else:
            self._skip_close_prompt = False

        if not self.settings_page.cancel_xiaomi_installation():
            self._skip_close_prompt = True
            event.ignore()
            QtCore.QTimer.singleShot(100, self, self.close)
            return

        self.floating_text_toolbar.dispose()
        self.project_ctrl.shutdown_autosave(clear_recovery=True)
        self.shutdown()

        # Save all settings when the application is closed
        self.settings_page.save_settings()
        self.project_ctrl.save_main_page_settings()
        self.image_ctrl.cleanup()
        
        # Delete temp archive folders
        for archive in self.file_handler.archive_info:
            temp_dir = archive['temp_dir']
            if os.path.exists(temp_dir): 
                shutil.rmtree(temp_dir)  

        for root, dirs, files in os.walk(self.temp_dir, topdown=False):
            for name in files:
                os.remove(os.path.join(root, name))
            for name in dirs:
                os.rmdir(os.path.join(root, name))
        os.rmdir(self.temp_dir)

        super().closeEvent(event)

    def shutdown(self):
        if getattr(self, "_is_shutting_down", False):
            return
        self._is_shutting_down = True
        self._model_cache_timer.stop()
        self.pipeline.close_model_state()

        self.batch_report_ctrl.shutdown()

        try:
            self.cancel_current_task()
        except Exception:
            pass

        try:
            self.threadpool.clear()
            self.threadpool.waitForDone(2000)
        except Exception:
            pass
